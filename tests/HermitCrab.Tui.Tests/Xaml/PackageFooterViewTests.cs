using Avalonia.Input;
using Avalonia.Input.Raw;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The package search's footer: the highlighted result in five lines of fixed height, the description wrapped
/// to two of them and the rest on one each, at 80 columns and narrower.</summary>
[TestClass]
public sealed class PackageFooterViewTests
{
    private sealed class Answering(params PackageHit[] hits) : IPackageSource
    {
        public string Name => "Homebrew";

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(Name, SearchOutcome.Answered, hits));
    }

    private const string Long = "Search tool like grep and The Silver Searcher, recursively searching directories for a regex pattern while respecting your gitignore";

    private static readonly PackageHit Ripgrep = new(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")
    {
        Description = Long,
        Version = "15.2.0",
        Homepage = "https://github.com/BurntSushi/ripgrep",
        Installs = 65_000,
    };

    // WinGet has no site, and this one names no homepage: no page line.
    private static readonly PackageHit Pageless = new(new PackageRef(PackageSourceKind.Winget, "Some.Tool"), "Some Tool") { Description = "Short" };

    private static async Task<(XamlHost.OpenWindow Window, AddItemViewModel Form, Screen Screen)> Open(ushort columns, ushort rows)
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new Answering(Ripgrep, Pageless)], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, columns, rows);
        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "rip";
        });
        return (window, form, await window.WaitFor("Homebrew 2"));
    }

    /// <summary>At 80 columns the long description fits its two lines; at 58 it's trimmed at the end of the second,
    /// and nothing of it runs on into the note's line.</summary>
    [TestMethod]
    [DataRow((ushort)80, true)]
    [DataRow((ushort)58, false)]
    public async Task The_description_wraps_to_two_lines_and_each_other_footer_line_is_one_with_the_page_and_its_key(ushort columns, bool whole)
    {
        var (window, _, screen) = await Open(columns, 26);
        await using var open = window;

        var title = screen.Find("ripgrep · Homebrew formula · 15.")!.Value.Y;
        screen.Row(title).Should().Contain(" · 65k installs/30d", "at 58 columns the version is cut, never the count");
        screen.Row(title + 1).Should().Contain("Search tool like grep").And.NotContain("…");
        if (whole)
        {
            screen.Row(title + 2).Should().Contain("your gitignore");
        }
        else
        {
            // The row runs on to the box's right edge.
            screen.Row(title + 2).TrimEnd().TrimEnd('│').TrimEnd().Should().EndWith("…").And.NotContain("gitignore");
        }

        screen.Row(title + 3).Should().NotContain("gitignore").And.NotContain("respecting", "nothing of the description runs on past two lines");
        screen.Row(title + 4).Should().Contain("^o  formulae.brew.sh/formula/ripgrep");
        screen.Row(title + 5).Should().Contain("↑↓ move");
    }

    [TestMethod]
    public async Task The_footer_keeps_its_height_as_the_highlight_moves_so_the_list_doesnt_jump()
    {
        var (window, form, screen) = await Open(80, 26);
        await using var open = window;
        var hint = screen.Find("↑↓ move")!.Value.Y;
        var firstResult = screen.Find("ripgrep ")!.Value.Y;

        await XamlHost.Ui(() => form.MoveResult(1));
        var moved = await window.WaitFor("Some Tool (Some.Tool) · WinGet");

        moved.Find("↑↓ move")!.Value.Y.Should().Be(hint);
        moved.Find("ripgrep ")!.Value.Y.Should().Be(firstResult);
        moved.Find("formulae.brew.sh").Should().BeNull("a result with no page has no page line");
    }

    /// <summary>The Stage box takes digits as typing, but / opens the stages, where ↵ and esc are the picker's.</summary>
    [TestMethod]
    public async Task Through_the_window_slash_in_the_stage_box_opens_the_stages_and_enter_picks_one()
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
        await rig.Status.CheckAsync();
        var finished = 0;
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => finished++);
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 80, 24);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Focus = AddItemField.Stage;
        });
        await window.WaitFor("/ pick a stage");
        await window.Settled();
        await XamlHost.Ui(() => window.Console.Type('7'));
        await window.WaitFor(_ => form.Stage == "7", "a digit is typed");

        await XamlHost.Ui(() => window.Console.Type('/'));
        var screen = await window.WaitFor("Setup stages");
        screen.Row(screen.Find("Install cloud sync")!.Value.Y).Should().Contain("30");
        screen.Find("Final  Everything else: no stage").Should().NotBeNull("the whole list fits a 24-row terminal");

        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor(_ => form is { IsPickingStage: false, Stage: "30" }, "↵ takes the third stage");

        await XamlHost.Ui(() => window.Console.Type('/'));
        await window.WaitFor("Setup stages");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("Add a setting");
        (form.Stage, finished).Should().Be(("30", 0), "esc closes the picker, not the form, and nothing was added");
    }

    /// <summary>Keys sent as a person types them, through ShellWindow's own handler: o typed in the query box is a letter,
    /// never the page key; ⇥ hands the keys to the results, where o opens the page; ⌫ takes them back to the query, where
    /// ^o opens it.</summary>
    [TestMethod]
    public async Task Through_the_window_o_types_in_the_query_and_opens_the_page_only_from_the_results()
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").Expect(c => c.Executable == "open", Results.Ok());
        await rig.Status.CheckAsync();
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new Answering(Ripgrep, Pageless)], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 80, 26);
        var shell = (ShellWindow)window.Window;
        int Opened() => rig.Transport.Calls.Count(c => c.Executable == "open");

        await XamlHost.Ui(() =>
        {
            shell.ShowAddItem(form);
            form.SearchPackages();
        });
        await window.WaitFor("Find a package");
        foreach (var c in "ripo")
        {
            await XamlHost.Ui(() => window.Console.Type(c));
        }

        await window.WaitFor(_ => form.PackageQuery == "ripo" && form.HasSelectedPage, "ripo typed, and its results");
        Opened().Should().Be(0, "o in the query box is a letter");

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        form.ResultsFocused.Should().BeTrue();
        await XamlHost.Ui(() => window.Console.Type('o'));
        await window.WaitFor(_ => Opened() == 1, "o from the results opens the page");
        form.PackageQuery.Should().Be("ripo");
        rig.Transport.Calls.Single(c => c.Executable == "open").Arguments.Should().Equal("https://formulae.brew.sh/formula/ripgrep");

        await XamlHost.Ui(() => window.Console.Press(Key.Back));
        await window.WaitFor(_ => form.PackageQuery == "rip", "⌫ edits the query");
        form.ResultsFocused.Should().BeFalse("editing the query takes the keys back to it");
        await XamlHost.Ui(() => window.Console.Type('o'));
        await window.WaitFor(_ => form.PackageQuery == "ripo", "o typed again");
        Opened().Should().Be(1);

        await XamlHost.Ui(() => window.Console.Press(Key.O, 'o', RawInputModifiers.Control));
        await window.WaitFor(_ => Opened() == 2, "^o from the query opens the page");
        form.PackageQuery.Should().Be("ripo");
    }
}
