using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Catalog;

[TestClass]
public sealed class PackagePagesTests
{
    private const string BrewCache = "/Users/tester/Library/Caches/hermitcrab/brew-index.json";

    // In the shape `winget show --id Git.Git --exact` prints (winget 1.29): top-level `Key: value` lines, sections indented
    // under theirs. Written for the test, not recorded; only the top-level Homepage line is read.
    private const string WingetShowGit =
        "Found Git [Git.Git]\r\n" +
        "Version: 2.52.0\r\n" +
        "Publisher: The Git Development Community\r\n" +
        "Publisher Url: https://gitforwindows.org\r\n" +
        "Description: Git for Windows focuses on offering a lightweight, native set of tools.\r\n" +
        "Homepage: https://gitforwindows.org/\r\n" +
        "License: GPL-2.0\r\n" +
        "Installer:\r\n" +
        "  Installer Type: inno\r\n" +
        "  Installer Url: https://github.com/git-for-windows/git/releases/download/v2.52.0.windows.1/Git-2.52.0-64-bit.exe\r\n";

    private const string WingetShowNoHomepage =
        "Found Some Tool [Some.Tool]\r\n" +
        "Version: 1.0\r\n" +
        "Publisher: Someone\r\n" +
        "Installer:\r\n" +
        "  Homepage: https://not-top-level.example\r\n";

    private static CatalogItem Brew(string name, string? subtype) =>
        new(new SpecItem(name, ItemKind.Package) { Backend = PackageBackend.Brew }, subtype is null ? null : new NativeEntry(name) { Subtype = subtype });

    private static CatalogItem Package(string name, PackageBackend backend) =>
        new(new SpecItem(name, ItemKind.Package) { Backend = backend }, new NativeEntry(name));

    private static CatalogItem Toolchain(string runtime) =>
        new(new SpecItem(runtime, ItemKind.Toolchain) { Runtime = runtime }, null);

    private static CheckContext Context(FakeTransport transport) =>
        new(transport, transport.Target, "/repo", new FleetState("t"));

    private static FakeTransport WithBrewCache(params (string Name, string? Homepage, bool Cask)[] entries)
    {
        var file = new BrewIndexFile(DateTimeOffset.UnixEpoch, null, null,
            [.. entries.Where(e => !e.Cask).Select(e => new BrewIndexEntry(e.Name, null, null, null, e.Homepage, [], false))],
            [.. entries.Where(e => e.Cask).Select(e => new BrewIndexEntry(e.Name, null, null, null, e.Homepage, [], false))]);
        return new FakeTransport().WithFile(BrewCache, JsonSerializer.Serialize(file, BrewIndexJsonContext.Default.BrewIndexFile));
    }

    [TestMethod]
    [DataRow("ripgrep", "brew", "https://formulae.brew.sh/formula/ripgrep")]
    [DataRow("node@22", "brew", "https://formulae.brew.sh/formula/node@22")]
    [DataRow("ghostty", "cask", "https://formulae.brew.sh/cask/ghostty")]
    [DataRow("homebrew/cask/ghostty", "cask", "https://formulae.brew.sh/cask/ghostty")]
    [DataRow("homebrew/core/git", "brew", "https://formulae.brew.sh/formula/git")]
    [DataRow("homebrew/cask/ghostty", null, "https://formulae.brew.sh/cask/ghostty")]
    [DataRow("ms-python.python", "vscode", "https://marketplace.visualstudio.com/items?itemName=ms-python.python")]
    public void A_homebrew_package_has_its_page_on_formulae_brew_sh(string name, string? subtype, string page) =>
        PackagePages.PageFor(Brew(name, subtype), TargetOs.MacOS).Should().Be(page);

    [TestMethod]
    [DataRow("jdx/tap/hk", "brew", "a third-party tap's formula isn't on formulae.brew.sh")]
    [DataRow("someone/tap/thing", "cask", "nor is its cask")]
    [DataRow("Xcode", "mas", "the Brewfile names a store app, not its store id")]
    [DataRow("ripgrep", null, "with no Brewfile entry, a bare name doesn't say formula or cask")]
    [DataRow("some/tool", "brew", "a two-part name is no tap's package")]
    public void A_homebrew_package_without_a_stable_page_has_none(string name, string? subtype, string because) =>
        PackagePages.PageFor(Brew(name, subtype), TargetOs.MacOS).Should().BeNull(because);

