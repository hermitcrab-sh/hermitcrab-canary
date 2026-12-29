using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>The other OS's package for one being added: shown with its id, publisher and homepage, and added only when
/// the person turns it on.</summary>
/// <param name="Package">What adding it writes: a WinGet id, or a Homebrew formula or cask.</param>
/// <param name="Name">What it's called.</param>
public sealed record PackagePair(PackageRef Package, string Name)
{
    /// <summary>Who publishes it, by WinGet's manifest; null for Homebrew, which doesn't say.</summary>
    public string? Publisher { get; init; }

    public string? Homepage { get; init; }

    public string? Version { get; init; }

    /// <summary>Why it's offered, in a sentence: "The same name, and both come from github.com/warpdotdev/warp."</summary>
    public string Why { get; init; } = "";

    /// <summary>It as a search result, for what adds and shows one.</summary>
    public PackageHit ToHit() => new(Package, Name) { Homepage = Homepage, Version = Version };
}

/// <summary>What one lookup of a package's counterpart came to.</summary>
/// <param name="Pair">The counterpart; null when there's none to offer.</param>
/// <param name="Looked">The lookup could read what it needed: both indexes, and every manifest that could have
/// decided it. False means it couldn't look (offline, or an index that won't read), so no pair says nothing about
/// whether there is one.</param>
public sealed record PairLookup(PackagePair? Pair, bool Looked = true)
{
    /// <summary>Why it couldn't look, short enough for a note: which source, and what failed ("WinGet's index didn't
    /// download: cdn.winget.microsoft.com didn't answer in time."). Null when it looked, or nothing said why.</summary>
    public string? Problem { get; init; }

    /// <summary>What failed in full, for the Log: the address, and the exception's type and message, or SQLite's result
    /// code and version. Nothing secret is in it: the addresses are public, and nothing is sent but a package's id.</summary>
    public string? Detail { get; init; }

    public static PairLookup None { get; } = new((PackagePair?)null);

    public static PairLookup CouldNotLook { get; } = new((PackagePair?)null, Looked: false);

    /// <summary>It couldn't look, and why.</summary>
    public static PairLookup Failed(string problem, string? detail = null) => new((PackagePair?)null, Looked: false) { Problem = problem, Detail = detail ?? problem };
}

/// <summary>What the Add screen asks for a package's counterpart on the other OS (<see cref="PackagePairing"/>).</summary>
public interface IPackagePairs
{
    /// <summary>Starts what the first suggestion needs loading, so it doesn't wait for it.</summary>
    Task WarmAsync(CancellationToken ct = default);

    /// <summary>The counterpart for <paramref name="package"/>; null when there's none to offer. Never throws but
    /// for cancelling.</summary>
    Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default);

    /// <summary><see cref="SuggestAsync"/>, saying too whether it could look at all. Never throws but for
    /// cancelling.</summary>
    async Task<PairLookup> LookUpAsync(PackageRef package, CancellationToken ct = default) =>
        new(await SuggestAsync(package, ct).ConfigureAwait(false));

    /// <summary><see cref="LookUpAsync"/> for each of <paramref name="packages"/>, each as it answers, with its index in
    /// the list. Never throws but for cancelling.</summary>
    async IAsyncEnumerable<(int Index, PairLookup Lookup)> LookUpAllAsync(
        IReadOnlyList<PackageRef> packages, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        for (var i = 0; i < packages.Count; i++)
        {
            yield return (i, await LookUpAsync(packages[i], ct).ConfigureAwait(false));
        }
    }
}

/// <summary>
/// Finds a package's counterpart on the other OS, from Homebrew's index and WinGet's, both read on this machine: a
/// cask or formula's WinGet package on a Mac, a WinGet package's cask or formula on Windows. It takes
/// <see cref="PairingRules"/>' name and origin signals together, and offers nothing on a tie, for a mise tool (which
/// installs the same everywhere already), or for what <see cref="RepoActions.WingetRefusal"/> refuses.
/// <list type="bullet">
/// <item>Homebrew to WinGet: candidates come from the index alone (names, monikers, ids, commands, tags), the best
/// <see cref="Candidates"/>; only those with a name signal have their manifest fetched, best first, stopping as soon as
/// none left could beat or tie the best found. A package with no WinGet name like it costs no request at all.</item>
/// <item>WinGet to Homebrew: Homebrew's whole index is local, so only the WinGet package's own manifest is fetched,
/// and only when some formula or cask has a name like it.</item>
/// </list>
/// Nothing here is ever an error: offline, or with an index that won't read, there's no pair, and adding a package
/// is as it was.
/// </summary>
public sealed class PackagePairing : IPackagePairs
{
    /// <summary>How many of the index's candidates are compared by their manifests.</summary>
    internal const int Candidates = 5;

