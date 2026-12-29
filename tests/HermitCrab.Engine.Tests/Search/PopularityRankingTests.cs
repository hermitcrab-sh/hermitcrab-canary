using System.Text.Json;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Search;

/// <summary>Homebrew's install analytics blended into the search's order, from trimmed copies of the live files
/// (Fixtures/brew/analytics-*-30d.json).</summary>
[TestClass]
public sealed class PopularityRankingTests
{
    private const string AnalyticsCache = "/Users/tester/Library/Caches/hermitcrab/brew-analytics.json";
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static BrewIndexEntry Entry(string name, string? title = null, string? description = null) =>
        new(name, title, description ?? name, "1", null, [], false);

    /// <summary>What the live index has for "chrome", cut down: three formulae starting with it, and casks that
    /// start with it or only contain it.</summary>
    private static readonly BrewIndexFile Chrome = new(Now, null, null,
        [Entry("chrome-cli"), Entry("chrome-export"), Entry("chrome-devtools-mcp")],
        [Entry("google-chrome", "Google Chrome"), Entry("google-chrome@beta", "Google Chrome Beta"), Entry("google-chrome@canary", "Google Chrome Canary"),
            Entry("chrome-remote-desktop-host", "Chrome Remote Desktop")]);

    /// <summary>The order the names alone give, as before popularity counted.</summary>
    private static readonly string[] ChromeByName =
        ["chrome-cli", "chrome-export", "chrome-devtools-mcp", "chrome-remote-desktop-host", "google-chrome", "google-chrome@beta", "google-chrome@canary"];

