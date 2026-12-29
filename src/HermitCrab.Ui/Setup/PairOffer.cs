using HermitCrab.Engine;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Setup;

/// <summary>
/// The other OS's package offered beside one being added (<see cref="PackagePairing"/>): WinGet's
/// <c>Mozilla.Firefox</c> beside the cask <c>firefox</c>, or the cask beside it on Windows. It goes in its own package
/// manager's file for the same machines (<see cref="RepoActions.PairDestinationAsync"/>), and is added only when the
/// person turns it on. A pair the repo lists already isn't offered; one that can't go where the package goes says why.
/// </summary>
/// <param name="Pair">What pairing found.</param>
/// <param name="Os">The OS it's for: <c>Windows</c>, <c>macOS</c>, <c>macOS and Linux</c>.</param>
/// <param name="Destination">Its file; null when it can't go in beside the package, and <paramref name="Problem"/> says why.</param>
/// <param name="Problem">Why it can't be added there; null when it can.</param>
public sealed record PairOffer(PackagePair Pair, string Os, PackageDestination? Destination, string? Problem)
{
    public PackageHit Hit { get; } = Pair.ToHit();

    public bool CanAdd => Destination is not null && Problem is null;

    /// <summary><c>Also for Windows: Mozilla Firefox (Mozilla.Firefox) · WinGet · 128.0.3</c>.</summary>
    public string Heading => $"Also for {Os}: " + string.Join(" · ", new[] { PackageDetails.Named(Hit), Hit.Ref.SourceLabel, Hit.Version }.OfType<string>());

    /// <summary>Who publishes it and its homepage, without the scheme: <c>by Mozilla · mozilla.org/firefox</c>; null
    /// when it has neither (Homebrew doesn't say who publishes).</summary>
    public string? Detail => string.Join(" · ", new[] { Pair.Publisher is { } who ? $"by {who}" : null, Link(Pair.Homepage) }.OfType<string>()) is { Length: > 0 } detail
        ? detail
        : null;

    /// <summary>Why it's offered, or why it can't be added.</summary>
    public string Reason => Problem ?? Pair.Why;

    /// <summary>What adding it writes, for the screen: <c>Mozilla.Firefox (from winget) to configuration.dsc.yaml</c>.
    /// Who it's for is <see cref="Heading"/>'s, and the file's name says which profile.</summary>
    public string Writes => $"{RepoActions.PackageEntry(Hit.Ref)} to {Destination?.File}";

    /// <summary>The pair for <paramref name="package"/> when it goes in <paramref name="where"/>, or null when there's
    /// none to offer: nothing found, a mise tool, or a pair the repo lists already. Never throws for what pairing
    /// couldn't read: that's no pair.</summary>
    public static async Task<PairOffer?> FindAsync(RepoActions actions, IPackagePairs pairs, PackageHit package, PackageDestination where, CancellationToken ct = default) =>
        await SuggestAsync(actions, pairs, package, ct).ConfigureAwait(false) is { } offer ? await offer.PlaceAsync(actions, where, ct).ConfigureAwait(false) : null;

    /// <summary><see cref="FindAsync"/> before it's placed (<see cref="Place"/>): its <see cref="Destination"/> is null.</summary>
    public static async Task<PairOffer?> SuggestAsync(RepoActions actions, IPackagePairs pairs, PackageHit package, CancellationToken ct = default)
    {
        if (package.Ref.Backend == PackageBackend.Mise || await pairs.SuggestAsync(package.Ref, ct).ConfigureAwait(false) is not { } pair)
        {
            return null;
        }

        var hit = pair.ToHit();
        var shared = new PackageDestination(hit.Ref.Backend == PackageBackend.Brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName, null);
        return actions.OtherOs(hit.Ref) is { } os && actions.AlreadyListed(hit, shared) is null ? new PairOffer(pair, os, null, null) : null;
    }

    /// <summary>The same pair for its package going in <paramref name="where"/> instead: For changed.</summary>
    public async Task<PairOffer> PlaceAsync(RepoActions actions, PackageDestination where, CancellationToken ct = default) =>
        Place(actions, where, await actions.PackageDestinationsAsync(Hit.Ref, ct).ConfigureAwait(false));

    /// <summary><see cref="PlaceAsync"/> from <paramref name="options"/>, the pair's own package manager's files.</summary>
    public PairOffer Place(RepoActions actions, PackageDestination where, IReadOnlyList<PackageDestination> options)
    {
        var (destination, problem) = RepoActions.PairDestination(Hit.Ref, where, options);
        return this with { Destination = destination, Problem = problem ?? (destination is null ? null : actions.PackageRefusal(Hit, destination)) };
    }

    private static string? Link(string? url) => url is null ? null
        : url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? url["https://".Length..].TrimEnd('/')
        : url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? url["http://".Length..].TrimEnd('/')
        : url;
}
