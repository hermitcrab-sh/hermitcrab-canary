using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

// formulae.brew.sh's formula.json and cask.json, and `brew info --json=v2`, which has the same entries. Only what a
// search shows is read; the rest of each entry (bottles, dependencies, artifacts) is skipped as it streams past.
internal sealed record BrewApiVersions(string? Stable);

internal sealed record BrewApiUrl(string? Url);

internal sealed record BrewApiUrls(BrewApiUrl? Stable, BrewApiUrl? Head);

internal sealed record BrewApiFormula(
    string? Name, string? FullName, IReadOnlyList<string>? Aliases, IReadOnlyList<string>? Oldnames, string? Desc,
    string? Homepage, BrewApiVersions? Versions, bool Deprecated, bool Disabled, BrewApiUrls? Urls = null);

internal sealed record BrewApiCask(
    string? Token, string? FullToken, IReadOnlyList<string>? Name, IReadOnlyList<string>? OldTokens, string? Desc,
    string? Homepage, string? Version, bool Deprecated, bool Disabled, string? Url = null);

internal sealed record BrewApiInfo(IReadOnlyList<BrewApiFormula>? Formulae, IReadOnlyList<BrewApiCask>? Casks);

// formulae.brew.sh's install analytics: each item names a formula or a cask (a tap's in full, user/tap/name) and how many
// installs it had, as a string with thousands separators ("65,007").
internal sealed record BrewApiAnalyticsItem(string? Formula, string? Cask, string? Count);

internal sealed record BrewApiAnalytics(IReadOnlyList<BrewApiAnalyticsItem>? Items);

/// <summary>One formula or cask, as HermitCrab's cache keeps it.</summary>
/// <param name="Name">The formula's name or the cask's token: what the Brewfile says.</param>
/// <param name="Title">A cask's own name ("Mozilla Firefox"); null for a formula.</param>
/// <param name="Description">What it is, in its index's words.</param>
/// <param name="Version">The newest version: a formula's stable one, a cask's.</param>
/// <param name="Homepage">Its homepage.</param>
/// <param name="Others">Other names a Brewfile may use: aliases, old names, the tap's full name.</param>
/// <param name="Deprecated">Homebrew has deprecated it.</param>
/// <param name="Source">Where it's downloaded from: a formula's source (its stable release, else its repository), a
/// cask's download. Kept for the repository it names (<see cref="PackageMatcher.SameProject"/>) and for pairing, by
/// that repository and the download host (<see cref="PackagePairing"/>).</param>
internal sealed record BrewIndexEntry(
    string Name, string? Title, string? Description, string? Version, string? Homepage, IReadOnlyList<string> Others, bool Deprecated, string? Source = null);

/// <summary>The cache file: both indexes cut down to what a search needs (about 3 MB of the 50 the two weigh), with
/// when they were fetched and their ETags, so a refresh downloads only what changed. <paramref name="Format"/> is
/// <see cref="BrewSearchSource.IndexFormat"/> when it was written; a cache from before then is missing what was added
/// since, so it's downloaded again in full.</summary>
internal sealed record BrewIndexFile(
    DateTimeOffset Fetched, string? FormulaETag, string? CaskETag, IReadOnlyList<BrewIndexEntry> Formulae, IReadOnlyList<BrewIndexEntry>? Casks,
    int Format = 0);

/// <summary>The analytics cache file: each formula's and cask's installs in the last 30 days, by name, with when they
/// were fetched and their ETags. A file of its own, so analytics that don't download never cost the index. A kind whose
/// file didn't download (or casks, off a Mac) is null, so its packages have no count rather than a count of 0.</summary>
internal sealed record BrewAnalyticsFile(
    DateTimeOffset Fetched, string? FormulaETag, string? CaskETag, IReadOnlyDictionary<string, long>? Formulae, IReadOnlyDictionary<string, long>? Casks)
{
    /// <summary>The hit's installs: 0 when its kind's analytics don't list it, null when there are none for its kind.</summary>
    public long? Installs(PackageHit hit) =>
        (hit.Ref.Kind == PackageSourceKind.BrewCask ? Casks : Formulae) is { } installs ? installs.GetValueOrDefault(hit.Id) : null;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(BrewApiFormula))]
