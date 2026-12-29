using System.Runtime.CompilerServices;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>One package manager's search. Never throws for a missing tool, a failing command or being offline: each
/// is a <see cref="SourceResult"/> to show, as a backend's is a state.</summary>
public interface IPackageSource
{
    /// <summary>How the results name it: "Homebrew", "WinGet", "mise".</summary>
    string Name { get; }

    /// <summary>The longest a search may take before it's stopped and shown as timed out.</summary>
    TimeSpan Timeout { get; }

    /// <summary>Get ready before the first query: load or download an index, list what's installed. A search
    /// started meanwhile waits for the same work rather than doing it twice.</summary>
    Task WarmAsync(CancellationToken ct = default);

    Task<SourceResult> SearchAsync(string query, CancellationToken ct = default);
}

/// <summary>
/// Searches every package manager this machine has at once, and hands each one's results back as it answers, so a
/// slow or missing one never holds up the rest. Each result says whether the repo already lists it, from the items
/// the workspace loaded. Nothing is installed, and nothing is written: <c>RepoActions.AddPackageAsync</c>
/// does that.
/// </summary>
public sealed class PackageSearch
{
    /// <summary>Shorter queries match too much to be useful.</summary>
    public const int MinimumQuery = 2;

    private readonly IReadOnlyList<CatalogItem> _repo;

    /// <param name="sources">What to search, in the order results are shown.</param>
    /// <param name="repo">The workspace's items, to say what's already listed.</param>
    public PackageSearch(IReadOnlyList<IPackageSource> sources, IReadOnlyList<CatalogItem> repo)
    {
        Sources = sources;
        _repo = repo;
    }

    public IReadOnlyList<IPackageSource> Sources { get; }

    /// <summary>The sources for this machine: Homebrew (formulae everywhere it runs, casks on a Mac), the App Store on a
    /// Mac, whose apps go in the Brewfile too, and mise on macOS and Linux; WinGet and mise on Windows. A backend turned
    /// off in Settings isn't searched either.</summary>
    public static PackageSearch For(Workspace workspace, IIndexDownloader? downloader = null, TimeProvider? clock = null)
    {
        var context = workspace.Context;
        var target = context.Target;
        var sources = new List<IPackageSource>();
        if (target.Os == TargetOs.Windows && !context.DisabledBackends.Contains("winget"))
        {
            sources.Add(new WingetSearchSource(context.Transport));
        }

        if (target.Os != TargetOs.Windows && !context.DisabledBackends.Contains("brew"))
        {
            sources.Add(new BrewSearchSource(context.Transport, target, downloader ?? HttpIndexDownloader.Shared, clock ?? TimeProvider.System));
            if (target.Os == TargetOs.MacOS)
            {
                sources.Add(new MasSearchSource(context.Transport));
            }
        }

        if (!context.DisabledBackends.Contains("mise"))
        {
            sources.Add(new MiseSearchSource(context.Transport, target));
        }

        return new PackageSearch(sources, workspace.AllItems);
    }

    /// <summary>Start every source's <see cref="IPackageSource.WarmAsync"/>, for when the search box opens.</summary>
    public void Warm(CancellationToken ct = default)
    {
        foreach (var source in Sources)
        {
            _ = WarmQuietlyAsync(source, ct);
        }
    }

    private static async Task WarmQuietlyAsync(IPackageSource source, CancellationToken ct)
    {
        try
        {
            await source.WarmAsync(ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // The search that follows does the same work and reports what went wrong.
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Every source's answer to <paramref name="query"/>, in the order they come in. A source that throws or
    /// outlives its <see cref="IPackageSource.Timeout"/> is an answer too, never an exception; cancelling
    /// <paramref name="ct"/> (a newer query) ends the enumeration.</summary>
    public async IAsyncEnumerable<SourceResult> SearchAsync(string query, [EnumeratorCancellation] CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length < MinimumQuery)
        {
            yield break;
        }

        var running = Sources.Select(source => RunAsync(source, query, ct)).ToList();
        await foreach (var done in Task.WhenEach(running).WithCancellation(ct).ConfigureAwait(false))
        {
            var result = await done.ConfigureAwait(false);
            yield return result with { Hits = [.. result.Hits.Select(Annotate)] };
        }
    }

    private static async Task<SourceResult> RunAsync(IPackageSource source, string query, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(source.Timeout);
        try
        {
            return await source.SearchAsync(query, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SourceResult(source.Name, SearchOutcome.TimedOut, [], $"{source.Name} didn't answer in {source.Timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return SourceResult.Failed(source.Name, $"{source.Name}'s search failed: {SearchText.Clean(e.Message)}");
        }
    }

    /// <summary>The hit with the file that lists it, when one does: the same package manager and kind (a formula and a
    /// cask can share a name), by its id or any of its other names, a tap's package by its short name too.</summary>
    internal PackageHit Annotate(PackageHit hit) =>
        Listing(_repo, hit) is { } item ? hit with { ListedIn = ListedIn(item) } : hit;

    /// <summary>The item of <paramref name="repo"/> a native file lists <paramref name="hit"/> as, if any. An App Store
    /// app is the same app by its store number too, whatever name its line gives it.</summary>
    internal static CatalogItem? Listing(IReadOnlyList<CatalogItem> repo, PackageHit hit)
    {
        var names = new[] { hit.Id }.Concat(hit.OtherIds).ToList();
        return repo.FirstOrDefault(item => item.Native is { } native
            && item.Kind is ItemKind.Package or ItemKind.Toolchain
            && item.Item.Backend == hit.Ref.Backend
            && (hit.Ref.BrewfileWord is not { } word || string.Equals(native.Subtype ?? "brew", word, StringComparison.Ordinal))
            && (names.Any(name => SameName(native.Id, name)) || hit.Ref.AppStoreId is { } id && native.AppStoreId == id));
    }

    private static bool SameName(string listed, string name) =>
        string.Equals(listed, name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(listed[(listed.LastIndexOf('/') + 1)..], name, StringComparison.OrdinalIgnoreCase) && !name.Contains('/');

    internal static string ListedIn(CatalogItem item) => item.Item.Backend switch
    {
        PackageBackend.Mise => "mise's config",
        PackageBackend.Winget => item.Native!.File ?? Workspace.WingetConfigurationName,
        _ => item.Native!.File ?? Workspace.BrewfileName,
    };
}
