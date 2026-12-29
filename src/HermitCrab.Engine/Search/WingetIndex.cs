using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>One package in WinGet's index, as HermitCrab's cache keeps it.</summary>
/// <param name="Id">Its identifier: <c>Mozilla.Firefox</c>. Always <see cref="PackageRef.IsWritable"/>.</param>
/// <param name="Name">Its name in the newest version.</param>
/// <param name="Moniker">Its short name (<c>firefox</c>); null when it has none.</param>
/// <param name="Version">The newest version.</param>
/// <param name="Hash">The SHA-256 of its <c>versionData.mszyml</c>, in lowercase hex: where that file is, and what it
/// must hash to (<see cref="WingetManifests"/>). Null when the index has none, so its manifest can't be fetched.</param>
/// <param name="Publishers">Its publishers, as WinGet normalizes them (<c>mozilla</c>).</param>
/// <param name="Commands">The commands it puts on the path.</param>
/// <param name="Tags">Its tags.</param>
internal sealed record WingetIndexEntry(
    string Id, string Name, string? Moniker, string Version, string? Hash,
    IReadOnlyList<string> Publishers, IReadOnlyList<string> Commands, IReadOnlyList<string> Tags);

/// <summary>The cache file: WinGet's index cut down to what pairing reads, with when it was fetched and its ETag.
/// <paramref name="Format"/> is <see cref="WingetIndex.IndexFormat"/> when it was written; any other is downloaded
/// again, and never read as if it were current.</summary>
internal sealed record WingetIndexFile(DateTimeOffset Fetched, string? ETag, IReadOnlyList<WingetIndexEntry> Packages, int Format = 0);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WingetIndexFile))]
internal sealed partial class WingetIndexJsonContext : JsonSerializerContext;

/// <summary>
/// WinGet's own package index, read on this machine whatever its OS: Microsoft publishes it for the winget client as
/// <c>source2.msix</c> (4 MB, a zip holding the SQLite database <c>Public/index.db</c>, every package's id, name,
/// moniker, publishers, commands and tags). It's downloaded at most once a day, with its ETag, read with the system's
/// SQLite (<see cref="SystemSqlite"/>) and kept cut down in <see cref="HermitCrabCache"/>, so the database is opened
/// only when a new index comes in. Nothing is sent: what's looked up in it stays on this machine. The download is
/// untrusted: HTTPS only, limited in what it may weigh packed and unpacked, opened read-only, and every id that isn't
/// a plain WinGet id is dropped. Whatever can't be had or read is null, which means no pair, never an error.
/// </summary>
internal sealed class WingetIndex(ITransport transport, TargetInfo target, IIndexDownloader downloader, TimeProvider clock)
{
    public static readonly Uri IndexUrl = new("https://cdn.winget.microsoft.com/cache/source2.msix");

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    internal const string CacheName = "winget-index.json";

    /// <summary>What the cache keeps, by number.</summary>
    internal const int IndexFormat = 1;

    // About 4 and 10 MB today; room to grow, but not for a file that's something else.
    internal const long MaxPacked = 32L * 1024 * 1024;
    internal const long MaxUnpacked = 64L * 1024 * 1024;
    private const int MaxPackages = 200_000;
    private const string DatabaseEntry = "Public/index.db";

    private readonly Lock _gate = new();
    private Task<IndexLoad<WingetIndexFile>>? _index;

    public string CachePath => BackendResults.Combine(HermitCrabCache.Directory(target), CacheName, target);

    /// <summary>The index: the cache, refreshed when it's older than <see cref="MaxAge"/>; the old one when the refresh
    /// fails; null when there's neither.</summary>
    public async Task<WingetIndexFile?> LoadAsync(CancellationToken ct = default) => (await LoadReportingAsync(ct).ConfigureAwait(false)).File;

