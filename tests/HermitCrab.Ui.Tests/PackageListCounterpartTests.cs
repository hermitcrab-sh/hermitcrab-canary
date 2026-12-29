using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

/// <summary>The review of every one of the repo's packages for another OS (<see cref="PackageListViewModel.FindCounterpartsAsync"/>):
/// pairing's matches picked, the rest searched for by name with nothing picked, marked packages never looked up, and
/// nothing written until a, which adds the ready ones and writes the marks together. Both directions.</summary>
[TestClass]
public sealed class PackageListCounterpartTests
{
    /// <summary>Pairing from a table, counting what it's asked; an id in <see cref="Offline"/> couldn't be looked up.</summary>
    private sealed class Pairs(Dictionary<string, PackagePair> table) : IPackagePairs
    {
        public List<string> Asked { get; } = [];

        public HashSet<string> Offline { get; } = [];

        /// <summary>What a lookup that couldn't look says, by id.</summary>
        public Dictionary<string, PairLookup> Failures { get; } = [];

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public async Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default) => (await LookUpAsync(package, ct)).Pair;

        public Task<PairLookup> LookUpAsync(PackageRef package, CancellationToken ct = default)
        {
            Asked.Add(package.Id);
            return Task.FromResult(Failures.GetValueOrDefault(package.Id)
                ?? (Offline.Contains(package.Id) ? PairLookup.CouldNotLook : new PairLookup(table.GetValueOrDefault(package.Id))));
        }
    }

    /// <summary>A search from a table, counting its queries; a query in <see cref="Failing"/> fails, and one in
    /// <see cref="Missing"/> answers as if the package manager weren't on this machine.</summary>
    private sealed class Source(string name, Dictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public const string MissingMessage = "winget isn't installed here (App Installer, from the Microsoft Store).";

        public List<string> Queries { get; } = [];

        public HashSet<string> Failing { get; } = [];

        public HashSet<string> Missing { get; } = [];

        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
        {
            lock (Queries)
            {
                Queries.Add(query);
            }

            return Task.FromResult(Failing.Contains(query) ? new SourceResult(name, SearchOutcome.Failed, [])
                : Missing.Contains(query) ? SourceResult.Unavailable(name, MissingMessage)
                : new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []));
        }
    }

    private static PackageHit Winget(string id, string name) => new(new PackageRef(PackageSourceKind.Winget, id) { Channel = "winget" }, name);

    private static PackageHit Cask(string id, string name) => new(new PackageRef(PackageSourceKind.BrewCask, id), name);

    private static readonly Dictionary<string, PackagePair> Table = new()
    {
        ["firefox"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox") { Channel = "winget" }, "Mozilla Firefox")
        {
            Homepage = "https://www.mozilla.org/firefox/", Why = "The same name, and both come from mozilla.org.",
        },
        ["Mozilla.Firefox"] = new PackagePair(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Firefox")
        {
            Homepage = "https://www.mozilla.org/firefox/", Why = "The same name, and both come from mozilla.org.",
        },
    };

    // jq's WinGet package is a clear match by name, which a typed list would pick: here, only pairing picks.
    private static readonly Dictionary<string, PackageHit[]> WingetHits = new()
    {
        ["jq"] = [Winget("jqlang.jq", "jq")],
        ["turso"] = [Winget("Turso.TursoCLI", "Turso CLI")],
        ["firefox"] = [Winget("Mozilla.Firefox", "Mozilla Firefox")],
    };

    private static readonly Dictionary<string, PackageHit[]> BrewHits = new()
    {
        ["firefox"] = [Cask("firefox", "Firefox")],
        ["slack"] = [new(new PackageRef(PackageSourceKind.MasApp, "Slack for Desktop") { AppStoreId = 803453959 }, "Slack for Desktop")],
        ["git"] = [new(new PackageRef(PackageSourceKind.BrewFormula, "git"), "git"), new(new PackageRef(PackageSourceKind.BrewFormula, "git-lfs"), "git-lfs")],
    };

    private const string WingetConfig = "properties:\n  configurationVersion: 0.2.0\n  resources:\n";

    private static string WingetEntries(params string[] ids) => WingetConfig + string.Concat(ids.Select(id =>
        $"    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: {id}\n      settings:\n        id: {id}\n        source: winget\n"));

    private sealed class Rig
    {
        public Rig(TargetOs os, IReadOnlyList<CatalogItem> items, string spec = "items: []\n", string? config = null)
        {
            Os = os;
            Transport = new FakeTransport();
            Transport.Target = Transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
            Transport.WithFile(Path("hermitcrab.yaml"), spec)
                .WithFile(Path("Brewfile"), "brew \"git\"\n" + string.Concat(items.Where(i => i.Item.Backend == PackageBackend.Brew).Select(i => $"{i.Native!.Subtype} \"{i.Id}\"\n")))
                .WithFile(Path("configuration.dsc.yaml"), config ?? WingetEntries("Git.Git"))
                .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
                .WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");
            var context = new CheckContext(Transport, Transport.Target, "/repo", new FleetState("t"));
            var workspace = new Workspace(context, items, []);
            Actions = new RepoActions(workspace);
            Source = os == TargetOs.Windows ? new Source("WinGet", WingetHits) : new Source("Homebrew", BrewHits);
            Form = new AddItemViewModel(Actions, Finished.Add, () => new PackageSearch([Source], workspace.Items), _ => Pairs) { SearchDelay = TimeSpan.Zero, Log = Logged.Add };
        }

        public List<string> Logged { get; } = [];

        public TargetOs Os { get; }

        public FakeTransport Transport { get; }

        public RepoActions Actions { get; }

        public Pairs Pairs { get; } = new(Table);

        public Source Source { get; }

        public AddItemViewModel Form { get; }

        public PackageListViewModel List => Form.List!;

        public List<string?> Finished { get; } = [];

        public string Path(string file) => Os == TargetOs.Windows ? $"/repo\\{file}" : $"/repo/{file}";

        public string? File(string name) => Transport.Files.GetValueOrDefault(Path(name));

        public PackageListRow Row(string id) => List.Rows.Single(r => r.Label == id);

        public async Task OpenAsync()
        {
            await Form.FindAllCounterpartsAsync();
            Form.List.Should().NotBeNull();
        }

        public void Select(string id) => List.SelectedRow = Row(id);
    }

    private static CatalogItem Brew(string id, string subtype = "brew", SpecItem? spec = null) =>
        new(spec ?? new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = subtype }) { InSpec = spec is not null };

    private static CatalogItem WingetItem(string id) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry(id) { Subtype = "WinGetPackage" });

    private static CatalogItem[] WindowsItems() => [Brew("firefox", "cask"), Brew("jq"), Brew("tursodatabase/tap/turso"), Brew("tmux")];

    [TestMethod]
    public async Task On_windows_every_homebrew_package_gets_a_row_and_only_pairings_match_is_picked()
    {
        var rig = new Rig(TargetOs.Windows, WindowsItems());

        await rig.OpenAsync();

        rig.List.IsCounterparts.Should().BeTrue();
        rig.List.Title.Should().Be("Find Windows packages for 4 Homebrew packages");
        rig.List.ShowsDestinations.Should().BeFalse("each counterpart goes in its original's machines' file");
        rig.List.Rows.Select(r => (r.Label, r.State)).Should().Equal(
            ("firefox", PackageRowState.Ready), ("jq", PackageRowState.NeedsChoice), ("tursodatabase/tap/turso", PackageRowState.NeedsChoice), ("tmux", PackageRowState.NotFound));
        rig.Row("firefox").Main!.Id.Should().Be("Mozilla.Firefox");
        rig.Row("firefox").Why.Should().Be("The same name, and both come from mozilla.org.");
        PackageMatcher.Classify("jq", WingetHits["jq"]).Clear.Should().NotBeNull("a typed list would pick it");
        rig.Row("jq").Main.Should().BeNull("only pairing's match is picked without asking");
        rig.Source.Queries.Should().BeEquivalentTo(["jq", "turso", "tmux"], "the name search is only for what pairing didn't match, by plain name");
        rig.Pairs.Asked.Should().BeEquivalentTo(["firefox", "jq", "tursodatabase/tap/turso", "tmux"]);
        rig.List.Progress.Should().Be("4 packages: 1 ready · 2 need a choice · 1 not found");
        rig.List.Writes.Should().Be("Adds 1 package to configuration.dsc.yaml. 3 more aren't ready.");

        rig.Select("firefox");
        rig.List.SelectedPair.Should().Be("Beside cask \"firefox\" in Brewfile, and linked to it");
        rig.List.SelectedPairDetail.Should().Be("The same name, and both come from mozilla.org.");
        rig.File("configuration.dsc.yaml").Should().Be(WingetEntries("Git.Git"), "nothing is written before a");
        rig.File("hermitcrab.yaml").Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_marked_package_is_never_looked_up_and_is_counted_as_skipped_and_a_hand_written_os_list_counts_the_same()
    {
        var tmux = new SpecItem("tmux", ItemKind.Package) { Backend = PackageBackend.Brew, Os = [TargetOs.MacOS, TargetOs.Linux] };
        var jq = new SpecItem("jq", ItemKind.Package) { Backend = PackageBackend.Brew, Os = [TargetOs.MacOS] };
        var rig = new Rig(TargetOs.Windows, [Brew("firefox", "cask"), Brew("jq", spec: jq), Brew("tmux", spec: tmux)]);

        await rig.OpenAsync();

        rig.List.Rows.Select(r => r.Label).Should().Equal("firefox");
        rig.Pairs.Asked.Should().Equal("firefox");
        rig.Source.Queries.Should().BeEmpty("firefox was paired, and the marked ones aren't searched for either");
        rig.List.Progress.Should().Be("1 package: 1 ready · 2 skipped as marked");
    }

    [TestMethod]
    public async Task One_whose_counterpart_was_found_before_and_is_in_the_repo_is_skipped_as_already_there_with_no_lookup()
    {
        var rig = new Rig(TargetOs.Windows, [Brew("firefox", "cask"), Brew("tmux"), WingetItem("Mozilla.Firefox")], config: WingetEntries("Git.Git", "Mozilla.Firefox"));
        await rig.Actions.CounterpartCache.SaveAsync([(new PackageRef(PackageSourceKind.BrewCask, "firefox"), new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"))]);

        await rig.OpenAsync();

        rig.List.Rows.Select(r => r.Label).Should().Equal("tmux");
        rig.Pairs.Asked.Should().Equal("tmux");
        rig.List.Progress.Should().Be("1 package: 1 not found · 1 already there");
        (await rig.Actions.CounterpartsLeftAsync()).Should().Be(1, "What's next counts the same way");
    }

    [TestMethod]
    public async Task One_pairing_couldnt_look_up_or_a_search_that_failed_is_couldnt_look_and_N_marks_only_the_ones_not_found()
    {
        var rig = new Rig(TargetOs.Windows, [Brew("firefox", "cask"), Brew("htop"), Brew("tmux"), Brew("xz")]);
        rig.Pairs.Offline.Add("htop");
        rig.Source.Failing.Add("xz");

        await rig.OpenAsync();

        rig.Row("htop").State.Should().Be(PackageRowState.CouldNotLook, "offline, nothing found proves nothing");
        rig.Row("xz").State.Should().Be(PackageRowState.CouldNotLook, "a source failed");
        rig.Row("tmux").State.Should().Be(PackageRowState.NotFound);
        rig.List.Rows.Select(r => r.Label).Should().Equal(["firefox", "tmux", "htop", "xz"], "the ones that couldn't be looked up go together at the end");
        rig.Select("htop");
        rig.List.SelectedTitle.Should().Be("Couldn't look for htop's Windows package: ↵ looks again, r all of them.");
        rig.List.Hint.Should().Contain("r look again");

        rig.List.MarkAllNotFound();

        rig.List.Rows.Where(r => r.State == PackageRowState.Marked).Select(r => r.Label).Should().Equal("tmux");
        rig.Row("htop").Marked.Should().BeFalse();
        rig.Row("xz").Marked.Should().BeFalse();
        rig.List.Writes.Should().Be("Adds 1 package to configuration.dsc.yaml. Marks 1 in hermitcrab.yaml. 2 more aren't ready.");

        rig.List.MarkAllNotFound();
        rig.Row("tmux").State.Should().Be(PackageRowState.NotFound, "N again takes them back");

        // One by one, a person can still mark one that couldn't be looked up.
        rig.Select("xz");
        rig.List.ToggleMark();
        rig.Row("xz").State.Should().Be(PackageRowState.Marked);
        rig.List.ToggleMark();

        // ↵ on one looks again for it alone; r for every one left. Back online, they're found or not like the rest.
        rig.Pairs.Offline.Clear();
        rig.Select("htop");
        await rig.List.ChooseAsync();
        rig.Pairs.Asked.Should().Equal(["firefox", "htop", "tmux", "xz", "htop"]);
        rig.Row("htop").State.Should().Be(PackageRowState.NotFound);
        rig.Source.Failing.Clear();
        await rig.List.LookAgainAsync();
        rig.Pairs.Asked.Should().Equal(["firefox", "htop", "tmux", "xz", "htop", "xz"]);
        rig.Row("xz").State.Should().Be(PackageRowState.NotFound);
        rig.List.Hint.Should().NotContain("r look again");

        await rig.List.LookAgainAsync();
        rig.Pairs.Asked.Should().HaveCount(6, "r looks only for the ones that couldn't be looked up, and none are left");
    }

    /// <summary>A row that couldn't be looked up says why on its detail line, as the Add screen's note does; the Log has
    /// each reason in full once per look, not once per row, since offline every row fails for the same one.</summary>
    [TestMethod]
    public async Task A_row_that_couldnt_be_looked_up_says_why_and_the_log_has_each_reason_once_per_look()
    {
        var rig = new Rig(TargetOs.Windows, [Brew("htop"), Brew("tmux"), Brew("xz")]);
        var offline = PairLookup.Failed("WinGet's index didn't download: cdn.winget.microsoft.com didn't answer in time.",
            "WinGet's index didn't download: GET https://cdn.winget.microsoft.com/cache/source2.msix: TaskCanceledException: timed out");
        rig.Pairs.Failures["htop"] = offline;
        rig.Pairs.Failures["xz"] = offline;
        rig.Pairs.Failures["tmux"] = PairLookup.Failed("Tmux.Tmux's manifest didn't download: the CDN answered 404 Not Found.");

        await rig.OpenAsync();

        rig.Select("htop");
        rig.List.SelectedTitle.Should().Be("Couldn't look for htop's Windows package: ↵ looks again, r all of them.");
        rig.List.SelectedDetail.Should().StartWith("WinGet's index didn't download: cdn.winget.microsoft.com didn't answer in time.");
        rig.Select("tmux");
        rig.List.SelectedDetail.Should().StartWith("Tmux.Tmux's manifest didn't download: the CDN answered 404 Not Found.");
        rig.Logged.Should().Equal(
            "Couldn't look up Windows packages: WinGet's index didn't download: GET https://cdn.winget.microsoft.com/cache/source2.msix: TaskCanceledException: timed out",
            "Couldn't look up Windows packages: Tmux.Tmux's manifest didn't download: the CDN answered 404 Not Found.");

        rig.Pairs.Failures.Remove("tmux");
        await rig.List.LookAgainAsync();

        rig.Logged.Should().HaveCount(3, "r is a new look: its one reason is logged once more, for both rows");
        rig.Logged[^1].Should().Contain("TaskCanceledException");
        rig.Select("tmux");
        rig.List.SelectedDetail.Should().NotContain("didn't download", "looked up this time, it has no reason to give");
    }

    [TestMethod]
    public async Task N_never_marks_one_this_OSs_package_manager_wasnt_there_to_search_for_or_a_name_too_short_to_search()
    {
        var rig = new Rig(TargetOs.Windows, [Brew("htop"), Brew("tmux"), Brew("r")]);
        rig.Source.Missing.Add("htop");

        await rig.OpenAsync();
        rig.List.MarkAllNotFound();

        rig.List.Rows.Select(r => (r.Label, r.State)).Should().Equal(
            ("tmux", PackageRowState.Marked), ("htop", PackageRowState.CouldNotLook), ("r", PackageRowState.CouldNotLook));
        rig.Source.Queries.Should().NotContain("r", "too short to search");

        rig.Select("htop");
        rig.List.SelectedTitle.Should().Be("Couldn't look for htop's Windows package: ↵ looks again, r all of them.");
        rig.List.SelectedDetail.Should().Be(Source.MissingMessage, "the source says why, not that the machine is offline");
        rig.Select("r");
        rig.List.SelectedTitle.Should().Be("\"r\" is too short to search for: n marks it by hand.");
        rig.List.SelectedDetail.Should().Be("Too short to search: at least 2 letters.");

        rig.List.ToggleMark();
        rig.Row("r").State.Should().Be(PackageRowState.Marked, "a person can still mark it");
    }

    [TestMethod]
    public async Task Adding_writes_the_ready_ones_and_the_marks_together_leaves_out_a_skipped_one_and_keeps_the_matches()
    {
        var rig = new Rig(TargetOs.Windows, WindowsItems());
        await rig.OpenAsync();
        rig.Select("jq");
        await rig.List.ChooseAsync();
        rig.List.UseChoice();
        rig.Select("tursodatabase/tap/turso");
        rig.List.ToggleSkip();
        rig.Select("tmux");
        rig.List.ToggleMark();
        rig.List.Hint.Should().Contain("a add 2, mark 1");

        await rig.List.AddAsync();

        rig.List.Problem.Should().BeNull();
        rig.Finished.Single().Should().StartWith("Of 4: 2 found, 1 not found. Added 2 packages").And.EndWith("Marked tmux as having no Windows version, in hermitcrab.yaml.");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Mozilla.Firefox", "jqlang.jq");
        var spec = SpecLoader.Parse(rig.File("hermitcrab.yaml")!);
        spec.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        spec.Spec!.Items.Select(i => (i.Id, string.Join(",", i.Os))).Should().Equal(("tmux", "MacOS,Linux"));
        rig.File("configuration.dsc.yaml").Should().NotContain("Turso", "the skipped one is left out");
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"firefox\" # winget: Mozilla.Firefox\nbrew \"jq\" # winget: jqlang.jq\nbrew \"tursodatabase/tap/turso\"\nbrew \"tmux\"\n",
            "each one found is linked to its original; the skipped and marked ones aren't");

        var known = await rig.Actions.CounterpartCache.LoadAsync();
        known.Keys.Should().BeEquivalentTo(["cask:firefox", "formula:jq"]);
    }

    [TestMethod]
    public async Task On_a_mac_a_winget_packages_cask_goes_in_the_brewfile_and_esc_closes_without_writing()
    {
        var rig = new Rig(TargetOs.MacOS, [WingetItem("Mozilla.Firefox"), WingetItem("Microsoft.PowerToys"), WingetItem("Git.Git")],
            config: WingetEntries("Mozilla.Firefox", "Microsoft.PowerToys", "Git.Git"));

        await rig.OpenAsync();

        rig.List.Title.Should().Be("Find macOS packages for 3 WinGet packages");
        rig.List.Rows.Select(r => (r.Label, r.State)).Should().Equal(
            ("Mozilla.Firefox", PackageRowState.Ready), ("Microsoft.PowerToys", PackageRowState.NotFound), ("Git.Git", PackageRowState.NeedsChoice));
        rig.Source.Queries.Should().BeEquivalentTo(["PowerToys", "Git"]);
        rig.List.Writes.Should().Be("Adds 1 package to Brewfile. 2 more aren't ready.");
        rig.Select("Microsoft.PowerToys");
        rig.List.SelectedTitle.Should().Be("Nothing called \"PowerToys\" for macOS: e edits the name, n marks it.");
        rig.List.Hint.Split('\n').Should().AllSatisfy(line => line.Length.Should().BeLessThanOrEqualTo(AddItemViewModel.HintColumns));

        rig.List.Back();

        rig.Finished.Should().Equal([null]);
        rig.File("Brewfile").Should().Be("brew \"git\"\n");
        rig.File("hermitcrab.yaml").Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task With_nothing_left_to_look_for_it_says_why_and_a_adds_nothing()
    {
        var tmux = new SpecItem("tmux", ItemKind.Package) { Backend = PackageBackend.Brew, Os = [TargetOs.MacOS, TargetOs.Linux] };
        var rig = new Rig(TargetOs.Windows, [Brew("tmux", spec: tmux)]);

        await rig.OpenAsync();

        rig.List.Rows.Should().BeEmpty();
        rig.List.Progress.Should().Be("Nothing to look for: 1 skipped as marked.");
        rig.Pairs.Asked.Should().BeEmpty();
        await rig.List.AddAsync();
        rig.Finished.Should().BeEmpty();
        rig.List.Problem.Should().StartWith("Nothing is ready to add or mark");
    }

    /// <summary>A match the repo lists already is linked to its original by a, and nothing is added; x leaves it out.</summary>
    [TestMethod]
    public async Task A_match_the_repo_lists_already_is_linked_by_a_without_adding_it_again()
    {
        var rig = new Rig(TargetOs.Windows, [Brew("firefox", "cask"), Brew("tmux"), WingetItem("Mozilla.Firefox")], config: WingetEntries("Git.Git", "Mozilla.Firefox"));

        await rig.OpenAsync();

        rig.Row("firefox").State.Should().Be(PackageRowState.AlreadyListed);
        rig.Row("firefox").StateText.Should().Be("already listed, links");
        rig.Select("firefox");
        rig.List.SelectedTitle.Should().Be("Mozilla.Firefox is already in configuration.dsc.yaml: a links it to cask \"firefox\".");
        rig.List.Writes.Should().Be("Links 1 the repo lists already. 1 more isn't ready.");
        rig.List.Hint.Should().Contain("a add 0, link 1");

        rig.List.ToggleSkip();
        rig.List.Writes.Should().Be("Nothing is ready to add yet. 1 more isn't ready.", "a skipped row isn't linked");
        rig.List.ToggleSkip();

        await rig.List.AddAsync();

        rig.List.Problem.Should().BeNull();
        rig.Finished.Single().Should().EndWith("Linked cask \"firefox\" in Brewfile to Mozilla.Firefox, so the two show as one.");
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"firefox\" # winget: Mozilla.Firefox\nbrew \"tmux\"\n");
        rig.File("configuration.dsc.yaml").Should().Be(WingetEntries("Git.Git", "Mozilla.Firefox"), "nothing is added again");
    }

    /// <summary>An App Store app the repo lists can't be linked, so a remembers it, even when that's all there is to do.</summary>
    [TestMethod]
    public async Task A_listed_app_store_app_picked_for_a_row_is_remembered_by_a_with_nothing_else_to_add()
    {
        var listed = new CatalogItem(new SpecItem("Slack for Desktop", ItemKind.Package) { Backend = PackageBackend.Brew },
            new NativeEntry("Slack for Desktop") { Subtype = "mas", AppStoreId = 803453959 });
        var rig = new Rig(TargetOs.MacOS, [WingetItem("SlackTechnologies.Slack"), listed], config: WingetEntries("SlackTechnologies.Slack"));
        var brewfile = rig.File("Brewfile");
        await rig.OpenAsync();
        rig.Select("SlackTechnologies.Slack");
        await rig.List.ChooseAsync();
        rig.List.UseChoice();

        rig.Row("SlackTechnologies.Slack").State.Should().Be(PackageRowState.AlreadyListed);
        rig.List.SelectedTitle.Should().Be("Slack for Desktop is already in Brewfile: a remembers it as SlackTechnologies.Slack's macOS version.");
        rig.List.Writes.Should().Be("Remembers 1 the repo lists already.");
        rig.List.Hint.Should().Contain("a remember 1");

        var cache = rig.Actions.CounterpartCache.CachePath;
        rig.Transport.FailWrite = path => path == cache;
        await rig.List.AddAsync();
        rig.List.Problem.Should().Be($"Couldn't remember 1 the repo lists already: {cache} can't be written.");
        rig.Finished.Should().BeEmpty();

        rig.Transport.FailWrite = null;
        await rig.List.AddAsync();

        rig.List.Problem.Should().BeNull();
        rig.Finished.Single().Should().EndWith("Remembered 1 the repo lists already.");
        (await rig.Actions.CounterpartsLeftAsync()).Should().Be(0);
        rig.File("Brewfile").Should().Be(brewfile);
    }

    /// <summary>With something else to add, the packages still go in when the cache can't be written, and the summary says
    /// what wasn't remembered.</summary>
    [TestMethod]
    public async Task Adding_one_and_remembering_another_says_so_when_only_the_remembering_failed()
    {
        var listed = new CatalogItem(new SpecItem("Slack for Desktop", ItemKind.Package) { Backend = PackageBackend.Brew },
            new NativeEntry("Slack for Desktop") { Subtype = "mas", AppStoreId = 803453959 });
        var rig = new Rig(TargetOs.MacOS, [WingetItem("Mozilla.Firefox"), WingetItem("SlackTechnologies.Slack"), listed],
            config: WingetEntries("Mozilla.Firefox", "SlackTechnologies.Slack"));
        await rig.OpenAsync();
        rig.Select("SlackTechnologies.Slack");
        await rig.List.ChooseAsync();
        rig.List.UseChoice();
        rig.List.Rows.Select(r => (r.Label, r.State)).Should().BeEquivalentTo([("Mozilla.Firefox", PackageRowState.Ready), ("SlackTechnologies.Slack", PackageRowState.AlreadyListed)]);
        var cache = rig.Actions.CounterpartCache.CachePath;
        rig.Transport.FailWrite = path => path == cache;

        await rig.List.AddAsync();

        rig.List.Problem.Should().BeNull("the package was added");
        rig.File("Brewfile").Should().Contain("cask \"firefox\" # winget: Mozilla.Firefox");
        rig.Finished.Single().Should().Contain("Added cask \"firefox\"").And.EndWith($" Couldn't remember 1 the repo lists already: {cache} can't be written.");
    }
}
