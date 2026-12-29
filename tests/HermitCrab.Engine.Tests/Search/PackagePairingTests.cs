using HermitCrab.Engine.Search;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Search.PairingFixtures;

namespace HermitCrab.Engine.Tests.Search;

/// <summary>
/// Pairing against the hand-checked answer keys in Fixtures/pairing, with no network: any wrong pair fails, and the
/// number of right ones is held, so a change that offers fewer says so. A change that offers more updates the
/// numbers here on purpose. unseen-80.tsv is the check nobody tunes against.
/// <para>Of the misses, four are casks Homebrew has disabled (alacritty, intellij-idea-ce, pycharm-ce, qbittorrent),
/// which are never offered; nine have a WinGet package with an MSIX installer (Slack, Notion, Teams…), never offered either; and some share only a repository with their counterpart (go-task's WinGet package is
/// "Task", git-delta's "delta"): a repository alone also pairs the BLAKE3 library with b3sum, so a name is
/// required.</para>
/// </summary>
[TestClass]
public sealed class PackagePairingTests
{
    [TestMethod]
    public async Task Homebrew_to_winget_offers_no_wrong_pair_and_finds_the_measured_number()
    {
        var answers = Answers("mac-to-winget.tsv");
        var pairs = await Pairing(Target(TargetOs.MacOS), Online()).SuggestAllAsync([.. answers.Select(a => Brew(a.From))]);

        var (right, none, wrong, missed) = Score(answers, pairs);

        wrong.Should().BeEmpty();
        (right, none, missed.Count).Should().Be((112, 22, 31), $"missed: {string.Join(", ", missed)}");
    }

    [TestMethod]
    public async Task Winget_to_homebrew_offers_no_wrong_pair_and_finds_the_measured_number()
    {
        var answers = Answers("windows-to-homebrew.tsv");
        var pairs = await Pairing(Target(TargetOs.Windows), Online())
            .SuggestAllAsync([.. answers.Select(a => new PackageRef(PackageSourceKind.Winget, a.From))]);

        var (right, none, wrong, missed) = Score(answers, pairs);

        wrong.Should().BeEmpty();
        (right, none, missed.Count).Should().Be((113, 21, 29), $"missed: {string.Join(", ", missed)}");
    }

    [TestMethod]
    public async Task Unseen_packages_get_no_wrong_pair()
    {
        var answers = Answers("unseen-80.tsv");
        var pairs = await Pairing(Target(TargetOs.MacOS), Online()).SuggestAllAsync([.. answers.Select(a => Brew(a.From))]);

        var (right, none, wrong, missed) = Score(answers, pairs);

        wrong.Should().BeEmpty();
        (right, none, missed.Count).Should().Be((21, 55, 4), $"missed: {string.Join(", ", missed)}");
    }

    [TestMethod]
    [DataRow("cask:warp", "Warp.Warp", DisplayName = "warp is the terminal, not Cloudflare's WARP (whose moniker is warp)")]
    [DataRow("formula:task", null, DisplayName = "task is Taskwarrior, not go-task's Task.Task")]
    [DataRow("formula:go-task", null, DisplayName = "go-task shares only a repository with Task.Task, whose name is Task: missed, not guessed")]
    [DataRow("formula:blake3", null, DisplayName = "blake3 is the library; b3sum, from the same repository, is the command")]
    [DataRow("cask:temurin@17", null, DisplayName = "temurin@17 is never another version's Temurin (missed: only WinGet's id says 17)")]
    [DataRow("cask:firefox", "Mozilla.Firefox", DisplayName = "firefox is Firefox, not a locale's build or the MSIX one")]
    [DataRow("cask:firefox@nightly", null, DisplayName = "firefox@nightly has only an MSIX build")]
    [DataRow("formula:git", null, DisplayName = "git: neither Git.Git (Git for Windows' site) nor Microsoft.Git shares an address with git-scm.com")]
    [DataRow("formula:helm", "Helm.Helm", DisplayName = "helm is Kubernetes' Helm, not the Helm synthesizer")]
    [DataRow("formula:opentofu", "OpenTofu.Tofu", DisplayName = "opentofu is OpenTofu.Tofu, not its alpha")]
    [DataRow("formula:mise", null, DisplayName = "mise's WinGet package is refused, so it isn't offered")]
    [DataRow("cask:slack", null, DisplayName = "Slack's WinGet package has an MSIX installer beside its exe, so it isn't offered")]
    public async Task The_awkward_ones(string from, string? expected)
    {
        var pair = await Pairing(Target(TargetOs.MacOS), Online()).SuggestAsync(Brew(from));

        pair?.Package.Id.Should().Be(expected);
        (pair is null).Should().Be(expected is null, $"got {pair?.Package.Id}");
    }

