using Avalonia.Input;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The recipe row on the Add screen, rendered by Consolonia at 80×26 and driven through ShellWindow's own keys:
/// under the package and its pair with the note still in view, <c>i</c> for what it runs in the form's place, and space
/// to turn it off.</summary>
[TestClass]
public sealed class AddItemRecipeViewTests
{
    private sealed class Pairs(Dictionary<string, PackagePair> table) : IPackagePairs
    {
        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default) => Task.FromResult(table.GetValueOrDefault(package.Id));
    }

    private sealed class ByName(string name, IReadOnlyDictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []));
    }

    private static readonly Dictionary<string, PackageHit[]> Brew = new()
    {
        ["tailscale"] = [new(new PackageRef(PackageSourceKind.BrewCask, "tailscale-app"), "Tailscale") { Description = "Mesh VPN" }],
    };

    private static readonly Dictionary<string, PackagePair> Table = new()
    {
        ["tailscale-app"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Tailscale.Tailscale"), "Tailscale") { Publisher = "Tailscale", Why = "The same name, and both come from tailscale.com." },
    };

    private static async Task<(StatusRig.Rig Rig, AddItemViewModel Form, XamlHost.OpenWindow Window)> Open()
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        await rig.Status.CheckAsync();
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new ByName("Homebrew", Brew), new ByName("mise", new Dictionary<string, PackageHit[]>())], rig.Workspace.Items), _ => new Pairs(Table))
        {
            SearchDelay = TimeSpan.Zero,
        };
        var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 80, 26);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Package);
        });
        return (rig, form, window);
    }

    private static async Task PickAsync(AddItemViewModel form, XamlHost.OpenWindow window)
    {
        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "tailscale";
        });
        await window.WaitFor("Mesh VPN");
        await (await XamlHost.Ui(form.UseResultAsync));
        await window.WaitFor("[ ] Also for Windows");
    }

    [TestMethod]
    public async Task The_recipe_row_is_on_under_the_pair_and_the_note_still_fits()
    {
        var (rig, form, window) = await Open();
        await using var _ = window;
        await PickAsync(form, window);

        var screen = await window.WaitFor("[x] Use the Tailscale recipe (tailscale@1) to check its setup");
        var description = screen.Find("Signed in to a tailnet counts as set up")!.Value;
        screen.Find("turned off.")!.Value.Y.Should().BeInRange(description.Y, description.Y + 1, "the description wraps rather than being cut off");
        screen.Find("i shows what it runs, on macOS and Windows").Should().NotBeNull();
        screen.Find("[ ] Also for Windows").Should().NotBeNull();
        screen.Find("Note: optional").Should().NotBeNull("the note still fits under the pair and the recipe");
        string.Join(" ", screen.Rows.Select(r => r.Trim(' ', '│'))).Should().Contain("Writes cask \"tailscale-app\" to Brewfile, and its recipe to hermitcrab.yaml.", string.Join("\n", screen.Rows));
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor(_ => rig.Transport.Files["/repo/Brewfile"].Contains("tailscale-app", StringComparison.Ordinal), "the package written");
        SpecLoader.Parse(rig.Transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items.Single().Recipe.Should().Be(new LibraryRef("tailscale", 1));
    }

    [TestMethod]
    public async Task I_on_the_row_shows_what_it_runs_in_the_forms_place_and_esc_goes_back()
    {
        var (_, form, window) = await Open();
        await using var _ = window;
        await PickAsync(form, window);
        await XamlHost.Ui(() => form.Focus = AddItemField.Recipe);
        await window.WaitFor("space or ←→ don't use it · i what it runs");

        await XamlHost.Ui(() => window.Console.Type('i'));
        var screen = await window.WaitFor("Tailscale recipe, version 1 (tailscale@1)");

        screen.Find("↑↓ scroll · i or esc back to the form").Should().NotBeNull();
        screen.Find("open -a Tailscale").Should().NotBeNull();
        screen.Find("Note: optional").Should().BeNull("the commands show in the form's place");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        screen = await window.WaitFor("Note: optional");
        screen.Find("[x] Use the Tailscale recipe").Should().NotBeNull("esc only closed the commands");
    }

    [TestMethod]
    public async Task Space_on_the_row_turns_it_off_and_the_package_is_added_without_it()
    {
        var (rig, form, window) = await Open();
        await using var _ = window;
        await PickAsync(form, window);
        await XamlHost.Ui(() => form.Focus = AddItemField.Recipe);

        await XamlHost.Ui(() => window.Console.Type(' '));
        var screen = await window.WaitFor("[ ] Use the Tailscale recipe");
        screen.Find("Writes cask \"tailscale-app\" to Brewfile.").Should().NotBeNull();

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor(_ => rig.Transport.Files["/repo/Brewfile"].Contains("tailscale-app", StringComparison.Ordinal), "the package written");
        rig.Transport.Files["/repo/hermitcrab.yaml"].Should().Be("items: []\n");
    }
}
