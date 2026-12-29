using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Search;

[TestClass]
public sealed class WingetSearchTests
{
    private static FakeTransport Windows() => new FakeTransport
    {
        Target = new FakeTransport().Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" },
    }.Expect(c => c.Arguments is ["list", ..], Results.Ok(Fixture.Read("winget/list.txt")));

    [TestMethod]
    public void Each_row_is_a_package_with_its_version_source_and_why_it_matched()
    {
        var hits = WingetSearchOutput.Parse(Fixture.Read("winget/search-ripgrep.txt"))!;

        hits.Should().HaveCount(8);
        hits.Single(h => h.Id == "BurntSushi.ripgrep.MSVC").Should().BeEquivalentTo(new
        {
            Name = "RipGrep MSVC",
            Version = "15.2.0",
            Description = "Matched by Tag: ripgrep",
            Ref = new { Kind = PackageSourceKind.Winget, Channel = "winget" },
        });
    }

    [TestMethod]
    public void A_store_package_keeps_its_source_and_has_no_version_and_a_name_match_says_nothing()
    {
        var hits = WingetSearchOutput.Parse(Fixture.Read("winget/search-firefox.txt"))!;

        hits.Single(h => h.Id == "9NZVDKPMR9RD").Should().BeEquivalentTo(new { Name = "Mozilla Firefox", Version = (string?)null, Ref = new { Channel = "msstore" } });
        hits.Single(h => h.Id == "Firefox2000000.MoonscraperChartEditor").Description.Should().BeNull();
        hits.Single(h => h.Id == "Ablaze.Floorp").Version.Should().Be("12.20.2@158.0.1");
        hits[0].Should().BeEquivalentTo(new { Id = "Mozilla.Firefox", Name = "Mozilla Firefox (en-US)", Version = "159.0" });
    }

    [TestMethod]
    public void A_row_a_narrow_console_cut_short_is_left_out()
    {
        const string table = "Name   Id           Version Source\n-----------------------------------\nGit    Git.Git      2.52.0  winget\nGitHub GitHub.cl…   2.83.0  winget\n";

        WingetSearchOutput.Parse(table)!.Select(h => h.Id).Should().Equal("Git.Git");
    }

    [TestMethod]
    public async Task Nothing_found_is_an_answer_with_no_results()
    {
        var transport = Windows().Expect(c => c.Arguments is ["search", ..],
            CliResultOf(Fixture.Read("winget/search-none.txt"), WingetSearchOutput.NoPackageFound));

        var result = await new WingetSearchSource(transport).SearchAsync("hermitcrab-no-such-package");

        result.Should().BeEquivalentTo(new { Outcome = SearchOutcome.Answered, Hits = Array.Empty<PackageHit>() });
    }

    [TestMethod]
    public async Task A_search_passes_the_query_as_its_value_and_marks_what_winget_list_says_is_installed()
    {
        var transport = Windows().Expect(c => c.Arguments is ["search", ..],
            Results.Ok("Name   Id         Version Source\n--------------------------------\nGit    Git.Git    2.52.0  winget\nGitLab GitLab.cli 1.2.0   winget\n"));

        var result = await new WingetSearchSource(transport).SearchAsync("--git");

        transport.Calls.Single(c => c.Arguments[0] == "search").Arguments.Should().StartWith(["search", "--query", "git", "--count", "50"]);
        result.Hits.Select(h => (h.Id, h.Installed)).Should().Equal(("Git.Git", true), ("GitLab.cli", false));
    }

    /// <summary>winget lists the Store's VLC before VideoLAN's: the search puts winget's own source first, each source
    /// in winget's order, so the result highlighted first is one that can be added.</summary>
    [TestMethod]
    public async Task Results_from_wingets_own_source_come_before_the_stores()
    {
        static string Row(params string[] cells) => $"{cells[0],-17}{cells[1],-15}{cells[2],-8}{cells[3]}\n";
        var table = Row("Name", "Id", "Version", "Source") + new string('-', 46) + "\n" + Row("VLC", "XPDM1ZW6815MQM", "Unknown", "msstore")
            + Row("VLC media player", "VideoLAN.VLC", "3.0.21", "winget") + Row("VLC skins", "Someone.VLCSkin", "1.0", "winget");
        var transport = Windows().Expect(c => c.Arguments is ["search", ..], Results.Ok(table));

        var result = await new WingetSearchSource(transport).SearchAsync("vlc");

        result.Hits.Select(h => (h.Id, h.Ref.Channel)).Should().Equal(("VideoLAN.VLC", "winget"), ("Someone.VLCSkin", "winget"), ("XPDM1ZW6815MQM", "msstore"));
    }

