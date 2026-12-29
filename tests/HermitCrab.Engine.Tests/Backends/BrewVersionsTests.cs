using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class BrewVersionsTests
{
    private const string Brewfile = """
        brew "asciiquarium"
        brew "depot/tap/depot"
        brew "gh"
        brew "glib-utils"
        brew "cowsay"
        cask "claude-code"
        cask "antigravity-cli"
        cask "rigsmith/tap/clauderig-ui"
        mas "Xcode", id: 497799835
        """;

    private static readonly IReadOnlyList<CatalogItem> Items = BuildCatalog("items: []", BrewfileParser.Parse(Brewfile));

    private static readonly BrewInfo Info = BrewInfo.Parse(Fixture.Read("brew/info-installed.json"))!;

    private static bool IsBundleCheck(CommandRequest c) => c.Arguments is ["bundle", "check", ..];

    private static bool IsInfo(CommandRequest c) => c.Arguments is ["info", "--json=v2", "--installed"];

    private static bool IsIndexProbe(CommandRequest c) => c.Executable == "/bin/sh";

    private static PackageVersion? Find(string id, string subtype) => Info.Find(new NativeEntry(id) { Subtype = subtype });

    [TestMethod]
    public void Recorded_info_gives_installed_newest_and_brews_own_outdated_verdict()
    {
        Find("asciiquarium", "brew").Should().BeEquivalentTo(
            new PackageVersion("1.1_7", "1.1_7", false) { Index = "Homebrew" }, "the revision is part of both versions");
        Find("gh", "brew")!.UpdateAvailable.Should().BeFalse();
        Find("claude-code", "cask").Should().BeEquivalentTo(new PackageVersion("2.1.308", "2.1.311", true) { Index = "Homebrew" });
        Find("aws-c-auth", "brew").Should().BeEquivalentTo(
            new PackageVersion("1.0.0", "1.0.3_1", true) { Index = "Homebrew" }, "brew outdated printed 1.0.3_1 for it");
    }

    [TestMethod]
    public void A_tap_package_is_found_by_its_full_or_short_name_and_a_renamed_one_by_its_old_name()
    {
        Find("depot/tap/depot", "brew")!.Newest.Should().Be("2.103.10");
        Find("depot", "brew")!.Installed.Should().Be("2.102.4");
        Find("rigsmith/tap/clauderig-ui", "cask")!.UpdateAvailable.Should().BeTrue();
        Find("glib-utils", "brew")!.Installed.Should().Be("2.90.0", "glib-utils is glib's old name");
    }

    [TestMethod]
    public void With_several_kegs_installed_the_linked_one_counts()
    {
        Find("glib", "brew").Should().BeEquivalentTo(new PackageVersion("2.90.0", "2.90.1", true) { Index = "Homebrew" });
    }

    [TestMethod]
    public void A_cask_that_updates_itself_is_not_outdated_even_though_brews_record_is_behind()
    {
        var version = Find("antigravity-cli", "cask")!;

        version.UpdateAvailable.Should().BeFalse();
        version.UpdatesItself.Should().BeTrue();
        version.Installed.Should().Be("1.2.10,4751581200121856");
    }

    // version, bundle_short_version and bundle_version of the first three are what brew info printed on a Mac with those
    // apps on 2026-12-26 (Homebrew 7.0.22); Homebrew hadn't installed them, so "installed" and "outdated" are made up.
    // The rest are constructed.
    [TestMethod]
    [DataRow("1.4.0", "1.3.1", "15212", "1.2.0", true, "1.3.1", DisplayName = "ghostty: moved on from the record, still behind")]
    [DataRow("8.12.50", "8.12.50", "8.12.50", "8.11.0", false, "8.12.50", DisplayName = "1password: updated itself to the newest")]
    [DataRow("1.101.68.0,201.68", "151.1.93.136", "193.136", "1.90.0.0,190.0", false, "151.1.93.136", DisplayName = "brave-browser: numbered unlike its cask")]
    [DataRow("1.5.3,6604", "1.5.3", "6604", "1.2.0,4751", false, "1.5.3,6604", DisplayName = "version,build is the newest")]
    [DataRow("27.1.0-58756", "27.1.0", "58756", "26.0.0-57000", false, "27.1.0-58756", DisplayName = "version-build is the newest")]
    [DataRow("6604", "0.0", "6604", "4751", false, "6604", DisplayName = "a build alone that is the newest")]
    [DataRow("1.5.3,6604", "1.2.0", "4751", "1.2.0,4751", true, "1.2.0,4751", DisplayName = "still what Homebrew installed")]
    [DataRow("1.5.3,6604", "1.5.3", "6500", "1.2.0,4751", true, "1.5.3", DisplayName = "the newest version but an older build isn't the newest")]
    public void A_self_updating_apps_version_is_read_from_the_app(
        string newest, string shortVersion, string build, string recorded, bool outdated, string installed)
    {
        SelfUpdating(newest, $"\"{shortVersion}\"", $"\"{build}\"", recorded, outdated).Should().BeEquivalentTo(
            new PackageVersion(installed, newest, outdated) { Index = "Homebrew", UpdatesItself = true, Recorded = recorded });
    }

    [TestMethod]
    [DataRow("null", "null", """{"app":["Some.app"]}""", DisplayName = "the app isn't where the cask puts it")]
    [DataRow("\"0.0\"", "\"0\"", """{"app":["Some.app"]}""", DisplayName = "placeholder versions")]
    [DataRow("null", "\"15212\"", """{"app":["Some.app"]}""", DisplayName = "only a build, which isn't the cask's version")]
    [DataRow("\"3.0\"", "\"300\"", """{"app":["Some.app"]},{"app":["Other.app"]}""", DisplayName = "two apps")]
    [DataRow("\"3.0\"", "\"300\"", """{"pkg":["Some.pkg"]}""", DisplayName = "no app")]
    public void Without_one_apps_version_homebrews_record_is_all_there_is(string shortVersion, string build, string artifacts)
    {
        SelfUpdating("3.0", shortVersion, build, "1.0", false, artifacts).Should().BeEquivalentTo(
            new PackageVersion("1.0", "3.0", false) { Index = "Homebrew", UpdatesItself = true });
    }

    [TestMethod]
    public void An_app_that_doesnt_update_itself_keeps_homebrews_record()
    {
        // libreoffice on a real Mac: its bundle says 26.2.4.2 for the cask's 26.2.4.
        SelfUpdating("26.8.4", "\"26.2.4.2\"", "\"26.2.4.2\"", "26.2.4", true, autoUpdates: "null").Should().BeEquivalentTo(
            new PackageVersion("26.2.4", "26.8.4", true) { Index = "Homebrew" });
    }

    private static PackageVersion SelfUpdating(string newest, string shortVersion, string build, string recorded, bool outdated,
        string artifacts = """{"app":["Some.app"],"target":"/Applications/Some.app"},{"zap":[{"trash":["~/x"]}]}""", string autoUpdates = "true") =>
        BrewInfo.Parse($$"""
            {"formulae":[],"casks":[{"token":"some","installed":"{{recorded}}","version":"{{newest}}",
              "bundle_short_version":{{shortVersion}},"bundle_version":{{build}},"auto_updates":{{autoUpdates}},
              "outdated":{{(outdated ? "true" : "false")}},"artifacts":[{{artifacts}}]}]}
            """)!.Find(new NativeEntry("some") { Subtype = "cask" })!;

    [TestMethod]
    public void Formulae_and_casks_are_separate_and_other_entry_types_have_no_versions()
    {
        Find("claude-code", "brew").Should().BeNull();
        Find("gh", "cask").Should().BeNull();
        Find("Xcode", "mas").Should().BeNull();
        Find("cowsay", "brew").Should().BeNull("it isn't installed");
    }

    [TestMethod]
    public void A_pinned_formula_says_so()
    {
        var info = BrewInfo.Parse("""
            {"formulae":[{"name":"node","full_name":"node","versions":{"stable":"26.1.0"},"revision":0,
              "installed":[{"version":"25.0.0"}],"linked_keg":"25.0.0","outdated":true,"pinned":true}],"casks":[]}
            """)!;

        info.Find(new NativeEntry("node") { Subtype = "brew" })!.Pinned.Should().BeTrue();
    }

    [TestMethod]
    public void Control_characters_in_a_version_are_made_printable()
    {
        // A cask's metadata is the publisher's text: an escape sequence or a line break in it must not reach a terminal.
        var info = BrewInfo.Parse("""
            {"formulae":[],"casks":[{"token":"evil","installed":"1.0\u001b[2J","version":"2.0\nFAKE","outdated":true}]}
            """)!;

        info.Find(new NativeEntry("evil") { Subtype = "cask" }).Should().BeEquivalentTo(
            new PackageVersion("1.0?[2J", "2.0?FAKE", true) { Index = "Homebrew" });
    }

    [TestMethod]
    public void Text_that_is_not_brew_info_json_is_no_answer()
    {
        BrewInfo.Parse("Error: Unknown command: info").Should().BeNull();
        BrewInfo.Parse("""{"formulae":[]}""").Should().BeNull();
    }

    [TestMethod]
    public void The_index_time_is_the_newest_the_probe_printed_and_unknown_when_it_printed_none()
    {
        BrewIndex.Parse(Results.Ok("1794191885\n1794191000\n")).Should().Be(DateTimeOffset.FromUnixTimeSeconds(1794191885));
        BrewIndex.Parse(Results.Ok("")).Should().BeNull();
        BrewIndex.Parse(Results.Fail("sh: brew: not found")).Should().BeNull();
    }

    [TestMethod]
    public void The_index_probe_reads_the_repository_and_cache_of_the_first_brew_it_finds()
    {
        var request = BrewIndex.Request(new Dictionary<string, string>());

        request.Arguments.Should().StartWith(["-c", BrewIndex.Script, "sh"]);
        request.Arguments.Skip(3).Should().Equal(ToolLocator.Brew);
        BrewIndex.Script.Should().Contain("--repository").And.Contain("--cache").And.Contain(".git/FETCH_HEAD")
            .And.NotContain(" update");
    }

    [TestMethod]
    public async Task Listed_packages_get_versions_and_an_outdated_one_stays_ok()
    {
        var transport = new FakeTransport()
            .Expect(IsBundleCheck, Results.Fail("→ Formula cowsay needs to be installed or updated.\n"))
            .Expect(IsInfo, Results.Ok(Fixture.Read("brew/info-installed.json")))
            .Expect(IsIndexProbe, Results.Ok("1794191885\n"));

        var results = (await new BrewBackend().CheckAsync(Items, Context(transport))).ToDictionary(r => r.Id);

        results["claude-code"].State.Should().Be(ItemState.Ok, "an update available is not drift");
        results["claude-code"].Version.Should().BeEquivalentTo(new PackageVersion("2.1.308", "2.1.311", true)
        {
            Index = "Homebrew",
            IndexUpdatedAt = DateTimeOffset.FromUnixTimeSeconds(1794191885),
        });
        results["depot/tap/depot"].Version!.UpdateAvailable.Should().BeTrue();
        results["asciiquarium"].Version!.UpdateAvailable.Should().BeFalse();
        results["cowsay"].State.Should().Be(ItemState.Missing);
        results["cowsay"].Version.Should().BeNull();
        results["Xcode"].Version.Should().BeNull();
        results.Should().NotContainKey("aws-c-auth", "only what the Brewfile lists is reported, not its outdated dependencies");
        transport.Calls.Single(IsInfo).Environment!["HOMEBREW_NO_AUTO_UPDATE"].Should().Be("1");
    }

    [TestMethod]
    public async Task A_hung_brew_info_never_holds_up_the_verdict_and_is_stopped()
    {
        var fake = new FakeTransport().Expect(IsBundleCheck, Results.Ok());
        var transport = new HangingTransport(fake, IsInfo);
        var context = new CheckContext(transport, fake.Target, Repo, new HermitCrab.Engine.Fleet.FleetState(fake.Target.Hostname));

        var results = await new BrewBackend { VersionsGrace = TimeSpan.FromMilliseconds(50) }
            .CheckAsync(Items, context).WaitAsync(TimeSpan.FromSeconds(10));

        results.Should().OnlyContain(r => r.State == ItemState.Ok && r.Version == null, "the verdict comes without versions");
        transport.HungCommandCancelled.Should().BeTrue("brew info isn't left running");
    }

    [TestMethod]
    public async Task A_version_probe_that_throws_leaves_the_verdict_alone()
    {
        // The index probe throws as RunAsync is called, brew info from inside ToolLocator's await: both kinds of fault.
        var transport = new FakeTransport()
            .Expect(IsBundleCheck, Results.Fail("→ Formula cowsay needs to be installed or updated.\n"))
            .Expect(IsInfo, _ => throw new InvalidOperationException("brew info broke"))
            .Expect(IsIndexProbe, _ => throw new InvalidOperationException("sh broke"));

        var results = (await new BrewBackend().CheckAsync(Items, Context(transport))).ToDictionary(r => r.Id);

        results["asciiquarium"].Should().Match<ItemResult>(r => r.State == ItemState.Ok && r.Version == null);
        results["cowsay"].State.Should().Be(ItemState.Missing, "the bundle check's verdict stands");
    }

    [TestMethod]
    public async Task When_brew_info_fails_the_check_is_unchanged_and_there_are_no_versions()
    {
        var transport = new FakeTransport()
            .Expect(IsBundleCheck, Results.Ok())
            .Expect(IsInfo, Results.Fail("Error: something broke"));

        var results = await new BrewBackend().CheckAsync(Items, Context(transport));

        results.Should().OnlyContain(r => r.State == ItemState.Ok && r.Summary == "Installed." && r.Version == null);
    }
}
