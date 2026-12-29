using System.Text.Json;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Search;

[TestClass]
public sealed class BrewSearchTests
{
    private const string Cache = "/Users/tester/Library/Caches/hermitcrab/brew-index.json";
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static FakeDownloader Online() => new FakeDownloader()
        .Serve(BrewSearchSource.FormulaUrl, Fixture.Read("brew/api-formula.json"), "W/\"f1\"")
        .Serve(BrewSearchSource.CaskUrl, Fixture.Read("brew/api-cask.json"), "W/\"c1\"")
        .Serve(BrewSearchSource.FormulaAnalyticsUrl, Fixture.Read("brew/analytics-formula-30d.json"), "W/\"fa1\"")
        .Serve(BrewSearchSource.CaskAnalyticsUrl, Fixture.Read("brew/analytics-cask-30d.json"), "W/\"ca1\"");

    /// <summary>A Mac with brew, whose list commands say what's installed.</summary>
    private static FakeTransport Mac() => new FakeTransport()
        .Expect(c => c.Arguments is ["list", "--formula", "--versions"], Results.Ok("ripgrep 15.2.0\ngit 2.52.0\n"))
        .Expect(c => c.Arguments is ["list", "--cask", "--versions"], Results.Ok("ghostty 1.3.1\n"));

    private static BrewSearchSource Source(FakeTransport transport, IIndexDownloader downloader, TargetOs os = TargetOs.MacOS) =>
        new(transport, transport.Target with { Os = os }, downloader, new FixedClock(Now));

