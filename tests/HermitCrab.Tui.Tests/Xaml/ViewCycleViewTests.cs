using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary><c>]</c> and <c>[</c> through the real view tree: every view in the tab bar's order, both ways round, in
/// every layout, with or without the board, and past the views this machine can't show.</summary>
[TestClass]
public sealed class ViewCycleViewTests
{
    private static readonly ShellView[] Windows = [ShellView.Status, ShellView.Spec, ShellView.Log, ShellView.Settings, ShellView.Cleanup];
    private static readonly ShellView[] Mac = [ShellView.Status, ShellView.Spec, ShellView.Log, ShellView.Settings];

    [TestMethod]
    [DataRow(156, 42, true)]
    [DataRow(156, 42, false)]
    [DataRow(80, 24, true)]
    [DataRow(80, 24, false)]
    [DataRow(50, 20, false)]
    public async Task A_Windows_desktop_steps_through_Cleanup_both_ways(int columns, int rows, bool board)
    {
        var shell = await Shell(TargetOs.Windows, board);
        await using var window = await XamlHost.Open(shell, (ushort)columns, (ushort)rows);
        await window.WaitFor(_ => shell.View == ShellView.Status, "the status screen");

        await Round(window, shell, ']', Windows);
        await Round(window, shell, '[', [.. Windows.Reverse()]);
    }

    [TestMethod]
    [DataRow(156, 42, true)]
    [DataRow(80, 24, false)]
    [DataRow(50, 20, false)]
    public async Task A_Mac_skips_Cleanup_both_ways(int columns, int rows, bool board)
    {
        var shell = await Shell(TargetOs.MacOS, board);
        await using var window = await XamlHost.Open(shell, (ushort)columns, (ushort)rows);
        await window.WaitFor(_ => shell.View == ShellView.Status, "the status screen");

        await Round(window, shell, ']', Mac);
        await Round(window, shell, '[', [.. Mac.Reverse()]);
    }

    [TestMethod]
    [DataRow(156, 42, true)]
    [DataRow(80, 24, false)]
    [DataRow(50, 20, false)]
    public async Task Quick_presses_land_where_their_count_says(int columns, int rows, bool board)
    {
        var shell = await Shell(TargetOs.Windows, board);
        await using var window = await XamlHost.Open(shell, (ushort)columns, (ushort)rows);
        await window.WaitFor(_ => shell.View == ShellView.Status, "the status screen");

        // Presses with nothing drawn between them, Settings still loading when the next comes: four to Cleanup, then
        // five more, once round, back to it.
        await Type(window, ']', 4);
        await window.WaitFor(_ => shell.View == ShellView.Cleanup, "Cleanup after four ]");
        (await window.Settled()).Row(0).Should().Contain("Cleanup");
        await Type(window, ']', 5);
        await window.WaitFor(_ => shell.View == ShellView.Cleanup, "Cleanup after five more ]");
        (await window.Settled()).Row(0).Should().Contain("Cleanup");

        // [ is held until LeakedEscapeFilter's window closes, to tell it from a leaked escape sequence, and two inside
        // it are one: so the second comes once the first has moved the view, still without waiting for the screen.
        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor(_ => shell.View == ShellView.Settings, "Settings after [ from Cleanup");
        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor(_ => shell.View == ShellView.Log, "Log after [ [ from Cleanup");
        (await window.Settled()).Row(0).Should().Contain("Log");
    }

    private static Task Type(XamlHost.OpenWindow window, char key, int times) => XamlHost.Ui(() =>
    {
        for (var i = 0; i < times; i++)
        {
            window.Console.Type(key);
        }
    });

    [TestMethod]
    public async Task A_click_on_a_tab_still_opens_its_view()
    {
        var shell = await Shell(TargetOs.Windows, board: false);
        await using var window = await XamlHost.Open(shell, 156, 42);
        var screen = await window.WaitFor(s => s.Find("Cleanup") is { Y: 0 }, "the Cleanup tab");

        foreach (var (tab, view) in new[] { ("Cleanup", ShellView.Cleanup), ("Log", ShellView.Log), ("Settings", ShellView.Settings), ("Cleanup", ShellView.Cleanup), ("Status", ShellView.Status) })
        {
            var at = screen.FindIn(0, tab) ?? throw new AssertFailedException($"No {tab} tab on:\n{screen.Row(0)}");
            await XamlHost.Ui(() => window.Console.Click(at + 1, 0));
            await window.WaitFor(_ => shell.View == view, $"{view} after a click on its tab");
            screen = await window.Settled();
        }
    }

    private static async Task<ShellViewModel> Shell(TargetOs os, bool board)
    {
        var rig = SpecRig.Build(StatusRig.Build(os: os, items: [SpecRig.Ripgrep, SpecRig.Git, SpecRig.Zshrc], profile: "work"));
        var shell = await SpecRig.Shell(rig, settings: true);
        shell.Board = board;
        return shell;
    }

    /// <summary>Press <paramref name="key"/> once per view and check each lands, and stays, on the next in
    /// <paramref name="order"/>, its tab drawn, round to the first again.</summary>
    private static async Task Round(XamlHost.OpenWindow window, ShellViewModel shell, char key, ShellView[] order)
    {
        var start = Array.IndexOf(order, shell.View);
        var seen = new List<ShellView>();
        for (var i = 1; i <= order.Length; i++)
        {
            var expected = order[(start + i) % order.Length];
            await XamlHost.Ui(() => window.Console.Type(key));
            await window.WaitFor(_ => shell.View != (seen.Count > 0 ? seen[^1] : order[start]), $"a view after {key}");
            var screen = await window.Settled();
            seen.Add(shell.View);
            shell.View.Should().Be(expected, $"{key} from {order[(start + i - 1) % order.Length]} (so far: {string.Join(", ", seen)}) on\n{screen.Dump()}");
            screen.Row(0).Should().Contain(expected.ToString(), "the view's tab is drawn");
        }
    }
}
