using Avalonia.Input;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The Add item screen's package search and the form after a pick, rendered by Consolonia at a terminal a
/// little bigger than the box (84×23), so the box's own size decides what fits.</summary>
[TestClass]
public sealed class AddItemPackageViewTests
{
    private sealed class Answering(string name, params PackageHit[] hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(hits.Length == 0
                ? SourceResult.Unavailable(name, "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row.")
                : new SourceResult(name, SearchOutcome.Answered, hits));
    }

    private static readonly PackageHit Ripgrep = new(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")
    {
        Description = "Search tool like grep and The Silver Searcher",
        Version = "15.2.0",
        Homepage = "https://github.com/BurntSushi/ripgrep",
        Installed = true,
    };

    private static readonly PackageHit Firefox = new(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Mozilla Firefox")
    {
        Description = "Web browser",
        Version = "160.0",
    };

    private static AddItemViewModel Form()
    {
        var rig = StatusRig.Build(profile: "work");
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        return new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new Answering("Homebrew", Ripgrep, Firefox), new Answering("mise")], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
    }

    private static Task<XamlHost.OpenWindow> Show(AddItemViewModel form, ushort height = 26) => XamlHost.OpenContent(() =>
    {
        var view = new AddItemView();
        view.Show(form);
        return view;
    }, form, 90, height);

    [TestMethod]
    public async Task The_search_lists_each_result_with_its_kind_version_and_state_and_says_why_a_source_found_none()
    {
        var form = Form();
        await using var window = await Show(form);

        // Typed, as the query box's binding sets it: the search starts from the property.
        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "rip";
        });
        var screen = await window.WaitFor("Homebrew 2 · mise: not here");