    /// <summary><see cref="LoadAsync"/>, saying why when there's no index. One that loaded is kept; one that didn't
    /// isn't, so the next lookup tries again.</summary>
    internal async Task<IndexLoad<WingetIndexFile>> LoadReportingAsync(CancellationToken ct = default)
    {
        Task<IndexLoad<WingetIndexFile>> loading;
        lock (_gate)
        {
            loading = _index ??= QuietlyAsync();
        }

        var load = await loading.WaitAsync(ct).ConfigureAwait(false);
        if (load.File is null)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_index, loading))
                {
                    _index = null;
                }
            }
        }

        return load;

        async Task<IndexLoad<WingetIndexFile>> QuietlyAsync()
        {
            try
            {
                return await LoadIndexAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // No pair, which is what adding a package was before; the Log says what happened.
                return new(null, $"WinGet's index didn't load ({e.GetType().Name}).", $"WinGet's index didn't load: {HttpIndexDownloader.Chain(e)}");
            }
        }
    }

    internal async Task<IndexLoad<WingetIndexFile>> LoadIndexAsync(CancellationToken ct)
    {
        var cached = await ReadCacheAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (cached is not null && now - cached.Fetched < MaxAge)
        {
            return new(cached);
        }

        IndexLoad<IReadOnlyList<WingetIndexEntry>>? read = null;
        var fetch = await downloader.GetAsync(IndexUrl, cached?.ETag, async (body, token) => read = await ReadMsixAsync(body, token).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
        var fresh = fetch.Status switch
        {
            IndexFetchStatus.Downloaded when read?.File is { } packages => new WingetIndexFile(now, fetch.ETag, packages, IndexFormat),
            IndexFetchStatus.NotModified when cached is not null => cached with { Fetched = now, ETag = fetch.ETag ?? cached.ETag },
            _ => null,
        };
        if (fresh is null)
        {
            // Offline, or a file that wasn't the index: the old one, or none and why.
            return cached is not null ? new(cached)
                : fetch.Status == IndexFetchStatus.Downloaded
                    ? new(null, $"couldn't read WinGet's index: {read?.Problem ?? "nothing read"}.", $"WinGet's index ({IndexUrl}) downloaded but couldn't be read: {read?.Detail ?? read?.Problem}")
                    : new(null, $"WinGet's index didn't download: {fetch.Problem ?? "no answer"}", $"WinGet's index didn't download: {fetch.Detail ?? fetch.Problem}");
        }

        try
        {
            await transport.WriteFileAsync(CachePath, JsonSerializer.Serialize(fresh, WingetIndexJsonContext.Default.WingetIndexFile), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Downloaded again next time.
        }

        return new(fresh);
    }

    private async Task<WingetIndexFile?> ReadCacheAsync(CancellationToken ct)
    {
        try
        {
            return await transport.ReadFileAsync(CachePath, ct).ConfigureAwait(false) is { } json
                && JsonSerializer.Deserialize(json, WingetIndexJsonContext.Default.WingetIndexFile) is { Format: IndexFormat, Packages: not null } file
                ? file with { Packages = [.. file.Packages.Select(Checked).OfType<WingetIndexEntry>()] }
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A cached entry held to what a downloaded one is: anything in that file could have been edited since it
    /// was written, so an id that isn't a plain WinGet id, or a hash that isn't one, never leaves it.</summary>
    private static WingetIndexEntry? Checked(WingetIndexEntry? entry) =>
        entry is { Id: { } id, Name: { } name, Version: { } version } && new PackageRef(PackageSourceKind.Winget, id).IsWritable
            && SearchText.Clean(name) is { } cleanName && SearchText.Clean(version) is { } cleanVersion
            ? entry with
            {
                Name = cleanName,
                Version = cleanVersion,
                Moniker = SearchText.Clean(entry.Moniker),
                Hash = entry.Hash is { Length: 64 } hash && hash.All(char.IsAsciiHexDigitLower) ? hash : null,
                Publishers = [.. (entry.Publishers ?? []).Select(SearchText.Clean).OfType<string>()],
                Commands = [.. (entry.Commands ?? []).Select(SearchText.Clean).OfType<string>()],
                Tags = [.. (entry.Tags ?? []).Select(SearchText.Clean).OfType<string>()],
            }
            : null;

    /// <summary>The packages in <c>source2.msix</c>; none, and why, when the body is too big, isn't a zip with the
    /// database in it, can't be unpacked to <paramref name="temp"/> (the temp folder), or the database isn't the one
    /// this reads.</summary>
    internal static async Task<IndexLoad<IReadOnlyList<WingetIndexEntry>>> ReadMsixAsync(Stream body, CancellationToken ct, string? temp = null)
    {
        var packed = await ReadAtMostAsync(body, MaxPacked, ct).ConfigureAwait(false);
        if (packed is null)
        {
            return new(null, $"it's over {MaxPacked / 1024 / 1024} MB");
        }

        var path = Path.Combine(temp ?? Path.GetTempPath(), $"hermitcrab-winget-{Guid.NewGuid():N}.db");
        try
        {
            using (var zip = new ZipArchive(packed, ZipArchiveMode.Read))
            {
                if (zip.GetEntry(DatabaseEntry) is not { } entry)
                {
                    return new(null, $"it has no {DatabaseEntry}");
                }

                if (entry.Length > MaxUnpacked)
                {
                    return new(null, $"its {DatabaseEntry} is over {MaxUnpacked / 1024 / 1024} MB");
                }

                await using var database = entry.Open();
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (!await CopyAtMostAsync(database, file, MaxUnpacked, ct).ConfigureAwait(false))
                {
                    return new(null, $"its {DatabaseEntry} unpacks to over {MaxUnpacked / 1024 / 1024} MB");
                }
            }

            return ReadDatabase(path, out var problem) is { } packages
                ? new(packages)
                : new(null, $"SQLite {SystemSqlite.Version() ?? "(none)"} couldn't read it", $"SQLite ({SystemSqlite.LibraryFile}) couldn't read {path}: {problem}");
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or NotSupportedException)
        {
            return new(null, $"it isn't a zip ({e.GetType().Name})", $"it isn't a zip, or a damaged one: {HttpIndexDownloader.Chain(e)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The body is all in memory by now: this is the temp file, not the network, so it isn't downloaded again.
            return new(null, $"it couldn't be unpacked to the temp folder ({e.GetType().Name})", $"it couldn't be unpacked to {path}: {HttpIndexDownloader.Chain(e)}");
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left in the temp folder, which the OS clears.
            }
        }
    }

    /// <summary>The packages in an index database at <paramref name="path"/>; null, with why, when it can't be opened,
    /// isn't version 2 of WinGet's schema, or doesn't read.</summary>
    internal static IReadOnlyList<WingetIndexEntry>? ReadDatabase(string path, out string? problem)
    {
        using var db = SystemSqlite.Open(path, out problem);
        if (db is null)
        {
            return null;
        }

        if (db.Query("SELECT value FROM metadata WHERE name = 'majorVersion'", r => r.Text(0, 16), 1) is not { } major)
        {
            problem = db.Problem;
            return null;
        }

        if (major is not ["2"])
        {
            problem = $"its schema is version {(major.Count > 0 ? major[0] : "(none)")}, not 2";
            return null;
        }

        var publishers = Lists(db, "SELECT package, norm_publisher FROM norm_publishers2");
        var commands = Lists(db, "SELECT m.package, c.command FROM commands2_map m JOIN commands2 c ON c.rowid = m.command");
        var tags = Lists(db, "SELECT m.package, t.tag FROM tags2_map m JOIN tags2 t ON t.rowid = m.tag");
        var rows = db.Query(
            "SELECT rowid, id, name, moniker, latest_version, hash FROM packages",
            r => (Row: r.Int64(0), Id: r.Text(1, 256), Name: r.Text(2, 512), Moniker: r.Text(3, 256), Version: r.Text(4, 256), Hash: r.Blob(5, 32)),
            MaxPackages);
        if (rows is null || publishers is null || commands is null || tags is null)
        {
            problem = db.Problem;
            return null;
        }

        var packages = new List<WingetIndexEntry>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Id is not { } id || !new PackageRef(PackageSourceKind.Winget, id).IsWritable
                || SearchText.Clean(row.Name) is not { } name || SearchText.Clean(row.Version) is not { } version)
            {
                continue;
            }

            packages.Add(new WingetIndexEntry(
                id, name, SearchText.Clean(row.Moniker), version, row.Hash is { Length: 32 } hash ? Convert.ToHexStringLower(hash) : null,
                publishers.GetValueOrDefault(row.Row) ?? [], commands.GetValueOrDefault(row.Row) ?? [], tags.GetValueOrDefault(row.Row) ?? []));
        }

        return packages;

        static Dictionary<long, List<string>>? Lists(SqliteFile db, string sql)
        {
            var pairs = db.Query(sql, r => (Package: r.Int64(0), Value: SearchText.Clean(r.Text(1, 256))), MaxPackages * 20);
            if (pairs is null)
            {
                return null;
            }

            var lists = new Dictionary<long, List<string>>();
            foreach (var (package, value) in pairs)
            {
                if (value is not null)
                {
                    (lists.TryGetValue(package, out var list) ? list : lists[package] = []).Add(value);
                }
            }

            return lists;
        }
    }

    /// <summary>All of <paramref name="body"/> in memory, or null when it's longer than <paramref name="max"/>.</summary>
    internal static async Task<MemoryStream?> ReadAtMostAsync(Stream body, long max, CancellationToken ct)
    {
        var memory = new MemoryStream();
        if (!await CopyAtMostAsync(body, memory, max, ct).ConfigureAwait(false))
        {
            return null;
        }

        memory.Position = 0;
        return memory;
    }

    private static async Task<bool> CopyAtMostAsync(Stream from, Stream to, long max, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > max)
            {
                return false;
            }

            await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return true;
    }
}
