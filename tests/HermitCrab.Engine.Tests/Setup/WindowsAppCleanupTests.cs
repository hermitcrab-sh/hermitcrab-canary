using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Tests.Library;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class WindowsAppCleanupTests
{
    private const string ListPath = @"/repo\windows-cleanup.txt";
    private const string News = "Microsoft.BingNews_8wekyb3d8bbwe";
    private const string Weather = "Microsoft.BingWeather_8wekyb3d8bbwe";
    private const string Preview = "Preview selection";

    private sealed class Host(params string[] choices) : ISetupHost
    {
        private readonly Queue<string> _choices = new(choices);
        public List<string> Lines { get; } = [];
        public bool HasTerminal { get; init; } = true;
        public string? Path { get; set; }
        public bool OffersWindowsCleanup => true;
        public bool Review { get; init; } = true;
        public bool Save { get; init; }
        public bool Automatic { get; init; }
        public string? Remove { get; init; }

        public void Say(string text) => Lines.Add(text);

        public bool Confirm(string question)
        {
            Lines.Add(question);
            return question.StartsWith("Review optional") ? Review
                : question.StartsWith("Save this selection") ? Save
                : question.StartsWith("Automatically remove") ? Automatic
                : Remove is not null && question.StartsWith($"Remove {Remove} for tester only?");
        }

        public string? Choose(string question, IReadOnlyList<string> options)
        {
            Lines.AddRange(options);
            return _choices.TryDequeue(out var next) ? options.Single(o => o == next) : null;
        }
    }

    [TestMethod]
    public async Task Snapshot_keeps_absent_choices_but_rejects_removing_them_or_using_another_scan()
    {
        var transport = Machine(Results.Ok($"{Weather}\nMicrosoft.BingNews_other12345678")).WithFile(ListPath, News);
        var workspace = new Workspace(Context(transport), [], []);
        var inventory = await WindowsAppCleanup.InspectAsync(workspace);
        inventory.Apps.Should().HaveCount(2);
        var absent = inventory.Apps.Single(a => a.Saved);
        absent.Family.Should().Be(News);
        absent.Installed.Should().BeFalse();
        var fresh = await WindowsAppCleanup.InspectAsync(workspace);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.RemoveAsync(absent));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.RemoveAsync(fresh.Apps.Single(a => a.Installed)));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.SaveAsync(fresh.Apps, false));
        transport.WithFile(ListPath, "mode=automatic\n" + News);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inventory.SaveAsync(inventory.Apps, false));
        transport.Files[ListPath].Should().Be("mode=automatic\n" + News);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Snapshot_refuses_non_desktop_windows_before_scanning()
    {
        var transport = Machine();
        transport.Target = transport.Target with { Session = SessionKind.Ssh };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            WindowsAppCleanup.InspectAsync(new Workspace(Context(transport), [], [])));
        transport.Calls.Should().BeEmpty();
    }

    private static FakeTransport Machine(CliResult? scan = null, CliResult? remove = null)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        return transport.Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{"entryState":{},"scriptState":{}}"""))
            .Expect(c => c.Executable == "chezmoi", Results.Ok())
            .Expect(IsRemoval, remove ?? Results.Ok())
            .Expect(c => c.ToString().Contains("Get-AppxPackage"), scan ?? Results.Ok($"{News}\r\n{Weather}\r\n"));
    }

    private static bool IsRemoval(CommandRequest command) => command.ToString().Contains("Remove-AppxPackage");

    private static Task<int> Setup(FakeTransport transport, Host host, bool yes = false) =>
        new SetupRun(transport, host).MachineAsync(new Workspace(Context(transport), [], []), new SetupOptions(Yes: yes));

    [TestMethod]
    [DataRow(TargetOs.Windows, SessionKind.Desktop, true, true)]
    [DataRow(TargetOs.Windows, SessionKind.Desktop, false, false)]
    [DataRow(TargetOs.Windows, SessionKind.Ssh, true, false)]
    [DataRow(TargetOs.Linux, SessionKind.Desktop, true, false)]
    [DataRow(TargetOs.MacOS, SessionKind.Desktop, true, false)]
    public async Task Unattended_or_unsupported_setup_never_offers_or_scans(TargetOs os, SessionKind session, bool terminal, bool yes)
    {
        var transport = Machine().WithFile(ListPath, News);
        transport.Target = transport.Target with { Os = os, Session = session };
        var host = new Host(Preview) { HasTerminal = terminal, Remove = "Microsoft News" };
        (await Setup(transport, host, yes)).Should().Be(SetupRun.Done);
        host.Lines.Should().NotContain(s => s.StartsWith("Review optional"));
        transport.Calls.Should().NotContain(c => c.ToString().Contains("AppxPackage"));
    }

    [TestMethod]
    public async Task Declining_review_never_scans_even_with_a_saved_list()
    {
        var transport = Machine().WithFile(ListPath, Weather);
        var host = new Host { Review = false };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.StartsWith("Review optional"));
        transport.Calls.Should().NotContain(c => c.ToString().Contains("AppxPackage"));
    }

    [TestMethod]
    public async Task Cancel_discards_edits_and_never_removes()
    {
        var transport = Machine().WithFile(ListPath, News);
        var host = new Host("[x] Microsoft News", "[ ] Weather", "Cancel cleanup") { Save = true, Remove = "Weather" };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        transport.Files[ListPath].Should().Be(News);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Can_save_a_preview_without_removing_and_must_confirm_each_app_again()
    {
        var transport = Machine();
        var preview = new Host("[ ] Weather", "[ ] Microsoft News", Preview) { Save = true };
        (await Setup(transport, preview)).Should().Be(SetupRun.Done);
        transport.Files[ListPath].Should().Be($"mode=review\n{News}\n{Weather}\n");
        transport.Calls.Where(IsRemoval).Should().BeEmpty();

        var host = new Host(Preview) { Remove = "Weather" };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        var firstPrompt = host.Lines.FindIndex(s => s.StartsWith("Remove Microsoft News for tester"));
        var before = host.Lines.Take(firstPrompt).ToList();
        before.Should().Contain(s => s.Contains(News));
        before.Should().Contain(s => s.Contains(Weather));
        var command = transport.Calls.Single(IsRemoval);
        command.Executable.Should().Be("powershell.exe");
        command.Arguments.Last().Should().Contain(Weather).And.NotContain(News).And.Contain("PackageFullName");
        transport.Calls.Should().NotContain(c => c.ToString().Contains("-AllUsers") || c.ToString().Contains("-User ") || c.ToString().Contains("Provisioned"));
    }

    [TestMethod]
    public async Task Unknown_or_unavailable_entries_cannot_be_removed()
    {
        var transport = Machine(Results.Ok(Weather + "\nMicrosoft.Unknown_8wekyb3d8bbwe\n"))
            .WithFile(ListPath, News);
        var host = new Host(Preview) { Remove = "Microsoft News" };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.Contains("Skip (unavailable)") && s.Contains(News));
        host.Lines.Should().NotContain(s => s.Contains("Microsoft.Unknown") || s.StartsWith("Remove "));
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_failed_scan_stops_before_selection()
    {
        var transport = Machine(Results.Fail("Appx unavailable"));
        var host = new Host(Preview);
        (await Setup(transport, host)).Should().Be(SetupRun.Left);
        host.Lines.Last().Should().Contain("Appx unavailable");
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Failed_removal_is_named_and_setup_reports_it()
    {
        var transport = Machine(remove: Results.Fail("App is in use")).WithFile(ListPath, Weather);
        var host = new Host(Preview) { Remove = "Weather" };
        (await Setup(transport, host)).Should().Be(SetupRun.Left);
        host.Lines.Should().Contain(s => s.Contains("Weather") && s.Contains("App is in use"));
        host.Lines.Last().Should().Contain("1 failed");
    }

    [TestMethod]
    public async Task PowerShell_matches_one_removable_family_and_refuses_a_changed_inventory()
    {
        var transport = Machine().WithFile(ListPath, Weather);
        (await Setup(transport, new Host(Preview) { Remove = "Weather" })).Should().Be(SetupRun.Done);
        var scan = transport.Calls.Single(c => c.ToString().Contains("Get-AppxPackage") && !IsRemoval(c));
        var remove = transport.Calls.Single(IsRemoval);
        scan.Arguments.Last().Should().NotContain("-Name ");
        remove.Arguments.Last().Should().Contain("Get-AppxPackage -Name 'Microsoft.BingWeather'");

        // Exercise the pipeline with pwsh on any OS. Neither Windows cmdlet is invoked.
        const string fixture = """
            function Get-TestPackage {
                [CmdletBinding()] param([ValidateSet('Main')] $PackageTypeFilter, [ValidateSet('Microsoft.BingWeather')] $Name)
                [pscustomobject]@{PackageFamilyName='Microsoft.BingWeather_8wekyb3d8bbwe';PackageFullName='protected';NonRemovable=$true}
                [pscustomobject]@{PackageFamilyName='Microsoft.BingWeather_other';PackageFullName='different';NonRemovable=$false}
                if ($installed) {
                    [pscustomobject]@{PackageFamilyName='Microsoft.BingWeather_8wekyb3d8bbwe';PackageFullName='exact';NonRemovable=$false}
                }
            }
            function Remove-TestPackage {
                [CmdletBinding()] param([string] $Package)
                Write-Output "Removed $Package"
            }
            """;
        static Task<CliResult> Run(CommandRequest command, bool installed)
        {
            var script = command.Arguments.Last().Replace("Get-AppxPackage", "Get-TestPackage").Replace("Remove-AppxPackage", "Remove-TestPackage");
            return new LocalTransport().RunAsync(CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command",
                fixture + "\n$installed = $" + installed + "\n" + script));
        }

        var inventory = await Run(scan, true);
        if (inventory.Failure == CliFailure.NotStarted)
        {
            Assert.Inconclusive("The Windows cleanup pipeline needs pwsh.");
        }

        inventory.Ok.Should().BeTrue(inventory.Stderr);
        inventory.Stdout.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Should().Equal("Microsoft.BingWeather_other", Weather);
        var exact = await Run(remove, true);
        exact.Ok.Should().BeTrue(exact.Stderr);
        exact.Stdout.Trim().Should().Be("Removed exact");
        var changed = await Run(remove, false);
        changed.Ok.Should().BeFalse();
        changed.Stderr.Should().Contain("App selection changed");
        changed.Stdout.Should().BeEmpty();
    }

    private const string Suite = "office:microsoft-365";
    private const string DesktopNotes = "office:onenote";
    private const string Copilot = "Microsoft.Copilot_8wekyb3d8bbwe";
    private const string Home = "O365HomePremRetail";
    private const string Notes = "OneNoteFreeRetail";

    private static bool Deploy(CommandRequest command) => command.ToString().Contains("/configure");
    private static bool OfficeScan(CommandRequest command) => command.ToString().Contains("ProductReleaseIds") && !Deploy(command);

    [TestMethod]
    [DataRow(Suite, Home, Notes)]
    [DataRow(DesktopNotes, Notes, Home)]
    public async Task Only_the_selected_desktop_product_is_removed_in_every_language(string choice, string target, string keep)
    {
        const string unrelated = "VisioProRetail\nProjectProRetail\nProPlus2024Retail\nHomeBusiness2021Retail\nO365HomePremRetailExtra\nOneNote2024Volume";
        var installed = $"True\n{target.ToLowerInvariant()}\n{target}\n{keep}\n{unrelated}";
        var transport = Machine(Results.Ok()).Expect(OfficeScan, _ => Results.Ok(installed))
            .Expect(Deploy, _ =>
            {
                installed = $"True\n{keep}\n{unrelated}";
                return Results.Ok();
            });
        var workspace = new Workspace(Context(transport), [], []);
        var inventory = await WindowsAppCleanup.InspectAsync(workspace);
        inventory.Apps.Should().HaveCount(2);
        var app = inventory.Apps.Single(a => a.Family == choice);
        app.Products.Should().Equal(target);
        app.Warning.Should().Contain("Sync notebooks").And.Contain("English");
        app.AllAccounts.Should().BeTrue();
        transport.Calls.Should().NotContain(c => c.ToString().Contains("Invoke-WebRequest"));
        (await inventory.RemoveAsync(app)).Should().BeNull();
        var script = transport.Calls.Single(Deploy).Arguments.Last();
        var config = System.Xml.Linq.XElement.Parse(script[script.IndexOf("<Configuration>", StringComparison.Ordinal)..(script.IndexOf("</Configuration>", StringComparison.Ordinal) + "</Configuration>".Length)]);
        config.Element("Remove")!.Attribute("All")!.Value.Should().Be("FALSE");
        config.Descendants("Product").Single().Attribute("ID")!.Value.Should().Be(target);
        config.Descendants("Language").Should().BeEmpty();
        config.Element("Property")!.Attribute("Value")!.Value.Should().Be("FALSE");
        script.Should().Contain("https://officecdn.microsoft.com/pr/wsus/setup.exe").And.Contain("Microsoft Corporation")
            .And.Contain("$signature.Status -ne 'Valid'").And.NotContain("-Verb RunAs").And.NotContain("UninstallString");
        script.IndexOf("Get-AuthenticodeSignature", StringComparison.Ordinal).Should().BeLessThan(script.IndexOf("Start-Process", StringComparison.Ordinal));
        script.IndexOf("$installed = @(Get-OfficeProducts)", StringComparison.Ordinal).Should().BeLessThan(script.IndexOf("Start-Process", StringComparison.Ordinal));
        transport.Calls.Where(OfficeScan).Should().HaveCount(3);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("False\nO365HomePremRetail", "administrator")]
    [DataRow("True\nO365HomePremRetail\nO365BusinessRetail", "changed")]
    [DataRow("True\nOneNoteFreeRetail", "changed")]
    [DataRow("", "unavailable")]
    public async Task No_download_when_privileges_or_fresh_identity_are_missing(string fresh, string reason)
    {
        var installed = "True\n" + Home;
        var transport = Machine().Expect(OfficeScan, _ => Results.Ok(installed));
        var inventory = await WindowsAppCleanup.InspectAsync(new Workspace(Context(transport), [], []));
        installed = fresh;
        (await inventory.RemoveAsync(inventory.Apps.Single(a => a.AllAccounts))).Should().Contain(reason);
        transport.Calls.Should().NotContain(c => c.ToString().Contains("Invoke-WebRequest") || c.ToString().Contains("RunAs"));
    }

    [TestMethod]
    [DataRow(true, "signature failed")]
    [DataRow(false, "verify removal")]
    public async Task Deployment_failure_or_a_product_still_present_is_not_success(bool fail, string message)
    {
        var transport = Machine().WithFile(ListPath, $"mode=automatic-all-accounts\n{Suite}")
            .Expect(OfficeScan, Results.Ok("True\n" + Home))
            .Expect(Deploy, fail ? Results.Fail(message) : Results.Ok());
        var host = new Host();
        (await Setup(transport, host, yes: true)).Should().Be(SetupRun.Left);
        host.Lines.Should().Contain(line => line.Contains(message));
        host.Lines.Last().Should().Contain("1 failed");
    }

    [TestMethod]
    public async Task Office_preferences_replicate_through_absence_and_resolve_the_new_machines_products()
    {
        var first = Machine(Results.Ok()).Expect(OfficeScan, Results.Ok($"False\n{Home}\n{Notes}"));
        var inventory = await WindowsAppCleanup.InspectAsync(new Workspace(Context(first), [], []));
        await inventory.SaveAsync(inventory.Apps, automatic: true, allAccounts: true);
        var text = first.Files[ListPath];
        text.Should().Be($"mode=automatic-all-accounts\n{Suite}\n{DesktopNotes}\n");
        first.Calls.Should().NotContain(c => c.ToString().Contains("Invoke-WebRequest"));

        var absent = Machine(Results.Ok()).WithFile(ListPath, text).Expect(OfficeScan, Results.Ok("True"));
        var replica = await WindowsAppCleanup.InspectAsync(new Workspace(Context(absent), [], []));
        replica.Apps.Should().HaveCount(2).And.OnlyContain(a => a.Saved && !a.Installed);
        await replica.SaveAsync(replica.Apps, automatic: true, allAccounts: true);
        absent.Files[ListPath].Should().Be(text);
        (await Setup(absent, new Host(), yes: true)).Should().Be(SetupRun.Done);
        absent.Calls.Where(Deploy).Should().BeEmpty();

        var products = "True\nO365ProPlusRetail\nO365BusinessEEANoTeamsRetail";
        var next = Machine().WithFile(ListPath, text).Expect(OfficeScan, _ => Results.Ok(products))
            .Expect(Deploy, _ =>
            {
                products = "True";
                return Results.Ok();
            });
        var host = new Host { HasTerminal = false };
        (await Setup(next, host, yes: true)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(line => line.Contains("all accounts") && line.Contains("bundled OneNote"));
        next.Calls.Single(Deploy).ToString().Should().Contain("<Product ID=\"O365ProPlusRetail\" />")
            .And.Contain("<Product ID=\"O365BusinessEEANoTeamsRetail\" />").And.NotContain("<Product ID=\"O365HomePremRetail\"");
    }

    [TestMethod]
    [DataRow("mode=automatic", true, SetupRun.Done)]
    [DataRow("mode=automatic", false, SetupRun.Done)]
    [DataRow("mode=automatic-all-accounts", false, SetupRun.Left)]
    [DataRow("mode=automatic-all-accounts", true, SetupRun.Left)]
    public async Task Mixed_cleanup_limits_consent_and_keeps_Appx_working(string mode, bool known, int expected)
    {
        const string store = "Microsoft.WindowsStore_8wekyb3d8bbwe";
        var transport = Machine(Results.Ok($"{store}\n{Copilot}\nMicrosoft.Copilot_other12345678"))
            .WithFile(ListPath, $"{mode}\n{Suite}\n{Copilot}\n{store}")
            .Expect(OfficeScan, known ? Results.Ok("False\n" + Home) : Results.Fail("denied"));
        var host = new Host();
        (await Setup(transport, host, yes: true)).Should().Be(expected);
        transport.Calls.Where(Deploy).Should().BeEmpty();
        transport.Calls.Single(IsRemoval).ToString().Should().Contain(Copilot).And.NotContain(store).And.NotContain("-AllUsers");
        host.Lines.Should().Contain(s => s.Contains("Copilot (standalone)") && s.Contains("for tester only"));
        host.Lines.Should().Contain(s => s.Contains("Microsoft 365 suite") && s.Contains("all accounts"));
    }

    [TestMethod]
    public async Task Interactive_review_names_the_scope_and_separates_automatic_approval_from_immediate_removal()
    {
        var transport = Machine(Results.Ok(Copilot)).WithFile(ListPath, $"mode=review\n{Suite}\n{Copilot}")
            .Expect(OfficeScan, Results.Ok("True\n" + Home));
        var host = new Host(Preview) { Save = true, Automatic = true };
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.StartsWith("Remove Microsoft 365 suite for all accounts?") && s.Contains("Sync notebooks"));
        host.Lines.Should().Contain(s => s.StartsWith("Remove Copilot (standalone) for tester only?"));
        host.Lines.FindIndex(s => s.Contains(Home)).Should().BeLessThan(host.Lines.FindIndex(s => s.StartsWith("Remove Microsoft 365")));
        transport.Files[ListPath].Should().StartWith("mode=automatic-all-accounts\n");
        transport.Calls.Should().NotContain(c => Deploy(c) || IsRemoval(c));
    }

    [TestMethod]
    public void Catalog_has_groups_and_explicit_warnings_for_manual_apps()
    {
        WindowsAppCatalog.Apps.Should().HaveCount(162);
        WindowsAppCatalog.Apps.Select(a => a.Category).Should().Contain(["Gaming", "Productivity", "Entertainment", "Microsoft apps", "OEM software"]);
        WindowsAppCatalog.Apps.Where(a => a.Manual).Should().NotBeEmpty().And.OnlyContain(a => !string.IsNullOrWhiteSpace(a.Warning));
        WindowsAppCatalog.Find("Microsoft.BingWeather_other12345678").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.Edge_8wekyb3d8bbwe").Should().BeNull();
        WindowsAppCatalog.Find(Copilot)!.Title.Should().Be("Copilot (standalone)");
        WindowsAppCatalog.Find("Microsoft.Copilot_other12345678").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe")!.Title.Should().Be("Microsoft 365 Copilot");
        WindowsAppCatalog.Find("Microsoft.Office.OneNote_8wekyb3d8bbwe")!.Title.Should().Be("OneNote for Windows 10");
        WindowsAppCatalog.Find("Microsoft.OneDrive_8wekyb3d8bbwe").Should().BeNull();
        WindowsAppCatalog.Find("Microsoft.MicrosoftPCManager_8wekyb3d8bbwe")!.Title.Should().Be("PC Manager");
    }

    [TestMethod]
    public async Task Categories_keep_selections_and_show_impact_in_preview_and_confirmation()
    {
        const string game = "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe";
        var transport = Machine(Results.Ok($"{game}\n{Weather}\n"));
        var warning = WindowsAppCatalog.Find(game)!.Warning!;
        var host = new Host("Gaming (0/1 selected)", $"[ ] Game Bar {warning}", "Back to categories",
            "Microsoft apps (0/1 selected)", "[ ] Weather", Preview);
        (await Setup(transport, host)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain("Gaming (1/1 selected)");
        host.Lines.Should().Contain(s => s.Contains(game) && s.Contains(warning));
        host.Lines.Should().Contain(s => s.StartsWith("Remove Game Bar for tester") && s.Contains(warning));
        host.Lines.Should().Contain(s => s.Contains(Weather));
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_fresh_machine_uses_only_the_repo_profile_including_automatic_mode()
    {
        var transport = Machine().WithFile(@"/repo\.chezmoiignore", "fleet/**\n");
        var work = new Workspace(Context(transport) with { Profile = "work" }, [], []);
        var host = new Host("[ ] Weather", Preview) { Save = true, Automatic = true };
        (await new SetupRun(transport, host).ReviewWindowsAppsAsync(work)).Should().Be(SetupRun.Done);
        const string file = @"/repo\windows-cleanup.work.txt";
        transport.Files[file].Should().Be("mode=automatic\n" + Weather + "\n");
        transport.Files[@"/repo\.chezmoiignore"].Should().Be("fleet/**\nwindows-cleanup.work.txt\n");
        transport.Calls.Where(IsRemoval).Should().BeEmpty();

        // Only the file in the repo travels. Another desktop, different user, no local preferences.
        var second = Machine().WithFile(file, transport.Files[file]);
        second.Target = second.Target with { User = "alex", HomeDirectory = @"D:\Users\alex", Hostname = "new-pc" };
        var later = new Host { HasTerminal = false };
        var home = new Workspace(Context(second) with { Profile = "home" }, [], []);
        (await new SetupRun(second, later).MachineAsync(home, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);
        second.Calls.Where(IsRemoval).Should().BeEmpty();
        var replica = new Workspace(Context(second) with { Profile = "work" }, [], []);
        (await new SetupRun(second, later).MachineAsync(replica, new SetupOptions(Yes: true))).Should().Be(SetupRun.Done);
        later.Lines.Should().Contain(s => s.Contains("Applying windows-cleanup.work.txt for alex only"));
        second.Calls.Single(IsRemoval).ToString().Should().Contain(Weather).And.NotContain(News);
    }

    [TestMethod]
    public async Task Updated_catalog_allows_new_names_only_after_interactive_review_and_keeps_exact_consent()
    {
        const string added = "Example.New_other12345678";
        const string alias = "Microsoft.NewEdition_8wekyb3d8bbwe";
        const string store = "Microsoft.WindowsStore_8wekyb3d8bbwe";
        const string otherPublisher = "Example.New_123456789abcd";
        const string extra = """
            ,"windowsApps":[
              {"category":"Tools","title":"New app","names":["Example.New"]},
              {"category":"Tools","title":"Weather update","names":["Microsoft.BingWeather","Microsoft.NewEdition"]},
              {"category":"Tools","title":"Store","names":["Microsoft.WindowsStore"],"manual":false}
            ]
            """;
        var offline = LibraryLoader.BuiltIn;
        var library = offline.With(LibraryFileTests.Parse(LibraryFileTests.File(offline.Serial + 1, extra: extra)));
        var text = $"mode=automatic\n{added}\n{alias}\n{Weather}\n{store}\n";
        var transport = Machine(Results.Ok($"{added}\n{alias}\n{Weather}\n{store}\n{otherPublisher}")).WithFile(ListPath, text);
        var workspace = new Workspace(Context(transport), [], []);
        var host = new Host { HasTerminal = false };
        (await WindowsAppCleanup.RunAsync(workspace, host, true, false, default, library)).Ok.Should().BeTrue();
        transport.Calls.Single(IsRemoval).ToString().Should().Contain(Weather);
        transport.Files[ListPath].Should().Be(text);
        foreach (var family in new[] { added, alias, store })
        {
            host.Lines.Should().Contain(line => line.Contains("Skip (review required)") && line.Contains(family));
        }

        host.Lines.Should().NotContain(line => line.Contains(otherPublisher));
        var review = new Host(Preview) { Remove = "New app", Save = true };
        (await WindowsAppCleanup.RunAsync(workspace, review, false, true, default, library)).Ok.Should().BeTrue();
        transport.Files[ListPath].Should().StartWith("mode=review\n").And.Contain(added).And.Contain(alias);
        review.Lines.Should().Contain(line => line.StartsWith("Remove New app for tester only?") && line.Contains("Manual only."));
        transport.Calls.Where(IsRemoval).Should().HaveCount(2);
        transport.Calls.Last(IsRemoval).ToString().Should().Contain(added).And.NotContain(otherPublisher);
    }

    [TestMethod]
    [DataRow("Example.New_other12345678", false)]
    [DataRow(News, true)]
    public async Task Cleanup_skips_and_preserves_a_family_added_after_this_release_or_dropped_from_a_newer_catalog(
        string unknown, bool dropped)
    {
        var library = LibraryLoader.BuiltIn;
        if (dropped)
        {
            WindowsAppCatalog.Find(unknown, library).Should().NotBeNull();
            const string extra = ""","windowsApps":[{"category":"Tools","title":"Weather","names":["Microsoft.BingWeather"]}]""";
            library = library.With(LibraryFileTests.Parse(LibraryFileTests.File(library.Serial + 1, extra: extra)));
        }

        WindowsAppCatalog.Find(unknown, library).Should().BeNull();
        var text = $"mode=automatic\n{unknown}\n{Weather}\n";
        var transport = Machine(Results.Ok($"{unknown}\n{Weather}")).WithFile(ListPath, text);
        var workspace = new Workspace(Context(transport), [], []);
        var setup = new Host { HasTerminal = false };
        (await WindowsAppCleanup.RunAsync(workspace, setup, true, false, default, library)).Ok.Should().BeTrue();
        setup.Lines.Should().Contain(line => line.Contains("Skipped") && line.Contains(unknown));
        transport.Calls.Single(IsRemoval).ToString().Should().Contain(Weather).And.NotContain(unknown);
        transport.Files[ListPath].Should().Be(text);

        var review = new Host(Preview) { Save = true };
        (await WindowsAppCleanup.RunAsync(workspace, review, false, true, default, library)).Ok.Should().BeTrue();
        review.Lines.Should().Contain(line => line.Contains("Skipped") && line.Contains(unknown));
        transport.Files[ListPath].Should().Be($"mode=review\n{unknown}\n{Weather}\n");
        transport.Calls.Where(IsRemoval).Should().ContainSingle();
    }

    [TestMethod]
    public async Task Clearing_visible_choices_keeps_unknown_families_and_detects_edits_to_them()
    {
        const string unknown = "Example.Future_other12345678";
        var transport = Machine().WithFile(ListPath, $"mode=review\n{Weather}\n{unknown}\n");
        var workspace = new Workspace(Context(transport), [], []);
        var inventory = await WindowsAppCleanup.InspectAsync(workspace);
        inventory.Skipped.Should().Equal(unknown);
        await inventory.SaveAsync([], false);
        transport.Files[ListPath].Should().Be($"mode=review\n{unknown}\n");

        var fresh = await WindowsAppCleanup.InspectAsync(workspace);
        var changed = "mode=review\nOther.App_other12345678\n";
        transport.WithFile(ListPath, changed);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => fresh.SaveAsync([], false));
        transport.Files[ListPath].Should().Be(changed);
    }

    [TestMethod]
    public async Task Automatic_cleanup_skips_absent_and_manual_only_apps_and_keeps_the_saved_choices()
    {
        const string store = "Microsoft.WindowsStore_8wekyb3d8bbwe";
        var text = $"mode=automatic\n{News}\n{Weather}\n{store}\n";
        var transport = Machine(Results.Ok($"{Weather}\n{store}")).WithFile(ListPath, text);
        var host = new Host { HasTerminal = false };
        (await Setup(transport, host, yes: true)).Should().Be(SetupRun.Done);
        host.Lines.Should().Contain(s => s.Contains("Skip (unavailable)") && s.Contains(News));
        host.Lines.Should().Contain(s => s.Contains("Skip (review required)") && s.Contains(store));
        transport.Calls.Single(IsRemoval).ToString().Should().Contain(Weather).And.NotContain(store);
        transport.Files[ListPath].Should().Be(text);
    }

    [TestMethod]
    [DataRow("Microsoft.BingWeather_*")]
    [DataRow("Microsoft.BingNews_other12345678")]
    [DataRow("clipchamp.clipchamp_other12345678")]
    [DataRow("Example.Unknown_short")]
    [DataRow("Example.Unknown_other1234567*")]
    [DataRow("Example.Unknown_more_other12345678")]
    [DataRow("Bad Name_other12345678")]
    [DataRow("Example.*_other12345678")]
    [DataRow("anything")]
    [DataRow("office:VisioProRetail")]
    [DataRow("office:onenote; command")]
    [DataRow("O365HomePremRetail")]
    [DataRow("mode=review")]
    [DataRow("mode=unknown")]
    public async Task Invalid_config_refuses_the_entire_batch(string invalid)
    {
        var transport = Machine().WithFile(ListPath, $"mode=automatic\n{Weather}\n{invalid}");
        (await Setup(transport, new Host(), yes: true)).Should().Be(SetupRun.Left);
        transport.Calls.Should().NotContain(c => c.ToString().Contains("AppxPackage"));
    }

    [TestMethod]
    public async Task Standalone_review_never_auto_applies_and_can_change_the_repo_to_review_only()
    {
        var transport = Machine().WithFile(ListPath, $"mode=automatic\n{Weather}\n");
        var workspace = new Workspace(Context(transport), [], []);
        var review = new Host(Preview) { Save = true };
        (await new SetupRun(transport, review).ReviewWindowsAppsAsync(workspace)).Should().Be(SetupRun.Done);
        transport.Files[ListPath].Should().Be($"mode=review\n{Weather}\n");
        transport.Calls.Should().NotContain(c => c.Executable == "chezmoi");
        (await Setup(transport, new Host(), yes: true)).Should().Be(SetupRun.Done);
        transport.Calls.Where(IsRemoval).Should().BeEmpty();
    }
}
