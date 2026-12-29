using System.Diagnostics;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Library.Updates;

/// <summary>
/// Library updates for this process (docs/how-it-works.md#library-updates), made once at startup by <see cref="Start"/>.
/// The first time anything reads <see cref="LibraryLoader.Current"/> it gives it the last good copy, verified again,
/// and starts the daily check in the background. When the spec names a recipe the library in use hasn't got,
/// <see cref="FindMissingAsync"/> checks for it at once and moves to what it finds, so a brand-new machine gets the
/// recipe on its first run. Every sentence for the Log goes to <see cref="Report"/>'s sink: <see cref="LibraryLoader"/>
/// swallows whatever <see cref="LibraryLoader.Newer"/> throws, so nothing is said there.
/// </summary>
public sealed class LibraryUpdater
{
    /// <summary>The longest <see cref="FindMissingAsync"/> holds a run up, waiting for a check already going included.</summary>
    public static readonly TimeSpan MissingWait = TimeSpan.FromSeconds(10);

    private readonly LibraryUpdates _updates;
    private readonly bool _enabled;
    private readonly Func<LibraryFile> _current;
    private readonly Func<ReadOnlyMemory<byte>, bool> _advance;
    private readonly Lock _gate = new();
    private readonly List<string> _said = [];
    private Action<string>? _sink;
    private Task<LibraryUpdate>? _background;
    private int _finds;
    private volatile bool _failed;

    /// <param name="updates">The machine's library updates.</param>
    /// <param name="enabled">The off switch (Settings › Download library updates).</param>
    /// <param name="current">The library in use: <see cref="LibraryLoader.Current"/>, except in tests.</param>
    /// <param name="advance">Moves to a newer verified library: <see cref="LibraryLoader.Advance"/>, except in tests.</param>
    public LibraryUpdater(LibraryUpdates updates, bool enabled, Func<LibraryFile> current, Func<ReadOnlyMemory<byte>, bool> advance)
    {
        _updates = updates;
        _enabled = enabled;
        _current = current;
        _advance = advance;
    }

    /// <summary>How long <see cref="FindMissingAsync"/> may take: <see cref="MissingWait"/>, shorter in tests.</summary>
    internal TimeSpan Wait { get; init; } = MissingWait;

    /// <summary>The one <see cref="Start"/> made; null until then, and in tests.</summary>
    public static LibraryUpdater? Shared { get; private set; }