    private static async Task<IReadOnlyDictionary<string, long>> Read(string fixture)
    {
        await using var body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Fixture.Read(fixture)));
        return await BrewSearchSource.ReadAnalyticsAsync(body, default);
    }

    private static async Task<BrewAnalyticsFile> Analytics() =>
        new(Now, null, null, await Read("brew/analytics-formula-30d.json"), await Read("brew/analytics-cask-30d.json"));

    private static FakeDownloader Online(bool analytics = true)
    {
        var downloader = new FakeDownloader()
            .Serve(BrewSearchSource.FormulaUrl, Fixture.Read("brew/api-formula.json"), "W/\"f1\"")
            .Serve(BrewSearchSource.CaskUrl, Fixture.Read("brew/api-cask.json"), "W/\"c1\"");
        return analytics
            ? downloader.Serve(BrewSearchSource.FormulaAnalyticsUrl, Fixture.Read("brew/analytics-formula-30d.json"), "W/\"fa1\"")
                .Serve(BrewSearchSource.CaskAnalyticsUrl, Fixture.Read("brew/analytics-cask-30d.json"), "W/\"ca1\"")
            : downloader;
    }

    private static FakeTransport Mac() => new FakeTransport()
        .Expect(c => c.Arguments is ["list", "--formula", "--versions"], Results.Ok(""))
        .Expect(c => c.Arguments is ["list", "--cask", "--versions"], Results.Ok(""));

    private static BrewSearchSource Source(FakeTransport transport, IIndexDownloader downloader, DateTimeOffset? now = null) =>
        new(transport, transport.Target with { Os = TargetOs.MacOS }, downloader, new FixedClock(now ?? Now));

    [TestMethod]
    public async Task The_analytics_files_count_installs_by_name_with_their_thousands_separators_and_taps_in_full()
    {
        var formulae = await Read("brew/analytics-formula-30d.json");
        var casks = await Read("brew/analytics-cask-30d.json");

        formulae["git"].Should().Be(116_970);
        formulae["aeroxy/tap/chrome-devtools"].Should().Be(14);
        formulae.Should().NotContainKey("chrome-devtools", "a tap's package is counted under its full name only");
        casks["google-chrome"].Should().Be(65_007);
        casks["GOOGLE-CHROME"].Should().Be(65_007);
        casks["caligraltd/tap/google-chrome-linux"].Should().Be(73);
    }

    [TestMethod]
    public void A_tap_package_gets_its_own_count_and_a_core_package_of_the_same_short_name_does_not()
    {
        var analytics = new BrewAnalyticsFile(Now, null, null, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["aeroxy/tap/chrome-devtools"] = 14 }, null);

        analytics.Installs(new PackageHit(new PackageRef(PackageSourceKind.BrewFormula, "aeroxy/tap/chrome-devtools"), "chrome-devtools")).Should().Be(14);
        analytics.Installs(new PackageHit(new PackageRef(PackageSourceKind.BrewFormula, "chrome-devtools"), "chrome-devtools")).Should().Be(0);
        analytics.Installs(new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "aeroxy/tap/chrome-devtools"), "chrome-devtools")).Should().BeNull("a formula's count isn't a cask's, and there are no cask analytics");
    }

    [TestMethod]
    public void An_exact_name_wins_outright_however_popular_the_rest()
    {
        SearchText.Score(0, 0).Should().BeLessThan(SearchText.Score(1, 0));
        SearchText.Score(1, 0).Should().BeLessThan(SearchText.Score(2, 1_000_000_000_000));
        SearchText.Score(0, 0).Should().BeLessThan(SearchText.Score(2, long.MaxValue));
    }

    [TestMethod]
    public void A_hundred_times_the_installs_passes_one_step_of_match_and_ten_times_does_not()
    {
        SearchText.Score(3, 10_000).Should().BeLessThan(SearchText.Score(2, 100), "a name containing the query, a hundred times as popular as one starting with it");
        SearchText.Score(3, 1_000).Should().BeGreaterThan(SearchText.Score(2, 100), "ten times as popular isn't enough");
        SearchText.Score(2, 99).Should().Be(SearchText.Score(2, 10), "the same order of magnitude is the same score, so the names decide");
        SearchText.Score(4, 0).Should().Be(4 * 5, "with no installs the score is the rank's");
    }

    [TestMethod]
    [DataRow(0L, 0)]
    [DataRow(9L, 0)]
    [DataRow(10L, 1)]
    [DataRow(65_007L, 4)]
    [DataRow(1_000_000L, 6)]
    public void Orders_of_magnitude_are_counted_exactly(long installs, int magnitude) =>
        SearchText.Magnitude(installs).Should().Be(magnitude);

    [TestMethod]
    public async Task Chrome_finds_google_chrome_first()
    {
        var hits = BrewSearchSource.Find(Chrome, "chrome", await Analytics());

        hits.Select(h => h.Id).Should().Equal(
            "google-chrome", "chrome-devtools-mcp", "chrome-remote-desktop-host", "google-chrome@canary", "chrome-cli", "chrome-export", "google-chrome@beta");
    }

    [TestMethod]
    public void Without_analytics_the_names_alone_decide_as_before()
    {
        BrewSearchSource.Find(Chrome, "chrome").Select(h => h.Id).Should().Equal(ChromeByName);
        BrewSearchSource.Find(Chrome, "chrome", new BrewAnalyticsFile(Now, null, null, new Dictionary<string, long>(), new Dictionary<string, long>()))
            .Select(h => h.Id).Should().Equal(ChromeByName);
    }

    [TestMethod]
    public void Git_is_git_first_even_when_something_containing_it_is_installed_far_more()
    {
        var file = new BrewIndexFile(Now, null, null, [Entry("git-lfs"), Entry("lazygit"), Entry("git")], [Entry("github", "GitHub Desktop")]);
        var analytics = new BrewAnalyticsFile(Now, null, null,
            new Dictionary<string, long> { ["git-lfs"] = 50_000_000, ["lazygit"] = 31_687 }, new Dictionary<string, long> { ["github"] = 13_656 });

        BrewSearchSource.Find(file, "git", analytics).Select(h => h.Id).Should().Equal("git", "git-lfs", "github", "lazygit");
    }

    [TestMethod]
    public async Task A_package_the_analytics_dont_list_counts_as_never_installed_and_is_still_found()
    {
        var file = Chrome with { Formulae = [.. Chrome.Formulae, Entry("chrome-newthing")] };

        var hits = BrewSearchSource.Find(file, "chrome", await Analytics());

        hits.Select(h => h.Id).Should().EndWith(["chrome-export", "google-chrome@beta", "chrome-newthing"],
            "below chrome-export's tens of installs, and below google-chrome@beta's hundreds, a hundred times more though it only contains the query");
    }

    [TestMethod]
    public void Ties_keep_the_shorter_name_then_the_name_not_the_bigger_count()
    {
        var installs = new Dictionary<string, long> { ["chrome-aab"] = 900, ["chrome-zz"] = 100, ["chrome-aaa"] = 500 };
        var file = new BrewIndexFile(Now, null, null, [Entry("chrome-aab"), Entry("chrome-zz"), Entry("chrome-aaa")], []);

        BrewSearchSource.Find(file, "chrome", new BrewAnalyticsFile(Now, null, null, installs, null)).Select(h => h.Id)
            .Should().Equal("chrome-zz", "chrome-aaa", "chrome-aab");
        SearchText.Best(installs.Keys, "chrome", n => (n, [], null), 10, n => installs[n])
            .Should().Equal(["chrome-zz", "chrome-aaa", "chrome-aab"], "each source's own ranking, before Homebrew merges its two, keeps the same order");
    }

    [TestMethod]
    public async Task A_search_carries_each_homebrew_results_installs_and_caches_the_analytics_beside_the_index()
    {
        var transport = Mac();

        var result = await Source(transport, Online()).SearchAsync("firefox");

        result.Hits.Select(h => (h.Id, h.Installs)).Should().Equal(("firefox", 36_755L), ("firefox@esr", 201L));
        result.Message.Should().BeNull();
        var cached = JsonSerializer.Deserialize(transport.Files[AnalyticsCache], BrewIndexJsonContext.Default.BrewAnalyticsFile)!;
        cached.Should().BeEquivalentTo(new { Fetched = Now, FormulaETag = "W/\"fa1\"", CaskETag = "W/\"ca1\"" });
        cached.Casks!["google-chrome"].Should().Be(65_007);

        var offline = new FakeDownloader();
        var again = await Source(transport, offline, Now.AddHours(23)).SearchAsync("firefox");

        offline.Requests.Should().BeEmpty("a day-old cache is fresh enough for both");
        again.Hits[0].Installs.Should().Be(36_755);
    }

    [TestMethod]
    public async Task Analytics_that_dont_download_leave_the_search_working_in_the_old_order_and_say_nothing()
    {
        var transport = Mac();

        var result = await Source(transport, Online(analytics: false)).SearchAsync("ripgrep");

        result.Outcome.Should().Be(SearchOutcome.Answered);
        result.Hits.Select(h => h.Id).Should().Equal("ripgrep", "ripgrep-all");
        result.Hits.Should().AllSatisfy(h => h.Installs.Should().BeNull());
        result.Message.Should().BeNull();
        transport.Files.Should().ContainKey("/Users/tester/Library/Caches/hermitcrab/brew-index.json")
            .And.NotContainKey(AnalyticsCache, "nothing to save, so the next search box tries again");
    }

    [TestMethod]
    public async Task Analytics_still_downloading_dont_hold_up_the_results_which_are_ranked_by_name_meanwhile()
    {
        var source = new BrewSearchSource(Mac(), Mac().Target with { Os = TargetOs.MacOS }, Online(analytics: false).Hang(BrewSearchSource.FormulaAnalyticsUrl), new FixedClock(Now))
        {
            AnalyticsWait = TimeSpan.FromMilliseconds(50),
        };

        var result = await source.SearchAsync("ripgrep").WaitAsync(TimeSpan.FromSeconds(10));

        result.Outcome.Should().Be(SearchOutcome.Answered);
        result.Hits.Select(h => h.Id).Should().Equal("ripgrep", "ripgrep-all");
        result.Hits.Should().AllSatisfy(h => h.Installs.Should().BeNull());
    }

    [TestMethod]
    public async Task When_only_the_cask_analytics_fail_casks_have_no_count_rather_than_zero_and_formulae_keep_theirs()
    {
        var downloader = new FakeDownloader()
            .Serve(BrewSearchSource.FormulaUrl, Fixture.Read("brew/api-formula.json"))
            .Serve(BrewSearchSource.CaskUrl, Fixture.Read("brew/api-cask.json"))
            .Serve(BrewSearchSource.FormulaAnalyticsUrl, Fixture.Read("brew/analytics-formula-30d.json"));
        var transport = Mac();

        var source = Source(transport, downloader);
        var firefox = await source.SearchAsync("firefox");
        var ripgrep = await source.SearchAsync("ripgrep");

        firefox.Hits.Should().NotBeEmpty().And.AllSatisfy(h => h.Installs.Should().BeNull());
        ripgrep.Hits.Select(h => (h.Id, h.Installs)).Should().Equal(("ripgrep", 81_564L), ("ripgrep-all", 331L));
        transport.Files.Should().NotContainKey(AnalyticsCache, "half the analytics isn't saved, so the next search box tries again");
    }

    [TestMethod]
    public async Task Offline_stale_analytics_are_still_used_and_not_saved_as_fresh()
    {
        var transport = Mac();
        await Source(transport, Online()).SearchAsync("firefox");

        var result = await Source(transport, new FakeDownloader(), Now.AddDays(3)).SearchAsync("firefox");

        result.Hits[0].Installs.Should().Be(36_755);
        JsonSerializer.Deserialize(transport.Files[AnalyticsCache], BrewIndexJsonContext.Default.BrewAnalyticsFile)!.Fetched.Should().Be(Now);
    }

    [TestMethod]
    public async Task A_cached_analytics_file_that_isnt_json_is_downloaded_again()
    {
        var transport = Mac().WithFile(AnalyticsCache, "{not json");

        var result = await Source(transport, Online()).SearchAsync("firefox");

        result.Hits[0].Installs.Should().Be(36_755);
    }
}
