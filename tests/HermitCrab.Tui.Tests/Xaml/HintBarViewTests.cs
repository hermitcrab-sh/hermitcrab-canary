using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>Each view's hint bar at 80 columns: a bar whose hints end with esc back keeps it, and drops the hints before
/// it ([ ] views first) when the bar is short. With <c>HERMITCRAB_CAPTURE_DIR</c> set, the bars are written there.</summary>
[TestClass]
public sealed class HintBarViewTests
{
    [TestMethod]
    public async Task At_80_columns_every_view_that_offers_esc_back_still_shows_it()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig, settings: true);
        await using var window = await XamlHost.Open(shell, 80, 24);
        await window.WaitFor(s => s.Find(" LOCAL ") is not null, "the status screen");
        var bars = new List<string>();

        foreach (var view in new[] { ShellView.Status, ShellView.Spec, ShellView.Log, ShellView.Settings })
        {
            await (await XamlHost.Ui(() => shell.ShowViewAsync(view)));
            await window.WaitFor(_ => shell.View == view, $"the {view} view");
            var screen = await window.Settled();
            var bar = screen.Row(screen.Height - 1).TrimEnd();
            bars.Add($"{view}: {bar}");

            var hints = shell.Hints(shell.Layout).ToList();
            if (hints[^1] == ("esc", "back"))
            {
                bar.Should().EndWith("esc back", $"esc back is the way out of {view}, and the bar is cut from before it");
            }
        }

        bars.Single(b => b.StartsWith("Settings:", StringComparison.Ordinal)).Should().NotContain("[ ]", "[ ] views is the first to go");
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, "hint-bars-80.txt"), string.Join('\n', bars) + "\n");
        }
    }
}