    /// <summary>Pairing for this machine, the same on every OS: Homebrew's index through the search's own source when it
    /// has one (so the two share one download and cache), else a source of its own, which only ever reads the index
    /// (Windows, where Homebrew isn't searched); WinGet's index from Microsoft's CDN, read with the system's SQLite.</summary>
    public static PackagePairing For(Workspace workspace, PackageSearch? search = null, IIndexDownloader? downloader = null, TimeProvider? clock = null)
    {
        var context = workspace.Context;
        var (load, time) = (downloader ?? HttpIndexDownloader.Shared, clock ?? TimeProvider.System);
        var brew = search?.Sources.OfType<BrewSearchSource>().FirstOrDefault() ?? new BrewSearchSource(context.Transport, context.Target, load, time);
        return new PackagePairing(context.Transport, context.Target, load, time, brew);
    }

    private readonly Func<CancellationToken, Task<IndexLoad<BrewIndexFile>>> _brewIndex;
    private readonly WingetIndex _wingetIndex;
    private readonly WingetManifests _manifests;
    private readonly Lock _gate = new();
    private (WingetIndexFile File, Lazy<WingetSides> Sides)? _winget;
    private (BrewIndexFile File, Lazy<IReadOnlyList<BrewSide>> Sides)? _brew;

    public PackagePairing(ITransport transport, TargetInfo target, IIndexDownloader downloader, TimeProvider clock, BrewSearchSource brew)
        : this(brew.PairingIndexAsync, new WingetIndex(transport, target, downloader, clock), new WingetManifests(transport, target, downloader))
    {
    }

    internal PackagePairing(Func<CancellationToken, Task<IndexLoad<BrewIndexFile>>> brewIndex, WingetIndex wingetIndex, WingetManifests manifests)
    {
        _brewIndex = brewIndex;
        _wingetIndex = wingetIndex;
        _manifests = manifests;
    }

    /// <summary>Starts both indexes loading and what the rules compare in them built, off the caller's thread, so the
    /// first suggestion doesn't wait for them.</summary>
    public Task WarmAsync(CancellationToken ct = default) => Task.Run(() => Task.WhenAll(Quietly(BrewAsync(ct)), Quietly(WingetAsync(ct))), CancellationToken.None);

