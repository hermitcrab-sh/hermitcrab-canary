using Avalonia.Input;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class CleanupViewTests
{
    private const string Weather = "Microsoft.BingWeather_8wekyb3d8bbwe";
    private const string News = "Microsoft.BingNews_8wekyb3d8bbwe";
    private const string File = @"/repo\windows-cleanup.work.txt";

    [TestMethod]
    public async Task Status_group_click_and_space_edit_the_same_checkboxes_as_the_tab()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.WithFile(File, News).Expect("powershell.exe", [], Results.Ok(Weather));
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { });
        await using var window = await XamlHost.Open(shell);
        var screen = await window.WaitFor("Windows cleanup");
        screen.Find("Weather").Should().BeNull();
        var group = screen.Find("Windows cleanup")!.Value;
        await XamlHost.Ui(() => window.Console.Click(group.X, group.Y));
        screen = await window.WaitFor("Weather");
        screen.Find("Absent").Should().NotBeNull();
        screen.Find("Installed").Should().NotBeNull();
        var box = screen.Find("[ ]")!.Value;
        await XamlHost.Ui(() => window.Console.Click(box.X + 1, box.Y));
        await window.WaitFor("2 selected");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("1 selected");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        screen = await window.WaitFor("Windows app cleanup");
        screen.Find("windows-cleanup.work.txt").Should().NotBeNull();
        screen.Find("Review only").Should().NotBeNull();
        screen.Find("Win11Debloat by Raphire").Should().NotBeNull();
        screen.Find("https://github.com/Raphire/Win11Debloat").Should().NotBeNull();
        box = screen.Find("[ ]")!.Value;
        await XamlHost.Ui(() => window.Console.Click(box.X + 1, box.Y));
        screen = await window.WaitFor("2 selected");
        var save = screen.Find("Save review")!.Value;
        await XamlHost.Ui(() => window.Console.Click(save.X, save.Y));
        await window.WaitFor("Save for review only?");
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor("No apps removed");
        rig.Transport.Files[File].Should().Be($"mode=review\n{News}\n{Weather}\n");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("2 selected");
        shell.View.Should().Be(ShellView.Status);
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
    }

    [TestMethod]
    public async Task Keyboard_scroll_preview_cancel_and_explicit_apply_work_on_a_compact_screen()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        var names = new[] { "3DBuilder", "Microsoft3DViewer", "WindowsCamera", "Paint", "MSPaint", "Windows.Photos",
            "Print3D", "ScreenSketch", "WindowsSoundRecorder", "ZuneMusic", "ZuneVideo", "BingNews", "BingWeather", "WindowsStore" };
        var installed = string.Join('\n', names.Select(name => $"Microsoft.{name}_8wekyb3d8bbwe"));
        rig.Transport.Expect(c => c.ToString().Contains("Remove-AppxPackage"), _ =>
        {
            installed = Weather;
            return Results.Ok();
        }).Expect("powershell.exe", [], _ => Results.Ok(installed));
        var shell = new ShellViewModel(rig.Status, () => { });
        await using var window = await XamlHost.Open(shell, 140, 36);
        await window.WaitFor("Cleanup");
        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor("3D Builder");
        foreach (var (columns, rows) in new (ushort, ushort)[] { (156, 42), (80, 24), (50, 20) })
        {
            await window.Resize(columns, rows);
            foreach (var board in new[] { true, false })
            {
                await XamlHost.Ui(() => shell.Board = board && shell.Layout != LayoutMode.Compact);
                var layout = await window.WaitFor(s => s.Width == columns && s.Find("Windows app cleanup") is { Y: > 0 } at && at.Y < rows - 2,
                    $"Windows cleanup at {columns}×{rows}, board {shell.Board}");
                layout.Row(0).Should().Contain("Cleanup");
                layout.Find("Preview").Should().NotBeNull();
                layout.Find("[ ]").Should().NotBeNull();
            }
        }

        await XamlHost.Ui(() => window.Console.Press(Key.End));
        var screen = await window.WaitFor("Weather");
        screen.Find("3D Builder").Should().BeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Up));
        await window.WaitFor("Manual only");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("[x]");
        await XamlHost.Ui(() => window.Console.Type('p'));
        screen = await window.WaitFor("Windows cleanup preview");
        screen.Find("for tester only").Should().NotBeNull();
        screen.Find("Microsoft Store").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("1 pending");
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Remove-AppxPackage"));
        await XamlHost.Ui(() => window.Console.Type('p'));
        screen = await window.WaitFor("y apply");
        var apply = screen.Find("y apply")!.Value;
        await XamlHost.Ui(() => window.Console.Click(apply.X + 2, apply.Y));
        await window.WaitFor("0 pending");
        rig.Transport.Calls.Single(c => c.ToString().Contains("Remove-AppxPackage")).ToString().Should().Contain("Microsoft.WindowsStore");
        rig.Transport.Files.Should().NotContainKey(File);
    }

    [TestMethod]
    public async Task Compact_checklist_keeps_machine_scope_and_sync_warning_visible()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, profile: "work");
        rig.Transport.Expect(c => c.ToString().Contains("ProductReleaseIds"), Results.Ok("True\nO365HomePremRetail\nOneNoteFreeRetail"))
            .Expect("powershell.exe", [], Results.Ok("Microsoft.Copilot_8wekyb3d8bbwe"));
        var shell = new ShellViewModel(rig.Status, () => { });
        await using var window = await XamlHost.Open(shell, 50, 20);
        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor("Copilot (standalone)");
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor("All accounts · Microsoft 365");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("1 pending");
        await XamlHost.Ui(() => window.Console.Type('p'));
        var preview = await window.WaitFor("all accounts?");
        preview.Find("Sync notebooks").Should().NotBeNull();
        preview.Find("O365HomePremRetail").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("1 pending");
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor("All accounts · OneNote");
        await XamlHost.Ui(() => window.Console.Type('a'));
        await window.WaitFor("Automate Office for all accounts?");
        await XamlHost.Ui(() => window.Console.Type('n'));
        rig.Transport.Calls.Should().NotContain(c => c.ToString().Contains("Invoke-WebRequest") || c.ToString().Contains("Remove-AppxPackage"));
        rig.Transport.Files.Should().NotContainKey(File);
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, SessionKind.Desktop)]
    [DataRow(TargetOs.Linux, SessionKind.Desktop)]
    [DataRow(TargetOs.Windows, SessionKind.Ssh)]
    public async Task Other_sessions_cannot_open_cleanup(TargetOs os, SessionKind session)
    {
        var rig = StatusRig.Build(os: os, session: session);
        var shell = new ShellViewModel(rig.Status, () => { });
        shell.ShowCleanupTab.Should().BeFalse();
        shell.NextView(-1).Should().Be(ShellView.Log);
        await shell.ShowViewAsync(ShellView.Cleanup);
        await shell.ExecuteAsync("debloat");
        shell.View.Should().Be(ShellView.Status);
        rig.Status.Cleanup.Should().BeNull();
        rig.Transport.Calls.Should().BeEmpty();
    }
}