[JsonSerializable(typeof(BrewApiCask))]
[JsonSerializable(typeof(BrewApiInfo))]
[JsonSerializable(typeof(BrewApiAnalytics))]
internal sealed partial class BrewApiJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BrewIndexFile))]
[JsonSerializable(typeof(BrewAnalyticsFile))]
internal sealed partial class BrewIndexJsonContext : JsonSerializerContext;

/// <summary>
/// Searches Homebrew without running brew for each query: formulae.brew.sh's public JSON index of every formula and
/// cask (names, descriptions, versions, homepages), downloaded once and kept in <see cref="HermitCrabCache"/>. A cache
/// older than <see cref="MaxAge"/> is refreshed with its ETags, so an unchanged index costs a 304; when that fails
/// (offline) the old one is searched and the results say how old. With no cache at all, <c>brew search</c> and
/// <c>brew info --json=v2</c> answer instead, from Homebrew's own copy of the index. Casks are searched only on a Mac,
/// but kept on every OS, so Windows can pair a WinGet package with its cask (<see cref="PackagePairing"/>).
/// Homebrew's public install analytics are cached the same way beside it, to put the packages people install first
/// (<see cref="SearchText.Score"/>); when they can't be had, results keep the order the names alone give them.
/// </summary>
public sealed class BrewSearchSource(ITransport transport, TargetInfo target, IIndexDownloader downloader, TimeProvider clock) : IPackageSource
{
    public static readonly Uri FormulaUrl = new("https://formulae.brew.sh/api/formula.json");
    public static readonly Uri CaskUrl = new("https://formulae.brew.sh/api/cask.json");
    public static readonly Uri FormulaAnalyticsUrl = new("https://formulae.brew.sh/api/analytics/install/30d.json");
    public static readonly Uri CaskAnalyticsUrl = new("https://formulae.brew.sh/api/analytics/cask-install/30d.json");

    /// <summary>How old the cache may be before it's refreshed. Homebrew's own is refreshed every few minutes, but a
    /// day is fresh enough to find a package by: the version it shows may be a day behind.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    internal const string CacheName = "brew-index.json";

    /// <summary>What the cache keeps, by number: 1 added each package's <see cref="BrewIndexEntry.Source"/>; 2 keeps
    /// casks on every OS, not only a Mac.</summary>
    internal const int IndexFormat = 2;
    internal const string AnalyticsCacheName = "brew-analytics.json";

    /// <summary>Results per kind: enough to scroll through, few enough to read.</summary>
    internal const int Limit = 30;