    [TestMethod]
    [DataRow("node", "https://mise-versions.jdx.dev/tools/node")]
    [DataRow("core:python", "https://mise-versions.jdx.dev/tools/python")]
    [DataRow("aqua:BurntSushi/ripgrep", "https://github.com/BurntSushi/ripgrep")]
    [DataRow("aqua:kubernetes/kubernetes/kubectl", "https://github.com/kubernetes/kubernetes")]
    [DataRow("ubi:BurntSushi/ripgrep[exe=rg]", "https://github.com/BurntSushi/ripgrep")]
    [DataRow("github:cli/cli", "https://github.com/cli/cli")]
    [DataRow("gitlab:gitlab-org/cli", "https://gitlab.com/gitlab-org/cli")]
    [DataRow("npm:prettier", "https://www.npmjs.com/package/prettier")]
    [DataRow("npm:@anthropic-ai/claude-code", "https://www.npmjs.com/package/@anthropic-ai/claude-code")]
    [DataRow("cargo:ripgrep", "https://crates.io/crates/ripgrep")]
    [DataRow("pipx:black", "https://pypi.org/project/black/")]
    [DataRow("gem:rubocop", "https://rubygems.org/gems/rubocop")]
    [DataRow("go:github.com/golangci/golangci-lint/cmd/golangci-lint", "https://pkg.go.dev/github.com/golangci/golangci-lint/cmd/golangci-lint")]
    [DataRow("cargo:https://github.com/someone/crate", "https://github.com/someone/crate")]
    [DataRow("vfox:version-fox/vfox-nodejs", PackagePages.MiseRegistry)]
    [DataRow("asdf:mise-plugins/mise-poetry", PackagePages.MiseRegistry)]
    [DataRow("http:my-tool", PackagePages.MiseRegistry)]
    public void A_mise_tool_has_its_backends_page_or_else_the_registry(string id, string page) =>
        PackagePages.PageFor(Package(id, PackageBackend.Mise), TargetOs.Linux).Should().Be(page);

    /// <summary>o opens <see cref="ItemPages.Site"/> and i <see cref="ItemPages.PackagePage"/>: a page is one or the other,
    /// never both, and a homepage is the site whatever the page is.</summary>
    [TestMethod]
    [DataRow("ubi:BurntSushi/ripgrep", "https://github.com/BurntSushi/ripgrep", null)]
    [DataRow("gitlab:gitlab-org/cli", "https://gitlab.com/gitlab-org/cli", null)]
    [DataRow("cargo:https://github.com/someone/crate", "https://github.com/someone/crate", null)]
    [DataRow("npm:prettier", null, "https://www.npmjs.com/package/prettier")]
    [DataRow("cargo:ripgrep", null, "https://crates.io/crates/ripgrep")]
    [DataRow("pipx:black", null, "https://pypi.org/project/black/")]
    [DataRow("gem:rubocop", null, "https://rubygems.org/gems/rubocop")]
    [DataRow("go:github.com/x/y", null, "https://pkg.go.dev/github.com/x/y")]
    [DataRow("jq", null, "https://mise-versions.jdx.dev/tools/jq")]
    [DataRow("vfox:version-fox/vfox-nodejs", null, PackagePages.MiseRegistry)]
    public void A_mise_tools_repository_is_its_site_and_a_registrys_page_its_package_page(string id, string? site, string? packagePage)
    {
        var pages = PackagePages.PagesFor(Package(id, PackageBackend.Mise), TargetOs.Linux);

        pages.Site.Should().Be(site);
        pages.PackagePage.Should().Be(packagePage);
    }

