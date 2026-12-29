using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>What finding every one of another OS's packages needs from the engine: the counterparts found here kept
/// (<see cref="CounterpartCache"/>), how many are left without looking anything up
/// (<see cref="RepoActions.CounterpartsLeftAsync"/>), and marks written with the packages added, or not at all.</summary>
[TestClass]
public sealed class CounterpartCacheTests
{
    private const string GitOnly = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";

    private static readonly PackageRef Firefox = new(PackageSourceKind.BrewCask, "firefox");
    private static readonly PackageRef MozillaFirefox = new(PackageSourceKind.Winget, "Mozilla.Firefox") { Channel = "winget" };

    private static (RepoActions Actions, FakeTransport Transport) Windows(string spec, params CatalogItem[] items)
    {
        var transport = new FakeTransport()
            .WithFile("/repo\\hermitcrab.yaml", spec)
            .WithFile("/repo\\Brewfile", "cask \"firefox\"\nbrew \"tmux\"\nbrew \"jq\"\n")
            .WithFile("/repo\\configuration.dsc.yaml", GitOnly);
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
        return (new RepoActions(new Workspace(context, items, [])), transport);
    }

    private static CatalogItem Brew(string id, string subtype = "brew", SpecItem? spec = null) =>
        new(spec ?? new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(id) { Subtype = subtype }) { InSpec = spec is not null };

    [TestMethod]
    public void A_packages_key_names_its_kind_and_lowercase_id_and_reads_back()
    {
        Counterparts.Key(Firefox).Should().Be("cask:firefox");
        Counterparts.Key(new PackageRef(PackageSourceKind.BrewFormula, "tursodatabase/tap/turso")).Should().Be("formula:tursodatabase/tap/turso");
        Counterparts.Key(MozillaFirefox).Should().Be("winget:mozilla.firefox");
        Counterparts.Key(new PackageRef(PackageSourceKind.Mise, "node")).Should().Be("mise:node");

        foreach (var package in new[] { Firefox, new PackageRef(PackageSourceKind.BrewFormula, "jq"), new PackageRef(PackageSourceKind.Mise, "node") })
        {
            Counterparts.FromKey(Counterparts.Key(package)).Should().Be(package);
        }

        Counterparts.FromKey("winget:mozilla.firefox")!.Kind.Should().Be(PackageSourceKind.Winget);
        Counterparts.FromKey("firefox").Should().BeNull();
        Counterparts.FromKey("cask:").Should().BeNull();
        Counterparts.FromKey("apt:firefox").Should().BeNull();
    }

    [TestMethod]
    public void An_app_store_apps_key_has_its_store_number_and_reads_back_even_with_a_colon_in_its_name()
    {
        var app = new PackageRef(PackageSourceKind.MasApp, "Things: To Do") { AppStoreId = 904280696 };

        Counterparts.Key(app).Should().Be("mas:904280696:things: to do");
        Counterparts.FromKey(Counterparts.Key(app)).Should().Be(app with { Id = "things: to do" });
        Counterparts.FromKey("mas:904280696").Should().BeNull();
        Counterparts.FromKey("mas:904280696:").Should().BeNull();
        Counterparts.FromKey("mas::things").Should().BeNull();
        Counterparts.FromKey("mas:things:things").Should().BeNull();
    }

