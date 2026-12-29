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

/// <summary>The Add screen offering a package's other OS's package (<see cref="PairOffer"/>): on one package's form and
/// on a list's rows, the same on a Mac and on Windows, off until turned on, and written in the same call as the package.</summary>
[TestClass]
public sealed class AddItemPairTests
{
    /// <summary>Pairing from a table; a package whose answer the test holds waits until it's let through.</summary>
    private sealed class Pairs(Dictionary<string, PackagePair> table) : IPackagePairs
    {
        public List<PackageRef> Asked { get; } = [];

        public Dictionary<string, TaskCompletionSource> Held { get; } = [];

        public int Warmed { get; private set; }

        /// <summary>Ids whose lookup throws, as a broken pairing would.</summary>
        public HashSet<string> Throws { get; } = [];

        public Task WarmAsync(CancellationToken ct = default)
        {
            Warmed++;
            return Task.CompletedTask;
        }

        public async Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default)
        {
            Asked.Add(package);
            if (Throws.Contains(package.Id))
            {
                throw new InvalidOperationException("the index went away");
            }

            if (Held.GetValueOrDefault(package.Id) is { } gate)
            {
                await gate.Task.WaitAsync(ct);
            }

            return table.GetValueOrDefault(package.Id);
        }
    }

    /// <summary>A source that answers each query from a table.</summary>
    private sealed class Source(string name, Dictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []));
    }

    private static PackageHit Cask(string id, string name) => new(new PackageRef(PackageSourceKind.BrewCask, id), name);

    private static PackageHit Formula(string id) => new(new PackageRef(PackageSourceKind.BrewFormula, id), id);

    private static PackageHit Winget(string id, string name) => new(new PackageRef(PackageSourceKind.Winget, id) { Channel = "winget" }, name);

    private static readonly PackageHit Firefox = Cask("firefox", "Firefox");
    private static readonly PackageHit Chrome = Cask("google-chrome", "Google Chrome");
    private static readonly PackageHit MozillaFirefox = Winget("Mozilla.Firefox", "Mozilla Firefox");

    private static readonly Dictionary<string, PackageHit[]> Brew = new()
    {
        ["firefox"] = [Firefox],
        ["jq"] = [Formula("jq")],
        ["chrome"] = [Chrome, Formula("chrome-cli")],
        ["docker"] = [Formula("docker")],
        ["docker-desktop"] = [Cask("docker-desktop", "Docker Desktop")],
    };

    private static readonly Dictionary<string, PackageHit[]> Mise = new() { ["usage"] = [new(new PackageRef(PackageSourceKind.Mise, "usage"), "usage")] };

    private static readonly Dictionary<string, PackageHit[]> WingetTable = new()
    {
        ["mozilla.firefox"] = [MozillaFirefox], ["firefox"] = [MozillaFirefox],
        ["docker.dockerdesktop"] = [Winget("Docker.DockerDesktop", "Docker Desktop")], ["docker.dockercli"] = [Winget("Docker.DockerCLI", "Docker CLI")],
    };

    private static Dictionary<string, PackagePair> Table() => new()
    {
        ["firefox"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"), "Mozilla Firefox")
        {
            Publisher = "Mozilla", Homepage = "https://www.mozilla.org/firefox/", Version = "128.0", Why = "The same name, and both come from mozilla.org.",
        },
        ["jq"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "jqlang.jq"), "jq") { Publisher = "jqlang", Why = "The same name, and both come from github.com/jqlang/jq." },
        ["google-chrome"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Google.Chrome"), "Google Chrome") { Why = "The same name, and both come from google.com." },
        ["usage"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "jdx.usage"), "usage") { Why = "never asked: a mise tool is the same everywhere" },
        ["Mozilla.Firefox"] = new PackagePair(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Firefox")
        {
            Homepage = "https://www.mozilla.org/firefox/", Version = "128.0", Why = "The same name, and both come from mozilla.org.",
        },

        // Two packages on one OS that both pair with one on the other.
        ["docker"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Docker.DockerDesktop"), "Docker Desktop") { Why = "Both come from docker.com." },
        ["docker-desktop"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Docker.DockerDesktop"), "Docker Desktop") { Why = "Both come from docker.com." },
        ["Docker.DockerDesktop"] = new PackagePair(new PackageRef(PackageSourceKind.BrewCask, "docker-desktop"), "Docker Desktop") { Why = "Both come from docker.com." },
        ["Docker.DockerCLI"] = new PackagePair(new PackageRef(PackageSourceKind.BrewCask, "docker-desktop"), "Docker Desktop") { Why = "Both come from docker.com." },
    };

    private sealed class Rig
    {
        public Rig(TargetOs os = TargetOs.MacOS, string? profile = null, IReadOnlyList<string>? profiles = null, IReadOnlyList<CatalogItem>? items = null, bool winget = false)
        {
            Os = os;
            Transport = new FakeTransport();
            Transport.Target = Transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
            Transport.WithFile(Path("hermitcrab.yaml"), "items: []\n").WithFile(Path("Brewfile"), "brew \"git\"\n")
                .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
                .WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");
            if (winget)
            {
                Transport.WithFile(Path("configuration.dsc.yaml"), "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n");
            }

            var context = new CheckContext(Transport, Transport.Target, "/repo", new FleetState("t")) { Profile = profile };
            var workspace = new Workspace(context, items ?? [], []) { RepoProfiles = profiles ?? [] };
            Sources = os == TargetOs.Windows ? [new Source("WinGet", WingetTable)] : [new Source("Homebrew", Brew), new Source("mise", Mise)];
            Form = new AddItemViewModel(new RepoActions(workspace), Finished.Add, () => new PackageSearch(Sources, workspace.Items), _ => Pairs)
            {
                SearchDelay = TimeSpan.Zero,
            };
            Form.Kind = Form.Kinds.Single(k => k.Kind == ItemKind.Package);
        }

        public TargetOs Os { get; }

        public FakeTransport Transport { get; }

        public IReadOnlyList<IPackageSource> Sources { get; }

        public Pairs Pairs { get; } = new(Table());

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public PackageListViewModel List => Form.List!;

        public string Path(string file) => Os == TargetOs.Windows ? $"/repo\\{file}" : $"/repo/{file}";

        public string? File(string name) => Transport.Files.GetValueOrDefault(Path(name));

        /// <summary>Search for <paramref name="query"/> and pick <paramref name="id"/>, without waiting for its pair.</summary>
        public async Task PickAsync(string query, string id)
        {
            Form.SearchPackages();
            await Form.SearchAsync(query);
            Form.SelectedResult = Form.PackageResults.Single(h => h.Id == id);
            await Form.UseResultAsync();
        }

        public async Task<PackageListViewModel> ReviewAsync(string text)
        {
            Form.OpenList(text);
            await List.FindAsync();
            await List.PairsFound;
            return List;
        }

        public PackageListRow Row(string name) => List.Rows.Single(r => r.Name == name);
    }

    [TestMethod]
    public async Task The_form_never_waits_for_the_pair_which_shows_when_it_arrives_and_is_off()
    {
        var rig = new Rig();
        var gate = rig.Pairs.Held["firefox"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await rig.PickAsync("firefox", "firefox");

        rig.Pairs.Warmed.Should().Be(1, "pairing starts loading with the search");
        rig.Form.HasPackage.Should().BeTrue("the form is ready while the lookup goes on");
        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.ShowsPair.Should().BeFalse();
        gate.SetResult();
        await rig.Form.Pairing;

        rig.Form.ShowsPair.Should().BeTrue();
        rig.Form.PairOn.Should().BeFalse("off until the person turns it on");
        rig.Form.PairHeading.Should().Be("Also for Windows: Mozilla Firefox (Mozilla.Firefox) · WinGet · 128.0");
        rig.Form.PairDetail.Should().Be("by Mozilla · www.mozilla.org/firefox");
        rig.Form.PairReason.Should().Be("The same name, and both come from mozilla.org.");
        rig.Form.PackageWrites.Should().Be("Writes cask \"firefox\" to Brewfile.");

        await rig.Form.AddAsync();

        rig.Finished.Single().Should().Be("Added cask \"firefox\" to Brewfile. It shows as missing until f installs it.");
        rig.File("configuration.dsc.yaml").Should().BeNull("a pair left off writes nothing");
    }

    [TestMethod]
    public async Task Turned_on_the_pair_is_written_with_the_package_in_one_call_with_its_note_and_stage_and_both_are_named()
    {
        var rig = new Rig();
        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;
        rig.Form.Note = "Browser";
        rig.Form.Stage = "20";

        rig.Form.Focus = AddItemField.Package;
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Pair, "the pair is the next stop after the package");
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.Hint.Should().Be("space or ←→ add it too · tab move · ↵ add · esc cancel");
        rig.Form.MoveChoice(1);

        rig.Form.PairOn.Should().BeTrue();
        rig.Form.Hint.Should().Be("space or ←→ leave it out · tab move · ↵ add · esc cancel");
        rig.Form.PackageWrites.Should().Be("Writes cask \"firefox\" to Brewfile and Mozilla.Firefox (from winget) to configuration.dsc.yaml, each with the note and stage in hermitcrab.yaml. Links them (# winget: Mozilla.Firefox).");
        rig.Form.Focus = AddItemField.Note;
        rig.Form.Hint.Should().Be("↵ add to Brewfile and configuration.dsc.yaml\n/ search again · tab move · esc cancel", "both files are too long for one line with the rest");

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Single().Should().StartWith("Added 2 packages: cask \"firefox\" to Brewfile; Mozilla.Firefox (from winget) to configuration.dsc.yaml, with 2 notes and 2 stages in hermitcrab.yaml.")
            .And.EndWith("firefox shows as missing until f installs it. Mozilla.Firefox is for Windows, so nothing installs it here. "
                + "Linked cask \"firefox\" in Brewfile to Mozilla.Firefox, so the two show as one.");
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"firefox\" # winget: Mozilla.Firefox\n");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
        SpecLoader.Parse(rig.File("hermitcrab.yaml")!).Spec!.Items.Select(i => (i.Id, i.Stage, i.Note)).Should().Equal(("firefox", 20, "Browser"), ("Mozilla.Firefox", 20, "Browser"));
    }

    [TestMethod]
    public async Task A_refused_pair_stops_the_package_too_and_nothing_is_written()
    {
        // The configuration can't be read back as one, so its writer refuses: the cask must not go in alone.
        var rig = new Rig(winget: true);
        rig.Transport.WithFile(rig.Path("configuration.dsc.yaml"), "properties: [not, a, configuration\n");
        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;
        rig.Form.TogglePair();
        var before = rig.Transport.Files.ToDictionary(f => f.Key, f => f.Value);

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().NotBeNull();
        rig.Finished.Should().BeEmpty();
        rig.Transport.Files.Should().BeEquivalentTo(before);
    }

    [TestMethod]
    public async Task With_no_pair_nothing_shows_and_the_form_is_as_it_was()
    {
        var rig = new Rig();
        await rig.PickAsync("chrome", "chrome-cli");
        await rig.Form.Pairing;

        rig.Pairs.Asked.Select(p => p.Id).Should().Equal("chrome-cli");
        rig.Form.ShowsPair.Should().BeFalse();
        rig.Form.Focus = AddItemField.Package;
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Note);
    }

    [TestMethod]
    public async Task A_pair_that_arrives_after_another_package_was_picked_is_dropped()
    {
        var rig = new Rig();
        var gate = rig.Pairs.Held["firefox"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await rig.PickAsync("firefox", "firefox");
        var late = rig.Form.Pairing;

        await rig.PickAsync("jq", "jq");
        await rig.Form.Pairing;
        gate.SetResult();
        await late;

        rig.Form.PairHeading.Should().Be("Also for Windows: jq (jqlang.jq) · WinGet");
        rig.Form.PairDetail.Should().Be("by jqlang");
    }

    [TestMethod]
    public async Task A_pair_the_repo_lists_already_is_not_offered()
    {
        var listed = new CatalogItem(new SpecItem("Mozilla.Firefox", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Mozilla.Firefox"));
        var rig = new Rig(items: [listed], winget: true);

        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;

        rig.Pairs.Asked.Should().ContainSingle();
        rig.Form.ShowsPair.Should().BeFalse();
    }

    /// <summary>A new repo, as a Mac drafts one: a profile, a Brewfile and no WinGet configuration. For starts on this
    /// machine's profile, and the pair can be turned on straight away: it goes in that profile's configuration, so only
    /// work machines get it, and no shared configuration is written.</summary>
    [TestMethod]
    public async Task In_a_new_repo_a_profiles_pair_can_be_turned_on_and_goes_in_that_profiles_file_only()
    {
        var rig = new Rig(profile: "work", profiles: ["work"]);
        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;

        (rig.Form.Destination!.Value as PackageDestination)!.File.Should().Be("Brewfile.work", "For keeps its default");
        rig.Form.PairBlocked.Should().BeFalse();
        rig.Form.TogglePair();
        rig.Form.PairOn.Should().BeTrue();
        rig.Form.PackageWrites.Should().Be("Writes cask \"firefox\" to Brewfile.work and Mozilla.Firefox (from winget) to configuration.work.dsc.yaml. Links them (# winget: Mozilla.Firefox).");
        rig.Form.Hint.Should().Be("↵ add to Brewfile.work and configuration.work.dsc.yaml\n/ search again · tab move · esc cancel", "too long for one line, it breaks between keys");

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Single().Should().Be("Added 2 packages: cask \"firefox\" to Brewfile.work; Mozilla.Firefox (from winget) to configuration.work.dsc.yaml. "
            + "firefox shows as missing until f installs it. Mozilla.Firefox is for work machines on Windows, so nothing installs it here. "
            + "Linked cask \"firefox\" in Brewfile.work to Mozilla.Firefox, so the two show as one.");
        WingetConfigurationParser.Parse(rig.File("configuration.work.dsc.yaml")!).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
        rig.File("configuration.dsc.yaml").Should().BeNull("a shared configuration would give it to every machine");
        rig.File(".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl").Should().Contain("{{ if stat (joinPath .chezmoi.sourceDir \"configuration.dsc.yaml\") -}}",
            "the new script, which runs the shared configuration only when the repo has it");
    }

    /// <summary>The same on Windows, where a drafted repo has no Brewfile: the cask goes in the profile's Brewfile.</summary>
    [TestMethod]
    public async Task On_windows_in_a_new_repo_a_profiles_cask_goes_in_that_profiles_brewfile()
    {
        var rig = new Rig(TargetOs.Windows, profile: "standard", profiles: ["standard"], winget: true);
        await rig.Transport.DeleteFileAsync(rig.Path("Brewfile"));
        await rig.PickAsync("firefox", "Mozilla.Firefox");
        await rig.Form.Pairing;

        rig.Form.Hint.Should().Be("↵ add to configuration.standard.dsc.yaml\n/ search again · tab move · esc cancel", "as reported at 110 columns, cut off on one line");
        rig.Form.PairBlocked.Should().BeFalse();
        rig.Form.TogglePair();
        rig.Form.PackageWrites.Should().Be("Writes Mozilla.Firefox (from winget) to configuration.standard.dsc.yaml and cask \"firefox\" to Brewfile.standard. Links them (# winget: Mozilla.Firefox).");

        await rig.Form.AddAsync();

        rig.Finished.Single().Should().Contain("firefox is for standard machines on macOS, so nothing installs it here.")
            .And.EndWith("Linked cask \"firefox\" in Brewfile.standard to Mozilla.Firefox, so the two show as one.");
        rig.File("Brewfile.standard").Should().Be("cask \"firefox\" # winget: Mozilla.Firefox\n");
        rig.File("Brewfile").Should().BeNull();
    }

    /// <summary>A short hint stays on one line.</summary>
    [TestMethod]
    public async Task A_short_hint_stays_on_one_line()
    {
        var rig = new Rig();
        await rig.PickAsync("firefox", "firefox");

        rig.Form.Hint.Should().Be("↵ add to Brewfile · / search again · tab move · esc cancel");
    }

    /// <summary>For picks the pair's file too, and beside an install script drafted before a profile's file could go
    /// without the shared one, a profile's pair says why it can't go in and can't be turned on; choosing every machine
    /// puts it in the shared configuration.</summary>
    [TestMethod]
    public async Task For_picks_the_pairs_file_and_beside_an_older_install_script_a_profile_file_with_no_shared_one_is_a_reason()
    {
        var rig = new Rig(profile: "work", profiles: ["work"]);
        rig.Transport.WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", HermitCrab.Engine.Tests.Setup.OlderPackageScripts.Winget);
        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;

        (rig.Form.Destination!.Value as PackageDestination)!.File.Should().Be("Brewfile.work");
        rig.Form.ShowsPair.Should().BeTrue();
        rig.Form.PairBlocked.Should().BeTrue();
        rig.Form.PairReason.Should().Be("Mozilla.Firefox can't go in configuration.work.dsc.yaml yet: the repo has no configuration.dsc.yaml, which its install script reads first. Choose every machine to add both.");
        rig.Form.TogglePair();
        rig.Form.PairOn.Should().BeFalse();
        rig.Form.Focus = AddItemField.Destination;
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Note, "a pair that can't go in isn't a stop");

        rig.Form.Focus = AddItemField.Destination;
        rig.Form.MoveChoice(-1);
        await rig.Form.Pairing;

        rig.Form.PairBlocked.Should().BeFalse();
        rig.Form.TogglePair();
        rig.Form.PackageWrites.Should().Be("Writes cask \"firefox\" to Brewfile and Mozilla.Firefox (from winget) to configuration.dsc.yaml. Links them (# winget: Mozilla.Firefox).");
        rig.Form.MoveChoice(1);
        await rig.Form.Pairing;
        rig.Form.PairOn.Should().BeFalse("back on work's file it can't go in, so it's off again");
    }

    [TestMethod]
    public async Task A_profiles_pair_goes_in_that_profiles_configuration()
    {
        var rig = new Rig(profile: "work", profiles: ["work"], winget: true);
        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;
        rig.Form.TogglePair();

        rig.Form.PackageWrites.Should().Be("Writes cask \"firefox\" to Brewfile.work and Mozilla.Firefox (from winget) to configuration.work.dsc.yaml. Links them (# winget: Mozilla.Firefox).");
        await rig.Form.AddAsync();

        rig.Finished.Single().Should().Contain("Mozilla.Firefox is for work machines on Windows, so nothing installs it here.")
            .And.EndWith("Linked cask \"firefox\" in Brewfile.work to Mozilla.Firefox, so the two show as one.");
        WingetConfigurationParser.Parse(rig.File("configuration.work.dsc.yaml")!).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
    }

    /// <summary>The same both ways: on Windows the WinGet package offers the cask, with the same wording, and it's written
    /// to the Brewfile though Homebrew isn't here.</summary>
    [TestMethod]
    public async Task On_windows_a_winget_package_offers_its_cask_the_same_way()
    {
        var rig = new Rig(TargetOs.Windows, winget: true);
        await rig.PickAsync("firefox", "Mozilla.Firefox");
        await rig.Form.Pairing;

        rig.Form.PairHeading.Should().Be("Also for macOS: firefox · Homebrew cask · 128.0");
        rig.Form.PairDetail.Should().Be("www.mozilla.org/firefox", "Homebrew doesn't say who publishes");
        rig.Form.PairOn.Should().BeFalse();
        rig.Form.TogglePair();
        rig.Form.PackageWrites.Should().Be("Writes Mozilla.Firefox (from winget) to configuration.dsc.yaml and cask \"firefox\" to Brewfile. Links them (# winget: Mozilla.Firefox).");

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Single().Should().Be("Added 2 packages: Mozilla.Firefox (from winget) to configuration.dsc.yaml; cask \"firefox\" to Brewfile. "
            + "Mozilla.Firefox shows as missing until f installs it. firefox is for macOS, so nothing installs it here. "
            + "Linked cask \"firefox\" in Brewfile to Mozilla.Firefox, so the two show as one.");
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"firefox\" # winget: Mozilla.Firefox\n");
    }

    [TestMethod]
    public async Task A_lookup_that_fails_is_no_pair_on_the_form_or_a_list_never_an_error()
    {
        var rig = new Rig();
        rig.Pairs.Throws.Add("firefox");

        await rig.PickAsync("firefox", "firefox");
        await rig.Form.Pairing;
        var list = await rig.ReviewAsync("firefox, jq");

        rig.Form.Problem.Should().BeNull();
        rig.Row("firefox").Pair.Should().BeNull();
        rig.Row("jq").Pair.Should().NotBeNull("the other rows' lookups go on");
        list.Problem.Should().BeNull();
    }

    [TestMethod]
    public async Task A_lists_rows_show_their_pairs_off_and_a_name_that_needs_a_choice_gets_one_once_its_made()
    {
        var rig = new Rig();
        var list = await rig.ReviewAsync("firefox, jq, chrome, usage");

        rig.Row("firefox").Should().BeEquivalentTo(new { State = PackageRowState.Ready, StateText = "ready, pair off", MatchText = "firefox", PairOn = false });
        rig.Row("firefox").Pair!.Hit.Id.Should().Be("Mozilla.Firefox");
        rig.Row("chrome").Pair.Should().BeNull();
        rig.Row("usage").Pair.Should().BeNull();
        rig.Pairs.Asked.Select(p => p.Id).Should().BeEquivalentTo(["firefox", "jq"], "a mise tool and an open choice aren't looked up");
        list.Hint.Should().Be("↑↓ move · ↵ choose · e edit · x skip · p pair · P all pairs\na add 3 · esc back", "two lines, broken between keys");
        list.SelectedRow = rig.Row("firefox");
        list.SelectedPair.Should().Be("[ ] Also for Windows: Mozilla Firefox (Mozilla.Firefox) · WinGet · 128.0");
        list.SelectedPairDetail.Should().Be("by Mozilla · www.mozilla.org/firefox");
        list.SelectedPairReason.Should().Be("The same name, and both come from mozilla.org.");

        list.SelectedRow = rig.Row("chrome");
        await list.ChooseAsync();
        list.SelectedChoice = Chrome;
        list.UseChoice();
        await list.PairsFound;

        rig.Row("chrome").Pair!.Hit.Id.Should().Be("Google.Chrome");
    }

    [TestMethod]
    public async Task P_turns_one_rows_pair_on_and_shift_p_every_one_shown_and_a_adds_them_with_their_packages()
    {
        var rig = new Rig();
        var list = await rig.ReviewAsync("firefox, jq, usage");

        list.SelectedRow = rig.Row("firefox");
        list.TogglePair();
        rig.Row("firefox").Should().BeEquivalentTo(new { StateText = "ready + pair", MatchText = "firefox + Mozilla.Firefox", SourceText = "Homebrew cask + WinGet" });
        list.SelectedPair.Should().StartWith("[x] ");
        rig.Row("jq").PairOn.Should().BeFalse();

        list.ToggleAllPairs();
        list.Rows.Where(r => r.Pair is not null).Should().OnlyContain(r => r.PairOn);
        list.ToggleAllPairs();
        list.Rows.Should().OnlyContain(r => !r.PairOn, "all on already, so P turns them all off");
        list.ToggleAllPairs();
        list.Writes.Should().Be("Adds 5 packages to Brewfile and configuration.dsc.yaml and mise's config.");

        await list.AddAsync();

        rig.Finished.Single().Should().StartWith("Added 5 packages: cask \"firefox\", brew \"jq\" to Brewfile; Mozilla.Firefox (from winget), jqlang.jq (from winget) to configuration.dsc.yaml; usage = \"latest\" to mise's config.")
            .And.Contain("Mozilla.Firefox and jqlang.jq are for Windows, so nothing installs them here.")
            .And.EndWith("Linked cask \"firefox\" in Brewfile to Mozilla.Firefox; brew \"jq\" in Brewfile to jqlang.jq, so each pair shows as one.");
        rig.File("Brewfile").Should().Contain("cask \"firefox\" # winget: Mozilla.Firefox").And.Contain("brew \"jq\" # winget: jqlang.jq");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Mozilla.Firefox", "jqlang.jq");
    }

    /// <summary>A new repo's list: p and P show, and the pair goes in the profile's file, which Writes names.</summary>
    [TestMethod]
    public async Task In_a_new_repo_a_lists_pairs_show_p_and_go_in_the_profiles_file()
    {
        var rig = new Rig(profile: "work", profiles: ["work"]);
        var list = await rig.ReviewAsync("firefox");

        list.Hint.Should().StartWith("↑↓ move · ↵ choose · e edit · x skip · p pair · P all pairs\n");
        rig.Row("firefox").StateText.Should().Be("ready, pair off");
        list.SelectedRow = rig.Row("firefox");
        list.SelectedPairBlocked.Should().BeFalse();
        list.TogglePair();
        rig.Row("firefox").StateText.Should().Be("ready + pair");
        list.Writes.Should().Be("Adds 2 packages to Brewfile.work and configuration.work.dsc.yaml.");

        await list.AddAsync();

        rig.Finished.Single().Should().Contain("Mozilla.Firefox is for work machines on Windows, so nothing installs it here.")
            .And.EndWith("Linked cask \"firefox\" in Brewfile.work to Mozilla.Firefox, so the two show as one.");
        WingetConfigurationParser.Parse(rig.File("configuration.work.dsc.yaml")!).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
        rig.File("configuration.dsc.yaml").Should().BeNull();
    }

    [TestMethod]
    public async Task In_a_list_beside_an_older_install_script_a_pair_whose_profile_file_cant_go_in_says_why_and_is_left_off_by_p_and_shift_p()
    {
        var rig = new Rig(profile: "work", profiles: ["work"]);
        rig.Transport.WithFile("/repo/.chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", HermitCrab.Engine.Tests.Setup.OlderPackageScripts.Winget);
        var list = await rig.ReviewAsync("firefox");
        list.SelectedRow = rig.Row("firefox");

        list.SelectedPairBlocked.Should().BeTrue();
        list.SelectedPairReason.Should().Be("Mozilla.Firefox can't go in configuration.work.dsc.yaml yet: the repo has no configuration.dsc.yaml, which its install script reads first. Choose every machine to add both.");
        rig.Row("firefox").StateText.Should().Be("ready");
        list.TogglePair();
        list.ToggleAllPairs();
        rig.Row("firefox").PairOn.Should().BeFalse();

        list.MoveDestination(-1);
        list.ToggleAllPairs();
        rig.Row("firefox").PairOn.Should().BeTrue("on every machine it goes in the shared configuration");
        list.MoveDestination(1);
        rig.Row("firefox").PairOn.Should().BeFalse("back on work's file it can't go in");
        list.MoveDestination(-1);
        list.ToggleAllPairs();
        await list.AddAsync();

        rig.File("Brewfile").Should().EndWith("cask \"firefox\" # winget: Mozilla.Firefox\n");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
    }

    /// <summary>Two names whose packages differ but pair with the same one: P turns both pairs on, both names are added,
    /// and the shared pair is written once, with the first. Only a repeated main package makes a row a repeat.</summary>
    [TestMethod]
    public async Task Two_rows_with_the_same_pair_are_both_added_and_the_pair_is_written_once_with_the_first()
    {
        var rig = new Rig(winget: true);
        var list = await rig.ReviewAsync("docker, docker-desktop");

        list.ToggleAllPairs();

        rig.Row("docker").Should().BeEquivalentTo(new { State = PackageRowState.Ready, StateText = "ready + pair", MatchText = "docker + Docker.DockerDesktop" });
        rig.Row("docker-desktop").Should().BeEquivalentTo(new
        {
            State = PackageRowState.Ready, StateText = "ready, pair with docker", MatchText = "docker-desktop", PairOn = true, PairWith = "docker",
        });
        list.SelectedRow = rig.Row("docker-desktop");
        list.SelectedTitle.Should().StartWith("Docker Desktop (docker-desktop)");
        list.SelectedPair.Should().StartWith("[x] ");
        list.SelectedPairReason.Should().Be("\"docker\" adds Docker.DockerDesktop already; it's written once.");
        list.Progress.Should().Be("2 names: 2 ready");
        list.Hint.Should().EndWith("a add 2 · esc back");
        list.Writes.Should().Be("Adds 3 packages to Brewfile and configuration.dsc.yaml.");

        await list.AddAsync();

        list.Problem.Should().BeNull("the pair isn't handed over twice, which AddPackagesAsync refuses");
        rig.Finished.Single().Should().StartWith("Added 3 packages: ");
        rig.File("Brewfile").Should().Be("brew \"git\"\nbrew \"docker\" # winget: Docker.DockerDesktop\ncask \"docker-desktop\"\n", "a link is one to one, so only the first row is linked to the pair");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Docker.DockerDesktop");
    }

    [TestMethod]
    public async Task When_the_first_row_with_a_pair_is_left_out_or_its_pair_is_off_the_next_row_writes_the_pair()
    {
        var rig = new Rig(winget: true);
        var list = await rig.ReviewAsync("docker, docker-desktop");
        list.ToggleAllPairs();

        list.SelectedRow = rig.Row("docker");
        list.TogglePair();
        rig.Row("docker-desktop").Should().BeEquivalentTo(new { StateText = "ready + pair", MatchText = "docker-desktop + Docker.DockerDesktop", PairWith = (string?)null });
        list.TogglePair();
        rig.Row("docker-desktop").PairWith.Should().Be("docker");

        list.ToggleSkip();
        rig.Row("docker").State.Should().Be(PackageRowState.Skipped);
        rig.Row("docker-desktop").Should().BeEquivalentTo(new { StateText = "ready + pair", MatchText = "docker-desktop + Docker.DockerDesktop", PairWith = (string?)null });
        list.Writes.Should().Be("Adds 2 packages to Brewfile and configuration.dsc.yaml.");

        await list.AddAsync();

        list.Problem.Should().BeNull();
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"docker-desktop\" # winget: Docker.DockerDesktop\n");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Docker.DockerDesktop");
    }

    [TestMethod]
    public async Task On_windows_two_winget_rows_with_the_same_cask_are_both_added_and_the_cask_is_written_once()
    {
        var rig = new Rig(TargetOs.Windows, winget: true);
        var list = await rig.ReviewAsync("Docker.DockerDesktop, Docker.DockerCLI");

        list.ToggleAllPairs();

        rig.Row("Docker.DockerCLI").Should().BeEquivalentTo(new { State = PackageRowState.Ready, StateText = "ready, pair with Docker.DockerDesktop", MatchText = "Docker.DockerCLI" });
        list.Writes.Should().Be("Adds 3 packages to configuration.dsc.yaml and Brewfile.");

        await list.AddAsync();

        list.Problem.Should().BeNull();
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"docker-desktop\" # winget: Docker.DockerDesktop\n");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Docker.DockerDesktop", "Docker.DockerCLI");
    }

    [TestMethod]
    public async Task On_windows_a_lists_winget_rows_offer_their_casks_the_same_way()
    {
        var rig = new Rig(TargetOs.Windows, winget: true);
        var list = await rig.ReviewAsync("Mozilla.Firefox");
        list.SelectedRow = rig.Row("Mozilla.Firefox");

        rig.Row("Mozilla.Firefox").StateText.Should().Be("ready, pair off");
        list.SelectedPair.Should().Be("[ ] Also for macOS: firefox · Homebrew cask · 128.0");
        list.TogglePair();
        await list.AddAsync();

        list.Problem.Should().BeNull();
        rig.Finished.Single().Should().Contain("firefox is for macOS, so nothing installs it here.")
            .And.EndWith("Linked cask \"firefox\" in Brewfile to Mozilla.Firefox, so the two show as one.");
        rig.File("Brewfile").Should().Be("brew \"git\"\ncask \"firefox\" # winget: Mozilla.Firefox\n");
    }
}