    [TestMethod]
    public void A_toolchains_download_page_is_its_site_a_homebrew_page_its_package_page_and_a_homepage_is_always_the_site()
    {
        PackagePages.PagesFor(Toolchain("node"), TargetOs.MacOS).Should().Match<ItemPages>(p =>
            p.Site == "https://nodejs.org/en/download" && p.PackagePage == null);
        PackagePages.PagesFor(Brew("ripgrep", "brew"), TargetOs.MacOS).Should().Match<ItemPages>(p =>
            p.Site == null && p.PackagePage == "https://formulae.brew.sh/formula/ripgrep");
        new ItemPages("https://formulae.brew.sh/formula/ripgrep", "https://github.com/BurntSushi/ripgrep").Should().Match<ItemPages>(p =>
            p.Site == "https://github.com/BurntSushi/ripgrep" && p.PackagePage == "https://formulae.brew.sh/formula/ripgrep");
        PackagePages.PagesFor(new CatalogItem(new SpecItem("dock", ItemKind.Setting), null), TargetOs.MacOS).Should().Be(ItemPages.None);
    }

    [TestMethod]
    public void A_winget_package_has_no_page_from_data_because_winget_has_no_site() =>
        PackagePages.PageFor(Package("Git.Git", PackageBackend.Winget), TargetOs.Windows).Should().BeNull();

    [TestMethod]
    public void Every_toolchain_runtime_has_an_official_https_page()
    {
        RuntimeCatalog.All.Should().NotBeEmpty();
        foreach (var runtime in RuntimeCatalog.All)
        {
            var page = PackagePages.PageFor(Toolchain(runtime.Id), TargetOs.MacOS);
            page.Should().StartWith("https://", runtime.Id);
            page.Should().Be(runtime.Page);
        }

        PackagePages.PageFor(Toolchain("node"), TargetOs.Windows).Should().Be("https://nodejs.org/en/download");
    }

    [TestMethod]
    public void A_setting_or_dotfile_has_no_page() =>
        PackagePages.PageFor(new CatalogItem(new SpecItem("dock", ItemKind.Setting), null), TargetOs.MacOS).Should().BeNull();

    [TestMethod]
    public async Task A_winget_packages_page_is_the_homepage_winget_show_prints()
    {
        var transport = new FakeTransport { Target = new FakeTransport().Target with { Os = TargetOs.Windows } }
            .Expect("winget", ["show", "--id", "Git.Git", "--exact"], Results.Ok(WingetShowGit));

        var pages = await PackagePages.LookUpAsync(Package("Git.Git", PackageBackend.Winget), Context(transport));

        pages.Should().Be(new ItemPages("https://gitforwindows.org/", null) { PageIsSite = true });
        pages.Site.Should().Be("https://gitforwindows.org/", "WinGet's page is the project's homepage");
        pages.PackagePage.Should().BeNull();
        transport.Calls.Single().Arguments.Should().Equal("show", "--id", "Git.Git", "--exact", "--accept-source-agreements", "--disable-interactivity");
    }

    [TestMethod]
    public async Task A_winget_package_whose_manifest_has_no_homepage_has_no_pages()
    {
        var transport = new FakeTransport().Expect("winget", ["show"], Results.Ok(WingetShowNoHomepage));

        (await PackagePages.LookUpAsync(Package("Some.Tool", PackageBackend.Winget), Context(transport))).Should().Be(ItemPages.None);
    }

    [TestMethod]
    public async Task A_winget_that_isnt_there_or_fails_gives_no_pages_rather_than_throwing()
    {
        var missing = new FakeTransport().Expect("winget", ["show"], Results.NotStarted());
        var failed = new FakeTransport().Expect("winget", ["show"], Results.Fail("No package found matching input criteria.", -1978335212));

        (await PackagePages.LookUpAsync(Package("Git.Git", PackageBackend.Winget), Context(missing))).Should().Be(ItemPages.None);
        (await PackagePages.LookUpAsync(Package("Git.Git", PackageBackend.Winget), Context(failed))).Should().Be(ItemPages.None);
    }

