using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class WingetListTests
{
    private const string ConfigPath = "/repo/configuration.dsc.yaml";

    private static readonly IReadOnlyDictionary<string, WingetListed> Recorded = WingetList.Parse(Fixture.Read("winget/list.txt"))!;

    private static bool IsTest(CommandRequest c) => c.Arguments is ["configure", "test", ..];

    private static bool IsList(CommandRequest c) => c.Arguments is ["list", ..];

    [TestMethod]
    public void Recorded_list_gives_each_ids_version_and_the_newer_one_its_source_has()
    {
        Recorded["Git.Git"].Should().Be(new WingetListed("2.56.0.3", "2.56.0.4", "winget"));
        Recorded["GitHub.cli"].Should().Be(new WingetListed("2.103.3", null, "winget"));
        Recorded["Microsoft.Teams"].Should().Be(new WingetListed("26134.1702.4747.7366", "26276.513.5241.9675", "winget"),
            "the widest cells fill their columns with one space to spare");
        Recorded["microsoft.vcredist.2015+.arm64"].Available.Should().Be("14.51.36247.0", "ids are case-insensitive");
    }

    [TestMethod]
    public void Versions_that_are_not_numbers_ids_with_spaces_and_packages_no_source_knows_are_read_whole()
    {
        Recorded["Microsoft.WindowsAppRuntime.1.8"].Version.Should().Be("> 1.8.10");
        Recorded[@"ARP\Machine\X86\Microsoft Copilot"].Should().Be(new WingetListed("157.0.4341.42", null, null));
        Recorded["Microsoft.UI.Xaml.2.8"].Version.Should().Be("8.2511.26001.0", "an id listed twice keeps its first row");
    }

    [TestMethod]
    public void Without_any_update_the_available_column_is_absent()
    {
        WingetList.Parse(Fixture.Read("winget/list-no-updates.txt"))!["GitHub.cli"]
            .Should().Be(new WingetListed("2.103.3", null, "winget"));
    }

    [TestMethod]
    public void A_double_width_name_shifts_the_columns_the_way_wingets_padding_does()
    {
        // winget pads by display width: 微信 is four columns in two characters, so the row is two characters short.
        const string output = "Name   Id             Version Available Source\n" +
                              "-----------------------------------------------\n" +
                              "微信   Tencent.WeChat 3.9.12  4.0.1     winget\n";

        WingetList.Parse(output)!["Tencent.WeChat"].Should().Be(new WingetListed("3.9.12", "4.0.1", "winget"));
    }

    [TestMethod]
    public void Combining_accents_take_no_column_of_their_own()
    {
        // Decomposed "Tiếng Việt": fourteen characters, four of them combining marks, drawn in ten columns. Counted as
        // columns, the marks would push every later cell four places right, past the one space between columns.
        const string output = "Name       Id      Version Available Source\n" +
                              "-------------------------------------------\n" +
                              "Tie\u0302\u0301ng Vie\u0323\u0302t Ms.Viet 1.0     1.1       winget\n";

        WingetList.Parse(output)!["Ms.Viet"].Should().Be(new WingetListed("1.0", "1.1", "winget"));
    }

    [TestMethod]
    public void A_control_character_in_a_cell_is_made_printable()
    {
        const string output = "Name Id      Version  Available Source\n" +
                              "--------------------------------------\n" +
                              "Git  Git.Git 2.56\u001b[m  2.57      winget\n";

        WingetList.Parse(output)!["Git.Git"].Version.Should().Be("2.56?[m");
    }

    [TestMethod]
    public void A_truncated_cell_spinner_lines_and_non_english_headers_are_handled_not_guessed()
    {
        const string truncated = "\r-\r\\\r  \rName   Id         Version  Available Source\n" +
                                 "-------------------------------------------------\n" +
                                 "Git    Git.Git    2.56.0.3 2.56.0.4  winget\n" +
                                 "Teams  Microsoft… 26134.17…          winget\n" +
                                 "Edge   Ms.Edge    157.0    158.0.43… winget\n" +
                                 "Code   Ms.Code    1.106              wing…\n";

        var listed = WingetList.Parse(truncated)!;
        listed.Keys.Should().Equal(["Git.Git"], "a cut-off update would read as a version, a cut-off source as up to date");

        WingetList.Parse("Name Id      Version  Verfügbar Quelle\n--------------------------------------\nGit  Git.Git 2.56.0.3 2.56.0.4  winget\n")
            .Should().NotBeNull("Name, Id and Version read the same in German");
        WingetList.Parse("Nom  ID      Version\n--------------------\nGit  Git.Git 2.56.0.3\n").Should().BeNull();
        WingetList.Parse("No installed package found matching input criteria.\n").Should().BeNull();
    }

    [TestMethod]
    public async Task Configured_packages_get_versions_and_an_update_never_changes_their_state()
    {
        var transport = new FakeTransport()
            .WithFile(ConfigPath, Fixture.Read("winget/configuration.dsc.yaml"))
            .Expect(IsTest, Results.Ok(
                "WinGetPackage [git]\n  System is in the described configuration state.\n" +
                "WinGetPackage [powershell]\n  System is in the described configuration state.\n" +
                "WinGetPackage [jq]\n  System is in the described configuration state.\n"))
            .Expect(IsList, Results.Ok(Fixture.Read("winget/list.txt")));
        var items = BuildCatalog("items: []", WingetConfigurationParser.Parse(Fixture.Read("winget/configuration.dsc.yaml")).ToNativeSource());

        var results = (await new WingetBackend().CheckAsync(items, Context(transport))).ToDictionary(r => r.Id);

        results["Git.Git"].State.Should().Be(ItemState.Ok);
        results["Git.Git"].Version.Should().Be(new PackageVersion("2.56.0.3", "2.56.0.4", true) { Index = "winget" });
        results["Microsoft.PowerShell"].Version.Should().Be(new PackageVersion("7.6.9.0", "7.6.9.0", false) { Index = "winget" },
            "listed with a source and nothing newer: it is at the newest");
        results["jqlang.jq"].Version.Should().BeNull("winget list doesn't list it");
        transport.Calls.Single(IsList).Arguments.Should().Equal("list", "--accept-source-agreements", "--disable-interactivity");
    }

    [TestMethod]
    public async Task With_no_verdicts_winget_list_is_stopped_rather_than_left_running()
    {
        var fake = new FakeTransport()
            .WithFile(ConfigPath, Fixture.Read("winget/configuration.dsc.yaml"))
            .Expect(IsTest, Results.Fail("The configuration file is invalid.", exitCode: -1978286075));
        var transport = new HangingTransport(fake, IsList);
        var context = new CheckContext(transport, fake.Target, Repo, new HermitCrab.Engine.Fleet.FleetState(fake.Target.Hostname));
        var items = BuildCatalog("items: []", WingetConfigurationParser.Parse(Fixture.Read("winget/configuration.dsc.yaml")).ToNativeSource());

        var results = await new WingetBackend().CheckAsync(items, context).WaitAsync(TimeSpan.FromSeconds(10));

        results.Should().OnlyContain(r => r.State == ItemState.CheckFailed);
        transport.HungCommandCancelled.Should().BeTrue();
    }

    [TestMethod]
    public async Task A_hung_winget_list_never_holds_up_the_verdicts_and_is_stopped()
    {
        var fake = new FakeTransport()
            .WithFile(ConfigPath, Fixture.Read("winget/configuration.dsc.yaml"))
            .Expect(IsTest, Results.Ok("WinGetPackage [git]\n  System is in the described configuration state.\n"
                + "WinGetPackage [powershell]\n  System is in the described configuration state.\n"
                + "WinGetPackage [jq]\n  System is in the described configuration state.\n"));
        var transport = new HangingTransport(fake, IsList);
        var context = new CheckContext(transport, fake.Target, Repo, new HermitCrab.Engine.Fleet.FleetState(fake.Target.Hostname));
        var items = BuildCatalog("items: []", WingetConfigurationParser.Parse(Fixture.Read("winget/configuration.dsc.yaml")).ToNativeSource());

        var results = await new WingetBackend { ListGrace = TimeSpan.FromMilliseconds(50) }
            .CheckAsync(items, context).WaitAsync(TimeSpan.FromSeconds(10));

        results.Should().OnlyContain(r => r.State == ItemState.Ok && r.Version == null, "the verdicts come without versions");
        transport.HungCommandCancelled.Should().BeTrue("winget list isn't left running");
    }

    [TestMethod]
    public async Task When_an_export_throws_winget_list_is_still_stopped()
    {
        // A not-in-state verdict asks for the export; reading its file throws, which CheckAsync passes on.
        var fake = new FakeTransport()
            .WithFile(ConfigPath, Fixture.Read("winget/configuration.dsc.yaml"))
            .Expect(IsTest, Results.Ok("WinGetPackage [git]\n  System is not in the described configuration state.\n"))
            .Expect(c => c.Arguments is ["export", ..], Results.Ok());
        var transport = new HangingTransport(fake, IsList) { ReadThrows = true };
        var context = new CheckContext(transport, fake.Target, Repo, new HermitCrab.Engine.Fleet.FleetState(fake.Target.Hostname));
        var items = BuildCatalog("items: []", WingetConfigurationParser.Parse(Fixture.Read("winget/configuration.dsc.yaml")).ToNativeSource());

        var check = () => new WingetBackend().CheckAsync(items, context).WaitAsync(TimeSpan.FromSeconds(10));

        await check.Should().ThrowAsync<UnauthorizedAccessException>();
        transport.HungCommandCancelled.Should().BeTrue("the finally stops winget list on the way out");
    }

    [TestMethod]
    public async Task When_winget_list_fails_the_verdicts_stand_without_versions()
    {
        var transport = new FakeTransport()
            .WithFile(ConfigPath, Fixture.Read("winget/configuration.dsc.yaml"))
            .Expect(IsTest, Results.Ok("WinGetPackage [git]\n  System is in the described configuration state.\n"
                + "WinGetPackage [powershell]\n  System is in the described configuration state.\n"
                + "WinGetPackage [jq]\n  System is in the described configuration state.\n"));
        var items = BuildCatalog("items: []", WingetConfigurationParser.Parse(Fixture.Read("winget/configuration.dsc.yaml")).ToNativeSource());

        var results = await new WingetBackend().CheckAsync(items, Context(transport));

        results.Should().OnlyContain(r => r.State == ItemState.Ok && r.Version == null);
    }
}
