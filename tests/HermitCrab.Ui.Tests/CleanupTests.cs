using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class CleanupTests
{
    private const string File = @"/repo\windows-cleanup.work.txt";
    private const string Weather = "Microsoft.BingWeather_8wekyb3d8bbwe";
    private const string News = "Microsoft.BingNews_8wekyb3d8bbwe";
    private const string Store = "Microsoft.WindowsStore_8wekyb3d8bbwe";

    [TestMethod]
    public async Task Status_group_is_collapsed_outside_the_catalog_and_shares_a_draft_with_the_tab()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.WithFile(File, $"mode=automatic\n{News}\n")
            .Expect("powershell.exe", [], Results.Ok(Weather));
        var status = rig.Status;
        var shell = new ShellViewModel(status, () => { });
        var cleanup = status.Cleanup!;
        rig.Transport.Calls.Should().BeEmpty();
        await status.CheckAsync();
        status.Rows.Last().Should().BeSameAs(cleanup);
        cleanup.Header.Should().Contain("Automatic").And.Contain("1 selected").And.Contain("0 pending");
        status.Rows.OfType<CleanupAppRow>().Should().BeEmpty();
        status.Selected.Should().BeOfType<ItemViewModel>();
        status.Selected = cleanup;
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        status.Rows.OfType<CleanupAppRow>().Should().HaveCount(2);
        status.MoveSelection(2);
        status.SelectedItem.Should().BeNull();
        status.SelectedListGroup.Should().BeNull();
        await status.FixSelectedAsync();
        await status.FixGroupAsync();
        await status.ToggleTickAsync();
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        cleanup.Counts.Should().Contain("2 selected").And.Contain("1 pending").And.Contain("unsaved");
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        shell.View.Should().Be(ShellView.Cleanup);
        cleanup.Current!.App.Family.Should().Be(Weather);
        await status.CheckAsync();
        cleanup.Dirty.Should().BeTrue();
        await shell.HandleKeyAsync(KeyPress.Of('s'));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        rig.Transport.Files[File].Should().StartWith("mode=automatic");
        await shell.HandleKeyAsync(KeyPress.Of('s'));
        await shell.HandleKeyAsync(KeyPress.Of('y'));
        rig.Transport.Files[File].Should().Be($"mode=review\n{News}\n{Weather}\n");
        cleanup.Dirty.Should().BeFalse();
        cleanup.Header.Should().Contain("Review only").And.Contain("1 pending");
        await shell.HandleKeyAsync(KeyPress.Of('k'));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Escape));
        status.Selected.Should().BeSameAs(cleanup.Current);
        cleanup.Current!.App.Family.Should().Be(News);
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        cleanup.Apps.Single(a => a.IsChecked).App.Family.Should().Be(Weather);
        status.Collapse();
        status.Selected.Should().BeSameAs(cleanup);
        status.Options = status.Options with { GroupBy = GroupBy.Kind };
        status.Rows.Last().Should().BeSameAs(cleanup);
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
    }

    [TestMethod]
    public async Task Automatic_is_explicit_and_clearing_is_a_review_save()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.Expect("powershell.exe", [], Results.Ok($"{Weather}\n{Store}"));
        var quits = 0;
        var shell = new ShellViewModel(rig.Status, () => quits++);
        var cleanup = rig.Status.Cleanup!;
        Task Key(char c) => shell.HandleKeyAsync(KeyPress.Of(c));
        await shell.ExecuteAsync("debloat");
        await Key(' ');
        cleanup.Current!.App.Manual.Should().BeTrue();
        await Key('a');
        shell.Question.Should().BeNull();
        await Key('j');
        await Key(' ');
        await Key('a');
        shell.Question!.Details.Should().Contain(s => s.Contains("every Windows") && s.Contains("--yes") && s.Contains("Manual-only"));
        await Key('n');
        rig.Transport.Files.Should().NotContainKey(File);
        await Key('q');
        await Key('n');
        quits.Should().Be(0);
        await Key('a');
        await Key('y');
        rig.Transport.Files[File].Should().Be($"mode=automatic\n{Weather}\n{Store}\n");
        await Key('c');
        await Key('r');
        cleanup.Counts.Should().Contain("0 selected");
        await Key('u');
        await Key('y');
        cleanup.Counts.Should().Contain("2 selected");
        await Key('c');
        await Key('s');
        await Key('y');
        rig.Transport.Files[File].Should().Be("mode=review\n");
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
    }

    [TestMethod]
    public async Task Preview_requires_yes_and_only_removes_reviewed_installed_apps_then_refreshes()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        var installed = $"{Store}\n{Weather}";
        var saved = $"mode=automatic\n{News}\n{Store}\n{Weather}\n";
        rig.Transport.WithFile(File, saved)
            .Expect(c => c.ToString().Contains("Remove-AppxPackage") && c.ToString().Contains(Store), Results.Fail("In use"))
            .Expect(c => c.ToString().Contains("Remove-AppxPackage"), _ =>
            {
                installed = Store;
                return Results.Ok();
            })
            .Expect("powershell.exe", [], _ => Results.Ok(installed));
        var shell = new ShellViewModel(rig.Status, () => { });
        await shell.Commands.Single(c => c.Id == "view.cleanup").Run();
        Task Key(char c) => shell.HandleKeyAsync(KeyPress.Of(c));
        await Key('p');
        shell.Question!.Details.Should().Contain(s => s.Contains(News) && s.Contains("Skip absent"));
        shell.Question.Details.Should().Contain(s => s.Contains(Store) && s.Contains("Manual only"));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        await Key('y');
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
        await Key('p');
        await Key('y');
        var removals = rig.Transport.Calls.Where(c => c.ToString().Contains("Remove-AppxPackage")).ToArray();
        removals.Should().HaveCount(2).And.NotContain(c => c.ToString().Contains(News));
        rig.Status.Message.Should().Contain("Microsoft Store").And.Contain("In use");
        rig.Status.Cleanup!.Counts.Should().Contain("3 selected").And.Contain("1 pending");
        rig.Transport.Files[File].Should().Be(saved);
    }

    [TestMethod]
    public async Task Cleanup_only_machine_has_no_fixes_or_ticks_and_a_stale_preview_cannot_apply()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work", items: []);
        rig.Transport.WithFile(File, $"mode=automatic\n{Weather}\n").Expect("powershell.exe", [], Results.Ok(Weather));
        var status = rig.Status;
        var shell = new ShellViewModel(status, () => { });
        await status.CheckAsync();
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Right));
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Down));
        status.Selected.Should().BeOfType<CleanupAppRow>();
        await status.FixAllAsync();
        await status.ToggleTickAsync();
        status.PendingFix.Should().BeNull();
        status.Items.Should().BeEmpty();
        await shell.HandleKeyAsync(KeyPress.Of('p'));
        shell.Question!.Yes.Should().Be("apply");
        await status.RecheckSelectedAsync();
        await shell.HandleKeyAsync(KeyPress.Of('y'));
        status.Message.Should().Contain("Review again");
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
        rig.Transport.Files[File].Should().Be($"mode=automatic\n{Weather}\n");
    }

    [TestMethod]
    public async Task Mixed_preview_and_automatic_setup_need_explicit_all_account_consent()
    {
        const string copilot = "Microsoft.Copilot_8wekyb3d8bbwe";
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work", items: []);
        var products = "True\nO365HomePremRetail\nOneNoteFreeRetail";
        var installed = copilot;
        rig.Transport.Expect(c => c.ToString().Contains("/configure"), _ =>
        {
            products = "True\nOneNoteFreeRetail";
            return Results.Ok();
        }).Expect(c => c.ToString().Contains("ProductReleaseIds"), _ => Results.Ok(products))
            .Expect(c => c.ToString().Contains("Remove-AppxPackage"), _ =>
            {
                installed = "";
                return Results.Ok();
            }).Expect("powershell.exe", [], _ => Results.Ok(installed));
        var shell = new ShellViewModel(rig.Status, () => { });
        var cleanup = rig.Status.Cleanup!;
        Task Key(char c) => shell.HandleKeyAsync(KeyPress.Of(c));
        rig.Status.Selected = cleanup;
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        rig.Status.Rows.OfType<CleanupAppRow>().Should().HaveCount(3);
        foreach (var row in rig.Status.Rows.OfType<CleanupAppRow>().Where(a => a.App.Family != "office:onenote"))
        {
            row.IsChecked = true;
        }

        await shell.ExecuteAsync("debloat");
        cleanup.Counts.Should().Contain("2 selected");
        await Key('p');
        shell.Question!.What.Should().Contain("all accounts");
        shell.Question.Details.Should().Contain(line => line.Contains("O365HomePremRetail") && line.Contains("Sync notebooks"));
        shell.Question.Details.Should().Contain(line => line.Contains(copilot) && line.Contains("tester only"));
        await Key('n');
        await Key('a');
        shell.Question!.Yes.Should().Be("Appx");
        shell.Question.Both.Should().Be("both");
        await Key('y');
        rig.Transport.Files[File].Should().Be($"mode=automatic\n{copilot}\noffice:microsoft-365\n");
        await Key('a');
        shell.Question!.What.Should().Contain("all accounts");
        await Key('b');
        var saved = rig.Transport.Files[File];
        saved.Should().Be($"mode=automatic-all-accounts\n{copilot}\noffice:microsoft-365\n");
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Invoke-WebRequest") || c.ToString().Contains("Remove-AppxPackage"));
        await Key('p');
        await Key('y');
        cleanup.Counts.Should().Contain("0 pending");
        cleanup.Apps.Single(a => a.App.Installed).App.Family.Should().Be("office:onenote");
        rig.Transport.Files[File].Should().Be(saved);
        rig.Transport.Calls.Single(c => c.ToString().Contains("/configure")).ToString().Should().NotContain("OneNoteFreeRetail");
    }

    [TestMethod]
    public async Task A_profile_switch_or_setup_cannot_lose_a_draft()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work", repoProfiles: ["home", "work"]);
        rig.Transport.Expect("powershell.exe", [], Results.Ok(Weather));
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            SwitchProfile = _ => throw new InvalidOperationException(),
            SetUpMachine = () => throw new InvalidOperationException(),
        };
        await shell.ExecuteAsync("debloat");
        await shell.HandleKeyAsync(KeyPress.Of(' '));
        shell.AskSwitchProfile("home");
        shell.Question.Should().BeNull();
        rig.Status.Message.Should().Contain("discard edits");
        await shell.ExecuteAsync("setup");
        rig.Status.Message.Should().Contain("discard edits");
        rig.Status.Cleanup!.Dirty.Should().BeTrue();
    }

    [TestMethod]
    public async Task Unknown_saved_families_are_reported_and_survive_clearing_visible_apps()
    {
        const string future = "Example.Future_other12345678";
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.WithFile(File, $"mode=automatic\n{Weather}\n{future}\n").Expect("powershell.exe", [], Results.Ok(Weather));
        var shell = new ShellViewModel(rig.Status, () => { });
        await shell.ExecuteAsync("debloat");
        var cleanup = rig.Status.Cleanup!;
        cleanup.CanEdit.Should().BeTrue();
        cleanup.Counts.Should().Contain("1 skipped");
        cleanup.Skipped.Should().Equal(future);
        cleanup.Apps.Should().ContainSingle().Which.App.Family.Should().Be(Weather);
        await shell.HandleKeyAsync(KeyPress.Of('c'));
        await shell.HandleKeyAsync(KeyPress.Of('s'));
        await shell.HandleKeyAsync(KeyPress.Of('y'));
        rig.Transport.Files[File].Should().Be($"mode=review\n{future}\n");
    }

    [TestMethod]
    public async Task Invalid_profile_scan_and_write_errors_are_visible_and_recoverable()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        var result = Results.Fail("Appx unavailable");
        rig.Transport.WithFile(File, "bad").Expect("powershell.exe", [], _ => result);
        var shell = new ShellViewModel(rig.Status, () => { });
        var cleanup = rig.Status.Cleanup!;
        Task Key(char c) => shell.HandleKeyAsync(KeyPress.Of(c));
        await shell.ExecuteAsync("debloat");
        cleanup.Error.Should().Contain("exact package");
        rig.Transport.Calls.Should().BeEmpty();
        rig.Transport.WithFile(File, "");
        await Key('r');
        cleanup.Error.Should().Contain("Appx unavailable");
        result = Results.Ok();
        await Key('r');
        cleanup.Apps.Should().BeEmpty();
        cleanup.Error.Should().BeNull();
        result = Results.Ok(Weather);
        await Key('r');
        await Key(' ');
        rig.Transport.FailWrite = path => path == File;
        await Key('s');
        await Key('y');
        rig.Status.Message.Should().Contain("Can't write");
        cleanup.Dirty.Should().BeTrue();
        rig.Transport.WithFile(File, News);
        await Key('r');
        cleanup.Error.Should().Contain("changed");
        await Key('p');
        shell.Question.Should().BeNull();
        await Key('u');
        await Key('y');
        cleanup.Apps.Single(a => a.IsChecked).App.Family.Should().Be(News);
    }
}
