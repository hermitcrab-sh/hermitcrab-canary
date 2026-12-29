using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class AddItemPackageTests
{
    /// <summary>A source whose answer the test hands over when it likes.</summary>
    private sealed class Scripted(string name) : IPackageSource
    {
        public TaskCompletionSource<SourceResult> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Queries { get; } = [];

        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
        {
            Queries.Add(query);
            return Answer.Task.WaitAsync(ct);
        }

        public Scripted Answers(params PackageHit[] hits)
        {
            Answer.TrySetResult(new SourceResult(name, SearchOutcome.Answered, hits));
            return this;
        }
    }

    private static readonly PackageHit Ripgrep = new(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep")
    {
        Description = "Search tool like grep and The Silver Searcher",
        Version = "15.2.0",
        SourceUrl = "https://github.com/BurntSushi/ripgrep/archive/refs/tags/15.2.0.tar.gz",
    };

    private static readonly PackageHit MiseRipgrep = new(new PackageRef(PackageSourceKind.Mise, "ripgrep"), "ripgrep");

    private sealed class Rig
    {
        public Rig(string? profile = null, IReadOnlyList<CatalogItem>? items = null, IReadOnlyList<string>? repoProfiles = null)
        {
            Status = StatusRig.Build(profile: profile, items: items, repoProfiles: repoProfiles);
            Status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n")
                .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
                .WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");
            Form = new AddItemViewModel(new RepoActions(Status.Workspace), Finished.Add,
                () => new PackageSearch([Brew, Mise], Status.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
            Form.Kind = Form.Kinds.Single(k => k.Kind == ItemKind.Package);
        }

        public StatusRig.Rig Status { get; }

        public Scripted Brew { get; } = new("Homebrew");

        public Scripted Mise { get; } = new("mise");

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public string File(string name) => Status.Transport.Files[$"/repo/{name}"];

        /// <summary>Search, with both sources answering, and pick the first result.</summary>
        public async Task PickAsync(params PackageHit[] hits)
        {
            Form.SearchPackages();
            Brew.Answers([.. hits.Where(h => h.Ref.Backend == PackageBackend.Brew)]);
            Mise.Answers([.. hits.Where(h => h.Ref.Backend == PackageBackend.Mise)]);
            await Form.SearchAsync("ripgrep");
            await Form.UseResultAsync();
        }
    }

    private static async Task Until(Func<bool> done)
    {
        for (var waited = 0; !done() && waited < 2000; waited += 10)
        {
            await Task.Delay(10);
        }

        done().Should().BeTrue();
    }

    [TestMethod]
    public async Task A_stage_is_offered_for_a_brew_package_and_written_without_a_note()
    {
        var rig = new Rig();
        rig.Form.ShowsStage.Should().BeFalse("nothing is picked yet");
        await rig.PickAsync(Ripgrep);

        rig.Form.ShowsStage.Should().BeTrue();
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Stage, "it follows the note");
        rig.Form.IsTyping.Should().BeTrue();
        rig.Form.Stage = "20";
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile, and its stage to hermitcrab.yaml.");
        rig.Form.Note = "Search";
        rig.Form.PackageWrites.Should().Contain("and its note and stage to hermitcrab.yaml");
        rig.Form.Note = "";
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        SpecLoader.Parse(rig.File("hermitcrab.yaml")).Spec!.Items.Single().Stage.Should().Be(20);
        rig.File("Brewfile").Should().EndWith("brew \"ripgrep\"\n");
    }

    [TestMethod]
    public async Task A_mise_tool_has_no_stage_even_when_one_was_typed_for_another_package()
    {
        var rig = new Rig();
        rig.Form.Stage = "20";
        await rig.PickAsync(MiseRipgrep);

        rig.Form.ShowsStage.Should().BeFalse();
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.File("hermitcrab.yaml").Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task Adding_with_nothing_picked_opens_the_search_and_writes_nothing()
    {
        var rig = new Rig();

        rig.Form.Hint.Should().StartWith("↵ or / search packages");
        await rig.Form.AddAsync();

        rig.Form.IsSearchingPackages.Should().BeTrue();
        rig.Form.Title.Should().Be("Find a package");
        rig.Form.ShowsForm.Should().BeFalse();
        rig.Finished.Should().BeEmpty();
        rig.File("Brewfile").Should().Be("brew \"git\"\n");
    }

    [TestMethod]
    public async Task Each_sources_results_go_up_as_it_answers_in_the_sources_order()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();

        var searching = rig.Form.SearchAsync("ripgrep");
        rig.Form.SearchStatus.Should().Be("Homebrew… · mise…");
        rig.Mise.Answers(MiseRipgrep);
        // The form shows an answer's results before its status line, and the answer lands on another thread: wait
        // for the status, which comes last, or the results can be up while the status still says "mise…".
        await Until(() => rig.Form.SearchStatus != "Homebrew… · mise…");

        rig.Form.PackageResults.Should().Equal(MiseRipgrep);
        rig.Form.SearchStatus.Should().Be("Homebrew… · mise 1");
        rig.Brew.Answers(Ripgrep);
        await searching;

        rig.Form.PackageResults.Should().Equal(Ripgrep, MiseRipgrep);
        rig.Form.SelectedResult.Should().Be(MiseRipgrep, "the highlight stays where it was");
        rig.Form.SearchStatus.Should().Be("Homebrew 1 · mise 1");
    }

    [TestMethod]
    public async Task A_missing_source_says_why_beside_the_others_results()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();
        rig.Brew.Answers(Ripgrep);
        rig.Mise.Answer.SetResult(SourceResult.Unavailable("mise", "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row."));

        await rig.Form.SearchAsync("ripgrep");

        rig.Form.PackageResults.Should().Equal(Ripgrep);
        rig.Form.SearchStatus.Should().Be("Homebrew 1 · mise: not here");
        rig.Form.SearchNote.Should().Be("mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row.");
    }

    [TestMethod]
    public async Task A_query_too_short_searches_nothing()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();

        await rig.Form.SearchAsync("r");

        rig.Brew.Queries.Should().BeEmpty();
        rig.Form.SearchStatus.Should().Be("Type at least 2 letters.");
    }

    [TestMethod]
    public async Task Picking_a_result_says_what_it_writes_where_and_adding_writes_it_and_finishes()
    {
        var rig = new Rig();
        await rig.PickAsync(Ripgrep);

        rig.Form.IsSearchingPackages.Should().BeFalse();
        rig.Form.PackageSummary.Should().Be("ripgrep · Homebrew formula · 15.2.0");
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile.");
        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.Note = "grep, faster";
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile, and its note to hermitcrab.yaml.");
        rig.File("Brewfile").Should().Be("brew \"git\"\n", "nothing is written until the form's own ↵");

        await rig.Form.AddAsync();

        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"ripgrep\"\n");
        rig.File("hermitcrab.yaml").Should().Contain("id: \"ripgrep\"").And.Contain("backend: brew").And.Contain("note: \"grep, faster\"");
        rig.Finished.Should().ContainSingle().Which.Should().StartWith("Added brew \"ripgrep\" to Brewfile, with its note in hermitcrab.yaml.");
    }

    [TestMethod]
    public async Task A_homebrew_result_says_how_often_it_is_installed_and_one_without_a_count_says_nothing()
    {
        var rig = new Rig();
        rig.Form.SearchPackages();
        rig.Brew.Answers(Ripgrep with { Installs = 81_564 });
        rig.Mise.Answers(MiseRipgrep);

        await rig.Form.SearchAsync("ripgrep");

        rig.Form.SelectedTitle.Should().Be("ripgrep · Homebrew formula · 15.2.0 · 82k installs/30d");
        rig.Form.MoveResult(1);
        rig.Form.SelectedTitle.Should().Be("ripgrep · mise");
        rig.Form.MoveResult(-1);
        await rig.Form.UseResultAsync();
        rig.Form.PackageSummary.Should().Be("ripgrep · Homebrew formula · 15.2.0 · 82k installs/30d");
    }

    [TestMethod]
    [DataRow(null, null)]
    [DataRow(0L, null)]
    [DataRow(1L, "1 install/30d")]
    [DataRow(777L, "777 installs/30d")]
    [DataRow(1_526L, "1.5k installs/30d")]
    [DataRow(2_000L, "2k installs/30d")]
    [DataRow(9_990L, "10k installs/30d")]
    [DataRow(65_007L, "65k installs/30d")]
    [DataRow(999_700L, "1M installs/30d")]
    [DataRow(1_234_567L, "1.2M installs/30d")]
    [DataRow(24_776_966L, "25M installs/30d")]
    public void Installs_are_shown_compactly(long? installs, string? expected) =>
        AddItemViewModel.Popularity(installs).Should().Be(expected);

    [TestMethod]
    public async Task With_a_profile_its_file_is_the_one_chosen_and_the_for_row_can_pick_the_shared_one()
    {
        var rig = new Rig("work");
        await rig.PickAsync(Ripgrep);

        rig.Form.ShowsDestinations.Should().BeTrue();
        rig.Form.Destinations.Select(d => d.Label).Should().Equal("every machine (Brewfile)", "work machines, like this one (Brewfile.work)");
        rig.Form.Destination.Should().BeSameAs(rig.Form.Destinations[1]);
        rig.Form.Hint.Should().StartWith("↵ add to Brewfile.work");
        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Destination);
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.MoveChoice(-1);

        await rig.Form.AddAsync();

        rig.File("Brewfile").Should().EndWith("brew \"ripgrep\"\n");
        rig.Status.Transport.Files.Should().NotContainKey("/repo/Brewfile.work");
    }

    [TestMethod]
    public async Task The_for_row_offers_every_machine_then_this_machines_profile_then_the_repos_others()
    {
        var rig = new Rig("standard", repoProfiles: ["minimal-dev", "standard", "travel"]);
        await rig.PickAsync(Ripgrep);

        rig.Form.Destinations.Select(d => d.Label).Should().Equal(
            "every machine (Brewfile)",
            "standard machines, like this one (Brewfile.standard)",
            "minimal-dev machines (Brewfile.minimal-dev)",
            "travel machines (Brewfile.travel)");
        rig.Form.Destination!.Label.Should().Be("standard machines, like this one (Brewfile.standard)");
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile.standard.");
    }

    [TestMethod]
    public async Task A_package_for_another_profile_goes_in_its_new_file_and_says_its_cant_check_here()
    {
        var rig = new Rig("standard", repoProfiles: ["standard", "minimal-dev"]);
        await rig.PickAsync(Ripgrep);
        rig.Form.Focus = AddItemField.Destination;

        rig.Form.MoveChoice(1);

        rig.Form.Destination!.Label.Should().Be("minimal-dev machines (Brewfile.minimal-dev)");
        rig.Form.Focus = AddItemField.Note;
        rig.Form.Hint.Should().StartWith("↵ add to Brewfile.minimal-dev");
        rig.Form.PackageWrites.Should().Be("Writes brew \"ripgrep\" to Brewfile.minimal-dev. Nothing is installed here: it's for minimal-dev machines.");

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Single().Should().StartWith("Added brew \"ripgrep\" to Brewfile.minimal-dev.")
            .And.EndWith("Nothing is installed here: it's for minimal-dev machines, so here it shows as \"can't check here\".");
        rig.File("Brewfile.minimal-dev").Should().Be("brew \"ripgrep\"\n");
        rig.File("Brewfile").Should().Be("brew \"git\"\n");
        rig.Status.Transport.Files.Should().NotContainKey("/repo/Brewfile.standard");
    }

    [TestMethod]
    public async Task A_repo_with_no_profiles_has_no_for_row_and_adds_to_the_shared_file()
    {
        var rig = new Rig();
        await rig.PickAsync(Ripgrep);

        rig.Form.ShowsDestinations.Should().BeFalse();
        rig.Form.Destinations.Select(d => d.Label).Should().Equal("Brewfile");

        await rig.Form.AddAsync();

        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"ripgrep\"\n");
        rig.Finished.Single().Should().EndWith("It shows as missing until f installs it.");
    }

    [TestMethod]
    public async Task A_mise_tool_brings_a_version_box_starting_at_latest()
    {
        var rig = new Rig();
        await rig.PickAsync(MiseRipgrep);
        var visited = new List<AddItemField>();
        for (var i = 0; i < 4; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        rig.Form.ShowsVersion.Should().BeTrue();
        rig.Form.Version.Should().Be("latest");
        rig.Form.ShowsDestinations.Should().BeFalse();
        visited.Should().Equal(AddItemField.Kind, AddItemField.Package, AddItemField.Version, AddItemField.Note);
        rig.Form.Version = "15";
        rig.Form.PackageWrites.Should().Be("Writes ripgrep = \"15\" to mise's config.");

        await rig.Form.AddAsync();

        rig.File("dot_config/mise/config.toml").Should().Be("[tools]\nripgrep = \"15\"\n");
    }

    [TestMethod]
    public async Task Mise_from_winget_says_why_it_isnt_put_in_the_configuration_before_anything_is_written()
    {
        var rig = new Rig();
        var mise = new PackageHit(new PackageRef(PackageSourceKind.Winget, "jdx.mise") { Channel = "winget" }, "mise");
        rig.Form.SearchPackages();
        rig.Brew.Answers(mise);
        rig.Mise.Answers();
        await rig.Form.SearchAsync("mise");

        rig.Form.SelectedNote.Should().Contain("isn't put in the WinGet configuration");
        await rig.Form.UseResultAsync();

        rig.Form.Problem.Should().StartWith("jdx.mise isn't put in the WinGet configuration");
        await rig.Form.AddAsync();
        rig.Finished.Should().BeEmpty();
        rig.Status.Transport.Files.Should().NotContainKey("/repo/configuration.dsc.yaml");
    }

    [TestMethod]
    public async Task A_result_the_repo_lists_already_says_where_and_isnt_added()
    {
        var listed = new CatalogItem(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ripgrep") { Subtype = "brew" });
        var rig = new Rig(items: [listed]);
        await rig.PickAsync(Ripgrep);

        rig.Form.Problem.Should().Be("ripgrep is already in Brewfile.");
        rig.Form.PackageSummary.Should().EndWith("in repo");
        await rig.Form.AddAsync();

        rig.Finished.Should().BeEmpty();
        rig.Form.Problem.Should().Be("ripgrep is already in Brewfile.");
    }

    [TestMethod]
    public async Task A_result_in_this_profiles_file_is_refused_there_but_can_go_in_another_profiles()
    {
        var listed = new CatalogItem(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["standard"] },
            new NativeEntry("ripgrep") { Subtype = "brew", File = "Brewfile.standard", Profile = "standard" });
        var rig = new Rig("standard", [listed], ["standard", "minimal-dev"]);
        await rig.PickAsync(Ripgrep);

        rig.Form.Problem.Should().Be("ripgrep is already in Brewfile.standard.");
        rig.Form.Focus = AddItemField.Destination;
        rig.Form.MoveChoice(1);
        rig.Form.Problem.Should().BeNull();

        await rig.Form.AddAsync();

        rig.Finished.Single().Should().StartWith("Added brew \"ripgrep\" to Brewfile.minimal-dev.");
        rig.File("Brewfile.minimal-dev").Should().Be("brew \"ripgrep\"\n");
    }

    [TestMethod]
    public async Task Esc_on_the_search_goes_back_to_the_form_as_it_was()
    {
        var rig = new Rig();
        await rig.PickAsync(Ripgrep);
        rig.Form.Note = "mine";

        rig.Form.SearchPackages();
        rig.Form.CloseSearch();

        rig.Form.ShowsForm.Should().BeTrue();
        (rig.Form.Package, rig.Form.Note).Should().Be((Ripgrep, "mine"));
    }

    [TestMethod]
    public void Other_kinds_keep_their_fields_and_package_is_the_first_kind()
    {
        var rig = new Rig();

        rig.Form.Kinds.Select(k => k.Kind).Should().StartWith(ItemKind.Package);
        rig.Form.ShowsId.Should().BeFalse();
        rig.Form.MoveKind(1);

        rig.Form.IsToolchain.Should().BeTrue();
        rig.Form.ShowsId.Should().BeTrue();
        rig.Form.ShowsVersion.Should().BeTrue();
        rig.Form.Version.Should().Be("24");
    }

    /// <summary>A source that answers each name from a table, at once or once the test lets that name through.</summary>
    private sealed class ByName(string name, IReadOnlyDictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public Dictionary<string, TaskCompletionSource> Held { get; } = [];

        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
        {
            if (Held.GetValueOrDefault(query) is { } gate)
            {
                await gate.Task.WaitAsync(ct);
            }

            return new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []);
        }
    }

    private static readonly PackageHit Chrome = new(new PackageRef(PackageSourceKind.BrewCask, "google-chrome"), "Google Chrome") { Description = "Web browser" };

    private static readonly PackageHit Code = new(new PackageRef(PackageSourceKind.BrewCask, "visual-studio-code"), "Microsoft Visual Studio Code") { OtherIds = ["vscode"] };

    private static PackageHit Formula(string id) => new(new PackageRef(PackageSourceKind.BrewFormula, id), id);

    private static PackageHit Tool(string id) => new(new PackageRef(PackageSourceKind.Mise, id), id);

    private static readonly Dictionary<string, PackageHit[]> BrewTable = new()
    {
        ["ripgrep"] = [Ripgrep],
        ["chrome"] = [Chrome, Formula("chrome-cli")],
        ["vscode"] = [Code],
        ["visual studio code"] = [Code],
        ["git"] = [Formula("git")],
        ["node"] = [Formula("node")],
        ["jq"] = [Formula("jq")],
        ["task"] = [Formula("task") with { Homepage = "https://taskwarrior.org/" }],
    };

    // As mise's registry has them: its ripgrep installs from ripgrep's repository and its node is its own, so both are
    // Homebrew's too; its task is go-task, which Homebrew's isn't.
    private static readonly Dictionary<string, PackageHit[]> MiseTable = new()
    {
        ["ripgrep"] = [MiseRipgrep with { OtherIds = ["aqua:BurntSushi/ripgrep"] }],
        ["node"] = [Tool("node") with { OtherIds = ["core:node"] }],
        ["usage"] = [Tool("usage")],
        ["task"] = [Tool("task") with { OtherIds = ["aqua:go-task/task"] }],
    };

    private sealed class ListRig
    {
        public ListRig(string? profile = null, IReadOnlyList<CatalogItem>? items = null, Dictionary<string, PackageHit[]>? brew = null)
        {
            Status = StatusRig.Build(profile: profile, items: items);
            Status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n")
                .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
                .WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");
            Brew = new ByName("Homebrew", brew ?? BrewTable);
            Form = new AddItemViewModel(new RepoActions(Status.Workspace), Finished.Add,
                () => new PackageSearch([Brew, new ByName("mise", MiseTable)], Status.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        }

        public StatusRig.Rig Status { get; }

        public ByName Brew { get; }

        public AddItemViewModel Form { get; }

        public PackageListViewModel List => Form.List!;

        public List<string?> Finished { get; } = [];

        public string File(string name) => Status.Transport.Files[$"/repo/{name}"];

        /// <summary>The list with <paramref name="text"/>, every name of it searched.</summary>
        public async Task<PackageListViewModel> ReviewAsync(string text)
        {
            Form.OpenList(text);
            await List.FindAsync();
            return List;
        }

        public PackageListRow Row(string name) => List.Rows.Single(r => r.Name == name);
    }

    [TestMethod]
    public void A_comma_typed_into_the_search_or_lines_pasted_into_it_open_the_list_and_esc_goes_back_to_the_form()
    {
        var rig = new ListRig();
        rig.Form.SearchPackages();
        rig.Form.SearchStatus.Should().Contain("or a list with commas");

        rig.Form.PackageQuery = "chrome,";

        rig.Form.IsListing.Should().BeTrue();
        rig.Form.IsSearchingPackages.Should().BeFalse();
        rig.Form.ShowsForm.Should().BeFalse();
        rig.Form.Title.Should().Be("List the packages to add");
        rig.List.Text.Should().Be("chrome,");
        rig.List.NameCount.Should().Be("1 name");
        rig.List.Hint.Should().Be("⇥ find these · ↵ new line · esc back");

        rig.List.Back();
        rig.Form.IsListing.Should().BeFalse();
        rig.Form.ShowsForm.Should().BeTrue();

        rig.Form.SearchPackages();
        rig.Form.PackageQuery = "node";
        rig.Form.PasteIntoSearch("ripgrep").Should().BeFalse("one name is the query box's to take");
        rig.Form.PasteIntoSearch("\nripgrep\r\njq").Should().BeTrue();
        rig.List.Text.Should().Be("node\nripgrep\r\njq");
        rig.List.NameCount.Should().Be("3 names");
    }

    [TestMethod]
    public async Task Only_a_clear_match_is_preselected_and_every_name_says_where_it_stands()
    {
        var listed = new CatalogItem(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("git") { Subtype = "brew" });
        var rig = new ListRig(items: [listed]);

        var list = await rig.ReviewAsync("ripgrep, chrome, git, nothing-here, node");

        list.Title.Should().Be("Add packages from a list");
        rig.Row("ripgrep").Should().BeEquivalentTo(new { State = PackageRowState.Ready, MatchText = "ripgrep", SourceText = "Homebrew formula", StateText = "ready" });
        rig.Row("chrome").Should().BeEquivalentTo(new { State = PackageRowState.NeedsChoice, MatchText = "2 to choose from", StateText = "needs a choice" });
        rig.Row("chrome").Packages.Should().BeEmpty("google-chrome only contains the name, so it isn't picked for the person");
        rig.Row("git").Should().BeEquivalentTo(new { State = PackageRowState.AlreadyListed, Problem = "git is already in Brewfile." });
        rig.Row("nothing-here").State.Should().Be(PackageRowState.NotFound);
        rig.Row("node").Packages.Single().Ref.Kind.Should().Be(PackageSourceKind.BrewFormula, "Homebrew's node, which mise's own node is too");
        list.Progress.Should().Be("5 names: 2 ready · 1 needs a choice · 1 already listed · 1 not found");
        list.Writes.Should().Be("Adds 2 packages to Brewfile. 2 more aren't ready.");
        list.Hint.Should().Contain("a add 2").And.EndWith("esc back");

        await list.AddAsync();

        rig.Finished.Single().Should().Be("Added 2 packages: brew \"ripgrep\", brew \"node\" to Brewfile. They show as missing until f installs them."
            + " Left out: chrome (needs a choice), nothing-here (not found).");
        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"ripgrep\"\nbrew \"node\"\n");
    }

    [TestMethod]
    public void A_title_too_long_for_its_line_is_cut_in_the_name_or_version_never_in_the_installs()
    {
        var chrome = new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "google-chrome"), "Google Chrome") { Version = "159.0.8154.113", Installs = 100_000 };
        var details = new PackageDetails(chrome, HermitCrab.Engine.Transport.TargetOs.MacOS, "^o");

        details.Title.Should().Be("Google Chrome (google-chrome) · Homebrew cask · 159.0.8154.113 · 100k installs/30d");
        details.Fit(74).Should().Be("Google Chrome (google-chrome) · Homebrew cask · 159.0… · 100k installs/30d").And.HaveLength(74);
        details.Fit(30).Should().Be("Google Ch… · 100k installs/30d");
        details.Fit(100).Should().Be(details.Title);
        new PackageDetails(chrome with { Installs = null }, HermitCrab.Engine.Transport.TargetOs.MacOS, "^o").Fit(40).Should().EndWith("…").And.HaveLength(40);
    }

    [TestMethod]
    public void The_homepage_follows_the_page_and_gives_way_to_it_short_of_room()
    {
        var ripgrep = new PackageHit(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"), "ripgrep") { Homepage = "https://github.com/BurntSushi/ripgrep" };
        var details = new PackageDetails(ripgrep, HermitCrab.Engine.Transport.TargetOs.MacOS, "^o");

        details.FitLink(80).Should().Be("formulae.brew.sh/formula/ripgrep · github.com/BurntSushi/ripgrep");
        details.FitLink(50).Should().StartWith("formulae.brew.sh/formula/ripgrep · ").And.HaveLength(50).And.Contain("…");
        details.FitLink(46).Should().Be("formulae.brew.sh/formula/ripgrep", "too little of the homepage would show");
        details.FitLink(20).Should().HaveLength(20).And.Contain("…").And.NotContain("github");
    }

    [TestMethod]
    public async Task While_choosing_the_highlighted_choice_has_its_details_and_its_page_and_the_hint_says_how_to_open_it()
    {
        var rig = new ListRig();
        var list = await rig.ReviewAsync("chrome");
        list.ChoiceDetails.Should().BeNull("nothing is being chosen yet");

        await list.ChooseAsync();

        list.ChoiceDetails!.Package.Should().Be(Chrome);
        list.ChoiceDetails.Description.Should().Be("Web browser");
        list.ChoiceDetails.PageKey.Should().Be("^o");
        list.ShowsRowDetails.Should().BeFalse("the details take the row's line while choosing");
        list.Hint.Should().Be("↑↓ move · ^o page · ↵ use this · esc back");
        list.Move(1);
        list.ChoiceDetails!.Package.Id.Should().Be("chrome-cli");
        list.CloseChoices();
        list.ChoiceDetails.Should().BeNull();
        list.ShowsRowDetails.Should().BeTrue();

        // How opening a page went stays until the choices close, not into the next time they open.
        await list.ChooseAsync();
        list.PageMessage = "Opened formulae.brew.sh/cask/google-chrome.";
        list.Hint.Should().Be("Opened formulae.brew.sh/cask/google-chrome.");
        list.CloseChoices();
        await list.ChooseAsync();
        list.Hint.Should().Be("↑↓ move · ^o page · ↵ use this · esc back");
    }

    /// <summary>Homebrew's task is Taskwarrior and mise's is go-task: the shared name is all they have in common.</summary>
    [TestMethod]
    public async Task A_name_homebrew_and_mise_share_for_different_projects_needs_a_choice_with_both_offered()
    {
        var rig = new ListRig();
        var list = await rig.ReviewAsync("task, ripgrep");

        rig.Row("ripgrep").State.Should().Be(PackageRowState.Ready);
        rig.Row("task").Should().BeEquivalentTo(new { State = PackageRowState.NeedsChoice, MatchText = "2 to choose from" });
        list.SelectedRow = rig.Row("task");
        list.SelectedDetail.Should().Be("Homebrew formula task and mise's task may be different projects: nothing shows they're the same.");

        await list.ChooseAsync();
        list.Choices.Select(c => (c.Ref.Kind, c.Id)).Should().Equal((PackageSourceKind.BrewFormula, "task"), (PackageSourceKind.Mise, "task"));
    }

    [TestMethod]
    public async Task Enter_on_a_name_that_needs_a_choice_shows_what_was_found_and_the_one_picked_is_added()
    {
        var rig = new ListRig();
        var list = await rig.ReviewAsync("chrome");

        await list.ChooseAsync();

        list.IsChoosing.Should().BeTrue();
        list.ChoiceTitle.Should().Be("What \"chrome\" means: ↵ picks one");
        list.Choices.Should().Equal(Chrome, Formula("chrome-cli"));
        list.UseChoice();

        list.IsChoosing.Should().BeFalse();
        rig.Row("chrome").Should().BeEquivalentTo(new { State = PackageRowState.Ready, MatchText = "google-chrome", SourceText = "Homebrew cask" });
        await list.AddAsync();
        rig.File("Brewfile").Should().EndWith("cask \"google-chrome\"\n");
    }

    [TestMethod]
    public async Task Two_names_for_the_same_package_add_it_once_in_one_write_and_one_reload()
    {
        var rig = new ListRig();
        var list = await rig.ReviewAsync("vscode\nvisual studio code\nripgrep");

        rig.Row("vscode").State.Should().Be(PackageRowState.Ready);
        rig.Row("visual studio code").Should().BeEquivalentTo(new { State = PackageRowState.Duplicate, StateText = "same as vscode" });
        list.Writes.Should().Be("Adds 2 packages to Brewfile.");

        await list.AddAsync();

        rig.Finished.Should().ContainSingle("the repo is loaded again once, for the whole list")
            .Which.Should().StartWith("Added 2 packages: cask \"visual-studio-code\", brew \"ripgrep\" to Brewfile.");
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"visual-studio-code\"\nbrew \"ripgrep\"\n");
    }

    /// <summary>The review can't know the Brewfile has git as a formula when the catalog doesn't list it, so the write
    /// finds out: nothing is written, the review stays, and it says why.</summary>
    [TestMethod]
    public async Task A_batch_that_fails_while_its_files_are_worked_out_writes_nothing_and_stays_open()
    {
        var brew = new Dictionary<string, PackageHit[]>(BrewTable) { ["git"] = [new(new PackageRef(PackageSourceKind.BrewCask, "git"), "git")] };
        var rig = new ListRig(brew: brew);
        var list = await rig.ReviewAsync("ripgrep, usage, git");
        var before = rig.Status.Transport.Files.ToDictionary(f => f.Key, f => f.Value);

        await list.AddAsync();

        list.Problem.Should().Be("the Brewfile has brew \"git\" already, and HermitCrab keeps one item per name, so cask \"git\" can't go beside it.");
        list.IsReviewing.Should().BeTrue();
        rig.Finished.Should().BeEmpty();
        rig.Status.Transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task Who_they_are_for_is_chosen_once_and_mises_config_stays_every_machines()
    {
        var rig = new ListRig(profile: "work");
        var list = await rig.ReviewAsync("ripgrep, usage");

        list.Destinations.Select(d => d.Label).Should().Equal("every machine (Brewfile)", "work machines, like this one (Brewfile.work)");
        list.Writes.Should().Be("Adds 2 packages to Brewfile.work and mise's config. mise's config is every machine's.");
        list.MoveDestination(-1);
        list.Writes.Should().Be("Adds 2 packages to Brewfile and mise's config.");
        list.MoveDestination(1);

        await list.AddAsync();

        rig.File("Brewfile.work").Should().Be("brew \"ripgrep\"\n");
        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"mise\"\n");
        rig.File("dot_config/mise/config.toml").Should().Be("[tools]\nusage = \"latest\"\n");
    }

    [TestMethod]
    public async Task Esc_while_searching_stops_the_rest_and_enter_searches_a_stopped_name_again()
    {
        var rig = new ListRig();
        var jq = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Brew.Held["jq"] = jq;
        rig.Form.OpenList("ripgrep, jq");
        var list = rig.List;

        var finding = list.FindAsync();
        await Until(() => rig.Row("ripgrep").IsReady);
        list.IsSearching.Should().BeTrue();
        list.Hint.Should().EndWith("esc stop");
        rig.Row("jq").StateText.Should().Be("searching…");

        list.Back();
        await finding;

        list.IsSearching.Should().BeFalse();
        list.IsReviewing.Should().BeTrue("esc stopped the search; another esc goes back to the text");
        rig.Row("jq").State.Should().Be(PackageRowState.NotSearched);

        jq.SetResult();
        list.SelectedRow = rig.Row("jq");
        await list.ChooseAsync();
        rig.Row("jq").Should().BeEquivalentTo(new { State = PackageRowState.Ready, MatchText = "jq" });

        list.Back();
        list.IsEditing.Should().BeTrue();
        list.Text.Should().Be("ripgrep, jq");
    }

    [TestMethod]
    public async Task A_name_edited_while_searching_is_searched_with_the_rest_and_esc_stops_it_too()
    {
        var rig = new ListRig();
        rig.Brew.Held["jq"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Brew.Held["node"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Form.OpenList("ripgrep, jq, nodee");
        var list = rig.List;
        var finding = list.FindAsync();
        await Until(() => rig.Row("ripgrep").IsReady && rig.Row("nodee").Match is not null);

        list.SelectedRow = rig.Row("nodee");
        list.Rename();
        list.RenameText = "node";
        var renaming = list.RenameDoneAsync();

        list.IsSearching.Should().BeTrue();
        rig.Row("node").StateText.Should().Be("searching…");
        list.Progress.Should().Contain("for 2 names", "the edited name and jq, still waiting, are searched together");
        list.Back();
        await Task.WhenAll(finding, renaming);

        list.IsSearching.Should().BeFalse();
        rig.Row("node").State.Should().Be(PackageRowState.NotSearched, "esc stopped its search too");
        rig.Row("jq").State.Should().Be(PackageRowState.NotSearched);
        rig.Row("ripgrep").State.Should().Be(PackageRowState.Ready, "a name already answered isn't searched again");
    }

    /// <summary>A list has no stage or note: one typed on the form for the package picked there isn't put on every
    /// package of the list, nor lost without a word. The list says so, the confirmation too, and esc finds them kept.</summary>
    [TestMethod]
    public async Task A_stage_and_note_typed_on_the_form_arent_used_for_a_list_and_it_says_so()
    {
        var rig = new ListRig();
        rig.Form.Kind = rig.Form.Kinds.Single(k => k.Kind == ItemKind.Package);
        rig.Form.Package = Ripgrep;
        (rig.Form.Stage, rig.Form.Note) = ("10", "Search code");

        rig.Form.OpenList("jq");

        rig.List.Unused.Should().Be("The form's stage 10 and note aren't used for a list: esc goes back to the form, where they're kept.");
        rig.List.Back();
        rig.Form.IsListing.Should().BeFalse();
        (rig.Form.Package, rig.Form.Stage, rig.Form.Note).Should().Be((Ripgrep, "10", "Search code"));

        var list = await rig.ReviewAsync("jq");
        await list.AddAsync();

        rig.Finished.Single().Should().EndWith(" The form's stage 10 and note weren't used.");
        rig.File("hermitcrab.yaml").Should().Be("items: []\n", "neither went on jq");
        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"jq\"\n");
        var plain = new ListRig();
        plain.Form.OpenList("jq");
        plain.List.Unused.Should().BeNull("with nothing typed there's nothing to say");
    }

    [TestMethod]
    public async Task Adding_while_a_name_is_still_searching_names_it_as_left_out()
    {
        var rig = new ListRig();
        rig.Brew.Held["jq"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Form.OpenList("ripgrep, jq");
        var finding = rig.List.FindAsync();
        await Until(() => rig.Row("ripgrep").IsReady);

        await rig.List.AddAsync();
        await finding;

        rig.Finished.Single().Should().EndWith("Left out: jq (not searched).", "a name still searching is named, not dropped, and adding stops its search");
        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"ripgrep\"\n");
    }

    [TestMethod]
    public async Task A_name_edited_in_the_review_is_searched_again_and_a_skipped_one_is_left_out()
    {
        var rig = new ListRig();
        var list = await rig.ReviewAsync("nodee, ripgrep");

        list.SelectedRow = rig.Row("nodee");
        list.Rename();
        list.RenameText = "node";
        await list.RenameDoneAsync();
        list.SelectedRow = rig.Row("ripgrep");
        list.ToggleSkip();

        rig.Row("node").State.Should().Be(PackageRowState.Ready);
        rig.Row("ripgrep").State.Should().Be(PackageRowState.Skipped);
        await list.AddAsync();
        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"node\"\n");
    }
}