    /// <summary>The counterpart for <paramref name="package"/>; null when there's none to offer.</summary>
    public async Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default) =>
        (await LookUpAsync(package, ct).ConfigureAwait(false)).Pair;

    /// <summary><see cref="SuggestAsync"/>, saying too whether it could look: offline, with no index, or with a
    /// manifest that could have decided it out of reach, it couldn't.</summary>
    public async Task<PairLookup> LookUpAsync(PackageRef package, CancellationToken ct = default)
    {
        var lookup = await FindAsync(package, ct).ConfigureAwait(false);
        await _manifests.SaveAsync(ct).ConfigureAwait(false);
        return lookup;
    }

    /// <summary>A counterpart for each of <paramref name="packages"/>, in the same order: a pasted list. The manifests
    /// they need are fetched a few at a time between them all.</summary>
    public async Task<IReadOnlyList<PackagePair?>> SuggestAllAsync(IReadOnlyList<PackageRef> packages, CancellationToken ct = default)
    {
        var pairs = await Task.WhenAll(packages.Select(p => FindAsync(p, ct))).ConfigureAwait(false);
        await _manifests.SaveAsync(ct).ConfigureAwait(false);
        return [.. pairs.Select(p => p.Pair)];
    }

    /// <summary>A lookup for each of <paramref name="packages"/>, each as it answers: a repo's packages for another OS,
    /// whose counterparts are looked for all at once. The manifests they need are fetched a few at a time between them
    /// all, and the cache is written once, at the end.</summary>
    public async IAsyncEnumerable<(int Index, PairLookup Lookup)> LookUpAllAsync(
        IReadOnlyList<PackageRef> packages, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var running = packages.Select(async (p, i) => (Index: i, Lookup: await FindAsync(p, ct).ConfigureAwait(false))).ToList();
        await foreach (var done in Task.WhenEach(running).WithCancellation(ct).ConfigureAwait(false))
        {
            yield return await done.ConfigureAwait(false);
        }

        await _manifests.SaveAsync(ct).ConfigureAwait(false);
    }

    private async Task<PairLookup> FindAsync(PackageRef package, CancellationToken ct)
    {
        try
        {
            // On the thread pool from here: with the indexes loaded and a manifest cached, nothing below waits, and a
            // scan over every entry of an index isn't work for a screen's thread.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            return package.Kind switch
            {
                PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask => await ForBrewAsync(package, ct).ConfigureAwait(false),
                PackageSourceKind.Winget => await ForWingetAsync(package, ct).ConfigureAwait(false),
                _ => PairLookup.None,
            };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return PairLookup.Failed($"the lookup failed ({e.GetType().Name})", $"Looking for {package.Kind} {package.Id}'s counterpart failed: {HttpIndexDownloader.Chain(e)}");
        }
    }

    // Both indexes, or why the lookup can't have one.
    private async Task<(IReadOnlyList<BrewSide>? Brew, WingetSides? Winget, PairLookup? Failed)> IndexesAsync(CancellationToken ct)
    {
        var (brew, winget) = (await BrewAsync(ct).ConfigureAwait(false), await WingetAsync(ct).ConfigureAwait(false));
        return (brew.Sides, winget.Sides, brew.Sides is null ? PairLookup.Failed(brew.Problem!, brew.Detail)
            : winget.Sides is null ? PairLookup.Failed(winget.Problem!, winget.Detail)
            : null);
    }

    // Why the best manifest that couldn't be had wasn't.
    private PairLookup Unread(WingetIndexEntry entry) =>
        _manifests.ProblemFor(entry) is { } why ? PairLookup.Failed(why.Problem, why.Detail) : PairLookup.Failed($"{entry.Id}'s manifest couldn't be had");

    private async Task<PairLookup> ForBrewAsync(PackageRef package, CancellationToken ct)
    {
        var (brew, winget, failed) = await IndexesAsync(ct).ConfigureAwait(false);
        if (failed is not null || brew is null || winget is null)
        {
            return failed ?? PairLookup.CouldNotLook;
        }

        if (Find(brew, package) is not { } side)
        {
            return PairLookup.None;
        }

        // The index's best few, as it alone can rank them; a tag counts as a weak name here, to keep its place.
        var candidates = winget.All
            .Select(w => (Winget: w, Signal: PairingRules.NameSignal(side, w)))
            .Select(x => (x.Winget, x.Signal, Rank: x.Signal > 0 ? x.Signal : x.Winget.Tags.Contains(side.TokenNorm) ? 1 : 0))
            .Where(x => x.Rank > 0 && PairingRules.ChannelAgrees(side, x.Winget) && PairingRules.VersionAgrees(side, x.Winget))
            .OrderBy(x => -x.Rank).ThenBy(x => x.Winget.Segments.Length).ThenBy(x => x.Winget.Entry.Id.Length).ThenBy(x => x.Winget.Entry.Id, StringComparer.Ordinal)
            .Take(Candidates)
            .Where(x => x.Signal > 0)   // a name is required: a tag alone is never a pair
            .Select(x => (x.Winget, x.Signal, Variants: PairingRules.Variants(side, x.Winget)))
            .OrderBy(x => (-(x.Signal + 3), x.Variants, x.Winget.Segments.Length))
            .ToList();

        var scored = new List<(Key Key, WingetSide Winget, WingetManifest Manifest, (PairOrigin Origin, string What) Origin, int Signal)>();
        // What may have been the right package but can't be offered: one that couldn't be read, at the best it could
        // have ranked, and one refused for its installer, where its origin ranks it.
        var blocking = new List<Key>();
        var unread = new List<(Key Key, WingetIndexEntry Entry)>();
        foreach (var (candidate, signal, variants) in candidates)
        {
            // Fetched best first: once one would rank below the best so far even with the strongest origin, it couldn't
            // beat or tie it, and nor could any after it.
            var best = new Key(-(signal + 3), variants, candidate.Segments.Length, candidate.Entry.Id);
            if (scored.Count > 0 && best.CompareRank(scored.Min(s => s.Key)) > 0)
            {
                break;
            }

            if (await _manifests.GetAsync(candidate.Entry, ct).ConfigureAwait(false) is not { } manifest)
            {
                blocking.Add(best);
                unread.Add((best, candidate.Entry));
                continue;
            }

            if (PairingRules.Origin(side, candidate, manifest) is not { } origin)
            {
                continue;
            }

            var key = best with { Score = -(signal + PairingRules.Weight(origin.Origin)) };
            if (manifest.Msix)
            {
                blocking.Add(key);
                continue;
            }

            scored.Add((key, candidate, manifest, origin, signal));
        }

        scored.Sort((a, b) => a.Key.CompareTo(b.Key));
        if (scored.Count == 0)
        {
            // A manifest that couldn't be had may have been the one: that's not knowing, not none.
            return unread.Count > 0 ? Unread(unread[0].Entry) : PairLookup.None;
        }

        if (scored.Count > 1 && scored[0].Key.SameRank(scored[1].Key))
        {
            return PairLookup.None;   // two as good as each other: don't guess
        }

        // Offering the next best instead of one that was skipped would be a guess too.
        if (blocking.Any(b => b.CompareRank(scored[0].Key) <= 0))
        {
            return unread.FirstOrDefault(b => b.Key.CompareRank(scored[0].Key) <= 0) is { Entry: { } missed } ? Unread(missed) : PairLookup.None;
        }

        var chosen = scored[0];
        var id = new PackageRef(PackageSourceKind.Winget, chosen.Winget.Entry.Id);
        return RepoActions.WingetRefusal(id) is null
            ? new PairLookup(new PackagePair(id, chosen.Manifest.Name ?? chosen.Winget.Entry.Name)
            {
                Publisher = chosen.Manifest.Publisher,
                Homepage = chosen.Manifest.Homepage ?? chosen.Manifest.PublisherUrl,
                Version = chosen.Manifest.Version,
                Why = Why(chosen.Signal, chosen.Origin),
            })
            : PairLookup.None;
    }

    private async Task<PairLookup> ForWingetAsync(PackageRef package, CancellationToken ct)
    {
        if (RepoActions.WingetRefusal(package) is not null)
        {
            return PairLookup.None;
        }

        var (brew, winget, failed) = await IndexesAsync(ct).ConfigureAwait(false);
        if (failed is not null || brew is null || winget is null)
        {
            return failed ?? PairLookup.CouldNotLook;
        }

        if (!winget.ById.TryGetValue(package.Id, out var side))
        {
            return PairLookup.None;
        }

        // Only what has a name like it is worth the manifest's two requests.
        var named = brew
            .Select(b => (Brew: b, Signal: PairingRules.NameSignal(b, side)))
            .Where(x => x.Signal > 0 && PairingRules.ChannelAgrees(x.Brew, side) && PairingRules.VersionAgrees(x.Brew, side)
                && (x.Brew.Kind != PackageSourceKind.BrewCask || x.Brew.Token.StartsWith("font-", StringComparison.Ordinal) == side.Entry.Id.EndsWith("font", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (named.Count == 0)
        {
            return PairLookup.None;
        }

        if (await _manifests.GetAsync(side.Entry, ct).ConfigureAwait(false) is not { } manifest)
        {
            return Unread(side.Entry);
        }

        var scored = named
            .Select(x => (x.Brew, x.Signal, Origin: PairingRules.Origin(x.Brew, side, manifest)))
            .Where(x => x.Origin is not null)
            .Select(x => (x.Brew, x.Signal, Origin: x.Origin!.Value, Score: -(x.Signal + PairingRules.Weight(x.Origin!.Value.Origin)), Variants: PairingRules.Variants(x.Brew, side)))
            .OrderBy(x => x.Score).ThenBy(x => x.Variants).ThenBy(x => x.Brew.Token.Length)
            .ThenBy(x => (x.Brew.Kind == PackageSourceKind.BrewCask ? "cask:" : "formula:") + x.Brew.Entry.Name, StringComparer.Ordinal)
            .ToList();
        if (scored.Count == 0 || (scored.Count > 1 && (scored[0].Score, scored[0].Variants) == (scored[1].Score, scored[1].Variants)))
        {
            return PairLookup.None;
        }

        var chosen = scored[0];
        var entry = chosen.Brew.Entry;
        var pair = new PackageRef(chosen.Brew.Kind, entry.Name);
        return pair.IsWritable
            ? new PairLookup(new PackagePair(pair, entry.Title ?? entry.Name)
            {
                Homepage = WingetManifests.WebUrl(entry.Homepage),
                Version = entry.Version,
                Why = Why(chosen.Signal, chosen.Origin),
            })
            : PairLookup.None;
    }

    private static BrewSide? Find(IReadOnlyList<BrewSide> brew, PackageRef package) =>
        brew.FirstOrDefault(s => s.Kind == package.Kind && s.Entry.Name.Equals(package.Id, StringComparison.OrdinalIgnoreCase))
        ?? brew.FirstOrDefault(s => s.Kind == package.Kind && s.Entry.Others.Contains(package.Id, StringComparer.OrdinalIgnoreCase));

    private static string Why(int signal, (PairOrigin Origin, string What) origin)
    {
        var name = signal switch
        {
            3 => "The same name",
            2 => "The same short name",
            _ => "The same command",
        };
        return origin.Origin switch
        {
            PairOrigin.Repository => $"{name}, and both come from {origin.What}.",
            PairOrigin.Homepage => $"{name}, and the same homepage, {origin.What}.",
            PairOrigin.Host => $"{name}, and both homepages are on {origin.What}.",
            PairOrigin.Download => $"{name}, and both download from {origin.What}.",
            _ => $"{name}, and the publisher is the one {origin.What} belongs to.",
        };
    }

    // Built once for each index, however many packages ask at once: 17,000 WinGet packages, 16,000 Homebrew ones.
    private async Task<(IReadOnlyList<BrewSide>? Sides, string? Problem, string? Detail)> BrewAsync(CancellationToken ct)
    {
        var load = await _brewIndex(ct).ConfigureAwait(false);
        if (load.File is not { } file)
        {
            return (null, load.Problem ?? "Homebrew's index didn't load", load.Detail);
        }

        Lazy<IReadOnlyList<BrewSide>> sides;
        lock (_gate)
        {
            if (_brew is not { } known || !ReferenceEquals(known.File, file))
            {
                _brew = known = (file, new Lazy<IReadOnlyList<BrewSide>>(() =>
                [
                    .. file.Formulae.Select(e => new BrewSide(e, PackageSourceKind.BrewFormula)),
                    .. (file.Casks ?? []).Select(e => new BrewSide(e, PackageSourceKind.BrewCask)),
                ]));
            }

            sides = known.Sides;
        }

        return (sides.Value, null, null);
    }

    private async Task<(WingetSides? Sides, string? Problem, string? Detail)> WingetAsync(CancellationToken ct)
    {
        var load = await _wingetIndex.LoadReportingAsync(ct).ConfigureAwait(false);
        if (load.File is not { } file)
        {
            return (null, load.Problem ?? "WinGet's index didn't load", load.Detail);
        }

        Lazy<WingetSides> sides;
        lock (_gate)
        {
            if (_winget is not { } known || !ReferenceEquals(known.File, file))
            {
                _winget = known = (file, new Lazy<WingetSides>(() => WingetSides.Of(file)));
            }

            sides = known.Sides;
        }

        return (sides.Value, null, null);
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Pairing is a nicety: no index means no pair.
        }
    }

    private sealed record WingetSides(IReadOnlyList<WingetSide> All, Dictionary<string, WingetSide> ById)
    {
        public static WingetSides Of(WingetIndexFile file)
        {
            var ids = file.Packages.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var all = file.Packages.Select(p => new WingetSide(p, IsLocaleVariant(p.Id))).ToList();
            var byId = new Dictionary<string, WingetSide>(StringComparer.OrdinalIgnoreCase);
            foreach (var side in all)
            {
                byId.TryAdd(side.Entry.Id, side);
            }

            return new WingetSides(all, byId);

            bool IsLocaleVariant(string id)
            {
                var last = id.LastIndexOf('.');
                return id.Count(c => c == '.') >= 2 && PairingRules.IsLocale(id[(last + 1)..]) && ids.Contains(id[..last]);
            }
        }
    }

    /// <summary>How a WinGet candidate ranks: a stronger signal, then fewer variant words, then a shorter id, first;
    /// <see cref="Id"/> breaks a tie only for the order, never for the choice.</summary>
    private readonly record struct Key(int Score, int Variants, int Segments, string Id) : IComparable<Key>
    {
        public int CompareTo(Key other) =>
            (Score, Variants, Segments).CompareTo((other.Score, other.Variants, other.Segments)) is var c && c != 0 ? c : string.CompareOrdinal(Id, other.Id);

        public bool SameRank(Key other) => CompareRank(other) == 0;

        /// <summary>The order without <see cref="Id"/>: below 0 ranks above, 0 level with.</summary>
        public int CompareRank(Key other) => (Score, Variants, Segments).CompareTo((other.Score, other.Variants, other.Segments));
    }
}
