using Avalonia.Input;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>Install mise from Settings, as Consolonia draws it: i on mise's row asks in the short question dialog, the
/// file and its line on one line, the commands one line each. Writes what it drew to <c>HERMITCRAB_CAPTURE_DIR</c> when
/// that's set, for a person to read.</summary>
[TestClass]
public sealed class InstallMiseQuestionViewTests
{
    private static readonly MiseOffer Offer = new(
        [new MiseAddition("Brewfile", "brew \"mise\"")],
        ["chezmoi --source /Users/tester/.local/share/chezmoi --no-tty state delete --bucket=entryState --key=/Users/tester/.chezmoiscripts/install-packages.sh",
            "chezmoi --source /Users/tester/.local/share/chezmoi --no-tty apply --force /Users/tester/.chezmoiscripts/install-packages.sh"],
        null);

    [TestMethod]
    [DataRow((ushort)120, (ushort)30, "120")]
    [DataRow((ushort)80, (ushort)30, "80")]
    [DataRow((ushort)56, (ushort)24, "56")]
    public async Task I_on_mises_row_asks_with_the_file_the_line_and_the_commands(ushort columns, ushort rows, string name)
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status,
                _ => Task.FromResult<IReadOnlyList<BackendStatus>>(
                [
                    new("chezmoi", true, "2.74.2", "/opt/homebrew/bin/chezmoi"),
                    new("brew", true, "7.0.19", "/opt/homebrew/bin/brew"),
                    new("winget", false, null, "not used on macOS"),
                    new("mise", true, null, "not found"),
                ])),
            OfferMise = _ => Task.FromResult(Offer),
            InstallMise = _ => Task.CompletedTask,
        };
        await using var window = await XamlHost.Open(shell, columns, rows);
        await XamlHost.Ui(() => shell.HandleKeyAsync(KeyPress.Of(',')));
        await window.WaitFor("not found");
        await XamlHost.Ui(() => shell.Settings!.Selected = shell.Settings.Rows.Single(r => r.Label == "mise"));
        // The help says i at every width; the hint bar has room for it beside esc back only on a wide screen.
        await window.WaitFor(_ => shell.Settings!.MiseMissing, "mise's row selected");
        if (columns >= 120)
        {
            // The hint follows the selected row: there on mise's, gone off it.
            await window.WaitFor("i install mise");
            await XamlHost.Ui(() => shell.Settings!.Selected = shell.Settings.Rows.Single(r => r.Label == "brew"));
            await window.WaitFor(s => s.Find("i install mise") is null, "the hint gone off mise's row");
            await XamlHost.Ui(() => shell.Settings!.Selected = shell.Settings.Rows.Single(r => r.Label == "mise"));
        }

        await XamlHost.Ui(() => window.Console.Press(Key.I, 'i'));
        var screen = await window.WaitFor("Add mise to your spec and install it?");

        var (x, top) = screen.Find("┌─ Add mise to your spec and install it? ─")!.Value;
        screen.Find("Adds Brewfile: brew \"mise\"")!.Value.Y.Should().Be(top + 1, "the file and its line come first, on one line");
        screen.Find(HermitCrab.Tui.Views.Pty.TerminalRoute.PaneTurnedOff ? "Runs in the terminal; save the repo to keep it." : "Runs in a pane here; save the repo to keep it.").Should().NotBeNull("the footer is one line");
        screen.Find("n no (default)").Should().NotBeNull();
        screen.FindIn(top, "┐", x).Should().NotBeNull();
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, $"question-install-mise-{name}.txt"), screen.Dump() + "\n");
        }
    }
}
