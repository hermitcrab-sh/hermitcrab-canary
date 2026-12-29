using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using Text = HermitCrab.Engine.Library.LibraryText;

namespace HermitCrab.Ui.Setup;

/// <summary>
/// The Add screen's recipe row: when the package picked has a recipe in the library (<see cref="RecipeMatch.For(PackageRef, Engine.Transport.TargetOs?, LibraryFile?)"/>),
/// the form offers its newest version, on, with its title and what counts as set up; ↵ then writes
/// <c>recipe: tailscale@1</c> on the package's item in <c>hermitcrab.yaml</c>, and on its pair's when the recipe is for
/// that one too. <c>i</c> shows what it runs, in place of the form. Editing a package offers the same row, off until the
/// person turns it on, and for one that names a recipe already, on, so turning it off takes it out. A package with no
/// recipe has no row. Everything shown from the library is plain text (<see cref="Text"/>).
/// </summary>
public sealed partial class AddItemViewModel
{
    /// <summary>The recipe the row is for; null when there's no row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRecipe), nameof(RecipeHeading), nameof(RecipeDescription), nameof(RecipeReason), nameof(RecipeTitle), nameof(RecipeLines),
        nameof(PackageWrites), nameof(Hint))]
    private Recipe? _recipe;

    /// <summary>The recipe is written with the package (on an edit: saved on it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackageWrites), nameof(Hint))]
    private bool _recipeOn;

    /// <summary>What the recipe runs is showing in place of the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsForm))]
    private bool _isShowingRecipe;

    /// <summary>The row shows: a package with a recipe, and not one that ↵ only links or remembers.</summary>
    public bool ShowsRecipe => IsPackage && Recipe is not null && (IsEditing || Package is not null && !LinksOnly && !RemembersOnly);

    /// <summary><c>Use the Tailscale recipe (tailscale@1) to check its setup</c>.</summary>
    public string? RecipeHeading => Recipe is { } recipe ? $"Use the {Text.Line(recipe.Title)} recipe ({recipe.Ref}) to check its setup" : null;

    /// <summary>What counts as set up, as the recipe says it.</summary>
    public string? RecipeDescription => Recipe is { } recipe ? Text.Line(recipe.Description) : null;

    /// <summary>Who it's for and how to read it: the pair too when it's for that one, and a package's own setup lines
    /// winning over it on an edit.</summary>
    public string? RecipeReason => Recipe is not { } recipe ? null
        : _editor is { HasOwnSetup: true } ? "Its own setup-check or setup-launch still wins over the recipe's · i shows what it runs"
        : RecipeForPair ? $"For both packages, on {Text.Oses(recipe)} · i shows what it runs"
        : $"i shows what it runs, on {Text.Oses(recipe)}";

    /// <summary>The commands view's title: <c>Tailscale recipe, version 1 (tailscale@1)</c>.</summary>
    public string? RecipeTitle => Recipe is { } recipe ? Text.Heading(recipe) : null;

    /// <summary>What the recipe runs, a line each (<see cref="Text.Lines"/>).</summary>
    public IReadOnlyList<LibraryLine> RecipeLines => Recipe is { } recipe ? Text.Lines(recipe) : [];

    /// <summary>The recipe goes on the package as ↵ adds it.</summary>
    private bool AddsRecipe => RecipeOn && Recipe is not null && ShowsRecipe;

    /// <summary>The pair is being added and the recipe is for it too, so it gets it as well.</summary>
    private bool RecipeForPair => AddsPair && Recipe is { } recipe && Pair is { } pair
        && RecipeMatch.Covers(recipe, pair.Hit.Ref.Backend, pair.Hit.Id, RecipeMatch.OsesOf(pair.Hit.Ref));

    /// <summary>space or ←→ on the row: use the recipe or not.</summary>
    public void ToggleRecipe()
    {
        if (Recipe is not null)
        {
            RecipeOn = !RecipeOn;
        }
    }

    /// <summary><c>i</c> on the row: what the recipe runs, in place of the form.</summary>
    public void ShowRecipe()
    {
        if (Recipe is not null)
        {
            IsShowingRecipe = true;
        }
    }

    /// <summary>esc or <c>i</c> there: back to the form.</summary>
    public void CloseRecipe() => IsShowingRecipe = false;

    // A package picked: its recipe, on. None for another one picked without.
    private void OfferRecipe(PackageHit hit)
    {
        Recipe = RecipeMatch.For(hit.Ref, library: _actions.Library);
        RecipeOn = Recipe is not null;
        if (Recipe is null && Focus == AddItemField.Recipe)
        {
            Focus = AddItemField.Note;
        }
    }

    // What ↵ writes of the recipe on the package and on its pair.
    private LibraryRef? RecipeForAdd => AddsRecipe ? Recipe!.Ref : null;

    private LibraryRef? RecipeForPairAdd => AddsRecipe && RecipeForPair ? Recipe!.Ref : null;

    // An edit's recipe: the one it names while the row is on (its own version, not a newer one), the offered one when
    // the row was turned on, none when it was turned off. A recipe the library hasn't got has no row and stays.
    private LibraryRef? EditRecipe(LibraryRef? current) => Recipe is null ? current
        : RecipeOn ? current ?? Recipe.Ref
        : null;
}
