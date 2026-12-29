using Avalonia.Input;
using HermitCrab.Engine.Backends;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml.Board;

/// <summary>
/// The window draws every view in every layout, with the board on or off, since there is nothing else to draw
/// them: the Log at every width and under the board, and the compact layout's full-screen detail in the whole
/// window.
/// </summary>
[TestClass]
public sealed class EveryScreenTests
{
    /// <summary>Each view, wide, narrow and compact, board on and off, shows its own screen between the tab bar and
    /// the status bar: never a blank body.</summary>
    [TestMethod]
    public async Task Every_view_and_layout_draws_its_screen()
    {
        var (shell, rig) = await Build();
        shell.Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status,
            _ => Task.FromResult<IReadOnlyList<BackendStatus>>([]));
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        foreach (var (columns, rows) in new (ushort, ushort)[] { (156, 42), (80, 24), (50, 20) })
        {
            await window.Resize(columns, rows);
            foreach (var view in Enum.GetValues<ShellView>().Where(shell.IsAvailable))
            {
                foreach (var board in new[] { false, true })
                {
                    await XamlHost.Ui(() =>
                    {
                        shell.View = view;
                        shell.Board = board && shell.Layout != LayoutMode.Compact;
                    });
                    var marker = view switch
                    {
                        ShellView.Log => "Log · ",
                        ShellView.Spec => "[1] Files",
                        ShellView.Settings => "Run all checks on launch",
                        ShellView.Cleanup => "Windows app cleanup",
                        _ when shell.Board => "~ Drifted 2",
                        _ => "~ .zshrc",
                    };
                    var when = $"{view} at {columns}×{rows}, board {shell.Board}";
                    var screen = await window.WaitFor(s => s.Width == columns && s.Find(marker) is { Y: > 0 } at && at.Y < rows - 2, $"`{marker}` in the body, {when}");
                    screen.Row(rows - 1).Should().StartWith(view == ShellView.Settings ? " SETTINGS " : " LOCAL ", when);
                }
            }
        }
    }

    [TestMethod]
    public async Task The_log_draws_narrow_compact_and_under_the_board()
    {
        var (shell, _) = await Build();
        await XamlHost.Ui(() =>
        {
            for (var i = 1; i <= 40; i++)
            {
                shell.Status.Log.Append(i % 7 == 0 ? $"error: run {i} failed" : $"line {i} {new string('x', i * 2)}");
            }
        });
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow screen");
        var colors = await Colors();

        await XamlHost.Ui(() => window.Console.Type('L'));
        await window.WaitFor(_ => shell.View == ShellView.Log, "L to open the Log");
        var screen = await window.WaitFor("Log · ");
        screen.Row(0).TrimEnd().Should().EndWith("Log", "the current view's tab alone");
        Shows(screen, "on the narrow Log");

        screen = await window.Resize(50, 20);
        screen = await window.WaitFor(s => s.Width == 50 && s.Find("Log · ") is not null && s.Find("line 40") is not null, "the compact Log");
        screen.Row(0).TrimEnd().Should().EndWith("Log");
        Shows(screen, "on the compact Log");

        // The board stays on behind the Log: the Log keeps the tab bar (not the board's header), and the status bar
        // the board's key hints.
        await window.Resize(156, 42);
        await XamlHost.Ui(() => shell.Board = true);
        screen = await window.WaitFor("h/l column");
        screen.Row(0).Should().StartWith(" test-mac local ~2 ✗1");
        screen.Row(0).TrimEnd().Should().EndWith("Status  Spec  Log  Settings");
        screen.Find("6 items · 1 ok").Should().BeNull("the board's header isn't drawn over the Log");
        Shows(screen, "on the Log with the board on");

        // The Log follows its end, so the last line is in the pane's last body row; errors are in the drifted amber.
        void Shows(Screen s, string when)
        {
            var title = At(s, "┌─ Log · ");
            title.Y.Should().Be(2, $"the pane is a row below the tab bar {when}");
            var last = At(s, "line 40");
            last.Y.Should().Be(s.Height - 4, $"the last line is at the foot of the pane {when}");
            s.Row(s.Height - 3)[0].Should().Be('└', when);
            var error = At(s, "error: run 35 failed");
            s.Fg(error.X, error.Y).Should().Be(colors[Styles.Tokens.DriftedFg], when);
            s.Row(s.Height - 1).Should().StartWith(" LOCAL ", when);
        }
    }

    /// <summary>Enter on an item in the compact layout opens its detail full screen (design: below 60 columns),
    /// between the compact tab bar and status bar. NarrowStatusViewTests drives it.</summary>
    [TestMethod]
    public async Task Compact_enter_opens_the_full_screen_detail_in_the_window()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 50, rows: 20);
        await window.WaitFor(s => s.Width == 50 && s.Find("? keys") is not null, "the compact screen");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Detail, "Enter to open the detail");
        var screen = await window.WaitFor("Shell setup.");
        screen.Row(0).Should().StartWith(" test ~2 ✗1");
        screen.Row(19).Should().StartWith(" LOCAL ");
    }
}
