using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Search;

namespace HermitCrab.Engine.Library.Updates;

/// <summary>How a check for a library update went.</summary>
public enum LibraryUpdateOutcome
{
    /// <summary>Updates are turned off, or this HermitCrab trusts no key: nothing was fetched.</summary>
    Off,

    /// <summary>Not checked: the last check was too recent, another HermitCrab is checking, or the copy here already has
    /// the missing recipes.</summary>
    NotDue,

    /// <summary>The download didn't happen: offline, a server error, or the cache couldn't be written.</summary>
    Failed,

    /// <summary>The published file is the one already here, or one no newer than the library HermitCrab was built with.</summary>
    Unchanged,

    /// <summary>The published file was refused; nothing changed.</summary>
    Refused,

    /// <summary>A newer library was verified and saved as the last good copy.</summary>
    Saved,
}

/// <param name="Outcome">How it went.</param>
/// <param name="Note">One plain sentence for the Log; null when there's nothing worth saying.</param>
public sealed record LibraryUpdate(LibraryUpdateOutcome Outcome, string? Note = null);

/// <param name="Newer">The last good copy, verified again just now, when it's newer than the built-in library; null
/// means use the built-in one.</param>
/// <param name="Note">One plain sentence for the Log when a copy was there but set aside.</param>
public sealed record LibraryLoad(VerifiedLibrary? Newer, string? Note = null);

/// <summary>
/// Library updates on this machine (docs/how-it-works.md#library-updates): at most once a day, in the background,
/// download the published signed library, and keep it as the last good copy in HermitCrab's cache once
/// <see cref="SignedLibrary.Accept"/> passes it. Loading the library takes the copy only after verifying it again,
/// because any program can write to the cache. Nothing here throws for a network or file problem: a failure leaves
/// the built-in library, and a sentence for the Log.
///
/// The cache holds <see cref="CopyName"/>, the whole signed file; <see cref="StateName"/>, when it last checked and when
/// it last checked for missing recipes; and <see cref="LockName"/>, held while a check runs, so two HermitCrabs never
/// check at once. A download must be newer than the copy, but nothing else is remembered: with the copy lost, an older
/// signed library can be accepted again, which can only lack newer entries, since published versions never change.
/// </summary>
public sealed class LibraryUpdates
{
    /// <summary>The rolling GitHub release the library is published to (docs/releasing.md#library-updates).</summary>
    public static readonly Uri Address = new("https://github.com/hermitcrab-sh/hermitcrab/releases/download/library/hermitcrab-library.signed");

    public const string CopyName = "library.signed";

    public const string StateName = "library-updates.json";

    public const string LockName = "library-updates.lock";

    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>The longest a whole check may take, body included: the HTTP client's own timeout stops at the headers.</summary>
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromSeconds(60);

    /// <summary>How often <see cref="CheckForAsync"/> may check again for the same missing recipes.</summary>
    public static readonly TimeSpan AskInterval = TimeSpan.FromHours(1);

    /// <summary>The largest state file read; a bigger one counts as no state.</summary>
    internal const int MaxStateSize = 8 * 1024;

    private static readonly TimeSpan LockPoll = TimeSpan.FromMilliseconds(100);

    private readonly string _folder;
    private readonly IIndexDownloader _downloader;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyList<string> _trustedKeys;
    private readonly LibraryBaseline _builtIn;
    private readonly Uri _address;

