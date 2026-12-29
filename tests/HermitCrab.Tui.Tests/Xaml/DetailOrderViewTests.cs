using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.Board.NarrowStatusViewTests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Seen at 120×36 over SSH on Windows: a setting's kind, os, check and apply filled the detail, so what its check said
/// (the administrator hint among it) and what a fix was doing or how it ended were below the pane's edge. Now they come
/// right after the state line, in the wide detail and the narrow one, and the long check and apply after them.
/// </summary>
[TestClass]
public sealed class DetailOrderViewTests
{
    // As long as the library's PowerShell checks are.
    private const string LongCheck = "exit [int](-not (((Get-ItemProperty 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced' "
        + "-ErrorAction SilentlyContinue).'ShowTaskViewButton' -eq 0) -and ((Get-ItemProperty 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Search' "
        + "-ErrorAction SilentlyContinue).'SearchboxTaskbarMode' -eq 0) -and ((Get-ItemProperty 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced' "
        + "-ErrorAction SilentlyContinue).'TaskbarAl' -eq 0)))";

    private const string Apply = ".chezmoiscripts/run_onchange_after_taskbar-left-and-plain-with-no-search-box.ps1";
    private const string Why = "Not set as the spec says. It needs administrator approval: on the Windows desktop, press f on it in HermitCrab.";
    private const string CantFix = "Open HermitCrab on this PC's Windows desktop: only there can it ask Windows for administrator approval.";

    private static async Task<(ShellViewModel Shell, StatusRig.Rig Rig)> Build()
    {
        var item = StatusRig.Catalog(new SpecItem("taskbar-plain", ItemKind.Setting) { Os = [TargetOs.Windows], Check = LongCheck, Apply = Apply });
        var rig = await XamlHost.Ui(() => StatusRig.Build(ui: new AvaloniaDispatcher(), items: [item], os: TargetOs.Windows, session: SessionKind.Ssh));
        rig.Backend.Answers["taskbar-plain"] = (ItemState.Drifted, Why, $"$ {LongCheck}\n");
        rig.Transport.Expect(_ => true, Results.Ok(""));
        await rig.Status.CheckAsync();
        var shell = await XamlHost.Ui(() => new ShellViewModel(rig.Status, () => { }));
        return (shell, rig);
    }

    [TestMethod]
    public async Task Wide_at_120x36_why_and_the_fix_come_right_after_the_state_before_the_long_check()
    {
        var (shell, rig) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 36);
        var screen = await window.WaitFor("Not set as the spec says.");

        var state = At(screen, "state     ");
        var why = At(screen, "Not set as the spec says.");
        why.Should().Be((state.X, state.Y + 1), "what the check said is the line under the state");
        At(screen, "exit [int](-not").Y.Should().BeGreaterThan(why.Y, "the long check comes after it");

        await XamlHost.Ui(() => rig.Status.CantFix(rig.Status.SelectedItem!, CantFix));
        screen = await window.WaitFor("Open HermitCrab on this PC's");

        var fix = At(screen, "Open HermitCrab on this PC's");
        fix.Y.Should().Be(state.Y + 1, "the fix's outcome is right after the state");
        At(screen, "Not set as the spec says.").Y.Should().BeGreaterThan(fix.Y);
        At(screen, "exit [int](-not").Y.Should().BeGreaterThan(At(screen, "Not set as the spec says.").Y);
    }

    [TestMethod]
    public async Task Narrow_at_80x24_why_and_the_fix_come_under_the_title_before_the_check()
    {
        var (shell, rig) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);
        var screen = await window.WaitFor("Not set as the spec says.");

        var title = screen.Rows.Select((r, y) => (r, y)).Last(p => p.r.Contains("taskbar-plain", StringComparison.Ordinal) && p.r.Contains("setting", StringComparison.Ordinal)).y;
        var why = At(screen, "Not set as the spec says.");
        why.Y.Should().Be(title + 1, "what the check said is right under the title, and the administrator hint with it");
        At(screen, "exit [int](-not").Y.Should().BeGreaterThan(why.Y);

        await XamlHost.Ui(() => rig.Status.CantFix(rig.Status.SelectedItem!, CantFix));
        screen = await window.WaitFor("Open HermitCrab on this PC's");

        At(screen, "Open HermitCrab on this PC's").Y.Should().Be(title + 1);
        At(screen, "Not set as the spec says.").Y.Should().BeGreaterThan(At(screen, "Open HermitCrab on this PC's").Y);
    }
}
