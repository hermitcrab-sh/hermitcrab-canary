using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Tests.Search;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Catalog;

/// <summary>A homepage nothing has cached: the page lookup says it wants Homebrew's index, and
/// <see cref="BrewIndexWarmer"/> fetches it once into the search's own cache, after which the lookup has it.</summary>
[TestClass]
public sealed class BrewIndexWarmerTests
{
    private static readonly CatalogItem Ripgrep =
        new(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ripgrep") { Subtype = "brew" });

    private static readonly CatalogItem WingetRipgrep =
        new(new SpecItem("BurntSushi.ripgrep.MSVC", ItemKind.Package) { Backend = PackageBackend.Winget }, new NativeEntry("BurntSushi.ripgrep.MSVC") { Subtype = "WinGetPackage" });

    private static CheckContext Context(FakeTransport transport) => new(transport, transport.Target, "/repo", new FleetState("t"));

    private static FakeDownloader Homebrew() => new FakeDownloader()
        .Serve(BrewSearchSource.FormulaUrl, Fixture.Read("brew/api-formula.json"))
        .Serve(BrewSearchSource.CaskUrl, Fixture.Read("brew/api-cask.json"));

    [TestMethod]
    public async Task With_no_cached_index_the_lookup_wants_it_and_once_its_fetched_the_homepage_is_known()
    {
        var context = Context(new FakeTransport());

        var before = await PackagePages.LookUpAsync(Ripgrep, context);

        before.Homepage.Should().BeNull();
        before.WantsBrewIndex.Should().BeTrue();

        var downloader = Homebrew();
        var warmer = new BrewIndexWarmer(downloader, TimeProvider.System);
        (await warmer.LoadAsync(context)).Should().BeTrue();
        (await warmer.LoadAsync(context)).Should().BeTrue();
        downloader.Requests.Should().HaveCount(2, "formulae and casks, once each however often it's asked");

        var after = await PackagePages.LookUpAsync(Ripgrep, context);
        after.Homepage.Should().Be("https://github.com/BurntSushi/ripgrep");
        after.WantsBrewIndex.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_winget_package_linked_to_a_homebrew_one_wants_the_index_for_its_homepage_too()
    {
        var context = Context(new FakeTransport());
        var linked = WingetRipgrep with { Linked = Ripgrep };

        (await PackagePages.LookUpAsync(linked, context)).WantsBrewIndex.Should().BeTrue();
        (await PackagePages.LookUpAsync(WingetRipgrep, context)).WantsBrewIndex.Should().BeFalse("nothing Homebrew has would tell");

        await new BrewIndexWarmer(Homebrew(), TimeProvider.System).LoadAsync(context);

        (await PackagePages.LookUpAsync(linked, context)).Homepage.Should().Be("https://github.com/BurntSushi/ripgrep");
    }

    [TestMethod]
    public async Task Offline_it_says_so_and_isnt_tried_again_by_the_same_warmer()
    {
        var context = Context(new FakeTransport());
        var downloader = new FakeDownloader();
        var warmer = new BrewIndexWarmer(downloader, TimeProvider.System);

        (await warmer.LoadAsync(context)).Should().BeFalse();
        var asked = downloader.Requests.Count;
        (await warmer.LoadAsync(context)).Should().BeFalse();

        downloader.Requests.Should().HaveCount(asked);
        (await PackagePages.LookUpAsync(Ripgrep, context)).Homepage.Should().BeNull();
    }
}