    [TestMethod]
    public async Task A_homebrew_packages_homepage_comes_from_the_cached_index_and_nothing_is_run()
    {
        var transport = WithBrewCache(("ripgrep", "https://github.com/BurntSushi/ripgrep", false), ("ghostty", "https://ghostty.org/", true));

        var formula = await PackagePages.LookUpAsync(Brew("ripgrep", "brew"), Context(transport));
        var cask = await PackagePages.LookUpAsync(Brew("homebrew/cask/ghostty", "cask"), Context(transport));

        formula.Should().Be(new ItemPages("https://formulae.brew.sh/formula/ripgrep", "https://github.com/BurntSushi/ripgrep"));
        cask.Should().Be(new ItemPages("https://formulae.brew.sh/cask/ghostty", "https://ghostty.org/"));
        transport.Calls.Should().BeEmpty("the cache is read, never brew run or the index downloaded");
    }

    [TestMethod]
    public async Task A_formula_and_a_cask_of_the_same_name_each_get_their_own_homepage()
    {
        var transport = WithBrewCache(("docker", "https://www.docker.com/", false), ("docker", "https://www.docker.com/products/docker-desktop/", true));

        (await PackagePages.LookUpAsync(Brew("docker", "cask"), Context(transport))).Homepage.Should().Be("https://www.docker.com/products/docker-desktop/");
        (await PackagePages.LookUpAsync(Brew("docker", "brew"), Context(transport))).Homepage.Should().Be("https://www.docker.com/");
    }

    [TestMethod]
    public async Task A_homepage_the_same_as_the_page_isnt_given_twice()
    {
        var transport = WithBrewCache(("odd", "https://formulae.brew.sh/formula/odd/", false));

        (await PackagePages.LookUpAsync(Brew("odd", "brew"), Context(transport))).Should().Be(new ItemPages("https://formulae.brew.sh/formula/odd", null));
    }

    [TestMethod]
    public async Task With_no_cache_or_no_entry_in_it_a_homebrew_package_has_just_its_page()
    {
        var none = new FakeTransport();
        var other = WithBrewCache(("git", "https://git-scm.com", false));

        (await PackagePages.LookUpAsync(Brew("ripgrep", "brew"), Context(none))).Should().Be(
            new ItemPages("https://formulae.brew.sh/formula/ripgrep", null) { WantsBrewIndex = true }, "with no cache, the index would tell");
        (await PackagePages.LookUpAsync(Brew("ripgrep", "brew"), Context(other))).Should().Be(
            new ItemPages("https://formulae.brew.sh/formula/ripgrep", null), "an index without it wouldn't");
        none.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_broken_cache_or_a_homepage_that_isnt_a_web_url_gives_no_homepage()
    {
        var broken = new FakeTransport().WithFile(BrewCache, "{ not json");
        var notWeb = WithBrewCache(("ripgrep", "javascript:alert(1)", false));

        (await PackagePages.LookUpAsync(Brew("ripgrep", "brew"), Context(broken))).Homepage.Should().BeNull();
        (await PackagePages.LookUpAsync(Brew("ripgrep", "brew"), Context(notWeb))).Homepage.Should().BeNull();
    }

    [TestMethod]
    public async Task A_third_party_taps_formula_isnt_looked_up_in_homebrews_index_where_another_may_share_its_name()
    {
        var transport = WithBrewCache(("hk", "https://wrong.example", false));

        (await PackagePages.LookUpAsync(Brew("jdx/tap/hk", "brew"), Context(transport))).Should().Be(ItemPages.None);
    }

    [TestMethod]
    public async Task Mise_tools_and_toolchains_need_nothing_asked()
    {
        var transport = new FakeTransport();

        (await PackagePages.LookUpAsync(Package("npm:prettier", PackageBackend.Mise), Context(transport))).Should().Be(new ItemPages("https://www.npmjs.com/package/prettier", null));
        (await PackagePages.LookUpAsync(Toolchain("python"), Context(transport))).Should().Be(new ItemPages("https://www.python.org/downloads/", null) { PageIsSite = true });
        transport.Calls.Should().BeEmpty();
    }
}
