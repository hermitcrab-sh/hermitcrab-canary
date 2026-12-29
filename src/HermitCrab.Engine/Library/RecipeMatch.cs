using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Library;

/// <summary>
/// Which recipe a package can use. A recipe fits a package when it has an entry with the package's backend and id (as
/// <see cref="RecipeCatalog.Resolve(SpecItem, TargetOs, LibraryFile?)"/> compares them) on every OS the package is for:
/// a recipe for a formula's macOS side alone would leave it checking nothing on Linux, where it shows as check failed.
/// </summary>
public static class RecipeMatch
{
    /// <summary>The OSes a package manager installs this kind of package on: macOS and Linux for a formula, macOS for a
    /// cask or a Mac App Store app, Windows for WinGet, all three for mise.</summary>
    public static IReadOnlyList<TargetOs> OwnOs(PackageBackend backend, string? subtype = null) => backend switch
    {
        PackageBackend.Winget => [TargetOs.Windows],
        PackageBackend.Mise => [TargetOs.MacOS, TargetOs.Windows, TargetOs.Linux],
        _ => subtype is "cask" or "mas" ? [TargetOs.MacOS] : [TargetOs.MacOS, TargetOs.Linux],
    };

    /// <summary>The OSes a package found by a search is for, as an add writes it: <paramref name="limit"/> when the add
    /// limits it (a staged cask is <c>os: macos</c>), else every OS its package manager installs it on.</summary>
    public static IReadOnlyList<TargetOs> OsesOf(PackageRef package, TargetOs? limit = null) =>
        limit is { } only ? [only] : OwnOs(package.Backend, package.Kind is PackageSourceKind.BrewCask or PackageSourceKind.MasApp ? package.BrewfileWord : null);

    /// <summary>The OSes a package item in the repo is for: those its package manager installs it on, as its
    /// <c>os:</c> list limits them.</summary>
    public static IReadOnlyList<TargetOs> OsesOf(CatalogItem item) => OsesOf(item.Item, item.Native?.Subtype);

    /// <summary>The OSes a package entry in <c>hermitcrab.yaml</c> is for, given the kind of package its file lists
    /// (<paramref name="subtype"/>: <c>cask</c> for a cask, null when not known).</summary>
    public static IReadOnlyList<TargetOs> OsesOf(SpecItem item, string? subtype)
    {
        var own = OwnOs(item.Backend ?? PackageBackend.Brew, subtype);
        return item.Os.Count == 0 ? own : [.. own.Where(item.Os.Contains)];
    }

    /// <summary><paramref name="recipe"/> has an entry for <paramref name="backend"/>'s <paramref name="id"/> on every one
    /// of <paramref name="oses"/>. No OSes is no fit.</summary>
    public static bool Covers(Recipe recipe, PackageBackend backend, string id, IReadOnlyList<TargetOs> oses)
    {
        var name = BackendName(backend);
        return oses.Count > 0 && oses.All(os => recipe.Packages.Any(p => p.Os == OsName(os) && p.Backend == name && p.Id == id));
    }

    /// <summary>The recipe's entries for <paramref name="backend"/>'s <paramref name="id"/>, one per OS it's for.</summary>
    public static IReadOnlyList<RecipePackage> EntriesFor(Recipe recipe, PackageBackend backend, string id) =>
        [.. recipe.Packages.Where(p => p.Backend == BackendName(backend) && p.Id == id)];

    /// <summary>The newest version of the recipe that fits <paramref name="backend"/>'s <paramref name="id"/> on
    /// <paramref name="oses"/>, for an add or an edit to offer; null when none does. Of two recipes that both fit, the
    /// first by id.</summary>
    public static Recipe? Newest(PackageBackend backend, string id, IReadOnlyList<TargetOs> oses, LibraryFile? library = null) =>
        (library ?? LibraryLoader.Current).Recipes
            .Where(r => Covers(r, backend, id, oses))
            .OrderBy(r => r.Id, StringComparer.Ordinal).ThenByDescending(r => r.Version)
            .FirstOrDefault();

    /// <summary>The newest version of a search result's recipe (<see cref="Newest"/>).</summary>
    public static Recipe? For(PackageRef package, TargetOs? limit = null, LibraryFile? library = null) =>
        Newest(package.Backend, package.Id, OsesOf(package, limit), library);

    /// <summary>The newest version of a package item's recipe, for an item that names none yet.</summary>
    public static Recipe? For(CatalogItem item, LibraryFile? library = null) =>
        item.Kind == ItemKind.Package ? Newest(item.Item.Backend ?? PackageBackend.Brew, item.Id, OsesOf(item), library) : null;

    /// <summary>The highest version of the recipe <paramref name="item"/> pins that's above its pin and still fits it, for
    /// the person to review; null when the library has none, or hasn't got the pinned version to compare it with. Only
    /// a version above the pin: a library never moves a pin down.</summary>
    public static Recipe? Newer(CatalogItem item, LibraryFile? library = null)
    {
        if (item is not { Kind: ItemKind.Package, Item.Recipe: { } pinned })
        {
            return null;
        }

        library ??= LibraryLoader.Current;
        if (RecipeCatalog.Find(pinned, library) is null)
        {
            return null;
        }

        var backend = item.Item.Backend ?? PackageBackend.Brew;
        var oses = OsesOf(item);
        return library.Recipes
            .Where(r => r.Id == pinned.Id && r.Version > pinned.Version && Covers(r, backend, item.Id, oses))
            .MaxBy(r => r.Version);
    }

    internal static string OsName(TargetOs os) => os.ToString().ToLowerInvariant();

    internal static string BackendName(PackageBackend backend) => backend.ToString().ToLowerInvariant();
}