    /// <param name="cacheFolder">HermitCrab's cache folder on this machine (<see cref="HermitCrabCache"/>).</param>
    /// <param name="downloader">Over HTTPS: <see cref="HttpIndexDownloader.Shared"/>, except in tests.</param>
    /// <param name="clock">For "once a day".</param>
    /// <param name="trustedKeys">The keys a file must be signed with: <see cref="LibraryKeys.Trusted"/>, except in tests.</param>
    /// <param name="builtIn">The library HermitCrab was built with.</param>
    /// <param name="address">Where it's published: <see cref="Address"/>, except in tests. HTTPS only.</param>
    public LibraryUpdates(string cacheFolder, IIndexDownloader downloader, TimeProvider clock, IReadOnlyList<string> trustedKeys, LibraryBaseline builtIn,
        Uri? address = null)
    {
        _folder = cacheFolder;
        _downloader = downloader;
        _clock = clock;
        _trustedKeys = trustedKeys;
        _builtIn = builtIn;
        _address = address ?? Address;
        if (_address.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Library updates download over HTTPS only.", nameof(address));
        }
    }

    /// <summary>Whether this HermitCrab trusts any key, and so can take a library update at all.</summary>
    public bool CanUpdate => _trustedKeys.Count > 0;

    public string CopyPath => Path.Combine(_folder, CopyName);

    public string StatePath => Path.Combine(_folder, StateName);

    public string LockPath => Path.Combine(_folder, LockName);

    /// <summary>The longest a check may take, body included: <see cref="DefaultDeadline"/>, shorter in tests.</summary>
    internal TimeSpan Deadline { get; init; } = DefaultDeadline;

    /// <summary>The library to use instead of the built-in one, if any: the last good copy, verified again now, when
    /// updates are on and it's newer than the built-in library. Reads only; never downloads.</summary>
    public LibraryLoad Load(bool enabled)
    {
        if (!enabled || !CanUpdate)
        {
            return new(null);
        }

        var (file, problem, _) = ReadCopy();
        if (problem is not null)
        {
            return new(null, SetAside(problem));
        }

        if (file is null)
        {
            return new(null);
        }

        var check = SignedLibrary.Accept(file, _trustedKeys, _builtIn, lastAccepted: null);
        return check switch
        {
            { Library: { } accepted } => new(accepted),
            { Refusal: LibraryRefusal.NotNewer } => new(null),   // a release caught up with it
            _ => new(null, SetAside(check.Reason!)),
        };
    }

    private static string SetAside(string reason) =>
        $"The library update downloaded earlier was set aside, and HermitCrab uses the library it was built with: {reason}.";

    /// <summary><see cref="CheckAsync"/> on the thread pool, so the caller never waits for it. It never throws, and its
    /// task never faults: anything unforeseen comes back as <see cref="LibraryUpdateOutcome.Failed"/>.</summary>
    public Task<LibraryUpdate> CheckInBackground(bool enabled) => Task.Run(async () =>
    {
        try
        {
            return await CheckAsync(enabled).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            return new LibraryUpdate(LibraryUpdateOutcome.Failed, $"Couldn't check for a library update: {e.GetType().Name}: {e.Message}");
        }
    });

    /// <summary>Download the published library if a day has passed since the last check (or the copy here is
    /// damaged), and keep it if <see cref="SignedLibrary.Accept"/> passes it. A new copy is used from the next
    /// <see cref="Load"/>. It sends nothing the package-index downloads don't: a GET, with HermitCrab's version in the
    /// User-Agent. Another HermitCrab holding the lock means it's checking already, so this doesn't. It gives up after
    /// <see cref="Deadline"/>; only <paramref name="ct"/> being cancelled throws.</summary>
    public Task<LibraryUpdate> CheckAsync(bool enabled, CancellationToken ct = default) => CheckWithAsync(enabled, null, null, Deadline, ct);

    /// <summary><see cref="CheckAsync"/> now, a day since the last check or not, because the spec names recipes the
    /// library in use hasn't got (<paramref name="missing"/>): but not for the same recipes again within
    /// <see cref="AskInterval"/>, so a recipe no library has doesn't make every run download. When another HermitCrab
    /// holds the lock, it waits for it; then, before downloading, <paramref name="found"/> looks at the copy here and says
    /// whether that has them. It gives up after <paramref name="deadline"/>, waiting included.</summary>
    public Task<LibraryUpdate> CheckForAsync(bool enabled, IReadOnlyCollection<LibraryRef> missing, Func<bool> found, TimeSpan deadline,
        CancellationToken ct = default) =>
        CheckWithAsync(enabled, AskedFor(missing), found, deadline, ct);