    [TestMethod]
    [DataRow("Slack for Desktop", "Slack for Desktop")]
    [DataRow("Slack", "Slack for Desktop")]
    [DataRow("Slack #1", "Slack #1", DisplayName = "a name an add would refuse")]
    [DataRow("Slack 'Beta'", "Slack \"Beta\"", DisplayName = "quotes in the store's name")]
    public async Task An_app_store_app_found_for_a_winget_package_is_remembered_whatever_its_called(string listedAs, string name)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.MacOS };
        var winget = new CatalogItem(new SpecItem("SlackTechnologies.Slack", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("SlackTechnologies.Slack") { Subtype = "WinGetPackage" });
        var app = new CatalogItem(new SpecItem(listedAs, ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry(listedAs) { Subtype = "mas", AppStoreId = 803453959, File = "Brewfile" });
        RepoActions With(params CatalogItem[] items) => new(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), items, []));

        (await With(winget, app).CounterpartsLeftAsync()).Should().Be(1, "nothing was found here yet");
        await With(winget).CounterpartCache.SaveAsync([(With(winget).ForeignPackages.Single().Package, new PackageRef(PackageSourceKind.MasApp, name) { AppStoreId = 803453959 })]);

        (await With(winget, app).CounterpartsLeftAsync()).Should().Be(0, "the repo lists the app it was found as");
        (await With(winget).CounterpartsLeftAsync()).Should().Be(1, "the app isn't in the repo any more");
    }

    [TestMethod]
    public async Task The_cache_keeps_what_was_found_and_a_file_that_wont_read_is_an_empty_cache()
    {
        var (actions, transport) = Windows("items: []\n");
        var cache = actions.CounterpartCache;

        (await cache.LoadAsync()).Should().BeEmpty("there's no file yet");
        await cache.SaveAsync([(Firefox, MozillaFirefox)]);

        var known = await cache.LoadAsync();
        known.Should().ContainKey("cask:firefox");
        Counterparts.Key(known["cask:firefox"]).Should().Be("winget:mozilla.firefox");

        var written = transport.Files[cache.CachePath];
        await cache.SaveAsync([(Firefox, MozillaFirefox)]);
        transport.Files[cache.CachePath].Should().BeSameAs(written, "nothing is written when it's known already");

        transport.WithFile(cache.CachePath, "{ not json");
        (await cache.LoadAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Saving_says_whether_it_could_be_written()
    {
        var (actions, transport) = Windows("items: []\n");
        var cache = actions.CounterpartCache;

        transport.FailWrite = path => path == cache.CachePath;
        (await cache.SaveAsync([(Firefox, MozillaFirefox)])).Should().BeFalse();

        transport.FailWrite = null;
        (await cache.SaveAsync([(Firefox, MozillaFirefox)])).Should().BeTrue();
        transport.FailWrite = _ => true;
        (await cache.SaveAsync([(Firefox, MozillaFirefox)])).Should().BeTrue("it's known already, so there's nothing to write");
    }

    [TestMethod]
    public async Task Whats_left_counts_neither_a_marked_package_nor_one_whose_known_counterpart_the_repo_lists()
    {
        var tmux = new SpecItem("tmux", ItemKind.Package) { Backend = PackageBackend.Brew, Os = [TargetOs.MacOS, TargetOs.Linux] };
        var listed = new CatalogItem(new SpecItem("Mozilla.Firefox", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("Mozilla.Firefox") { Subtype = "WinGetPackage" });
        var (actions, _) = Windows("items:\n  - id: tmux\n    kind: package\n    backend: brew\n    os: [macos, linux]\n",
            Brew("firefox", "cask"), Brew("tmux", spec: tmux), Brew("jq"), listed);

        (await actions.CounterpartsLeftAsync()).Should().Be(2, "firefox and jq: tmux is marked, and nothing was found here yet");

        await actions.CounterpartCache.SaveAsync([(Firefox, MozillaFirefox), (new PackageRef(PackageSourceKind.BrewFormula, "jq"), new PackageRef(PackageSourceKind.Winget, "jqlang.jq"))]);

        (await actions.CounterpartsLeftAsync()).Should().Be(1, "firefox's counterpart is listed; jq's was found but isn't in the repo");
    }

    [TestMethod]
    public async Task Marks_are_written_with_the_packages_added_and_not_at_all_when_one_is_refused()
    {
        var (actions, transport) = Windows("items: []\n", Brew("firefox", "cask"), Brew("tmux"));
        var tmux = actions.ForeignPackages.Single(f => f.Package.Id == "tmux");
        var firefox = new PackageAddition(new PackageHit(MozillaFirefox, "Mozilla Firefox"), new PackageDestination("configuration.dsc.yaml", null));

        // Git.Git is listed already: the whole save is refused, the mark with it.
        var refused = await actions.AddPackagesAsync([firefox, new PackageAddition(new PackageHit(new PackageRef(PackageSourceKind.Winget, "Git.Git") { Channel = "winget" }, "Git"),
            new PackageDestination("configuration.dsc.yaml", null))], marks: [tmux]);
        refused.Ok.Should().BeFalse();
        transport.Files["/repo\\hermitcrab.yaml"].Should().Be("items: []\n");
        transport.Files["/repo\\configuration.dsc.yaml"].Should().Be(GitOnly);

        var result = await actions.AddPackagesAsync([firefox], marks: [tmux]);

        result.Ok.Should().BeTrue(result.Problem);
        result.Summary.Should().StartWith("Added Mozilla.Firefox (from winget) to configuration.dsc.yaml.").And.EndWith("Marked tmux as having no Windows version, in hermitcrab.yaml.");
        var spec = SpecLoader.Parse(transport.Files["/repo\\hermitcrab.yaml"]);
        spec.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        spec.Spec!.Items.Single().Os.Should().Equal(TargetOs.MacOS, TargetOs.Linux);
        WingetConfigurationParser.Parse(transport.Files["/repo\\configuration.dsc.yaml"]).Packages.Select(p => p.PackageId).Should().Equal("Git.Git", "Mozilla.Firefox");

        var marksOnly = await Windows("items: []\n", Brew("tmux")).Actions.AddPackagesAsync([], marks: [tmux]);
        marksOnly.Summary.Should().Be("Marked tmux as having no Windows version, in hermitcrab.yaml.", "marks alone are a save too");
    }
}
