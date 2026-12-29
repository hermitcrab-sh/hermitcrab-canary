using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class WingetBackendTests
{
    private const string ConfigPath = "/repo/configuration.dsc.yaml";

    private static readonly string Configuration = Fixture.Read("winget/configuration.dsc.yaml");

    private static IReadOnlyList<CatalogItem> Items(string configuration) =>
        BuildCatalog("items: []", WingetConfigurationParser.Parse(configuration).ToNativeSource());

    private static bool IsTest(CommandRequest c) => c.Arguments is ["configure", "test", ..];

    private static bool IsExport(CommandRequest c) => c.Arguments is ["export", ..];

    private static FakeTransport WithConfiguration() => new FakeTransport().WithFile(ConfigPath, Configuration);

    /// <summary>`winget export -o FILE` writes FILE; the fake has to do that for the backend to read it.</summary>
    private static FakeTransport ExportWrites(FakeTransport transport, string json) => transport.Expect(IsExport, call =>
    {
        transport.WithFile(call.Arguments[2], json);
        return Results.Ok("Installed package is not available from any source: Feedback Hub\n");
    });

    [TestMethod]
    public void Reads_the_package_resources_of_the_recorded_configuration()
    {
        var configuration = WingetConfigurationParser.Parse(Configuration);

        configuration.Diagnostics.Should().BeEmpty();
        configuration.Packages.Select(p => (p.ResourceId, p.PackageId, p.Version)).Should().Equal(
            ("git", "Git.Git", null),
            ("powershell", "Microsoft.PowerShell", "7.4.0.0"),
            ("jq", "jqlang.jq", null));
        configuration.ToNativeSource().Entries.Select(e => e.Id).Should().Equal("Git.Git", "Microsoft.PowerShell", "jqlang.jq");
    }

    [TestMethod]
    public void Reads_one_verdict_per_resource_and_ignores_the_closing_summary()
    {
        WingetConfigureTest.Parse(Fixture.Read("winget/configure-test.txt")).Should().BeEquivalentTo(
            new Dictionary<string, bool> { ["git"] = true, ["powershell"] = false, ["jq"] = false });

        // In the recording the last resource is already "not in state", so the closing summary agrees with it.
        // When the last resource IS in state, the unindented summary must not overwrite its verdict.
        WingetConfigureTest.Parse(
                "WinGetPackage [jq]\n  System is not in the described configuration state.\n" +
                "WinGetPackage [git]\n  System is in the described configuration state.\n" +
                "System is not in the described configuration state.\n")
            .Should().BeEquivalentTo(new Dictionary<string, bool> { ["jq"] = false, ["git"] = true });
    }

    [TestMethod]
    public void Reads_installed_versions_including_ones_that_are_not_numbers()
    {
        var installed = WingetExport.Parse(Fixture.Read("winget/export.json"))!;

        installed["Microsoft.PowerShell"].Should().Be("7.6.7.0");
        installed["microsoft.windowsappruntime.1.8"].Should().Be("> 1.8.10", "package ids are case-insensitive");
        installed.Should().NotContainKey("jqlang.jq");
        WingetExport.Parse("not json").Should().BeNull();
    }

    [TestMethod]
    public async Task Recorded_output_splits_not_in_state_into_missing_and_drifted()
    {
        var transport = ExportWrites(
            WithConfiguration().Expect(IsTest, Results.Fail("", stdout: Fixture.Read("winget/configure-test.txt"))),
            Fixture.Read("winget/export.json"));

        var results = ById(await new WingetBackend().CheckAsync(Items(Configuration), Context(transport)));

        results.Should().BeEquivalentTo(new Dictionary<string, (ItemState, string)>
        {
            ["Git.Git"] = (ItemState.Ok, "Installed as configured."),
            ["Microsoft.PowerShell"] = (ItemState.Drifted, "Installed at 7.6.7.0; the configuration pins 7.4.0.0."),
            ["jqlang.jq"] = (ItemState.Missing, "Not installed."),
        });

        var test = transport.Calls.First(IsTest);
        test.Arguments.Should().Equal("configure", "test", "-f", ConfigPath, "--accept-configuration-agreements", "--disable-interactivity");
        var exportFile = transport.Calls.Single(IsExport).Arguments[2];
        exportFile.Should().StartWith("/tmp/hermitcrab-winget-").And.EndWith(".json");
        transport.Files.Should().NotContainKey(exportFile, "the export file is deleted afterwards");
    }

    [TestMethod]
    public async Task Everything_in_state_needs_no_export()
    {
        var transport = WithConfiguration().Expect(IsTest, Results.Ok(
            "WinGetPackage [git]\n  System is in the described configuration state.\n" +
            "WinGetPackage [powershell]\n  System is in the described configuration state.\n" +
            "WinGetPackage [jq]\n  System is in the described configuration state.\n"));

        var results = await new WingetBackend().CheckAsync(Items(Configuration), Context(transport));

        results.Should().OnlyContain(r => r.State == ItemState.Ok);
        transport.Calls.Should().NotContain(c => IsExport(c));
    }

    [TestMethod]
    public async Task A_failed_export_still_reports_drift_and_says_why_it_cant_be_more_precise()
    {
        var transport = WithConfiguration()
            .Expect(IsTest, Results.Fail("", stdout: Fixture.Read("winget/configure-test.txt")))
            .Expect(IsExport, Results.Fail("export failed"));

        var results = ById(await new WingetBackend().CheckAsync(Items(Configuration), Context(transport)));

        results["Git.Git"].State.Should().Be(ItemState.Ok);
        results["jqlang.jq"].State.Should().Be(ItemState.Drifted);
        results["jqlang.jq"].Summary.Should().Contain("missing and wrong-version can't be told apart");
    }

    [TestMethod]
    public async Task No_winget_no_verdicts_or_no_configuration_is_check_failed()
    {
        var notInstalled = WithConfiguration().Expect(_ => true, Results.NotStarted());
        (await new WingetBackend().CheckAsync(Items(Configuration), Context(notInstalled)))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "winget isn't installed here (couldn't start it).");

        var silent = WithConfiguration().Expect(IsTest, Results.Fail("The configuration file is invalid.", exitCode: -1978286075));
        (await new WingetBackend().CheckAsync(Items(Configuration), Context(silent)))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary.EndsWith("The configuration file is invalid."));

        var noFile = new FakeTransport();
        (await new WingetBackend().CheckAsync(Items(Configuration), Context(noFile)))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "No configuration.dsc.yaml in the spec repo.");
    }

    private static readonly string NoDesktopSession = Fixture.Read("winget/configure-test-no-desktop-session.txt");

    private const string ComFailure =
        "Retrieving the COM class factory for component with CLSID {526534B8-7E46-47C8-8416-B1685C327D37} failed due to the following error: "
        + "8000401a The server process could not be started because the configured identity is incorrect. Check the username and password. (0x8000401A).";

    // What a draft writes for a clean Windows machine: resource ids are the package ids.
    private static readonly string Drafted = RepoSetup.WingetConfiguration([("Git.Git", "winget"), ("twpayne.chezmoi", "winget")]);

    [TestMethod]
    public void A_failed_test_says_why_rather_than_naming_the_first_package()
    {
        NoDesktopSession.Should().Contain(ComFailure, "the fixture carries the reported failure");
        WingetConfigureTest.Parse(NoDesktopSession).Should().BeEmpty();
        WingetConfigureTest.Failure(NoDesktopSession).Should().Be(WingetConfigureTest.NeedsSignedInDesktop);

        // Any other failure: the first line that carries it, past the details, the agreement, the headers, the unit's
        // generic failure and the log pointer.
        WingetConfigureTest.Failure(NoDesktopSession.Replace(ComFailure, "Access is denied. (0x80070005)", StringComparison.Ordinal))
            .Should().Be("Access is denied. (0x80070005)");
        WingetConfigureTest.Failure("WinGetPackage [git]\n  The configuration unit failed while attempting to test the current system state.\n")
            .Should().Be("The configuration unit failed while attempting to test the current system state.", "it's all there is");
        WingetConfigureTest.Failure("The configuration file is invalid.\r\n").Should().Be("The configuration file is invalid.");

        // An agreement worded differently, or in another language, isn't found: the details' indented lines are passed over.
        var noAgreement = string.Join('\n', NoDesktopSession.Replace(ComFailure, "Access is denied. (0x80070005)", StringComparison.Ordinal)
            .Split('\n').Where(l => !l.StartsWith("You are responsible", StringComparison.Ordinal)));
        WingetConfigureTest.Failure(noAgreement).Should().Be("Access is denied. (0x80070005)", "not the first package's Module line");
        WingetConfigureTest.Failure("\n").Should().BeNull();
    }

    [TestMethod]
    public async Task With_nobody_signed_in_to_the_desktop_every_package_says_so_in_plain_words()
    {
        var transport = new FakeTransport().WithFile(ConfigPath, Drafted)
            .Expect(IsTest, Results.Fail("", exitCode: 1, stdout: NoDesktopSession));

        var results = await new WingetBackend().CheckAsync(Items(Drafted), Context(transport));

        results.Select(r => r.Id).Should().BeEquivalentTo("Git.Git", "twpayne.chezmoi");
        results.Should().OnlyContain(r => r.State == ItemState.CheckFailed
            && r.Summary == "WinGet can only check packages while someone is signed in to this PC's desktop.");
        results.Should().OnlyContain(r => r.Detail != null && r.Detail.Contains("0x8000401A"), "WinGet's own words stay in the detail");
        transport.Calls.Should().NotContain(c => IsExport(c));
    }

    [TestMethod]
    public async Task Another_failure_for_every_package_shows_its_reason_not_the_first_header()
    {
        var transport = new FakeTransport().WithFile(ConfigPath, Drafted)
            .Expect(IsTest, Results.Fail("", exitCode: 1, stdout: NoDesktopSession.Replace(ComFailure, "Access is denied. (0x80070005)", StringComparison.Ordinal)));

        var results = await new WingetBackend().CheckAsync(Items(Drafted), Context(transport));

        results.Should().HaveCount(2).And.OnlyContain(r => r.State == ItemState.CheckFailed
            && r.Summary == "winget configure test gave no verdicts: Access is denied. (0x80070005)");
    }

    [TestMethod]
    public async Task A_resource_without_an_id_is_flagged_rather_than_guessed()
    {
        const string config = """
            properties:
              resources:
                - resource: Microsoft.WinGet.DSC/WinGetPackage
                  settings:
                    id: Git.Git
            """;

        WingetConfigurationParser.Parse(config).Diagnostics.Should().ContainSingle()
            .Which.Severity.Should().Be(DiagnosticSeverity.Warning);

        var transport = new FakeTransport().WithFile(ConfigPath, config);
        var result = (await new WingetBackend().CheckAsync(Items(config), Context(transport))).Should().ContainSingle().Which;

        result.State.Should().Be(ItemState.CheckFailed);
        result.Summary.Should().Contain("has no `id`");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void Temp_files_use_the_targets_separator()
    {
        var windows = new FakeTransport().Target with { Os = TargetOs.Windows, TempDirectory = @"C:\Users\Sam\AppData\Local\Temp\" };

        BackendResults.Combine(windows.TempDirectory, "x.json", windows).Should().Be(@"C:\Users\Sam\AppData\Local\Temp\x.json");
    }
}