    // The missing recipes as one short value for the state, the same whatever their order.
    private static string AskedFor(IEnumerable<LibraryRef> missing) =>
        Sha256(Encoding.UTF8.GetBytes(string.Join('\n', missing.Select(m => m.ToString()).Distinct().Order(StringComparer.Ordinal))));

    private async Task<LibraryUpdate> CheckWithAsync(bool enabled, string? asking, Func<bool>? found, TimeSpan limit, CancellationToken ct)
    {
        if (!enabled || !CanUpdate)
        {
            return new(LibraryUpdateOutcome.Off);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(limit);
        try
        {
            var held = await LockAsync(wait: asking is not null, deadline.Token).ConfigureAwait(false);
            if (held is null)
            {
                return new(LibraryUpdateOutcome.NotDue);
            }

            await using (held.ConfigureAwait(false))
            {
                return found?.Invoke() == true ? new(LibraryUpdateOutcome.NotDue) : await CheckCoreAsync(asking, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failed($"it didn't finish within {limit.TotalSeconds:0.#} seconds");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException)
        {
            return Failed(e.Message);
        }
    }

    private static LibraryUpdate Failed(string why) => new(LibraryUpdateOutcome.Failed, $"Couldn't check for a library update: {why}");

    // The lock, so one check runs at a time on the machine; null when another HermitCrab holds it and this one doesn't
    // wait. A lock file that can't be created at all throws, and so fails the check.
    private async Task<FileStream?> LockAsync(bool wait, CancellationToken ct)
    {
        Directory.CreateDirectory(_folder);
        while (true)
        {
            try
            {
                return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (File.Exists(LockPath))
            {
                if (!wait)
                {
                    return null;
                }
            }

            await Task.Delay(LockPoll, ct).ConfigureAwait(false);
        }
    }

    private async Task<LibraryUpdate> CheckCoreAsync(string? asking, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var state = ReadState();
        var (had, _, tooLarge) = ReadCopy();
        var copy = had is null ? null : SignedLibrary.Open(had, _trustedKeys).Library;
        var damaged = tooLarge || (had is not null && copy is null);
        var due = asking is null ? !Recent(state.Checked, now, Interval) : asking != state.AskedFor || !Recent(state.Asked, now, AskInterval);
        if (!damaged && !due)
        {
            return new(LibraryUpdateOutcome.NotDue);
        }

        // Written before the download, so one that stalls till the deadline waits for its next turn like any other.
        ct.ThrowIfCancellationRequested();
        WriteState(asking is null ? state with { Checked = now } : new(now, now, asking));

        // A copy that was read and doesn't verify is never used, so it goes: kept, it would make every start check
        // again, even when the download is refused too (a key taken out of the list, say). One that can't be read stays.
        if (damaged)
        {
            try
            {
                File.Delete(CopyPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Still never used; the next check tries again.
            }

            (had, copy) = (null, null);
        }

        byte[]? body = null;
        var bodyTooLarge = false;
        var fetch = await _downloader.GetAsync(_address, etag: null, async (stream, token) =>
        {
            body = (await WingetIndex.ReadAtMostAsync(stream, SignedLibrary.MaxSize, token).ConfigureAwait(false))?.ToArray();
            bodyTooLarge = body is null;
        }, ct).ConfigureAwait(false);

        return Judge(fetch, body, bodyTooLarge, had, copy);
    }

    private static bool Recent(DateTimeOffset? at, DateTimeOffset now, TimeSpan within) => at is { } then && then <= now && now - then < within;

    private LibraryUpdate Judge(IndexFetch fetch, byte[]? body, bool tooLarge, byte[]? had, VerifiedLibrary? copy)
    {
        if (fetch.Status != IndexFetchStatus.Downloaded)
        {
            // Nothing asked whether it had changed, so a 304 is the server misbehaving, not news.
            return Failed(fetch.Status == IndexFetchStatus.NotModified
                ? $"{_address.Host} answered 304 Not Modified, though HermitCrab didn't ask whether anything had changed"
                : fetch.Problem ?? "the download failed");
        }

        if (fetch.From is not { } from || from.Scheme != Uri.UriSchemeHttps)
        {
            return Refused($"it was served from {fetch.From?.ToString() ?? "an address the download didn't report"}, not over HTTPS");
        }

        if (tooLarge)
        {
            return Refused(SignedLibrary.TooLargeReason);
        }

        if (body is null)
        {
            return Refused("the download was empty");
        }

        if (copy is not null && body.AsSpan().SequenceEqual(had))
        {
            return new(LibraryUpdateOutcome.Unchanged);
        }

        var opened = SignedLibrary.Open(body, _trustedKeys);
        var check = SignedLibrary.Admit(opened, _builtIn, copy?.Serial);
        if (check.Library is not { } library)
        {
            // No newer than the built-in library: a release has it already, which is how it should end.
            return check.Refusal == LibraryRefusal.NotNewer && opened.Library!.Serial <= _builtIn.Serial
                ? new(LibraryUpdateOutcome.Unchanged)
                : Refused(check.Reason!);
        }

        WriteAtomically(CopyPath, body);
        return new(LibraryUpdateOutcome.Saved, $"Downloaded library {library.Serial}, signed by key {library.KeyId}; HermitCrab uses it from the next time it starts.");
    }

    private static LibraryUpdate Refused(string reason) =>
        new(LibraryUpdateOutcome.Refused, $"A library update was refused, and nothing changed: {reason}.");

    private static string Sha256(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    private LibraryUpdateState ReadState()
    {
        try
        {
            using var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxStateSize)
            {
                return new();
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return JsonSerializer.Deserialize(bytes, LibraryUpdateStateJson.Default.LibraryUpdateState) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    // A convenience only: unwritten, the next start checks again.
    private void WriteState(LibraryUpdateState state)
    {
        try
        {
            WriteAtomically(StatePath, JsonSerializer.SerializeToUtf8Bytes(state, LibraryUpdateStateJson.Default.LibraryUpdateState));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Replace <paramref name="path"/> with <paramref name="bytes"/> in one rename, so a reader sees the old
    /// file or the new one, never part of either.</summary>
    internal static void WriteAtomically(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>The copy's bytes; none and no problem when there's no copy; or why there are none to check though there's
    /// a file, with <c>TooLarge</c> when it was read and is larger than <see cref="SignedLibrary.MaxSize"/> rather than
    /// unreadable.</summary>
    private (byte[]? Bytes, string? Problem, bool TooLarge) ReadCopy()
    {
        try
        {
            using var stream = new FileStream(CopyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var kept = WingetIndex.ReadAtMostAsync(stream, SignedLibrary.MaxSize, CancellationToken.None).GetAwaiter().GetResult();
            return kept is null ? (null, SignedLibrary.TooLargeReason, true) : (kept.ToArray(), null, false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, null, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"it couldn't be read ({e.Message})", false);
        }
    }
}

/// <param name="Checked">When the last check ran, written as it starts.</param>
/// <param name="Asked">When <see cref="LibraryUpdates.CheckForAsync"/> last ran, and <see cref="AskedFor"/> a SHA-256 of
/// the missing recipes it ran for.</param>
/// <param name="AskedFor">See <see cref="Asked"/>.</param>
internal sealed record LibraryUpdateState(DateTimeOffset? Checked = null, DateTimeOffset? Asked = null, string? AskedFor = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LibraryUpdateState))]
internal sealed partial class LibraryUpdateStateJson : JsonSerializerContext;
