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
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>The Add screen opened for another OS's package (<see cref="AddItemViewModel.FindCounterpartAsync"/>): what
/// pairing finds is on the form, picked, for the same machines' file; with none, or offline, the search opens with the
/// plain name typed in, and <c>^n</c> marks it as having none. The same on Windows and on a Mac.</summary>
[TestClass]
public sealed class AddItemCounterpartTests
{
    /// <summary>Pairing from a table, counting what it's asked; an id in <see cref="Offline"/> couldn't be looked up, and
    /// one in <see cref="Held"/> waits until it's let through.</summary>
    private sealed class Pairs(Dictionary<string, PackagePair> table) : IPackagePairs
    {
        public List<PackageRef> Asked { get; } = [];

        public HashSet<string> Offline { get; } = [];

        /// <summary>What a lookup that couldn't look says, by id.</summary>
        public Dictionary<string, PairLookup> Failures { get; } = [];

        public Dictionary<string, TaskCompletionSource> Held { get; } = [];

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public async Task<PackagePair?> SuggestAsync(PackageRef package, CancellationToken ct = default) => (await LookUpAsync(package, ct)).Pair;

        public async Task<PairLookup> LookUpAsync(PackageRef package, CancellationToken ct = default)
        {
            Asked.Add(package);
            if (Held.GetValueOrDefault(package.Id) is { } gate)
            {
                await gate.Task.WaitAsync(ct);
            }

            return Failures.GetValueOrDefault(package.Id) ?? (Offline.Contains(package.Id) ? PairLookup.CouldNotLook : new PairLookup(table.GetValueOrDefault(package.Id)));
        }
    }

