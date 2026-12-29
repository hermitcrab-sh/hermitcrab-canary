using Avalonia.Input;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The other OS's package offered on the Add screen, rendered by Consolonia at 80×26 and driven through
/// ShellWindow's own keys: on one package's form beside its For, note and stage, and on a list's rows.</summary>
[TestClass]
public sealed class AddItemPairViewTests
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

    private static readonly PackageHit Firefox = new(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Firefox") { Description = "Web browser", Version = "128.0" };

    private static readonly Dictionary<string, PackageHit[]> Brew = new() { ["firefox"] = [Firefox], ["jq"] = [new(new PackageRef(PackageSourceKind.BrewFormula, "jq"), "jq")] };

    private static readonly Dictionary<string, PackagePair> Table = new()
    {
        ["firefox"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"), "Mozilla Firefox")
        {
            Publisher = "Mozilla", Homepage = "https://www.mozilla.org/firefox/", Version = "128.0", Why = "The same name, and both come from mozilla.org.",
        },
        ["jq"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "jqlang.jq"), "jq") { Publisher = "jqlang", Why = "The same name, and both come from github.com/jqlang/jq." },
    };

    private static async Task<(StatusRig.Rig Rig, AddItemViewModel Form, XamlHost.OpenWindow Window)> Open(ushort width = 80, ushort height = 26)
    {
        var rig = StatusRig.Build(profile: "work");
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n")
            .WithFile("/repo/configuration.dsc.yaml", "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n");
        await rig.Status.CheckAsync();
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new ByName("Homebrew", Brew), new ByName("mise", new Dictionary<string, PackageHit[]>())], rig.Workspace.Items), _ => new Pairs(Table))
        {
            SearchDelay = TimeSpan.Zero,
        };
        var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), width, height);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Package);
        });
        return (rig, form, window);
    }

    [TestMethod]
    public async Task On_the_form_the_pair_fits_under_the_for_choices_and_space_adds_it_with_the_package()
    {
        var (rig, form, window) = await Open();
        await using var _ = window;
        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "firefox";
        });
        await window.WaitFor("Web browser");
        await (await XamlHost.Ui(form.UseResultAsync));
        var screen = await window.WaitFor("[ ] Also for Windows: Mozilla Firefox (Mozilla.Firefox) · WinGet · 128.0");

        screen.Find("by Mozilla · www.mozilla.org/firefox").Should().NotBeNull();
        screen.Find("The same name, and both come from mozilla.org.").Should().NotBeNull();
        screen.Find("work machines, like this one (Brewfile.work)").Should().NotBeNull();
        screen.Find("Setup stage: optional")!.Value.Y.Should().Be(screen.Find("Note: optional")!.Value.Y, "the note and stage still fit under the pair");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        // From the note, back to the pair, and space turns it on.
        await XamlHost.Ui(() => window.Console.Press(Key.Tab, modifiers: RawInputModifiers.Shift));
        screen = await window.WaitFor("space or ←→ add it too · tab move · ↵ add · esc cancel");
        await XamlHost.Ui(() => window.Console.Type(' '));
        screen = await window.WaitFor("[x] Also for Windows");
        screen.Find("Writes cask \"firefox\" to Brewfile.work and Mozilla.Firefox (from winget)").Should().NotBeNull();
        screen.Find("to configuration.work.dsc.yaml.").Should().NotBeNull("the line wraps rather than losing the pair's file");

        // A stage typed, then the stage list open: it takes the form's place, and the pair is still on after it.
        await XamlHost.Ui(() => form.Focus = AddItemField.Stage);
        await XamlHost.Ui(() => window.Console.Type('/'));
        screen = await window.WaitFor("Setup stages");
        screen.Find("Also for Windows").Should().BeNull("the stage list shows in the form's place");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await XamlHost.Ui(() => form.Note = "Browser");
        screen = await window.WaitFor("to configuration.work.dsc.yaml, each with the note and stage in");
        screen.Find("hermitcrab.yaml.")!.Value.Y.Should().Be(screen.Find("each with the note and stage in")!.Value.Y + 1, "on its third line, not cut off");
        screen.Find("[x] Also for Windows").Should().NotBeNull();
        screen.Find("Note: optional").Should().NotBeNull("with the writes line on three, the note still fits");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor(_ => rig.Transport.Files.ContainsKey("/repo/configuration.work.dsc.yaml"), "both written");
        rig.Transport.Files["/repo/Brewfile.work"].Should().Be("cask \"firefox\" # winget: Mozilla.Firefox\n", "added as a pair, the two are linked");
        rig.Transport.Files["/repo/configuration.work.dsc.yaml"].Should().Contain("id: Mozilla.Firefox");
        SpecLoader.Parse(rig.Transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items.Select(i => $"{i.Id} {i.Note} {i.Stage}").Should().Equal("firefox Browser 10", "Mozilla.Firefox Browser 10");
    }

    /// <summary>At 110 columns, as reported: with the pair on, "↵ add to" names both files, too long for one line, so
    /// the hint takes its two lines, broken between keys, and nothing is cut off.</summary>
    [TestMethod]
    public async Task At_110_columns_a_long_hint_breaks_between_keys_and_is_whole()
    {
        var (_, form, window) = await Open(110, 30);
        await using var _ = window;
        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "firefox";
        });
        await window.WaitFor("Web browser");
        await (await XamlHost.Ui(form.UseResultAsync));
        await window.WaitFor("[ ] Also for Windows");
        await XamlHost.Ui(form.TogglePair);

        var screen = await window.WaitFor("↵ add to Brewfile.work and configuration.work.dsc.yaml");
        var at = screen.Find("↵ add to Brewfile.work and configuration.work.dsc.yaml")!.Value;
        screen.Row(at.Y + 1).Should().Contain("/ search again · tab move · esc cancel", "the rest of the keys, whole, on the next line");
        screen.Row(at.Y).Should().NotContain("/ search");
    }

    [TestMethod]
    public async Task On_a_list_each_row_shows_its_pair_off_p_turns_one_on_and_shift_p_every_one()
    {
        var (rig, form, window) = await Open();
        await using var _ = window;
        await XamlHost.Ui(() => form.OpenList("firefox, jq"));
        await window.WaitFor("2 names");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("2 names: 2 ready");
        var screen = await window.WaitFor("[ ] Also for Windows: Mozilla Firefox (Mozilla.Firefox) · WinGet · 128.0");

        screen.Row(screen.Find("firefox ")!.Value.Y).Should().Contain("ready, pair off");
        screen.Find("by Mozilla · www.mozilla.org/firefox").Should().NotBeNull();
        screen.Find("The same name, and both come from mozilla.org.").Should().NotBeNull("the reason has a line of its own, whole");
        screen.Find("↑↓ move · ↵ choose · e edit · x skip · p pair · P all pairs").Should().NotBeNull();
        screen.Find("←→ for · a add 2 · esc back").Should().NotBeNull("the hint breaks between keys, not inside one");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Type('p'));
        screen = await window.WaitFor("[x] Also for Windows");
        screen.Row(screen.Find("firefox ")!.Value.Y).Should().Contain("firefox + Mozilla.Fire").And.Contain("ready + pair");
        screen.Row(screen.Find("jq ")!.Value.Y).Should().Contain("ready, pair off");

        await XamlHost.Ui(() => window.Console.Type('P'));
        screen = await window.WaitFor("Adds 4 packages to Brewfile.work and configuration.work.dsc.yaml.");
        screen.Row(screen.Find("jq ")!.Value.Y).Should().Contain("ready + pair");

        await XamlHost.Ui(() => window.Console.Type('a'));
        await window.WaitFor(_ => rig.Transport.Files.ContainsKey("/repo/configuration.work.dsc.yaml"), "both written");
        rig.Transport.Files["/repo/Brewfile.work"].Should().Be("cask \"firefox\" # winget: Mozilla.Firefox\nbrew \"jq\" # winget: jqlang.jq\n", "each added as a pair is linked");
        rig.Transport.Files["/repo/configuration.work.dsc.yaml"].Should().Contain("id: Mozilla.Firefox").And.Contain("id: jqlang.jq");
    }
}