    [TestMethod]
    public async Task No_winget_is_unavailable_and_a_header_in_another_language_is_a_failure_that_says_why()
    {
        var missing = new WingetSearchSource(Windows().Expect(c => c.Arguments is ["search", ..], Results.NotStarted()));
        var german = new WingetSearchSource(Windows().Expect(c => c.Arguments is ["search", ..],
            Results.Ok("Name    ID       Version Quelle\n--------------------------------\nGit     Git.Git  2.52.0  winget\n")));

        (await missing.SearchAsync("git")).Outcome.Should().Be(SearchOutcome.Unavailable);
        var failed = await german.SearchAsync("git");
        failed.Outcome.Should().Be(SearchOutcome.Failed);
        failed.Message.Should().Contain("English headers");
    }

    private static Processes.CliResult CliResultOf(string stdout, int exitCode) =>
        Processes.CliResult.Failed(Processes.CliFailure.ExitCode, stdout, "", exitCode);
}

[TestClass]
public sealed class MiseSearchTests
{
    private static FakeTransport Mise(Processes.CliResult registry) => new FakeTransport()
        .Expect(c => c.Arguments is ["registry", "--json"], registry)
        .Expect(c => c.Arguments is ["ls", "--installed", "--json"], Results.Ok(Fixture.Read("mise/ls-installed.json")));

    [TestMethod]
    public void The_registry_json_gives_each_tool_its_description_homepage_and_other_names()
    {
        var tools = MiseRegistryOutput.ParseJson(Fixture.Read("mise/registry.json"))!;

        tools.Select(t => t.Id).Should().Equal("jq", "node", "ripgrep", "ripgrep-all", "usage");
        tools.Single(t => t.Id == "ripgrep").Should().BeEquivalentTo(new
        {
            Description = "ripgrep recursively searches directories for a regex pattern while respecting your gitignore",
            OtherIds = new[] { "rg", "aqua:BurntSushi/ripgrep", "asdf:https://gitlab.com/wt0f/asdf-ripgrep" },
            Ref = new { Kind = PackageSourceKind.Mise },
        });
        tools.Single(t => t.Id == "jq").Homepage.Should().Be("https://github.com/jqlang/jq");
        tools.Single(t => t.Id == "usage").Description.Should().BeNull();
    }

    [TestMethod]
    public void The_plain_table_has_names_and_backends_and_no_header_row()
    {
        var tools = MiseRegistryOutput.ParseTable(Fixture.Read("mise/registry.txt"));

        tools.Select(t => t.Id).Should().Equal("jq", "node", "ripgrep", "ripgrep-all", "usage");
        tools.Single(t => t.Id == "ripgrep").OtherIds.Should().Equal("aqua:BurntSushi/ripgrep", "asdf:https://gitlab.com/wt0f/asdf-ripgrep");
    }

    [TestMethod]
    public async Task A_search_finds_by_alias_and_description_and_marks_what_is_installed()
    {
        var source = new MiseSearchSource(Mise(Results.Ok(Fixture.Read("mise/registry.json"))), new FakeTransport().Target);

        (await source.SearchAsync("rg")).Hits.Select(h => h.Id).Should().Equal("ripgrep", "ripgrep-all");
        (await source.SearchAsync("JSON")).Hits.Select(h => h.Id).Should().Equal("jq");
        (await source.SearchAsync("node")).Hits.Single().Installed.Should().BeTrue();
        (await source.SearchAsync("ripgrep")).Hits.Should().AllSatisfy(h => h.Installed.Should().BeFalse());
    }

    [TestMethod]
    public async Task A_mise_without_json_is_searched_through_its_table()
    {
        var transport = Mise(Results.Fail("error: unexpected argument '--json' found", 2))
            .Expect(c => c.Arguments is ["registry"], Results.Ok(Fixture.Read("mise/registry.txt")));

        var result = await new MiseSearchSource(transport, transport.Target).SearchAsync("ripgrep");

        result.Hits.Select(h => h.Id).Should().Equal("ripgrep", "ripgrep-all");
    }

    [TestMethod]
    public async Task No_mise_is_unavailable_and_says_so()
    {
        var transport = new FakeTransport().Expect(c => true, Results.NotStarted());

        var result = await new MiseSearchSource(transport, transport.Target).SearchAsync("ripgrep");

        result.Should().BeEquivalentTo(new { Outcome = SearchOutcome.Unavailable, Message = "mise isn't installed here, so its registry wasn't searched. Settings (,) installs it: i on mise's row." });
    }
}
