using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests.Fixtures;

namespace HermitCrab.Engine.Tests;

/// <summary>
/// The parsers against output recorded on clean VMs (macOS 26.6 with mise 2026.9.16 and Homebrew 7.0.7, Windows Server
/// 2025 with winget 1.29.380), where the fixtures beside them were modelled from docs and source. Each recording is a
/// <c>recorded-*</c> file; the READMEs say how it was made.
/// </summary>
[TestClass]
public sealed class RecordedOutputTests
{
    [TestMethod]
    public void Mise_ls_global_json_reads_every_tool_with_its_request_and_install_path()
    {
        var list = MiseList.Parse(Results.Ok(Fixture.Read("mise/recorded-ls-global.json")));

        list.Failure.Should().BeNull();
        list.Tools.Keys.Should().BeEquivalentTo("dotnet", "node", "python", "shfmt");
        list.Tools["node"].Should().ContainSingle().Which.Should().BeEquivalentTo(new { Version = "22.23.5", Requested = "22", Installed = true });
        list.Tools["dotnet"].Single().InstallPath.Should().Be("/Users/tester/.local/share/mise/installs/dotnet/9.0.321");
    }

    [TestMethod]
    public void Mise_outdated_json_has_the_newest_within_the_request_and_nothing_when_up_to_date()
    {
        MiseOutdated.Parse(Fixture.Read("mise/recorded-outdated.json"))!.Find("node")
            .Should().Be(new MiseOutdatedTool("20.10.0", "20.20.2"));
        MiseOutdated.Parse(Fixture.Read("mise/recorded-outdated-bump.json"))!.Find("python")
            .Should().Be(new MiseOutdatedTool("3.12.16", "3.15.2"), "--bump's latest goes past the request");

        var none = MiseOutdated.Parse(Fixture.Read("mise/recorded-outdated-none.json"));
        none.Should().NotBeNull("an up-to-date config prints {}, not nothing");
        none!.Find("node").Should().BeNull();
    }

    [TestMethod]
    public void Mise_registry_json_and_its_headerless_table_give_the_same_tools()
    {
        string[] tools = ["1password", "dotnet", "node", "python", "ripgrep", "shfmt", "usage"];

        var json = MiseRegistryOutput.ParseJson(Fixture.Read("mise/recorded-registry.json"));
        json.Should().NotBeNull();
        json!.Select(h => h.Ref.Id).Should().Equal(tools);
        json.Single(h => h.Ref.Id == "dotnet").Description.Should().Be(".NET SDK");

        // Redirected, `mise registry` prints no `Tool  Backends` header, so the first line is a tool.
        MiseRegistryOutput.ParseTable(Fixture.Read("mise/recorded-registry.txt")).Select(h => h.Ref.Id).Should().Equal(tools);
    }

    [TestMethod]
    public void Brew_search_without_a_kind_lists_formulae_then_casks_after_a_blank_line()
    {
        BrewSearchOutput.Parse(Fixture.Read("brew/recorded-search-ripgrep.txt")).Should().Equal("ripgrep", "ripgrep-all", "ripme");
        BrewSearchOutput.Parse(Fixture.Read("brew/recorded-search-firefox.txt")).Should().Contain(["firefox", "firefox@esr", "firefoxpwa"]);
        BrewSearchOutput.Parse(Fixture.Read("brew/recorded-search-none.stderr.txt")).Should().BeEmpty();
    }

    [TestMethod]
    public async Task The_formulae_brew_sh_index_reads_ripgrep_as_it_is_served_now()
    {
        await using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Fixture.Read("brew/recorded-api-formula-ripgrep.json")));

        var entries = await BrewSearchSource.ReadFormulaeAsync(body, default);

        entries.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Name = "ripgrep",
            Description = "Search tool like grep and The Silver Searcher",
            Version = "16.0.0",
            Homepage = "https://github.com/BurntSushi/ripgrep",
            Others = new[] { "rg" },
            Deprecated = false,
        });
    }

    [TestMethod]
    public void Winget_search_reads_its_table_after_the_msstore_agreement_notice()
    {
        // The first search on a machine prints msstore's agreements above the table, even with --accept-source-agreements.
        var hits = WingetSearchOutput.Parse(Fixture.Read("winget/recorded-search-ripgrep-first-run.txt"));

        hits.Should().NotBeNull();
        hits!.Select(h => h.Ref.Id).Should().HaveCount(8).And.StartWith("Abyss116.IndexSearch");
        hits.Single(h => h.Ref.Id == "BurntSushi.ripgrep.MSVC").Should().BeEquivalentTo(new { Name = "RipGrep MSVC", Version = "16.0.0" });
        WingetSearchOutput.Parse(Fixture.Read("winget/recorded-search-none.txt")).Should().BeNull();
    }

    [TestMethod]
    public void Winget_list_on_server_2025_reads_what_setup_installed()
    {
        var listed = WingetList.Parse(Fixture.Read("winget/recorded-list-after-setup.txt"));

        listed.Should().NotBeNull();
        listed!["twpayne.chezmoi"].Version.Should().Be("2.74.2");
        listed["Microsoft.DotNet.SDK.9"].Version.Should().Be("9.0.321");
        listed["Microsoft.WindowsAppRuntime.1.8"].Should().Be(new WingetListed("1.8.0", "1.8.12", "winget"));
        listed.Keys.Should().Contain(["jdx.mise", "Schniz.fnm", "Rustlang.Rustup", "jqlang.jq"]);
    }

    [TestMethod]
    public void Fnm_list_with_two_versions_names_the_default()
    {
        FnmList.Parse(Results.Ok(Fixture.Read("fnm/recorded-list-two-versions.txt")))
            .Should().BeEquivalentTo(new FnmList(["20.20.2", "22.23.5"], "22.23.5", null));
        FnmList.Parse(Results.Ok(Fixture.Read("fnm/recorded-list-windows.txt")))
            .Should().BeEquivalentTo(new FnmList(["22.23.5"], "22.23.5", null));
    }
}
