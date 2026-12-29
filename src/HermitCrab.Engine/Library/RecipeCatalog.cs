using System.Globalization;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Library;

/// <summary>What a recipe gives one package on one OS.</summary>
/// <param name="Recipe">The recipe and version the spec names.</param>
/// <param name="Check">Its setup check.</param>
/// <param name="Launch">What opens the app; null for nothing.</param>
/// <param name="Instructions">What a person does to finish, for when the check says nothing itself.</param>
public sealed record RecipeSetup(LibraryRef Recipe, string Check, string? Launch, string? Instructions);

/// <summary>Finds the recipe a package item names (<c>recipe: tailscale@1</c>) and its part for this machine.</summary>
public static class RecipeCatalog
{
    /// <summary>What a person can do about a recipe or version the library hasn't got, as the end of a sentence; null,
    /// or a null result, for "update HermitCrab". Set at startup by <see cref="Updates.LibraryUpdater"/>, which knows
    /// whether library updates are off or the last download failed.</summary>
    public static Func<string?>? UpdateAdvice { get; set; }

    internal const string DefaultAdvice = "update HermitCrab";

    /// <summary>That version of the recipe, or null when the library hasn't got it.</summary>
    public static Recipe? Find(LibraryRef recipe, LibraryFile? library = null) =>
        (library ?? LibraryLoader.Current).Recipes.FirstOrDefault(r => r.Ref == recipe);

    /// <summary>The setup <paramref name="item"/>'s recipe gives it on <paramref name="os"/>, or why it gives none, in
    /// words for the person: the library hasn't got that recipe or version, or it has nothing for this package here.
    /// Both null for an item that names no recipe.</summary>
    public static (RecipeSetup? Setup, string? Problem) Resolve(SpecItem item, TargetOs os, LibraryFile? library = null) =>
        Resolve(item, os, library, UpdateAdvice?.Invoke());

    /// <summary><see cref="Resolve(SpecItem, TargetOs, LibraryFile?)"/>, with <paramref name="advice"/> (as
    /// <see cref="UpdateAdvice"/> gives it) for what a person can do about a missing recipe.</summary>
    internal static (RecipeSetup? Setup, string? Problem) Resolve(SpecItem item, TargetOs os, LibraryFile? library, string? advice)
    {
        advice ??= DefaultAdvice;
        if (item is not { Kind: ItemKind.Package, Recipe: { } wanted })
        {
            return (null, null);
        }

        library ??= LibraryLoader.Current;
        if (Find(wanted, library) is not { } recipe)
        {
            var versions = library.Recipes.Where(r => r.Id == wanted.Id).Select(r => r.Version).Order().ToList();
            return (null, versions.Count == 0
                ? $"This HermitCrab's library has no recipe called {wanted.Id}, so it can't check this app's setup. Check the name after recipe: in {SpecLoader.FileName}, or {advice}."
                : string.Create(CultureInfo.InvariantCulture,
                    $"This HermitCrab's library has the {wanted.Id} recipe up to version {versions[^1]}, not {wanted.Version}, so it can't check this app's setup. {char.ToUpperInvariant(advice[0])}{advice[1..]}, or pin a version it has."));
        }

        var here = OsName(os);
        var forOs = recipe.Packages.Where(p => p.Os == here).ToList();
        if (forOs.Count == 0)
        {
            return (null, $"The {wanted} recipe has nothing for {Display(os)}, so this app's setup can't be checked here.");
        }

        var backend = item.Backend?.ToString().ToLowerInvariant();
        if (forOs.FirstOrDefault(p => p.Backend == backend && p.Id == item.Id) is not { } package)
        {
            var listed = string.Join(" or ", forOs.Select(p => $"{p.Id} ({BackendName(p.Backend)})"));
            return (null, $"On {Display(os)} the {wanted} recipe is for {listed}, not this package, so its setup can't be checked.");
        }

        return (new RecipeSetup(wanted, package.CheckCommand, package.LaunchCommand, package.Instructions), null);
    }

    private static string OsName(TargetOs os) => os.ToString().ToLowerInvariant();

    private static string Display(TargetOs os) => os switch
    {
        TargetOs.MacOS => "macOS",
        TargetOs.Windows => "Windows",
        _ => "Linux",
    };

    private static string BackendName(string backend) => backend switch
    {
        "brew" => "Homebrew",
        "winget" => "WinGet",
        _ => backend,
    };
}