    /// <summary>Called from a screen's thread, even with both indexes loaded and the manifest cached, when nothing
    /// would wait: the scan over every index entry isn't done before the call returns.</summary>
    [TestMethod]
    public async Task A_suggestion_hands_its_caller_back_before_it_reads_the_indexes()
    {
        var pairing = Pairing(Target(TargetOs.MacOS), Online());
        await pairing.WarmAsync();
        await pairing.SuggestAsync(Brew("cask:firefox"));

        var again = pairing.SuggestAsync(Brew("cask:firefox"));

        again.IsCompleted.Should().BeFalse();
        (await again)!.Package.Id.Should().Be("Mozilla.Firefox");
    }

    [TestMethod]
    public async Task A_pair_shows_the_other_package_with_its_publisher_homepage_and_why()
    {
        var mac = await Pairing(Target(TargetOs.MacOS), Online()).SuggestAsync(Brew("cask:firefox"));
        var windows = await Pairing(Target(TargetOs.Windows), Online()).SuggestAsync(new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"));

        mac.Should().BeEquivalentTo(new
        {
            Package = new PackageRef(PackageSourceKind.Winget, "Mozilla.Firefox"),
            Name = "Mozilla Firefox (en-US)",
            Publisher = "Mozilla",
            Homepage = "https://www.mozilla.org/firefox/",
        });
        mac!.Why.Should().StartWith("The same name, and");
        windows.Should().BeEquivalentTo(new { Package = new PackageRef(PackageSourceKind.BrewCask, "firefox"), Name = "Mozilla Firefox", Publisher = (string?)null });
        windows!.Homepage.Should().StartWith("https://www.mozilla.org/");
    }

    [TestMethod]
    public async Task A_pasted_list_of_30_apps_costs_the_measured_requests_and_nothing_once_cached()
    {
        var apps = Answers("mac-to-winget.tsv").Where(a => a.From.StartsWith("cask:", StringComparison.Ordinal)).Take(30).Select(a => Brew(a.From)).ToList();
        var transport = Target(TargetOs.MacOS);
        var downloader = Online();

        await Pairing(transport, downloader).SuggestAllAsync(apps);
        var first = downloader.Requests;
        await Pairing(transport, downloader).SuggestAllAsync(apps);   // a new session, the same day: everything from the cache

        apps.Should().HaveCount(30);
        first.Count(r => r.Url.AbsoluteUri.StartsWith(WingetManifests.Cdn + "packages/", StringComparison.Ordinal)).Should().Be(32, "one version list per WinGet package compared, however many of the 30 compare it");
        first.Should().HaveCount(3 + 32 + 32, "Homebrew's two index files, WinGet's index, and each manifest fetched with its version list");
        downloader.Requests.Should().HaveCount(first.Count);
    }

    // Two WinGet packages for the cask foo: Foo.Foo by its name (the stronger), Acme.Other by its moniker, whose
    // homepage is foo's. Whatever happens to Foo.Foo, Acme.Other would match on its own.
    private const string FooHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OtherHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static WingetManifest FooManifest(bool msix, string homepage = "https://foo.example/") =>
        new("Foo.Foo", FooHash, "1.0", "Foo", "Foo Inc.", null, homepage, null, [homepage + "FooSetup.exe"], msix);

    private static FakeTransport FooAndAWeakerMatch(params WingetManifest[] cached)
    {
        const string caches = "/Users/tester/Library/Caches/hermitcrab/";
        var brew = new BrewIndexFile(Now, null, null, [],
            [new BrewIndexEntry("foo", "Foo", null, "1.0", "https://foo.example/", [], false, "https://foo.example/Foo.dmg")], BrewSearchSource.IndexFormat);
        var winget = new WingetIndexFile(Now, null,
            [new WingetIndexEntry("Foo.Foo", "Foo", null, "1.0", FooHash, ["foo"], [], []), new WingetIndexEntry("Acme.Other", "Other", "foo", "2.0", OtherHash, ["acme"], [], [])],
            WingetIndex.IndexFormat);
        WingetManifest other = new("Acme.Other", OtherHash, "2.0", "Other", "Acme", null, "https://foo.example/", null, ["https://acme.example/Other.exe"], false);
        return Target(TargetOs.MacOS)
            .WithFile(caches + "brew-index.json", System.Text.Json.JsonSerializer.Serialize(brew, BrewIndexJsonContext.Default.BrewIndexFile))
            .WithFile(caches + "winget-index.json", System.Text.Json.JsonSerializer.Serialize(winget, WingetIndexJsonContext.Default.WingetIndexFile))
            .WithFile(caches + "winget-manifests.json", System.Text.Json.JsonSerializer.Serialize(
                new WingetManifestFile(WingetManifests.CacheFormat, [other, .. cached]), WingetManifestJsonContext.Default.WingetManifestFile));
    }

    [TestMethod]
    public async Task When_the_best_candidate_can_be_read_it_is_offered_over_a_weaker_match()
    {
        var pair = await Pairing(FooAndAWeakerMatch(FooManifest(msix: false)), new FakeDownloader()).SuggestAsync(Brew("cask:foo"));

        pair!.Package.Id.Should().Be("Foo.Foo");
    }

    [TestMethod]
    public async Task When_the_best_candidate_cannot_be_downloaded_a_weaker_match_is_not_offered_instead()
    {
        var downloader = new FakeDownloader();

        var pair = await Pairing(FooAndAWeakerMatch(), downloader).SuggestAsync(Brew("cask:foo"));

        pair.Should().BeNull("Foo.Foo may have been the right package");
        downloader.Requests.Select(r => r.Url).Should().Equal(WingetManifests.VersionDataUrl("Foo.Foo", FooHash));
    }

    [TestMethod]
    public async Task When_the_best_candidate_is_refused_for_its_msix_installer_a_weaker_match_is_not_offered_instead()
    {
        var pair = await Pairing(FooAndAWeakerMatch(FooManifest(msix: true)), new FakeDownloader()).SuggestAsync(Brew("cask:foo"));

        pair.Should().BeNull("Foo.Foo is foo's own package, and it can't be offered");
    }

    [TestMethod]
    public async Task An_msix_candidate_from_somewhere_else_does_not_stop_the_right_one()
    {
        var pair = await Pairing(FooAndAWeakerMatch(FooManifest(msix: true, homepage: "https://elsewhere.example/")), new FakeDownloader()).SuggestAsync(Brew("cask:foo"));

        pair!.Package.Id.Should().Be("Acme.Other", "Foo.Foo shares only a name, so it was never foo's");
    }

    [TestMethod]
    public async Task A_mise_tool_is_never_paired_and_costs_nothing()
    {
        var downloader = new FakeDownloader();

        var pair = await Pairing(Target(TargetOs.MacOS), downloader).SuggestAsync(new PackageRef(PackageSourceKind.Mise, "node"));

        pair.Should().BeNull();
        downloader.Requests.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Offline_there_is_no_pair_and_no_error()
    {
        var pairs = await Pairing(Target(TargetOs.MacOS), new FakeDownloader()).SuggestAllAsync([Brew("cask:firefox"), Brew("formula:git")]);

        pairs.Should().AllSatisfy(p => p.Should().BeNull()).And.HaveCount(2);
    }

    /// <summary>Offline isn't "no match": the lookup says it couldn't look, so the screen doesn't tell the person there's
    /// no equivalent, and says which index didn't download and why.</summary>
    [TestMethod]
    public async Task Offline_a_lookup_says_it_could_not_look_and_why()
    {
        var lookup = await Pairing(Target(TargetOs.MacOS), new FakeDownloader()).LookUpAsync(Brew("cask:firefox"));

        lookup.Looked.Should().BeFalse();
        lookup.Pair.Should().BeNull();
        lookup.Problem.Should().Be("Homebrew's index didn't download: couldn't reach formulae.brew.sh: offline");
        lookup.Detail.Should().StartWith("Homebrew's index didn't download: ");
    }

    /// <summary>With Homebrew's index in and WinGet's not, it's WinGet's the reason names.</summary>
    [TestMethod]
    public async Task Without_wingets_index_the_reason_names_it()
    {
        var downloader = new FakeDownloader()
            .Serve(BrewSearchSource.FormulaUrl, Fixtures.Fixture.Read("pairing/brew-formula.json"))
            .Serve(BrewSearchSource.CaskUrl, Fixtures.Fixture.Read("pairing/brew-cask.json"));

        var lookup = await Pairing(Target(TargetOs.Windows), downloader).LookUpAsync(Brew("cask:firefox"));

        lookup.Looked.Should().BeFalse();
        lookup.Problem.Should().Be("WinGet's index didn't download: couldn't reach formulae.brew.sh: offline");
    }

    /// <summary>A lookup that couldn't look isn't remembered: the next one on the same pairing downloads again, so
    /// pressing e again really tries again. First with neither index, then with Homebrew's alone.</summary>
    [TestMethod]
    public async Task A_lookup_that_could_not_look_tries_again_the_next_time()
    {
        RequireSqlite();
        var nothing = new FakeDownloader();
        var brewOnly = new FakeDownloader()
            .Serve(BrewSearchSource.FormulaUrl, Fixtures.Fixture.Read("pairing/brew-formula.json"))
            .Serve(BrewSearchSource.CaskUrl, Fixtures.Fixture.Read("pairing/brew-cask.json"));

        foreach (var downloader in new[] { nothing, brewOnly })
        {
            var pairing = Pairing(Target(TargetOs.Windows), downloader);

            var offline = await pairing.LookUpAsync(Brew("cask:firefox"));
            Online(downloader);
            var online = await pairing.LookUpAsync(Brew("cask:firefox"));

            offline.Looked.Should().BeFalse();
            online.Pair!.Package.Id.Should().Be("Mozilla.Firefox", "the failed load wasn't kept, so the second lookup downloaded again");
        }
    }

    [TestMethod]
    public async Task With_the_indexes_but_no_manifests_a_lookup_says_it_could_not_look()
    {
        RequireSqlite();
        var downloader = new FakeDownloader()
            .Serve(BrewSearchSource.FormulaUrl, Fixtures.Fixture.Read("pairing/brew-formula.json"))
            .Serve(BrewSearchSource.CaskUrl, Fixtures.Fixture.Read("pairing/brew-cask.json"))
            .Serve(WingetIndex.IndexUrl, Bytes("source2.msix"));

        var lookup = await Pairing(Target(TargetOs.MacOS), downloader).LookUpAsync(Brew("cask:firefox"));

        lookup.Looked.Should().BeFalse("firefox's manifests couldn't be read, so one of them may have been its package");
        lookup.Problem.Should().MatchRegex(@"^Mozilla\.Firefox[A-Za-z.]*'s manifest didn't download: couldn't reach formulae\.brew\.sh: offline$");
        lookup.Detail.Should().Contain("cdn.winget.microsoft.com/cache/packages/Mozilla.Firefox");
    }

    /// <summary>Online, a match is found and a package with nothing to match is a normal answer, not a failure; the
    /// lookups for a list come back each with its place in it.</summary>
    [TestMethod]
    public async Task Online_a_lookup_finds_the_match_or_says_there_is_none_and_one_for_a_list_answers_each()
    {
        var pairing = Pairing(Target(TargetOs.MacOS), Online());
        var asked = new[] { Brew("cask:firefox"), Brew("formula:no-such-formula-anywhere") };

        var answers = new Dictionary<int, PairLookup>();
        await foreach (var (index, lookup) in pairing.LookUpAllAsync(asked))
        {
            answers[index] = lookup;
        }

        answers.Keys.Should().BeEquivalentTo([0, 1]);
        answers[0].Pair!.Package.Id.Should().Be("Mozilla.Firefox");
        answers[1].Should().Be(PairLookup.None, "it isn't in Homebrew's index, so there's nothing to match and nothing failed");
    }

    [TestMethod]
    public async Task With_the_indexes_but_no_manifests_there_is_no_pair()
    {
        RequireSqlite();
        var downloader = new FakeDownloader()
            .Serve(BrewSearchSource.FormulaUrl, Fixtures.Fixture.Read("pairing/brew-formula.json"))
            .Serve(BrewSearchSource.CaskUrl, Fixtures.Fixture.Read("pairing/brew-cask.json"))
            .Serve(WingetIndex.IndexUrl, Bytes("source2.msix"));

        var pair = await Pairing(Target(TargetOs.MacOS), downloader).SuggestAsync(Brew("cask:firefox"));

        pair.Should().BeNull();
    }

    [TestMethod]
    public async Task Cancelling_stops_the_downloads_and_says_so()
    {
        var downloader = new FakeDownloader().Hang(WingetIndex.IndexUrl);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var suggesting = () => Pairing(Target(TargetOs.MacOS), downloader).SuggestAllAsync([Brew("cask:firefox")], cancel.Token);

        await suggesting.Should().ThrowAsync<OperationCanceledException>();
    }
}
