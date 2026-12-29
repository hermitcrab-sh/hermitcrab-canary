using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>The package search's page: the highlighted result's page on its package manager's site (or its homepage),
/// opened with <c>o</c> from the results and <c>^o</c> from the query box, where <c>o</c> is a letter to type.</summary>
[TestClass]
public sealed class PackagePageTests
{
    private sealed class Answering(params PackageHit[] hits) : IPackageSource
    {
        public string Name => "Homebrew";

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(Name, SearchOutcome.Answered, hits));
    }

    private static readonly PackageHit Ripgrep = new(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")
    {
        Description = "Search tool like grep and The Silver Searcher",
        Version = "15.2.0",
        Homepage = "https://github.com/BurntSushi/ripgrep",
    };

    private static readonly PackageHit Winget = new(new PackageRef(PackageSourceKind.Winget, "BurntSushi.ripgrep.MSVC"), "RipGrep MSVC")
    {
        Homepage = "https://github.com/BurntSushi/ripgrep",
    };

    private static readonly PackageHit Pageless = new(new PackageRef(PackageSourceKind.Winget, "Some.Tool"), "Some Tool");

    private static async Task<(AddItemViewModel Form, FakeTransport Transport)> Search(SessionKind session = SessionKind.Desktop, params PackageHit[] hits)
    {
        var rig = StatusRig.Build(session: session);
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n")
            .Expect(c => c.Executable == "open", Results.Ok());
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new Answering(hits.Length > 0 ? hits : [Ripgrep])], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Package);
        form.SearchPackages();
        await form.SearchAsync("ripgrep");
        return (form, rig.Transport);
    }

    private static IEnumerable<string> Opened(FakeTransport transport) =>
        transport.Calls.Where(c => c.Executable == "open").Select(c => string.Join(' ', c.Arguments));

    [TestMethod]
    public async Task Ctrl_o_from_the_query_and_o_from_the_results_open_exactly_the_hits_page()
    {
        var (form, transport) = await Search();

        form.SelectedLink.Should().Be("formulae.brew.sh/formula/ripgrep", "Homebrew's own page comes before the homepage");
        form.TakesPageKey(new KeyPress('o', Ctrl: true)).Should().BeTrue();
        await form.OpenSelectedPageAsync();
        Opened(transport).Should().Equal("https://formulae.brew.sh/formula/ripgrep");
        form.SearchHint.Should().Be("Opened https://formulae.brew.sh/formula/ripgrep");

        form.ToggleResultsFocus();
        form.TakesPageKey(KeyPress.Of('o')).Should().BeTrue();
        await form.OpenSelectedPageAsync();
        Opened(transport).Should().Equal("https://formulae.brew.sh/formula/ripgrep", "https://formulae.brew.sh/formula/ripgrep");
    }

    /// <summary>In the query box o is a letter: searching for "foo" must type it, not open a page.</summary>
    [TestMethod]
    public async Task O_in_the_query_box_is_typed_and_only_the_results_take_it()
    {
        var (form, _) = await Search();

        form.ResultsFocused.Should().BeFalse("the search starts in the query box");
        form.TakesPageKey(KeyPress.Of('o')).Should().BeFalse("it types an o into the query");
        form.SearchHint.Should().Be("↑↓ move · ^o page · ⇥ results · ↵ use this · esc back");

        form.ToggleResultsFocus();
        form.TakesPageKey(KeyPress.Of('o')).Should().BeTrue();
        form.TakesPageKey(KeyPress.Of('p')).Should().BeFalse("any other letter goes back to the query");
        form.SearchHint.Should().Be("↑↓ move · o page · ⇥ query · ↵ use this · esc back");

        form.ToggleResultsFocus();
        form.TakesPageKey(KeyPress.Of('o')).Should().BeFalse();
    }

    /// <summary>Editing the query from the results (⌫, ⌦, ←→, Home, End, a letter) takes the keys back to the query box,
    /// so the next o is typed; ⇥ and the page key are the search's own.</summary>
    [TestMethod]
    [DataRow(KeyName.Backspace)]
    [DataRow(KeyName.Delete)]
    [DataRow(KeyName.Left)]
    [DataRow(KeyName.Right)]
    [DataRow(KeyName.Home)]
    [DataRow(KeyName.End)]
    public async Task A_key_that_edits_the_query_takes_the_keys_back_to_it(KeyName edit)
    {
        var (form, transport) = await Search();
        form.SearchKey(KeyPress.Named(KeyName.Tab)).Should().NotBeNull();
        form.ResultsFocused.Should().BeTrue();

        form.SearchKey(KeyPress.Named(edit)).Should().BeNull("the query box takes it");
        form.ResultsFocused.Should().BeFalse();
        form.SearchKey(KeyPress.Of('o')).Should().BeNull("o is typed into the query now");
        Opened(transport).Should().BeEmpty();

        form.SearchKey(KeyPress.Named(KeyName.Tab)).Should().NotBeNull();
        await form.SearchKey(KeyPress.Of('o'))!;
        Opened(transport).Should().Equal("https://formulae.brew.sh/formula/ripgrep");
    }

    [TestMethod]
    public async Task Over_ssh_the_page_is_shown_and_nothing_is_opened()
    {
        var (form, transport) = await Search(SessionKind.Ssh);

        await form.OpenSelectedPageAsync();

        Opened(transport).Should().BeEmpty();
        form.SearchHint.Should().Be("Over SSH there's no browser here to open it; its page is https://formulae.brew.sh/formula/ripgrep");
    }

    [TestMethod]
    public async Task A_hit_with_no_site_falls_back_to_its_homepage_and_one_with_neither_has_no_line_and_opens_nothing()
    {
        var (form, transport) = await Search(SessionKind.Desktop, Winget, Pageless);

        form.SelectedPage.Should().Be("https://github.com/BurntSushi/ripgrep", "WinGet has no site of its own");
        form.MoveResult(1);
        form.HasSelectedPage.Should().BeFalse();
        form.SelectedLink.Should().BeNull();
        form.SearchHint.Should().NotContain("page");
        await form.OpenSelectedPageAsync();
        Opened(transport).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("formulae.brew.sh/formula/ripgrep", 40, "formulae.brew.sh/formula/ripgrep")]
    [DataRow("github.com/a-very-long-organisation/a-very-long-repository-name", 21, "github.com…itory-name")]
    [DataRow("abc", 1, "…")]
    public void A_long_link_is_cut_in_the_middle(string link, int width, string shown)
    {
        AddItemViewModel.TrimMiddle(link, width).Should().Be(shown);
        AddItemViewModel.TrimMiddle(link, width).Length.Should().BeLessThanOrEqualTo(width);
    }
}