    /// <summary>Make this process's updater for the machine it runs on, and plug it into <see cref="LibraryLoader.Newer"/>
    /// and <see cref="RecipeCatalog.UpdateAdvice"/>. Once, before anything reads the library.</summary>
    /// <param name="enabled">The off switch.</param>
    /// <param name="note">A sentence for the Log about the switch itself, such as settings that couldn't be read.</param>
    public static LibraryUpdater Start(bool enabled, string? note = null)
    {
        var folder = CacheFolder(Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var updates = new LibraryUpdates(folder, HttpIndexDownloader.Shared, TimeProvider.System, LibraryKeys.Trusted,
            new LibraryBaseline(LibraryLoader.BuiltIn.Serial, [LibraryFile.SupportedFormat]));
        var updater = new LibraryUpdater(updates, enabled, () => LibraryLoader.Current, LibraryLoader.Advance);
        updater.Say(note);
        LibraryLoader.Newer = updater.LoadNewer;
        RecipeCatalog.UpdateAdvice = () => updater.Advice;
        Shared = updater;
        return updater;
    }

    /// <summary>HermitCrabCache's folder for this machine, with the home <see cref="LocalTargetProbe"/> gives the local
    /// target, so <c>hermitcrab reset</c> deletes this same folder. Without asking the transport: this runs first.</summary>
    internal static string CacheFolder(Func<string, string?> variable, string osProfile)
    {
        var os = OperatingSystem.IsWindows() ? TargetOs.Windows : OperatingSystem.IsMacOS() ? TargetOs.MacOS : TargetOs.Linux;
        var home = LocalTargetProbe.ResolveHome(OperatingSystem.IsWindows(), variable("USERPROFILE"), variable("HOME"), osProfile);
        return HermitCrabCache.Directory(new TargetInfo(os, "", "", "", "", home, default, ""));
    }

    /// <summary>What <see cref="RecipeCatalog"/> tells a person whose spec names a recipe the library hasn't got, as the
    /// end of a sentence; null for its default. With no trusted key, turning updates on would fetch nothing, so that
    /// isn't offered.</summary>
    public string? Advice =>
        !_updates.CanUpdate ? null
        : !_enabled ? "turn on Download library updates in Settings"
        : _failed ? "update HermitCrab, which couldn't download a newer library just now"
        : null;

    /// <summary>The background check <see cref="LoadNewer"/> started; null before.</summary>
    public Task<LibraryUpdate>? Background => _background;

    /// <summary>For <see cref="LibraryLoader.Newer"/>: the last good copy's library when it verifies again, and the daily
    /// check started in the background. Says why a copy was set aside.</summary>
    public ReadOnlyMemory<byte>? LoadNewer()
    {
        var load = _updates.Load(_enabled);
        Say(load.Note);
        lock (_gate)
        {
            _background ??= _updates.CheckInBackground(_enabled).ContinueWith(done =>
            {
                Say(done.Result.Note);
                return done.Result;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        // Typed as the result: a null byte[] would otherwise become an empty library, not none.
        return load.Newer is { } newer ? (ReadOnlyMemory<byte>?)newer.Library : null;
    }

    /// <summary>Send every sentence for the Log to <paramref name="sink"/>: all those said so far in this run, since each
    /// TUI reload makes a new Log, then each as it comes. A later call replaces the sink; null holds sentences until the
    /// next. A sentence said twice in a run is passed on once.</summary>
    public void Report(Action<string>? sink)
    {
        List<string> said;
        lock (_gate)
        {
            _sink = sink;
            said = [.. _said];
        }

        if (sink is not null)
        {
            said.ForEach(sink);
        }
    }

    private void Say(string? note)
    {
        Action<string>? sink;
        lock (_gate)
        {
            if (note is null || _said.Contains(note))
            {
                return;
            }

            _said.Add(note);
            sink = _sink;
        }

        sink?.Invoke(note);
    }

    /// <summary>The <c>recipe:</c> refs in <paramref name="items"/> the library in use hasn't got.</summary>
    public IReadOnlyList<LibraryRef> Missing(IEnumerable<SpecItem> items)
    {
        var library = _current();
        return [.. items
            .Where(i => i.Kind == ItemKind.Package)
            .Select(i => i.Recipe)
            .OfType<LibraryRef>()
            .Distinct()
            .Where(wanted => RecipeCatalog.Find(wanted, library) is null)];
    }

    /// <summary>When <paramref name="items"/> name recipes the library in use hasn't got and updates are on, get a newer
    /// library now and use it in this run, all within <see cref="MissingWait"/>. The first time in a run, wait for the
    /// background check if it's still going, and when it ran, use what it got; otherwise, and every later time (a TUI
    /// reload), check at once (<see cref="LibraryUpdates.CheckForAsync"/>, at most hourly for the same recipes). Only
    /// <c>recipe:</c> does this; a setting's tweak never does. Returns the refs still missing. Only <paramref name="ct"/>
    /// being cancelled throws.</summary>
    public async Task<IReadOnlyList<LibraryRef>> FindMissingAsync(IEnumerable<SpecItem> items, CancellationToken ct = default)
    {
        var first = Interlocked.Increment(ref _finds) == 1;
        var listed = items as IReadOnlyCollection<SpecItem> ?? [.. items];
        var missing = Missing(listed);
        if (!_enabled || missing.Count == 0)
        {
            return missing;
        }

        var started = Stopwatch.GetTimestamp();
        if (first && _background is { } background)
        {
            try
            {
                await background.WaitAsync(Wait, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _failed = true;
                Say($"Couldn't check for a library update with the recipes the spec names: it didn't finish within {Wait.TotalSeconds:0.#} seconds.");
                return missing;
            }

            // A check that ran just now, however it went, would only be repeated.
            var outcome = background.Result.Outcome;
            _failed = outcome is LibraryUpdateOutcome.Failed or LibraryUpdateOutcome.Refused;
            if (outcome is not (LibraryUpdateOutcome.NotDue or LibraryUpdateOutcome.Off))
            {
                UseNewest(missing);
                return Missing(listed);
            }
        }

        var left = Wait - Stopwatch.GetElapsedTime(started);
        if (left > TimeSpan.Zero)
        {
            var check = await _updates.CheckForAsync(_enabled, missing, () => UseNewest(missing) && Missing(listed).Count == 0, left, ct).ConfigureAwait(false);
            _failed = check.Outcome switch
            {
                LibraryUpdateOutcome.Failed or LibraryUpdateOutcome.Refused => true,
                LibraryUpdateOutcome.Saved or LibraryUpdateOutcome.Unchanged => false,
                _ => _failed,   // not checked again: the last word stands
            };
            if (check.Outcome != LibraryUpdateOutcome.Saved)
            {
                Say(check.Note);
            }
        }

        // Whatever happened, another HermitCrab may have saved a newer copy meanwhile.
        UseNewest(missing);
        return Missing(listed);
    }

    // Moves to the last good copy when it's newer than the library in use, and says so.
    private bool UseNewest(IReadOnlyList<LibraryRef> missing)
    {
        var load = _updates.Load(_enabled);
        if (load.Newer is not { } newer || !_advance(newer.Library))
        {
            Say(load.Note);
            return false;
        }

        // After the background check's "from the next time it starts", when it was that check that saved it.
        Say($"Library {newer.Serial}, signed by key {newer.KeyId}, is in use from now on, not only from the next start, because the spec names {string.Join(", ", missing)}.");
        return true;
    }
}
