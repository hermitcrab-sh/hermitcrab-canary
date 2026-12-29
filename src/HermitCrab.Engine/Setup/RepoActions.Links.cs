using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    /// <summary><paramref name="addition"/> writes only a link: the repo lists its package already, and it names the other
    /// OS's package for the same app (<see cref="PackageAddition.Counterpart"/>). What <c>e</c> on another OS's package
    /// does when this OS's is in the repo: the two become one item without either being added again.</summary>
    public bool LinksOnly(PackageAddition addition) =>
        addition.Counterpart is not null && AlreadyListed(addition.Package, addition.Destination) is not null;

    /// <summary>The two can be linked: one is a Homebrew formula or cask, the other a WinGet package. An App Store app
    /// can't be.</summary>
    public static bool CanLink(PackageRef package, PackageRef counterpart) => Linking(package, counterpart) is not null;

    /// <summary>The Brewfile entry a link would be written on and the WinGet id it names, as a confirmation shows it:
    /// <c>brew "awscli" # winget: Amazon.AWSCLI</c>. Null when the two aren't a Homebrew package and a WinGet one.</summary>
    public static string? LinkEntry(PackageRef package, PackageRef counterpart) =>
        Linking(package, counterpart) is var (brew, winget) ? $"{PackageEntry(brew)} {PackageLinks.Comment(winget.Id)}" : null;

    /// <summary>The file a link to <paramref name="package"/>'s other OS's package goes in when only the link is written:
    /// the Brewfile that lists the Homebrew side. Null when the repo doesn't list it.</summary>
    public string? LinkFile(PackageRef package, PackageRef counterpart) =>
        Linking(package, counterpart) is var (brew, _) && ListedPackage(brew) is { Native: { } native } ? native.File ?? Workspace.BrewfileName : null;

    // What stops a link-only addition: the two aren't a Homebrew and a WinGet package, or one isn't written like a name.
    private static string? LinkRefusal(PackageAddition addition) =>
        Linking(addition.Package.Ref, addition.Counterpart!) is null ? NotAPair(addition)
        : !addition.Package.Ref.IsWritable || !addition.Counterpart!.IsWritable ? $"{addition.Package.Id} or {addition.Counterpart!.Id} isn't written like a package name, so they aren't linked."
        : null;

    private static string NotAPair(PackageAddition addition) =>
        $"{addition.Package.Id} and {addition.Counterpart!.Id} can't be linked: a link is between a Homebrew package and a WinGet one.";

    // The Homebrew side and the WinGet side, whichever way round they come. The Homebrew side is a formula or a cask: an
    // App Store app's mas line carries no link (BrewfileParser reads links on brew and cask lines only).
    private static (PackageRef Brew, PackageRef Winget)? Linking(PackageRef package, PackageRef counterpart) =>
        package.Kind == PackageSourceKind.MasApp || counterpart.Kind == PackageSourceKind.MasApp ? null
        : (package.Backend, counterpart.Backend) switch
        {
            (PackageBackend.Brew, PackageBackend.Winget) => (package, counterpart),
            (PackageBackend.Winget, PackageBackend.Brew) => (counterpart, package),
            _ => null,
        };

    // The package item the repo lists it as; a toolchain's WinGet resource isn't one a link can name.
    private CatalogItem? ListedPackage(PackageRef package) =>
        PackageSearch.Listing(workspace.AllItems, new PackageHit(package, package.Id)) is { Kind: ItemKind.Package } item ? item : null;

    /// <summary>
    /// Writes each link <paramref name="additions"/> asks for (<see cref="PackageAddition.Counterpart"/>) into
    /// <paramref name="writes"/>, on the Brewfile line as the batch leaves it: the Homebrew package's own destination when
    /// the batch adds it, else the file that lists it. Both packages have to be in the repo once the batch is written. Each
    /// pair is linked once, however many of its additions ask, and a link is one to one as the catalog reads it: when two
    /// rows share a pair, only the first is linked to it. Returns why one can't be, or what was linked, for the
    /// summary; nothing is written here.
    /// </summary>
    private async Task<(string? Problem, IReadOnlyList<string> Linked)> LinkAsync(
        IReadOnlyList<PackageAddition> additions, List<(string Path, string Text)> writes, CancellationToken ct)
    {
        var linked = new List<string>();
        var brews = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wingets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var addition in additions.Where(a => a.Counterpart is not null))
        {
            if (Linking(addition.Package.Ref, addition.Counterpart!) is not var (brew, winget))
            {
                return (NotAPair(addition), []);
            }

            if (brews.Contains(brew.Id) || wingets.Contains(winget.Id))
            {
                continue;
            }

            brews.Add(brew.Id);
            wingets.Add(winget.Id);

            var adding = additions.FirstOrDefault(a => !LinksOnly(a) && a.Package.Ref.Kind == brew.Kind && string.Equals(a.Package.Id, brew.Id, StringComparison.OrdinalIgnoreCase));
            var listed = adding is null ? ListedPackage(brew) : null;
            if ((adding?.Destination.File ?? listed?.Native?.File ?? (listed is null ? null : Workspace.BrewfileName)) is not { } file)
            {
                return ($"{PackageEntry(brew)} isn't in the repo, so {winget.Id} can't be linked to it.", []);
            }

            // The catalog keeps the first line's link, so a second line naming the same WinGet package would be written
            // and then ignored. Moving a link is a different question from making one, and isn't asked here.
            if (LinkedTo(winget) is { } other && !SamePackage(other, brew, listed))
            {
                return ($"{winget.Id} is linked to {PackageEntry(other)} already, so {PackageEntry(brew)} isn't linked to it.", []);
            }

            var wingetAdded = additions.Any(a => !LinksOnly(a) && a.Package.Ref.Kind == PackageSourceKind.Winget && string.Equals(a.Package.Id, winget.Id, StringComparison.OrdinalIgnoreCase));
            if (!wingetAdded && ListedPackage(winget) is null)
            {
                return ($"{winget.Id} isn't in the repo, so {PackageEntry(brew)} can't be linked to it.", []);
            }

            var path = BackendResults.Combine(Context.SourceDirectory, file, Context.Target);
            if ((Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is not { } text)
            {
                return ($"{file} isn't there any more, so {PackageEntry(brew)} can't be linked to {winget.Id}.", []);
            }

            // A listed package is found by the name its file has, which may be an alias of the one searched for.
            var (updated, problem) = PackageLinks.WithLink(text, brew, winget.Id, file, listed?.Native is { } native ? [native.Id] : null);
            if (updated is null)
            {
                return (problem, []);
            }

            if (updated != text)
            {
                Put(writes, path, updated);
            }

            linked.Add($"{PackageEntry(brew)} in {file} to {winget.Id}");
        }

        return (null, linked);
    }

    // The Homebrew package the repo links this WinGet package to already, as the catalog folded them; null when none is.
    private PackageRef? LinkedTo(PackageRef winget)
    {
        foreach (var item in workspace.Items.Where(i => i.Linked is not null))
        {
            var (brewSide, wingetSide) = item.Item.Backend == PackageBackend.Winget ? (item.Linked!, item) : (item, item.Linked!);
            if (string.Equals(wingetSide.Native?.Id ?? wingetSide.Id, winget.Id, StringComparison.OrdinalIgnoreCase) && brewSide.Native is { } native)
            {
                return new PackageRef(native.Subtype == "cask" ? PackageSourceKind.BrewCask : PackageSourceKind.BrewFormula, native.Id);
            }
        }

        return null;
    }

    // The linked Homebrew package is this one, by its name or by the name its listed line has.
    private static bool SamePackage(PackageRef linked, PackageRef brew, CatalogItem? listed) =>
        linked.Kind == brew.Kind
        && (string.Equals(linked.Id, brew.Id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(linked.Id, listed?.Native?.Id, StringComparison.OrdinalIgnoreCase));

    // Removing one side of a link and keeping the other: the Brewfile line that stays loses its link; one going takes the
    // link with it. Either way the summary says what stays, and for which OS.
    private async Task<string?> UnlinkAsync(CatalogItem item, CatalogItem linked, Removal removal, CancellationToken ct)
    {
        if (linked.Native is not { } staying)
        {
            return null;
        }

        var file = staying.File ?? (linked.Item.Backend == PackageBackend.Brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName);
        if (linked.Item.Backend != PackageBackend.Brew)
        {
            removal.Notes.Add($"{linked.Id} stays in {file}, for Windows.");
            return null;
        }

        var brew = new PackageRef(staying.Subtype == "cask" ? PackageSourceKind.BrewCask : PackageSourceKind.BrewFormula, staying.Id);
        var path = BackendResults.Combine(Context.SourceDirectory, file, Context.Target);
        if ((Pending(removal.Writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is not { } text)
        {
            return $"{file} isn't there any more, so the link to {item.Id} can't come off {PackageEntry(brew)}.";
        }

        var (updated, problem) = PackageLinks.WithoutLink(text, brew, file, [staying.Id]);
        if (updated is null)
        {
            return problem;
        }

        if (updated != text)
        {
            removal.Writes.Add((path, updated));
        }

        removal.Notes.Add($"{PackageEntry(brew)} stays in {file}, for macOS and Linux, no longer linked.");
        return null;
    }

    // What was added, then what was linked: "Linked brew "awscli" in Brewfile to Amazon.AWSCLI, so they show as one."
    private static string LinkedSummary(string added, IReadOnlyList<string> links)
    {
        if (links.Count == 0)
        {
            return added;
        }

        var sentence = links.Count == 1
            ? $"Linked {links[0]}, so the two show as one."
            : $"Linked {string.Join("; ", links)}, so each pair shows as one.";
        return added.Length == 0 ? sentence : $"{added} {sentence}";
    }
}