        screen.Find("Find a package").Should().NotBeNull();
        screen.Find("firefox ").Should().NotBeNull();
        screen.Find("ripgrep · Homebrew formula").Should().NotBeNull("the highlighted one is shown in full");
        screen.Find("mise isn't installed here, so its registry wasn't searched.").Should().NotBeNull();
        screen.Find("i on mise's row.").Should().NotBeNull("the note says where to install it, on its next line where it wraps");
        var row = screen.Row(screen.Find("ripgrep ")!.Value.Y);
        row.Should().Contain("formula").And.Contain("15.2.0").And.Contain("installed");
        screen.Find("↑↓ move · ^o page · ⇥ results · ↵ use this · esc back").Should().NotBeNull("the hint is on the box's last line, not cut off");
    }

    [TestMethod]
    public async Task After_a_pick_the_form_shows_the_package_its_file_choice_what_it_writes_and_the_note()
    {
        var form = Form();
        await using var window = await Show(form);

        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "rip";
        });
        await window.WaitFor("Homebrew 2 · mise: not here");
        await (await XamlHost.Ui(form.UseResultAsync));
        var screen = await window.WaitFor("Writes brew \"ripgrep\" to Brewfile.work.");

        screen.Find("Add a package").Should().NotBeNull();
        screen.Find("ripgrep · Homebrew formula · 15.2.0 · installed").Should().NotBeNull();
        var shared = screen.Find("every machine (Brewfile)");
        var work = screen.Find("work machines, like this one (Brewfile.work)");
        shared.Should().NotBeNull();
        work.Should().NotBeNull();
        work!.Value.Y.Should().Be(shared!.Value.Y + 1, "the For row lists one file a line, the shared one first, as a repo can have several profiles");
        screen.Find("Note: optional").Should().NotBeNull("the note fits in the box below the package's rows");
        screen.Find("Id: a short name").Should().BeNull("a package's id is its name");
        screen.Find("Setup stage: optional")!.Value.Y.Should().Be(screen.Find("Note: optional")!.Value.Y, "the stage is beside the note");
    }

    [TestMethod]
    public async Task A_settings_stage_fits_beside_its_note_and_swaps_set_for_what_setup_opens()
    {
        var form = Form();
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        await using var window = await Show(form, 30);
        var screen = await window.WaitFor("Set: optional");
        screen.Find("Setup stage: optional")!.Value.Y.Should().Be(screen.Find("Note: optional")!.Value.Y);
        screen.Find("defaults write com.apple.dock autohide -bool true").Should().NotBeNull("the last box still fits");

        await XamlHost.Ui(() => form.Stage = "60");
        screen = await window.WaitFor("Open: optional, the sh command setup offers to run");

        screen.Find("Set: optional").Should().BeNull();
        screen.Find("exits 0 when it's done, 1 until then").Should().NotBeNull();
        screen.Find("open -a \"System Settings\"").Should().NotBeNull("the last box still fits");
    }

    /// <summary>A source that answers each name from a table.</summary>
    private sealed class ByName(string name, IReadOnlyDictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []));
    }

    /// <summary>
    /// A list pasted into the search as a terminal pastes it (one text input, carriage returns between the lines, an
    /// escape sequence in it), one more name typed as keys with ↵ between, then ⇥: the review, through ShellWindow's
    /// own keys, at 80 columns. Every row fits with its state, the clear matches are ready and the doubtful one waits.
    /// </summary>
    [TestMethod]
    public async Task A_pasted_list_is_reviewed_through_the_window_at_80_columns()
    {
        var rig = StatusRig.Build(profile: "work");
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        await rig.Status.CheckAsync();
        var chrome = new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "google-chrome"), "Google Chrome") { Description = "Web browser", Version = "143.0" };
        var code = new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "visual-studio-code"), "Microsoft Visual Studio Code") { OtherIds = ["vscode"] };
        var brew = new Dictionary<string, PackageHit[]>
        {
            ["chrome"] = [chrome, new(new PackageRef(PackageSourceKind.BrewFormula, "chrome-cli"), "chrome-cli")],
            ["vscode"] = [code],
            ["ripgrep"] = [Ripgrep],
            ["jq"] = [new(new PackageRef(PackageSourceKind.BrewFormula, "jq"), "jq")],
        };
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new ByName("Homebrew", brew), new ByName("mise", new Dictionary<string, PackageHit[]>())], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 80, 26);
        var shell = (ShellWindow)window.Window;

        await XamlHost.Ui(() =>
        {
            shell.ShowAddItem(form);
            form.SearchPackages();
        });
        await window.WaitFor("Find a package");
        await XamlHost.Ui(() => window.Console.Paste("chrome\rvscode\r- ripgrep\r\u001b[31mnothing-here\u001b[0m"));
        var editing = await window.WaitFor("4 names");

        editing.Find("List the packages to add").Should().NotBeNull();
        editing.Find("Names, by commas or new lines (\"a, b and c\"); a name may have spaces").Should().NotBeNull("the box's own line fits whole");
        editing.Find("⇥ find these · ↵ new line · esc back").Should().NotBeNull();
        form.List!.Text.Should().NotContain("\u001b").And.NotContain("[31m", "the paste's escape sequences are taken out before it's shown");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        foreach (var c in "jq")
        {
            await XamlHost.Ui(() => window.Console.Type(c));
        }

        await window.WaitFor("5 names");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        var screen = await window.WaitFor("5 names: 3 ready · 1 needs a choice · 1 not found");

        screen.Find("Add packages from a list").Should().NotBeNull();
        screen.Row(screen.Find("ripgrep ")!.Value.Y).Should().Contain("Homebrew formula").And.Contain("ready");
        screen.Row(screen.Find("vscode ")!.Value.Y).Should().Contain("visual-studio-code").And.Contain("Homebrew cask").And.Contain("ready");
        screen.Row(screen.Find("chrome ")!.Value.Y).Should().Contain("2 to choose from").And.Contain("needs a choice");
        screen.Row(screen.Find("nothing-here")!.Value.Y).Should().Contain("not found");
        screen.Find("No clear match for \"chrome\": ↵ shows what was found.").Should().NotBeNull("the highlighted row, chrome, says why it waits");
        screen.Find("work machines, like this one (Brewfile.work)").Should().NotBeNull();
        screen.Find("Adds 3 packages to Brewfile.work. 2 more aren't ready.").Should().NotBeNull();
        screen.Find("↑↓ move · ↵ choose · e edit · x skip · ←→ for · a add 3 · esc back").Should().NotBeNull("the hint fits on the box's last lines");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var choosing = await window.WaitFor("What \"chrome\" means: ↵ picks one");
        choosing.Row(choosing.Find("google-chrome")!.Value.Y).Should().Contain("cask").And.Contain("143.0");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("a add 4");

        await XamlHost.Ui(() => window.Console.Type('a'));
        await window.WaitFor(_ => rig.Transport.Files.ContainsKey("/repo/Brewfile.work"), "the ready packages written");
        rig.Transport.Files["/repo/Brewfile.work"].Should().Be("cask \"google-chrome\"\ncask \"visual-studio-code\"\nbrew \"ripgrep\"\nbrew \"jq\"\n");
    }

    /// <summary>At 80 columns, through ShellWindow: the package form's hint with the list's key, the stage beside the
    /// note once a package is picked, and a list opened with a stage typed saying the stage isn't used, as it edits and
    /// as it reviews.</summary>
    [TestMethod]
    public async Task At_80_columns_the_form_fits_its_stage_and_the_list_says_a_typed_stage_isnt_used()
    {
        var rig = StatusRig.Build(profile: "work");
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        await rig.Status.CheckAsync();
        var brew = new Dictionary<string, PackageHit[]> { ["ripgrep"] = [Ripgrep], ["jq"] = [new(new PackageRef(PackageSourceKind.BrewFormula, "jq"), "jq")] };
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new ByName("Homebrew", brew), new ByName("mise", new Dictionary<string, PackageHit[]>())], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 80, 26);
        var shell = (ShellWindow)window.Window;

        await XamlHost.Ui(() =>
        {
            shell.ShowAddItem(form);
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Package);
        });
        var empty = await window.WaitFor("↵ or / search packages · + a list · tab move · ←→ kind · esc cancel");
        empty.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() =>
        {
            form.SearchPackages();
            form.PackageQuery = "ripgrep";
        });
        await window.WaitFor("Search tool like grep");
        await (await XamlHost.Ui(form.UseResultAsync));
        await XamlHost.Ui(() => form.Stage = "10");
        var picked = await window.WaitFor("and its stage to hermitcrab.yaml");
        picked.Find("Setup stage: optional")!.Value.Y.Should().Be(picked.Find("Note: optional")!.Value.Y, "the stage is beside the note at 80 columns too");
        picked.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => form.OpenList("jq"));
        var editing = await window.WaitFor("1 name");
        editing.Find("The form's stage 10 isn't used for a list").Should().NotBeNull("a list has no stage, and says so rather than dropping it");
        editing.Find("⇥ find these · ↵ new line · esc back").Should().NotBeNull();
        editing.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        var review = await window.WaitFor("1 name: 1 ready");
        review.Find("The form's stage 10 isn't used for a list").Should().NotBeNull();
        review.Find("a add 1").Should().NotBeNull("the hint still fits under the notice");
        review.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("and its stage to hermitcrab.yaml");
        form.Stage.Should().Be("10", "esc goes back to the form with the stage kept");
    }

    private const string ChromeDescription = "Web browser from Google, fast and secure, with sync across your devices, extensions, and translation of pages";

    /// <summary>Choosing what a name means shows the highlighted choice as the search's footer shows its result: the
    /// title with every installs count whole however long the name and version, the description across two lines, and
    /// the page with ^o. The line saying the row needs a choice gives way to them.</summary>
    [TestMethod]
    [DataRow((ushort)80)]
    [DataRow((ushort)120)]
    public async Task Choosing_a_match_shows_the_highlighted_one_in_full_as_the_search_does(ushort columns)
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        var chrome = new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "google-chrome"), "Google Chrome")
        {
            Description = ChromeDescription,
            Version = "159.0.8154.113",
            Installs = 100_000,
        };
        var brew = new Dictionary<string, PackageHit[]> { ["chrome"] = [chrome, new(new PackageRef(PackageSourceKind.BrewFormula, "chrome-cli"), "chrome-cli")] };
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { },
            () => new PackageSearch([new ByName("Homebrew", brew), new ByName("mise", new Dictionary<string, PackageHit[]>())], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, columns, 26);

        await XamlHost.Ui(() => form.OpenList("chrome"));
        await (await XamlHost.Ui(form.List!.FindAsync));
        await (await XamlHost.Ui(form.List!.ChooseAsync));
        var screen = await window.WaitFor("^o  formulae.brew.sh/cask/google-chrome");

        var title = screen.Find("Google Chrome (google-chrome) · Homebrew cask")!.Value.Y;
        screen.Row(title).TrimEnd().TrimEnd('│').TrimEnd().Should().EndWith(" · 100k installs/30d", "the count is never the part that's cut");
        screen.Row(title).Should().NotContain("8154.113", "the version is cut to make room for it");
        screen.Row(title + 1).Should().Contain("Web browser from Google");
        screen.Row(title + 2).Should().Contain("translation of pages", "the rest of the description is on the next line");
        screen.Row(title + 4).Should().Contain("^o  formulae.brew.sh/cask/google-chrome");
        screen.Find("↑↓ move · ^o page · ↵ use this · esc back").Should().NotBeNull();
        screen.Find("No clear match").Should().BeNull("the details take its place while choosing");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= columns);
    }
}