    private static readonly TimeSpan BrewTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long results wait, once the index is in, for analytics still downloading (half a megabyte, under a
    /// second as a rule) before they're ranked without them.</summary>
    internal TimeSpan AnalyticsWait { get; init; } = TimeSpan.FromSeconds(3);

    private static readonly Dictionary<string, string> QuietEnvironment = new()
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1", // a search must not update Homebrew itself
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    private readonly Lock _gate = new();
    private Task<BrewLoad>? _index;
    private Task<BrewAnalyticsFile?>? _analytics;
    private Task<(IReadOnlySet<string>? Formulae, IReadOnlySet<string>? Casks)>? _installed;

    public string Name => "Homebrew";

    /// <summary>Long enough for the first download, which waits on two files of 5 and 3 MB.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(90);

    /// <summary>Casks are offered only where they install; the cache keeps them everywhere.</summary>
    private bool SearchesCasks => target.Os == TargetOs.MacOS;

    public string CachePath => BackendResults.Combine(HermitCrabCache.Directory(target), CacheName, target);

    public string AnalyticsCachePath => BackendResults.Combine(HermitCrabCache.Directory(target), AnalyticsCacheName, target);

    public Task WarmAsync(CancellationToken ct = default) => Task.WhenAll(Index(), Analytics(), Installed()).WaitAsync(ct);

    public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
    {
        // Shared work isn't tied to one query: a newer query cancels only its own wait. All three start at once.
        var (index, loadingAnalytics, installed) = (Index(), Analytics(), Installed());
        var (file, message, _, _) = await index.WaitAsync(ct).ConfigureAwait(false);
        // Popularity only orders the results, so a slow analytics download doesn't hold them up: rank by name meanwhile.
        await Task.WhenAny(loadingAnalytics, Task.Delay(AnalyticsWait, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var analytics = loadingAnalytics.IsCompletedSuccessfully ? loadingAnalytics.Result : null;
        var (formulae, casks) = await installed.WaitAsync(ct).ConfigureAwait(false);

        IReadOnlyList<PackageHit> hits;
        if (file is not null)
        {
            hits = Find(SearchesCasks ? file : file with { Casks = null }, query, analytics);
        }
        else
        {
            var (found, problem) = await SearchWithBrewAsync(query, analytics, ct).ConfigureAwait(false);
            if (found is null)
            {
                return problem!.Value.Missing
                    ? SourceResult.Unavailable(Name, problem.Value.Message)
                    : SourceResult.Failed(Name, $"{message} {problem.Value.Message}");
            }

            hits = found;
        }

        return new SourceResult(Name, SearchOutcome.Answered, [.. hits.Select(hit => hit with
        {
            Installed = (hit.Ref.Kind == PackageSourceKind.BrewCask ? casks : formulae) is { } installed
                ? new[] { hit.Id }.Concat(hit.OtherIds).Any(installed.Contains)
                : null,
            Installs = analytics?.Installs(hit),
        })], message);
    }

    /// <summary>The cache's best matches, formulae and casks ranked together, so the cask a query names comes before a
    /// formula that only mentions it: up to <see cref="Limit"/> of each. With <paramref name="analytics"/>, how often
    /// each is installed counts too (<see cref="SearchText.Score"/>); without, the names alone decide.</summary>
    internal static IReadOnlyList<PackageHit> Find(BrewIndexFile file, string query, BrewAnalyticsFile? analytics = null) =>
        [.. SearchText.Ranked(file.Formulae, query, e => (e.Name, e.Others, e.Description), e => analytics?.Formulae?.GetValueOrDefault(e.Name) ?? 0).Take(Limit)
            .Select(x => (Hit: Hit(x.Entry, PackageSourceKind.BrewFormula), x.Name, x.Score))
            .Concat(SearchText.Ranked(file.Casks ?? [], query, e => (e.Name, e.Title is null ? e.Others : e.Others.Append(e.Title), e.Description),
                    e => analytics?.Casks?.GetValueOrDefault(e.Name) ?? 0).Take(Limit)
                .Select(x => (Hit: Hit(x.Entry, PackageSourceKind.BrewCask), x.Name, x.Score)))
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Name.Length)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Hit)];

    private static PackageHit Hit(BrewIndexEntry entry, PackageSourceKind kind) => new(new PackageRef(kind, entry.Name), entry.Title ?? entry.Name)
    {
        Description = entry.Description,
        Version = entry.Version,
        Homepage = entry.Homepage,
        SourceUrl = entry.Source,
        Deprecated = entry.Deprecated,
        OtherIds = entry.Others,
    };

    private Task<BrewLoad> Index()
    {
        lock (_gate)
        {
            return _index ??= LoadAsync(CancellationToken.None);
        }
    }

    /// <summary>The index as loaded, with the message a search shows beside it, and for pairing, why it isn't all
    /// there: short (<paramref name="Problem"/>) and in full (<paramref name="Detail"/>).</summary>
    private sealed record BrewLoad(BrewIndexFile? File, string? Message, string? Problem = null, string? Detail = null);

    private Task<BrewAnalyticsFile?> Analytics()
    {
        lock (_gate)
        {
            return _analytics ??= QuietlyAsync();
        }

        // Ranking is a nicety: whatever goes wrong loading the analytics, the search goes on without them.
        async Task<BrewAnalyticsFile?> QuietlyAsync()
        {
            try
            {
                return await LoadAnalyticsAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    private Task<(IReadOnlySet<string>?, IReadOnlySet<string>?)> Installed()
    {
        lock (_gate)
        {
            return _installed ??= ListInstalledAsync(CancellationToken.None);
        }
    }

    /// <summary>The cache, refreshed when it's older than <see cref="MaxAge"/>; the old one when the refresh fails,
    /// with a message saying how old; null with why when there's neither.</summary>
    internal async Task<(BrewIndexFile? File, string? Message)> LoadIndexAsync(CancellationToken ct)
    {
        var (file, message, _, _) = await LoadAsync(ct).ConfigureAwait(false);
        return (file, message);
    }

    private async Task<BrewLoad> LoadAsync(CancellationToken ct)
    {
        var cached = await ReadCacheAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        // An older cache isn't asked about by its ETags: the index hasn't changed, but what the cache keeps of it has.
        // Offline, it's still searched.
        var current = cached?.Format == IndexFormat;
        if (cached is not null && current && now - cached.Fetched < MaxAge && cached.Casks is not null)
        {
            return new(cached, null);
        }

        var (formulae, formulaETag, formulaProblem, formulaDetail) = await FetchAsync(FormulaUrl, current ? cached?.FormulaETag : null, cached?.Formulae, ReadFormulaeAsync, ct).ConfigureAwait(false);
        var (casks, caskETag, caskProblem, caskDetail) = await FetchAsync(CaskUrl, current ? cached?.CaskETag : null, cached?.Casks, ReadCasksAsync, ct).ConfigureAwait(false);
        var problem = formulaProblem ?? caskProblem;
        var detail = $"Homebrew's index didn't download: {(formulaProblem is not null ? formulaDetail ?? formulaProblem : caskDetail ?? caskProblem)}";

        if (problem is null)
        {
            var fresh = new BrewIndexFile(now, formulaETag, caskETag, formulae!, casks, IndexFormat);
            try
            {
                await transport.WriteFileAsync(CachePath, JsonSerializer.Serialize(fresh, BrewIndexJsonContext.Default.BrewIndexFile), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return new(fresh, $"Couldn't save Homebrew's index in {HermitCrabCache.Directory(target)}, so it's downloaded again next time.");
            }

            return new(fresh, null);
        }

        // Not saved, so the next search box tries again. What there is gets searched meanwhile: an old cache, or one half.
        if (formulae is not null)
        {
            // Its format is the current one only when nothing in it came from an older cache.
            var partial = new BrewIndexFile(cached?.Fetched ?? now, null, null, formulae, casks ?? [], cached is null || current ? IndexFormat : 0);
            return new(partial, cached is not null
                ? $"Homebrew's index from {cached.Fetched.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}: couldn't refresh it ({problem})."
                : SearchesCasks || formulaProblem is not null ? $"Only Homebrew's formulae downloaded; its casks didn't ({problem})." : null,
                $"Homebrew's index didn't download: {problem}", detail);
        }

        return new(null, $"Couldn't download Homebrew's index ({problem}).", $"Homebrew's index didn't download: {problem}", detail);
    }

    /// <summary>The index for pairing a package with its counterpart on another OS: none, with why, unless every entry
    /// in it was read in the current <see cref="IndexFormat"/>, since an older cache has no
    /// <see cref="BrewIndexEntry.Source"/>. A load that gave none isn't kept, so the next lookup downloads again.</summary>
    internal async Task<IndexLoad<BrewIndexFile>> PairingIndexAsync(CancellationToken ct)
    {
        var loading = Index();
        BrewLoad load;
        try
        {
            load = await loading.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (loading.IsFaulted)
        {
            Forget(loading);
            throw;
        }

        if (load.File?.Format == IndexFormat)
        {
            return new(load.File);
        }

        Forget(loading);
        return new(null, load.Problem ?? "Homebrew's index is from an older HermitCrab", load.Detail ?? load.Problem);

        void Forget(Task<BrewLoad> failed)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_index, failed))
                {
                    _index = null;
                }
            }
        }
    }

    /// <summary>The install analytics, cached and refreshed as the index is; the old ones when a refresh fails, and what
    /// did download when only one file did; null when there are none. Nothing here is ever shown as a problem: without
    /// analytics, the results are ranked by their names alone.</summary>
    internal async Task<BrewAnalyticsFile?> LoadAnalyticsAsync(CancellationToken ct)
    {
        var cached = await ReadAnalyticsCacheAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (cached is not null && now - cached.Fetched < MaxAge && (cached.Casks is not null || !SearchesCasks))
        {
            return cached;
        }

        var (formulae, formulaETag, formulaProblem, _) = await FetchAsync(FormulaAnalyticsUrl, cached?.FormulaETag, cached?.Formulae, ReadAnalyticsAsync, ct).ConfigureAwait(false);
        var (casks, caskETag, caskProblem, _) = SearchesCasks
            ? await FetchAsync(CaskAnalyticsUrl, cached?.CaskETag, cached?.Casks, ReadAnalyticsAsync, ct).ConfigureAwait(false)
            : (null, null, null, null);

        if (formulaProblem is null && caskProblem is null)
        {
            var fresh = new BrewAnalyticsFile(now, formulaETag, caskETag, formulae!, SearchesCasks ? casks : null);
            try
            {
                await transport.WriteFileAsync(AnalyticsCachePath, JsonSerializer.Serialize(fresh, BrewIndexJsonContext.Default.BrewAnalyticsFile), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Downloaded again next time.
            }

            return fresh;
        }

        // Not saved, so the next search box tries again.
        return formulae is null && casks is null
            ? null
            : new BrewAnalyticsFile(cached?.Fetched ?? now, null, null, formulae, SearchesCasks ? casks : null);
    }

    // The entries downloaded, or the cached ones when the server says they're current; null with why when neither.
    private async Task<(T? Entries, string? ETag, string? Problem, string? Detail)> FetchAsync<T>(
        Uri url, string? etag, T? cached, Func<Stream, CancellationToken, Task<T>> read, CancellationToken ct)
        where T : class
    {
        T? entries = null;
        IndexFetch fetch;
        try
        {
            fetch = await downloader.GetAsync(url, cached is null ? null : etag, async (body, token) => entries = await read(body, token).ConfigureAwait(false), ct).ConfigureAwait(false);
        }
        catch (JsonException e)
        {
            return (cached, null, $"{url.Host} sent something other than its JSON index: {SearchText.Clean(e.Message)}", $"GET {url}: {HttpIndexDownloader.Chain(e)}");
        }

        return fetch.Status switch
        {
            IndexFetchStatus.Downloaded when entries is not null => (entries, fetch.ETag, null, null),
            IndexFetchStatus.NotModified when cached is not null => (cached, fetch.ETag ?? etag, null, null),
            _ => (cached, null, fetch.Problem ?? $"{url.Host} sent nothing", fetch.Detail),
        };
    }

    internal static async Task<IReadOnlyList<BrewIndexEntry>> ReadFormulaeAsync(Stream body, CancellationToken ct)
    {
        var entries = new List<BrewIndexEntry>();
        await foreach (var formula in JsonSerializer.DeserializeAsyncEnumerable(body, BrewApiJsonContext.Default.BrewApiFormula, ct).ConfigureAwait(false))
        {
            if (formula is not null && Entry(formula) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>Installs by name, from either analytics file: a tap's package under its full name, as Homebrew counts
    /// it. An item with no name or a count that isn't a number is skipped.</summary>
    internal static async Task<IReadOnlyDictionary<string, long>> ReadAnalyticsAsync(Stream body, CancellationToken ct)
    {
        var analytics = await JsonSerializer.DeserializeAsync(body, BrewApiJsonContext.Default.BrewApiAnalytics, ct).ConfigureAwait(false);
        var installs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in analytics?.Items ?? [])
        {
            if ((item.Formula ?? item.Cask) is { Length: > 0 } name
                && long.TryParse(item.Count?.Replace(",", "", StringComparison.Ordinal), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                installs[name] = installs.GetValueOrDefault(name) + count;
            }
        }

        return installs;
    }

    internal static async Task<IReadOnlyList<BrewIndexEntry>> ReadCasksAsync(Stream body, CancellationToken ct)
    {
        var entries = new List<BrewIndexEntry>();
        await foreach (var cask in JsonSerializer.DeserializeAsyncEnumerable(body, BrewApiJsonContext.Default.BrewApiCask, ct).ConfigureAwait(false))
        {
            if (cask is not null && Entry(cask) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    // A disabled package can't be installed any more, so it isn't offered. Everything shown is scrubbed: the index is
    // the internet's text, headed for a terminal.
    internal static BrewIndexEntry? Entry(BrewApiFormula formula)
    {
        if (formula.Disabled || SearchText.Clean(formula.Name) is not { } name)
        {
            return null;
        }

        return new BrewIndexEntry(name, null, SearchText.Clean(formula.Desc), SearchText.Clean(formula.Versions?.Stable), SearchText.Clean(formula.Homepage),
            Others(name, [formula.FullName, .. formula.Aliases ?? [], .. formula.Oldnames ?? []]), formula.Deprecated,
            SearchText.Clean(formula.Urls?.Stable?.Url) ?? SearchText.Clean(formula.Urls?.Head?.Url));
    }

    internal static BrewIndexEntry? Entry(BrewApiCask cask)
    {
        if (cask.Disabled || SearchText.Clean(cask.Token) is not { } token)
        {
            return null;
        }

        var title = cask.Name?.Select(SearchText.Clean).FirstOrDefault(n => n is not null);
        return new BrewIndexEntry(token, title, SearchText.Clean(cask.Desc) ?? title, SearchText.Clean(cask.Version), SearchText.Clean(cask.Homepage),
            Others(token, [cask.FullToken, .. cask.OldTokens ?? []]), cask.Deprecated, SearchText.Clean(cask.Url));
    }

    private static IReadOnlyList<string> Others(string name, IEnumerable<string?> names) =>
        [.. names.Select(SearchText.Clean).OfType<string>().Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

    private async Task<BrewIndexFile?> ReadCacheAsync(CancellationToken ct)
    {
        try
        {
            return await transport.ReadFileAsync(CachePath, ct).ConfigureAwait(false) is { } json
                ? JsonSerializer.Deserialize(json, BrewIndexJsonContext.Default.BrewIndexFile)
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;   // downloaded again, and the cache rewritten
        }
    }

    private async Task<BrewAnalyticsFile?> ReadAnalyticsCacheAsync(CancellationToken ct)
    {
        try
        {
            return await transport.ReadFileAsync(AnalyticsCachePath, ct).ConfigureAwait(false) is { } json
                && JsonSerializer.Deserialize(json, BrewIndexJsonContext.Default.BrewAnalyticsFile) is { Formulae: not null } file
                ? file with
                {
                    Formulae = IgnoringCase(file.Formulae),
                    Casks = IgnoringCase(file.Casks),
                }
                : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        static IReadOnlyDictionary<string, long>? IgnoringCase(IReadOnlyDictionary<string, long>? installs) =>
            installs is null ? null : new Dictionary<string, long>(installs, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>No cache to search: <c>brew search</c> for the names, then <c>brew info --json=v2</c> for what they
    /// are. Both read Homebrew's own copy of the index, so this works offline once brew has fetched it.</summary>
    private async Task<(IReadOnlyList<PackageHit>? Hits, (bool Missing, string Message)? Problem)> SearchWithBrewAsync(
        string query, BrewAnalyticsFile? analytics, CancellationToken ct)
    {
        if (CommandQuery(query) is not { } text)
        {
            return ([], null);
        }

        PackageSourceKind[] kinds = SearchesCasks ? [PackageSourceKind.BrewFormula, PackageSourceKind.BrewCask] : [PackageSourceKind.BrewFormula];
        var hits = new List<PackageHit>();
        foreach (var kind in kinds)
        {
            var flag = kind == PackageSourceKind.BrewCask ? "--cask" : "--formula";
            var search = await BrewAsync(["search", flag, text], ct).ConfigureAwait(false);
            if (search.Failure == CliFailure.NotStarted)
            {
                return (null, (true, "Homebrew isn't installed here, and its index couldn't be downloaded."));
            }

            if (!search.Ok && !NothingFound(search))
            {
                return (null, (false, $"brew search didn't answer either: {BackendResults.Why(search, "brew")}"));
            }

            var names = BrewSearchOutput.Parse(search.Stdout);
            var installs = kind == PackageSourceKind.BrewCask ? analytics?.Casks : analytics?.Formulae;
            var best = SearchText.Best(names, query, n => (n, [], null), Limit, n => installs?.GetValueOrDefault(n) ?? 0);
            if (best.Count == 0)
            {
                continue;
            }

            var info = await BrewAsync(["info", "--json=v2", flag, .. best], ct).ConfigureAwait(false);
            var entries = info.Ok ? BrewSearchOutput.ParseInfo(info.Stdout, kind) : null;
            hits.AddRange(best.Select(name => entries?.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } entry
                ? Hit(entry, kind)
                : new PackageHit(new PackageRef(kind, name), name)));
        }

        return (hits, null);
    }

    // "Error: No formulae or casks found for "x"." and exit 1 is an answer: none.
    private static bool NothingFound(CliResult search) =>
        search.Failure == CliFailure.ExitCode && search.Stderr.Contains("No formulae or casks found", StringComparison.Ordinal);

    /// <summary>The query as an argument: one starting with <c>-</c> would read as an option, so every dash and space it
    /// starts with goes (<c>- - -x</c> is <c>x</c>).</summary>
    internal static string? CommandQuery(string query) =>
        new string([.. query.SkipWhile(c => c == '-' || char.IsWhiteSpace(c))]).TrimEnd() is { Length: >= PackageSearch.MinimumQuery } text ? text : null;

    private async Task<(IReadOnlySet<string>?, IReadOnlySet<string>?)> ListInstalledAsync(CancellationToken ct)
    {
        var formulae = BrewAsync(["list", "--formula", "--versions"], ct);
        var casks = SearchesCasks ? BrewAsync(["list", "--cask", "--versions"], ct) : null;
        return (Names(await formulae.ConfigureAwait(false)), casks is null ? null : Names(await casks.ConfigureAwait(false)));

        static IReadOnlySet<string>? Names(CliResult run) =>
            run.Ok ? BrewList.Parse(run.Stdout).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
    }

    private Task<CliResult> BrewAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(transport, ToolLocator.Brew, brew => new CommandRequest(brew, arguments)
        {
            Environment = QuietEnvironment,
            Timeout = BrewTimeout,
        }, ct);
}

/// <summary>What <c>brew search</c> and <c>brew info --json=v2</c> print. Recorded in tests/…/Fixtures/brew.</summary>
public static class BrewSearchOutput
{
    /// <summary>One name per line. Redirected, brew prints no headings; on a terminal it heads each kind with
    /// <c>==&gt; Formulae</c>. A name never has a space and a heading or a message always does, so those are skipped,
    /// as is the blank line between kinds.</summary>
    public static IReadOnlyList<string> Parse(string output) =>
        [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.Contains(' '))
            .Select(ToolText.Printable)];

    internal static IReadOnlyList<BrewIndexEntry>? ParseInfo(string json, PackageSourceKind kind)
    {
        try
        {
            var info = JsonSerializer.Deserialize(json, BrewApiJsonContext.Default.BrewApiInfo);
            return kind == PackageSourceKind.BrewCask
                ? [.. (info?.Casks ?? []).Select(BrewSearchSource.Entry).OfType<BrewIndexEntry>()]
                : [.. (info?.Formulae ?? []).Select(BrewSearchSource.Entry).OfType<BrewIndexEntry>()];
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