    private sealed class Source(string name, Dictionary<string, PackageHit[]> hits) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(new SourceResult(name, SearchOutcome.Answered, hits.GetValueOrDefault(query.ToLowerInvariant()) ?? []));
    }

    private static PackageHit Winget(string id, string name) => new(new PackageRef(PackageSourceKind.Winget, id) { Channel = "winget" }, name);

    private static readonly PackageHit MozillaFirefox = Winget("Mozilla.Firefox", "Mozilla Firefox");
    private static readonly PackageHit FirefoxEsr = Winget("Mozilla.Firefox.ESR", "Mozilla Firefox ESR");

    private static readonly Dictionary<string, PackageHit[]> WingetTable = new()
    {
        ["firefox"] = [MozillaFirefox, FirefoxEsr],
        ["turso"] = [Winget("Turso.TursoCLI", "Turso CLI")],
        ["tmux"] = [],
    };

    private static readonly Dictionary<string, PackageHit[]> BrewTable = new()
    {
        ["powertoys"] = [],
        ["firefox"] = [new(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Firefox")],
    };

    private static Dictionary<string, PackagePair> Table() => new()
    {
        ["firefox"] = new PackagePair(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"), "Mozilla Firefox")
        {
            Publisher = "Mozilla", Homepage = "https://www.mozilla.org/firefox/", Version = "128.0", Why = "The same name, and both come from mozilla.org.",
        },
        ["Mozilla.Firefox"] = new PackagePair(new PackageRef(PackageSourceKind.BrewCask, "firefox"), "Firefox")
        {
            Homepage = "https://www.mozilla.org/firefox/", Version = "128.0", Why = "The same name, and both come from mozilla.org.",
        },
    };

    private const string GitOnly = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";

    private sealed class Rig
    {
        public Rig(TargetOs os, IReadOnlyList<CatalogItem> items, string? profile = null, IReadOnlyList<string>? profiles = null, string spec = "items: []\n", IPackageSource? also = null)
        {
            Os = os;
            Transport = new FakeTransport();
            Transport.Target = Transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
            Transport.WithFile(Path("hermitcrab.yaml"), spec).WithFile(Path("Brewfile"), "cask \"firefox\"\nbrew \"tmux\"\n").WithFile(Path("configuration.dsc.yaml"), GitOnly)
                .Expect(c => c.Arguments.Contains("source-path"), Results.Ok("/repo/dot_config/mise/config.toml\n"))
                .WithFile("/repo/dot_config/mise/config.toml", "[tools]\n");
            var context = new CheckContext(Transport, Transport.Target, "/repo", new FleetState("t")) { Profile = profile };
            var workspace = new Workspace(context, items, []) { RepoProfiles = profiles ?? [] };
            Actions = new RepoActions(workspace);
            IPackageSource[] sources = os == TargetOs.Windows ? [new Source("WinGet", WingetTable)] : [new Source("Homebrew", BrewTable)];
            sources = also is null ? sources : [.. sources, also];
            Form = new AddItemViewModel(Actions, Finished.Add, () => new PackageSearch(sources, workspace.Items), _ => Pairs) { SearchDelay = TimeSpan.Zero, Log = Logged.Add };
        }

        public TargetOs Os { get; }

        public FakeTransport Transport { get; }

        public RepoActions Actions { get; }

        public Pairs Pairs { get; } = new(Table());

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public List<string> Logged { get; } = [];

        public string Path(string file) => Os == TargetOs.Windows ? $"/repo\\{file}" : $"/repo/{file}";

        public string? File(string name) => Transport.Files.GetValueOrDefault(Path(name));

        public ForeignPackage Foreign(string id) => Actions.ForeignPackages.Single(f => f.Package.Id == id);

        public async Task FindAsync(string id)
        {
            await Form.FindCounterpartAsync(Foreign(id));
            await Form.Looking;
        }
    }

    private static CatalogItem Cask(string id, string? file = null, string? profile = null) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = "cask", File = file, Profile = profile });

    private static CatalogItem Formula(string id, SpecItem? spec = null) =>
        new(spec ?? new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = "brew" }) { InSpec = spec is not null };

    private static CatalogItem WingetItem(string id) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry(id) { Subtype = "WinGetPackage" });

    [TestMethod]
    public async Task On_windows_a_found_match_is_on_the_form_picked_with_why_and_nothing_is_written_until_its_added()
    {
        var rig = new Rig(TargetOs.Windows, [Cask("firefox")]);

        await rig.FindAsync("firefox");

        rig.Form.IsSearchingPackages.Should().BeFalse();
        rig.Form.Package!.Ref.Should().Be(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"));
        rig.Form.Title.Should().Be("Find firefox's Windows version");
        rig.Form.ShowsCounterpart.Should().BeTrue();
        rig.Form.CounterpartFor.Should().Be("Beside cask \"firefox\" in Brewfile, and linked to it");
        rig.Form.CounterpartDetail.Should().Be("by Mozilla · www.mozilla.org/firefox");
        rig.Form.CounterpartWhy.Should().Be("The same name, and both come from mozilla.org.");
        rig.Form.ShowsPair.Should().BeFalse("the original is the other OS's package: there's no pair to offer");
        rig.Pairs.Asked.Should().ContainSingle("only the original is looked up");
        rig.Form.PackageWrites.Should().Be("Writes Mozilla.Firefox (from winget) to configuration.dsc.yaml. Links them (# winget: Mozilla.Firefox).");
        rig.File("configuration.dsc.yaml").Should().Be(GitOnly, "nothing is written before ↵");

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Single().Should().StartWith("Added Mozilla.Firefox (from winget) to configuration.dsc.yaml.");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Mozilla.Firefox");
        rig.File("Brewfile").Should().Be("cask \"firefox\" # winget: Mozilla.Firefox\nbrew \"tmux\"\n", "the original stays, with only the link added to its line");
    }

    [TestMethod]
    public async Task On_a_mac_a_winget_package_gets_its_homebrew_package_the_same_way()
    {
        var rig = new Rig(TargetOs.MacOS, [WingetItem("Mozilla.Firefox")]);

        await rig.FindAsync("Mozilla.Firefox");

        rig.Form.Package!.Ref.Should().Be(new PackageRef(PackageSourceKind.BrewCask, "firefox"));
        rig.Form.CounterpartFor.Should().Be("Beside Mozilla.Firefox in configuration.dsc.yaml, and linked to it");
        rig.Form.CounterpartFor!.Length.Should().BeLessThanOrEqualTo(AddItemViewModel.HintColumns, "it fits the form at 80 columns");
        rig.Form.CounterpartDetail.Should().Be("www.mozilla.org/firefox", "Homebrew doesn't say who publishes");
        rig.Form.PackageWrites.Should().Be("Writes cask \"firefox\" to Brewfile. Links them (# winget: Mozilla.Firefox).");
    }

    /// <summary>With no match the search opens on the plain name and says so plainly, offering the mark; a tap's
    /// formula is searched by its own name.</summary>
    [TestMethod]
    public async Task With_no_match_the_search_opens_on_the_plain_name_and_says_none_was_found()
    {
        var rig = new Rig(TargetOs.Windows, [Formula("tursodatabase/tap/turso")]);

        await rig.FindAsync("tursodatabase/tap/turso");

        rig.Form.IsSearchingPackages.Should().BeTrue();
        rig.Form.PackageQuery.Should().Be("turso");
        rig.Form.PackageResults.Select(h => h.Id).Should().Equal("Turso.TursoCLI");
        rig.Form.SearchNote.Should().Be("No Windows package is clearly the same app as brew \"tursodatabase/tap/turso\": pick one below, or ^n marks it as having no Windows version.");
        rig.Form.SearchHint.Should().Contain("^n no Windows version");

        await rig.Form.UseResultAsync();

        rig.Form.CounterpartWhy.Should().Be("picked from the search");
        rig.Form.CounterpartDetail.Should().BeNull();
        rig.Form.PackageWrites.Should().Be("Writes Turso.TursoCLI (from winget) to configuration.dsc.yaml. Links them (# winget: Turso.TursoCLI).");
    }

    /// <summary>Offline, it says it couldn't look rather than that there's no match.</summary>
    [TestMethod]
    public async Task Offline_it_says_it_could_not_look_not_that_there_is_no_match()
    {
        var rig = new Rig(TargetOs.Windows, [Cask("firefox")]);
        rig.Pairs.Offline.Add("firefox");

        await rig.FindAsync("firefox");

        rig.Form.IsSearchingPackages.Should().BeTrue();
        rig.Form.PackageQuery.Should().Be("firefox");
        rig.Form.SearchNote.Should().Be("Couldn't look for cask \"firefox\"'s Windows package. Search below.");
        rig.Form.SearchNote.Should().NotContain("No Windows package is");
        rig.Form.SearchHint.Should().Contain("^n no Windows version");
    }

    /// <summary>A mise that isn't installed, as on the Windows PC where this was seen: never registered as a real source
    /// here, so only its answer matters.</summary>
    private sealed class MissingMise : IPackageSource
    {
        public string Name => "mise";

        public TimeSpan Timeout => TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) =>
            Task.FromResult(SourceResult.Unavailable(Name, "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row."));
    }

    /// <summary>What was seen on a Windows PC, cut off after two lines: the note now leads with why it couldn't look,
    /// leaves out what the status line says already (mise: not here) and the ^n the hint line has, and fits two lines at
    /// 80 columns. The Log has the whole story.</summary>
    [TestMethod]
    public async Task Couldnt_look_says_why_in_two_lines_and_the_log_has_the_detail()
    {
        var rig = new Rig(TargetOs.Windows, [Formula("tmux")], also: new MissingMise());
        rig.Pairs.Failures["tmux"] = PairLookup.Failed(
            "WinGet's index didn't download: cdn.winget.microsoft.com didn't answer in time.",
            "WinGet's index didn't download: GET https://cdn.winget.microsoft.com/cache/source2.msix: TaskCanceledException: The request was canceled due to the configured HttpClient.Timeout of 60 seconds elapsing.");

        await rig.FindAsync("tmux");

        rig.Form.SearchStatus.Should().Contain("mise: not here");
        rig.Form.SearchNote.Should().Be("Couldn't look for brew \"tmux\"'s Windows package: WinGet's index didn't download: cdn.winget.microsoft.com didn't answer in time.");
        Lines(rig.Form.SearchNote!, 78).Should().BeLessThanOrEqualTo(2, "the note has two rows at 80 columns, less the margins");
        rig.Logged.Should().ContainSingle().Which.Should().Be(
            "Couldn't look for brew \"tmux\"'s Windows package: WinGet's index didn't download: GET https://cdn.winget.microsoft.com/cache/source2.msix: TaskCanceledException: The request was canceled due to the configured HttpClient.Timeout of 60 seconds elapsing.");
    }

    /// <summary>A reason longer than the note's room is cut with an ellipsis, and the note still fits.</summary>
    [TestMethod]
    public async Task A_long_reason_is_cut_to_fit()
    {
        var rig = new Rig(TargetOs.Windows, [Cask("firefox")], also: new MissingMise());
        rig.Pairs.Failures["firefox"] = PairLookup.Failed(
            "WinGet's index didn't download: couldn't make a secure connection to cdn.winget.microsoft.com: The remote certificate is invalid according to the validation procedure: RemoteCertificateNameMismatch, RemoteCertificateChainErrors.");

        await rig.FindAsync("firefox");

        rig.Form.SearchNote.Should().StartWith("Couldn't look for cask \"firefox\"'s Windows package: WinGet's index didn't download: couldn't make").And.EndWith("…");
        Lines(rig.Form.SearchNote!, 78).Should().BeLessThanOrEqualTo(2);
    }

    // The rows a TextBlock's word wrapping gives text at width columns.
    private static int Lines(string text, int width)
    {
        var (lines, used) = (1, 0);
        foreach (var word in text.Split(' '))
        {
            if (used > 0 && used + 1 + word.Length > width)
            {
                (lines, used) = (lines + 1, word.Length);
            }
            else
            {
                used += (used > 0 ? 1 : 0) + word.Length;
            }
        }

        return lines;
    }

    /// <summary>A wrong match: <c>/</c> searches, starting from the plain name, and what's picked goes in the same file.</summary>
    [TestMethod]
    public async Task For_a_wrong_match_slash_searches_from_the_plain_name_and_the_pick_goes_in_the_same_file()
    {
        var rig = new Rig(TargetOs.Windows, [Cask("firefox", file: "Brewfile.work", profile: "work")], profile: "home", profiles: ["home", "work"]);
        await rig.FindAsync("firefox");

        rig.Form.SearchPackages();
        await rig.Form.SearchAsync(rig.Form.PackageQuery);

        rig.Form.PackageQuery.Should().Be("firefox");
        rig.Form.SelectedResult = FirefoxEsr;
        await rig.Form.UseResultAsync();

        rig.Form.Package.Should().Be(FirefoxEsr);
        rig.Form.CounterpartWhy.Should().Be("picked from the search");
        (rig.Form.Destination!.Value as PackageDestination)!.File.Should().Be("configuration.work.dsc.yaml", "the original is work machines', though this one is home");
    }

    /// <summary>A profile's package has its counterpart go in this OS's file for that profile, not this machine's.</summary>
    [TestMethod]
    public async Task A_profiles_package_has_its_match_go_in_that_profiles_file()
    {
        var rig = new Rig(TargetOs.Windows, [Cask("firefox", file: "Brewfile.work", profile: "work")], profile: "home", profiles: ["home", "work"]);
        rig.Transport.WithFile(rig.Path("Brewfile.work"), "cask \"firefox\"\n");

        await rig.FindAsync("firefox");

        (rig.Form.Destination!.Value as PackageDestination).Should().Be(new PackageDestination("configuration.work.dsc.yaml", "work", ThisMachine: false));
        rig.Form.PackageWrites.Should().Be("Writes Mozilla.Firefox (from winget) to configuration.work.dsc.yaml. Nothing is installed here: it's for work machines. Links them (# winget: Mozilla.Firefox).");
        await rig.Form.AddAsync();

        WingetConfigurationParser.Parse(rig.File("configuration.work.dsc.yaml")!).Packages.Single().PackageId.Should().Be("Mozilla.Firefox");
        WingetConfigurationParser.Parse(rig.File("configuration.dsc.yaml")!).Packages.Select(p => p.PackageId).Should().Equal("Git.Git");
        rig.File("Brewfile.work").Should().Contain("cask \"firefox\" # winget: Mozilla.Firefox", "the link goes on the original's own line");
    }

    /// <summary>Already in the repo: it says which file, and ↵ links the two rather than adding it twice, for a package
    /// added before links were written.</summary>
    [TestMethod]
    public async Task A_match_the_repo_lists_already_is_offered_as_a_link_and_enter_writes_only_the_link()
    {
        var listed = new CatalogItem(new SpecItem("Mozilla.Firefox", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Mozilla.Firefox"));
        var rig = new Rig(TargetOs.Windows, [Cask("firefox"), listed]);

        await rig.FindAsync("firefox");

        rig.Form.Problem.Should().BeNull("it isn't refused");
        rig.Form.LinksOnly.Should().BeTrue();
        rig.Form.PackageWrites.Should().Be(
            "Mozilla.Firefox is already in configuration.dsc.yaml: ↵ links it to cask \"firefox\" in Brewfile, writing only cask \"firefox\" # winget: Mozilla.Firefox.");
        rig.Form.Hint.Should().StartWith("↵ link to cask \"firefox\" · ");
        await rig.Form.AddAsync();

        rig.Finished.Single().Should().Be("Linked cask \"firefox\" in Brewfile to Mozilla.Firefox, so the two show as one.");
        rig.File("configuration.dsc.yaml").Should().Be(GitOnly, "nothing is added twice");
        rig.File("Brewfile").Should().Be("cask \"firefox\" # winget: Mozilla.Firefox\nbrew \"tmux\"\n");
    }

    /// <summary>The same when the person picks a listed package from the search.</summary>
    [TestMethod]
    public async Task Picking_a_listed_package_in_the_search_links_it_too()
    {
        var listed = new CatalogItem(new SpecItem("Turso.TursoCLI", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Turso.TursoCLI"));
        var rig = new Rig(TargetOs.Windows, [Formula("tursodatabase/tap/turso"), listed]);
        rig.Transport.WithFile(rig.Path("Brewfile"), "brew \"tursodatabase/tap/turso\"\n");

        await rig.FindAsync("tursodatabase/tap/turso");
        await rig.Form.UseResultAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Form.LinksOnly.Should().BeTrue();
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.File("Brewfile").Should().Be("brew \"tursodatabase/tap/turso\" # winget: Turso.TursoCLI\n");
        rig.File("configuration.dsc.yaml").Should().Be(GitOnly);
    }

    /// <summary>An App Store app can't be linked, so picking one the repo lists changes nothing there: ↵ remembers it,
    /// and What's next stops counting the original.</summary>
    [TestMethod]
    public async Task Picking_a_listed_app_store_app_remembers_it_and_writes_nothing_in_the_repo()
    {
        var app = new PackageHit(new PackageRef(PackageSourceKind.MasApp, "Slack for Desktop") { AppStoreId = 803453959 }, "Slack for Desktop");
        var listed = new CatalogItem(new SpecItem("Slack for Desktop", ItemKind.Package) { Backend = PackageBackend.Brew },
            new NativeEntry("Slack for Desktop") { Subtype = "mas", AppStoreId = 803453959 });
        var rig = new Rig(TargetOs.MacOS, [WingetItem("SlackTechnologies.Slack"), listed], also: new Source("App Store", new() { ["slack"] = [app] }));
        var brewfile = rig.File("Brewfile");

        await rig.FindAsync("SlackTechnologies.Slack");
        await rig.Form.UseResultAsync();

        rig.Form.Problem.Should().BeNull("it isn't refused");
        (rig.Form.RemembersOnly, rig.Form.LinksOnly).Should().Be((true, false));
        rig.Form.CounterpartFor.Should().Be("Beside SlackTechnologies.Slack in configuration.dsc.yaml");
        rig.Form.PackageWrites.Should().Be("Slack for Desktop is already in Brewfile: ↵ remembers it as SlackTechnologies.Slack's macOS version. The two can't be linked, so they stay separate items.");
        rig.Form.Hint.Should().StartWith("↵ remember for SlackTechnologies.Slack");
        (await rig.Actions.CounterpartsLeftAsync()).Should().Be(1, "nothing is remembered until ↵");

        var cache = rig.Actions.CounterpartCache.CachePath;
        rig.Transport.FailWrite = path => path == cache;
        await rig.Form.AddAsync();
        rig.Form.Problem.Should().Be($"Couldn't remember it: {cache} can't be written.");
        rig.Finished.Should().BeEmpty("nothing was kept, so it isn't done");

        rig.Transport.FailWrite = null;
        await rig.Form.AddAsync();

        rig.Finished.Single().Should().Be("Slack for Desktop is already in Brewfile, and is remembered as SlackTechnologies.Slack's macOS version.");
        (await rig.Actions.CounterpartsLeftAsync()).Should().Be(0);
        (rig.File("Brewfile"), rig.File("configuration.dsc.yaml"), rig.File("hermitcrab.yaml")).Should().Be((brewfile, GitOnly, "items: []\n"));
    }

    /// <summary>For decides whether ↵ adds the app with its recipe or only remembers one that profile lists, so the recipe's
    /// row comes and goes with it.</summary>
    [TestMethod]
    public async Task The_recipe_row_follows_for_when_only_another_profile_lists_the_app()
    {
        var app = new PackageHit(new PackageRef(PackageSourceKind.MasApp, "1Password for Safari") { AppStoreId = 1569813296 }, "1Password for Safari");
        var listed = new CatalogItem(new SpecItem("1Password for Safari", ItemKind.Package) { Backend = PackageBackend.Brew, Profiles = ["work"] },
            new NativeEntry("1Password for Safari") { Subtype = "mas", AppStoreId = 1569813296, File = "Brewfile.work", Profile = "work" });
        var original = new CatalogItem(new SpecItem("AgileBits.1Password", ItemKind.Package) { Backend = PackageBackend.Winget, Profiles = ["home"] },
            new NativeEntry("AgileBits.1Password") { Subtype = "WinGetPackage", File = "configuration.home.dsc.yaml", Profile = "home" });
        var rig = new Rig(TargetOs.MacOS, [original, listed], profile: "home", profiles: ["home", "work"], also: new Source("App Store", new() { ["1password"] = [app] }));
        rig.Transport.WithFile(rig.Path("Brewfile.home"), "").WithFile(rig.Path("Brewfile.work"), "mas \"1Password for Safari\", id: 1569813296\n");
        await rig.FindAsync("AgileBits.1Password");
        await rig.Form.UseResultAsync();
        var told = new List<bool>();
        rig.Form.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AddItemViewModel.ShowsRecipe))
            {
                told.Add(rig.Form.ShowsRecipe);
            }
        };
        AddItemOption For(string profile) => rig.Form.Destinations.Single(d => d.Value is PackageDestination where && where.Profile == profile);

        (rig.Form.Destination, rig.Form.ShowsRecipe).Should().Be((For("home"), true));
        rig.Form.Destination = For("work");
        rig.Form.RemembersOnly.Should().BeTrue();
        rig.Form.Destination = For("home");

        told.Should().Equal(false, true);
    }

    /// <summary>^n in the search marks it, through the same save as everything else: only hermitcrab.yaml changes, and
    /// it loads.</summary>
    [TestMethod]
    public async Task Ctrl_n_in_the_search_marks_it_as_having_no_version_here_and_the_spec_loads()
    {
        var rig = new Rig(TargetOs.Windows, [Formula("tmux")]);
        await rig.FindAsync("tmux");

        rig.Form.SearchNote.Should().StartWith("No Windows package is clearly the same app as brew \"tmux\"");
        await rig.Form.SearchKey(new KeyPress(Char: 'n', Ctrl: true))!;

        rig.Finished.Single().Should().Be("Marked tmux as having no Windows version, in hermitcrab.yaml.");
        var spec = SpecLoader.Parse(rig.File("hermitcrab.yaml")!);
        spec.Diagnostics.Should().BeEmpty();
        spec.Spec!.Items.Single().Os.Should().Equal(TargetOs.MacOS, TargetOs.Linux);
        rig.File("configuration.dsc.yaml").Should().Be(GitOnly);
    }

    /// <summary>One marked already can still be found by hand without taking the mark off, and isn't offered the mark again.</summary>
    [TestMethod]
    public async Task A_marked_package_can_still_be_found_by_hand_and_is_not_offered_the_mark()
    {
        var spec = new SpecItem("tmux", ItemKind.Package) { Backend = PackageBackend.Brew, Os = [TargetOs.MacOS, TargetOs.Linux] };
        var rig = new Rig(TargetOs.Windows, [Formula("tmux", spec)], spec: "items:\n  - id: tmux\n    kind: package\n    backend: brew\n    os: [macos, linux]\n");

        await rig.FindAsync("tmux");

        rig.Form.IsSearchingPackages.Should().BeTrue();
        rig.Form.CanMarkNone.Should().BeFalse();
        rig.Form.SearchNote.Should().Be("No Windows package is clearly the same app as brew \"tmux\": pick one below.");
        rig.Form.SearchHint.Should().NotContain("^n");
        rig.Form.SearchKey(new KeyPress(Char: 'n', Ctrl: true))!.IsCompleted.Should().BeTrue();
        rig.Finished.Should().BeEmpty();
    }

    /// <summary>esc in a search the lookup opened closes the Add screen, since the person never saw the form; in one
    /// they opened from a match on the form, it goes back to the match.</summary>
    [TestMethod]
    public async Task Esc_in_the_search_it_opened_closes_and_in_one_opened_from_a_match_goes_back_to_it()
    {
        var none = new Rig(TargetOs.Windows, [Formula("tmux")]);
        await none.FindAsync("tmux");
        none.Form.CloseSearch();
        none.Finished.Should().Equal([(string?)null], "cancelled, with nothing to say");

        var found = new Rig(TargetOs.Windows, [Cask("firefox")]);
        await found.FindAsync("firefox");
        found.Form.SearchPackages();
        found.Form.CloseSearch();
        found.Finished.Should().BeEmpty();
        found.Form.Package!.Id.Should().Be("Mozilla.Firefox");
    }

    /// <summary>What the person does while it looks wins: a search they opened isn't replaced by a late match.</summary>
    [TestMethod]
    public async Task A_match_that_arrives_after_the_person_opened_the_search_is_dropped()
    {
        var rig = new Rig(TargetOs.Windows, [Cask("firefox")]);
        var gate = rig.Pairs.Held["firefox"] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var finding = rig.Form.FindCounterpartAsync(rig.Foreign("firefox"));
        rig.Form.IsLookingForCounterpart.Should().BeTrue();
        rig.Form.PackageSummary.Should().Be("looking for firefox's Windows version…");
        rig.Form.SearchPackages();
        gate.SetResult();
        await finding;

        rig.Form.IsLookingForCounterpart.Should().BeFalse();
        rig.Form.Package.Should().BeNull();
        rig.Form.IsSearchingPackages.Should().BeTrue();
    }

    /// <summary>A match that doesn't install here isn't one: on Linux, a WinGet package's cask goes to the search instead.</summary>
    [TestMethod]
    public async Task On_linux_a_cask_match_does_not_count_and_the_search_opens()
    {
        var rig = new Rig(TargetOs.Linux, [WingetItem("Mozilla.Firefox")]);

        await rig.FindAsync("Mozilla.Firefox");

        rig.Form.Package.Should().BeNull();
        rig.Form.IsSearchingPackages.Should().BeTrue();
        rig.Form.PackageQuery.Should().Be("Firefox");
        rig.Form.SearchNote.Should().StartWith("No Linux package is clearly the same app as Mozilla.Firefox");
    }
}