    [TestMethod]
    public async Task The_api_index_keeps_names_aliases_versions_and_descriptions_and_drops_disabled_formulae()
    {
        await using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Fixture.Read("brew/api-formula.json")));

        var entries = await BrewSearchSource.ReadFormulaeAsync(body, default);

        entries.Select(e => e.Name).Should().BeEquivalentTo("git", "ripgrep", "ripgrep-all", "aamath");
        entries.Single(e => e.Name == "ripgrep").Should().BeEquivalentTo(new
        {
            Description = "Search tool like grep and The Silver Searcher",
            Version = "15.2.0",
            Homepage = "https://github.com/BurntSushi/ripgrep",
            Others = new[] { "rg" },
            Deprecated = false,
        });
        entries.Single(e => e.Name == "aamath").Deprecated.Should().BeTrue();
    }

    [TestMethod]
    public async Task A_cask_is_found_by_its_own_name_and_one_with_no_description_is_described_by_it()
    {
        await using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Fixture.Read("brew/api-cask.json")));

        var entries = await BrewSearchSource.ReadCasksAsync(body, default);

        entries.Single(e => e.Name == "firefox").Should().BeEquivalentTo(new { Title = "Mozilla Firefox", Description = "Web browser", Version = "160.0" });
        BrewSearchSource.Entry(new BrewApiCask("tool", null, ["A Tool"], null, null, null, "1", false, false))!.Description.Should().Be("A Tool");
    }

    [TestMethod]
    public async Task A_formula_keeps_where_its_source_comes_from_and_a_cask_its_download()
    {
        const string formulae = """
            [{"name":"jq","urls":{"stable":{"url":"https://github.com/jqlang/jq/releases/download/jq-1.8.1/jq-1.8.1.tar.gz","checksum":"x"},"head":{"url":"https://github.com/jqlang/jq.git"}}},
             {"name":"tip","urls":{"head":{"url":"https://github.com/owner/tip.git","branch":"main"}}},
             {"name":"bare"}]
            """;
        await using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(formulae));

        var entries = await BrewSearchSource.ReadFormulaeAsync(body, default);

        entries.Select(e => e.Source).Should().Equal("https://github.com/jqlang/jq/releases/download/jq-1.8.1/jq-1.8.1.tar.gz", "https://github.com/owner/tip.git", null);
        BrewSearchSource.Entry(new BrewApiCask("tool", null, null, null, null, null, "1", false, false, "https://github.com/owner/tool/releases/download/v1/Tool.dmg"))!
            .Source.Should().Be("https://github.com/owner/tool/releases/download/v1/Tool.dmg");
    }

    /// <summary>A cache written before it kept each package's source has none of them: however fresh, it's
    /// downloaded again in full, not asked about by its ETags, which would only say the index hasn't changed.</summary>
    [TestMethod]
    public async Task A_cache_from_before_it_kept_sources_is_downloaded_again_in_full()
    {
        var transport = Mac();
        var old = new BrewIndexFile(Now, "W/\"f0\"", "W/\"c0\"", [new BrewIndexEntry("git", null, null, "2.0", null, [], false)], []);
        transport.WithFile(Cache, JsonSerializer.Serialize(old, BrewIndexJsonContext.Default.BrewIndexFile));
        var online = Online();

        var (file, message) = await Source(transport, online).LoadIndexAsync(default);

        online.Requests.Should().BeEquivalentTo([(BrewSearchSource.FormulaUrl, (string?)null), (BrewSearchSource.CaskUrl, (string?)null)]);
        message.Should().BeNull();
        file!.Format.Should().Be(BrewSearchSource.IndexFormat);
        JsonSerializer.Deserialize(transport.Files[Cache], BrewIndexJsonContext.Default.BrewIndexFile)!.Format.Should().Be(BrewSearchSource.IndexFormat);

        var (offline, why) = await Source(Mac().WithFile(Cache, JsonSerializer.Serialize(old, BrewIndexJsonContext.Default.BrewIndexFile)), new FakeDownloader()).LoadIndexAsync(default);
        offline!.Formulae.Select(e => e.Name).Should().Equal("git");
        why.Should().Contain("couldn't refresh it", "offline, the old cache is still searched");
    }

    [TestMethod]
    [DataRow("ripgrep", new[] { "ripgrep", "ripgrep-all" })]
    [DataRow("rg", new[] { "ripgrep", "ripgrep-all" })]
    [DataRow("silver searcher", new[] { "ripgrep" })]
    [DataRow("GIT", new[] { "git" })]
    public async Task A_query_matches_names_then_other_names_then_descriptions(string query, string[] expected)
    {
        var transport = Mac();

        var result = await Source(transport, Online()).SearchAsync(query);

        result.Hits.Where(h => h.Ref.Kind == PackageSourceKind.BrewFormula).Select(h => h.Id).Should().Equal(expected);
    }

    [TestMethod]
    public void The_name_itself_ranks_above_an_alias_a_prefix_and_a_description()
    {
        SearchText.Rank("rg", "rg", [], null).Should().Be(0);
        SearchText.Rank("rg", "ripgrep", ["rg"], null).Should().Be(1);
        SearchText.Rank("rip", "ripgrep", [], null).Should().Be(2);
        SearchText.Rank("grep", "ripgrep", [], null).Should().Be(3);
        SearchText.Rank("rga", "ripgrep-all", ["rga-cli"], null).Should().Be(4);
        SearchText.Rank("json", "jq", [], "Command-line JSON processor").Should().Be(5);
        SearchText.Rank("json yaml", "jq", [], "Command-line JSON processor").Should().BeNull();
    }

    /// <summary>As the live index answered "firefox": formulae that only mention it, and the cask it names.</summary>
    [TestMethod]
    public void Formulae_and_casks_are_ranked_together_so_the_cask_a_query_names_comes_first()
    {
        BrewIndexEntry Entry(string name, string? title, string description) => new(name, title, description, "1", null, [], false);
        var file = new BrewIndexFile(Now, null, null,
            [Entry("firefoxpwa", null, "Tool to install, manage and use Progressive Web Apps in Mozilla Firefox"), Entry("ffsend", null, "Easily and securely share files from the command-line")],
            [Entry("firefox", "Mozilla Firefox", "Web browser"), Entry("firefox@esr", "Mozilla Firefox ESR", "Web browser")]);

        BrewSearchSource.Find(file, "firefox").Select(h => h.Id).Should().Equal("firefox", "firefoxpwa", "firefox@esr");
    }

    [TestMethod]
    public async Task Results_are_marked_with_what_is_installed()
    {
        var result = await Source(Mac(), Online()).SearchAsync("firefox");

        result.Outcome.Should().Be(SearchOutcome.Answered);
        result.Hits.Should().AllSatisfy(h => h.Ref.Kind.Should().Be(PackageSourceKind.BrewCask));
        result.Hits.Select(h => h.Id).Should().Equal("firefox", "firefox@esr");
        result.Hits[0].Should().BeEquivalentTo(new { Name = "Mozilla Firefox", Installed = (bool?)false });

        var ripgrep = (await Source(Mac(), Online()).SearchAsync("ripgrep")).Hits[0];
        ripgrep.Installed.Should().BeTrue();
    }

    [TestMethod]
    public async Task The_downloaded_index_is_cached_with_its_etags_and_a_fresh_cache_is_searched_without_downloading()
    {
        var transport = Mac();
        await Source(transport, Online()).SearchAsync("git");

        var cached = JsonSerializer.Deserialize(transport.Files[Cache], BrewIndexJsonContext.Default.BrewIndexFile)!;
        cached.Should().BeEquivalentTo(new { Fetched = Now, FormulaETag = "W/\"f1\"", CaskETag = "W/\"c1\"" });
        transport.Files[Cache].Length.Should().BeLessThan(Fixture.Read("brew/api-formula.json").Length);

        var offline = new FakeDownloader();
        var again = await new BrewSearchSource(transport, transport.Target, offline, new FixedClock(Now.AddHours(23))).SearchAsync("git");

        offline.Requests.Should().BeEmpty();
        again.Hits.Select(h => h.Id).Should().Contain("git");
        again.Message.Should().BeNull();
    }

    [TestMethod]
    public async Task A_day_old_cache_is_refreshed_with_its_etags_and_an_unchanged_index_keeps_its_entries()
    {
        var transport = Mac();
        await Source(transport, Online()).SearchAsync("git");
        var unchanged = new FakeDownloader().Unchanged(BrewSearchSource.FormulaUrl, "W/\"f1\"").Unchanged(BrewSearchSource.CaskUrl, "W/\"c1\"")
            .Unchanged(BrewSearchSource.FormulaAnalyticsUrl, "W/\"fa1\"").Unchanged(BrewSearchSource.CaskAnalyticsUrl, "W/\"ca1\"");

        var result = await new BrewSearchSource(transport, transport.Target, unchanged, new FixedClock(Now.AddDays(2))).SearchAsync("git");

        unchanged.Requests.Should().BeEquivalentTo([
            (BrewSearchSource.FormulaUrl, "W/\"f1\""), (BrewSearchSource.CaskUrl, "W/\"c1\""),
            (BrewSearchSource.FormulaAnalyticsUrl, "W/\"fa1\""), (BrewSearchSource.CaskAnalyticsUrl, "W/\"ca1\"")]);
        result.Hits.Select(h => h.Id).Should().Contain("git");
        result.Hits.Single(h => h.Id == "git").Installs.Should().Be(116_970, "unchanged analytics keep their counts");
        result.Message.Should().BeNull();
        JsonSerializer.Deserialize(transport.Files[Cache], BrewIndexJsonContext.Default.BrewIndexFile)!.Fetched.Should().Be(Now.AddDays(2));
    }

    [TestMethod]
    public async Task Offline_a_stale_cache_is_searched_and_the_results_say_how_old_it_is()
    {
        var transport = Mac();
        await Source(transport, Online()).SearchAsync("git");

        var result = await new BrewSearchSource(transport, transport.Target, new FakeDownloader(), new FixedClock(Now.AddDays(3))).SearchAsync("git");

        result.Outcome.Should().Be(SearchOutcome.Answered);
        result.Hits.Select(h => h.Id).Should().Contain("git");
        result.Message.Should().StartWith("Homebrew's index from ").And.Contain("couldn't refresh it (couldn't reach formulae.brew.sh: offline)");
        JsonSerializer.Deserialize(transport.Files[Cache], BrewIndexJsonContext.Default.BrewIndexFile)!.Fetched.Should().Be(Now, "a failed refresh isn't saved as fresh");
    }

    [TestMethod]
    public async Task Offline_with_no_cache_brew_search_and_brew_info_answer_from_homebrews_own_index()
    {
        var transport = Mac()
            .Expect(c => c.Arguments is ["search", "--formula", "ripgrep"], Results.Ok(Fixture.Read("brew/search-formula-ripgrep.txt")))
            .Expect(c => c.Arguments is ["search", "--cask", "ripgrep"], Results.Fail(Fixture.Read("brew/search-none.stderr.txt")))
            .Expect(c => c.Arguments is ["info", "--json=v2", "--formula", ..], Results.Ok(Fixture.Read("brew/info-search.json")));

        var result = await Source(transport, new FakeDownloader()).SearchAsync("ripgrep");

        result.Outcome.Should().Be(SearchOutcome.Answered);
        result.Hits.Select(h => h.Id).Should().Equal("ripgrep", "ripgrep-all");
        result.Hits[0].Description.Should().Be("Search tool like grep and The Silver Searcher");
        result.Message.Should().Be("Couldn't download Homebrew's index (couldn't reach formulae.brew.sh: offline).");
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("info")).Which.Arguments.Should().EndWith(["ripgrep", "ripgrep-all"]);
        transport.Calls.Where(c => c.Arguments.Contains("search")).Should().AllSatisfy(c => c.Environment!["HOMEBREW_NO_AUTO_UPDATE"].Should().Be("1"));
    }

    [TestMethod]
    public async Task With_no_index_and_no_brew_it_says_so_rather_than_failing()
    {
        var transport = new FakeTransport().Expect(c => true, Results.NotStarted());

        var result = await Source(transport, new FakeDownloader()).SearchAsync("ripgrep");

        result.Outcome.Should().Be(SearchOutcome.Unavailable);
        result.Message.Should().Contain("Homebrew isn't installed here");
    }

    [TestMethod]
    [DataRow(TargetOs.Linux)]
    [DataRow(TargetOs.Windows)]
    public async Task Off_a_mac_casks_are_kept_for_pairing_but_only_formulae_are_searched(TargetOs os)
    {
        var downloader = Online();
        var transport = Mac();
        var source = Source(transport, downloader, os);

        var result = await source.SearchAsync("fire");

        downloader.Requests.Select(r => r.Url).Should().BeEquivalentTo([BrewSearchSource.FormulaUrl, BrewSearchSource.CaskUrl, BrewSearchSource.FormulaAnalyticsUrl]);
        result.Hits.Should().NotContain(h => h.Ref.Kind == PackageSourceKind.BrewCask);
        result.Message.Should().BeNull();
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("--cask"));
        (await source.PairingIndexAsync(default)).File!.Casks!.Select(c => c.Name).Should().Contain("firefox");
    }

    [TestMethod]
    public async Task Each_entry_keeps_where_it_downloads_from()
    {
        var file = (await Source(Mac(), Online()).PairingIndexAsync(default)).File;

        file!.Casks!.Single(e => e.Name == "firefox").Source.Should().StartWith("https://download-installer.cdn.mozilla.net/");
        BrewSearchSource.Entry(new BrewApiFormula("jq", null, null, null, null, null, null, false, false,
            new BrewApiUrls(new BrewApiUrl("https://github.com/jqlang/jq/releases/download/jq-1.8.2/jq-1.8.2.tar.gz"), new BrewApiUrl("https://github.com/jqlang/jq.git"))))!
            .Source.Should().Be("https://github.com/jqlang/jq/releases/download/jq-1.8.2/jq-1.8.2.tar.gz");
        BrewSearchSource.Entry(new BrewApiFormula("x", null, null, null, null, null, null, false, false, new BrewApiUrls(null, new BrewApiUrl("https://github.com/o/x.git"))))!
            .Source.Should().Be("https://github.com/o/x.git", "with no stable release, the repository it's built from");
    }

    [TestMethod]
    public async Task A_cache_in_an_older_format_is_downloaded_again_in_full_and_not_used_for_pairing_offline()
    {
        var old = new BrewIndexFile(Now, "W/\"f0\"", "W/\"c0\"", [new BrewIndexEntry("git", null, null, "2.0", null, [], false)], [], Format: 1);
        var transport = Mac().WithFile(Cache, JsonSerializer.Serialize(old, BrewIndexJsonContext.Default.BrewIndexFile));

        var offline = new BrewSearchSource(transport, transport.Target, new FakeDownloader(), new FixedClock(Now.AddHours(1)));
        (await offline.SearchAsync("git")).Hits.Select(h => h.Id).Should().Contain("git", "offline, the old cache is still searched");
        var pairing = await offline.PairingIndexAsync(default);
        pairing.File.Should().BeNull("an older cache has no download URLs to pair by");
        pairing.Problem.Should().Be("Homebrew's index didn't download: couldn't reach formulae.brew.sh: offline");

        var downloader = Online();
        await Source(transport, downloader).SearchAsync("git");

        downloader.Requests.Where(r => r.Url == BrewSearchSource.FormulaUrl || r.Url == BrewSearchSource.CaskUrl)
            .Should().AllSatisfy(r => r.ETag.Should().BeNull("its ETags describe what the old cache kept"));
        JsonSerializer.Deserialize(transport.Files[Cache], BrewIndexJsonContext.Default.BrewIndexFile)!.Format.Should().Be(BrewSearchSource.IndexFormat);
    }

    [TestMethod]
    public void Brew_search_output_is_one_name_a_line_without_headings()
    {
        BrewSearchOutput.Parse(Fixture.Read("brew/search-cask-firefox.txt")).Should().Equal(
            "firefox", "firefox@beta", "firefox@cn", "firefox@developer-edition", "firefox@esr", "firefox@nightly");
        BrewSearchOutput.Parse("==> Formulae\nripgrep\nripgrep-all\n\n==> Casks\nripme\n").Should().Equal("ripgrep", "ripgrep-all", "ripme");
    }

    [TestMethod]
    [DataRow("--version", "version")]
    [DataRow("  rip ", "rip")]
    [DataRow("-x", null)]
    public void A_query_never_reaches_a_command_as_an_option(string query, string? expected) =>
        BrewSearchSource.CommandQuery(query).Should().Be(expected);
}
