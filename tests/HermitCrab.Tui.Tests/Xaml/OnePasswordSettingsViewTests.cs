using Avalonia.Input;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>Settings › 1Password as Consolonia draws it, wide (Sections beside the form) and narrow (the form across the
/// screen, help under it): the row after the backends with op's version and what's installed, and ↵ on it starting the
/// guided setup. Writes what it drew to <c>HERMITCRAB_CAPTURE_DIR</c> when that's set, for a person to read.</summary>
[TestClass]
public sealed class OnePasswordSettingsViewTests
{
    [TestMethod]
    [DataRow((ushort)156, (ushort)42, true, "156")]
    [DataRow((ushort)80, (ushort)30, false, "80")]
    public async Task The_row_shows_after_the_backends_and_enter_on_it_starts_the_setup(ushort columns, ushort rows, bool wide, string name)
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var setUps = 0;
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status,
                _ => Task.FromResult<IReadOnlyList<BackendStatus>>(
                [
                    new("chezmoi", true, "2.74.2", "/opt/homebrew/bin/chezmoi"),
                    new("brew", true, "7.0.19", "/opt/homebrew/bin/brew"),
                    new("winget", false, null, "not used on macOS"),
                    new("mise", true, "2026.12.0", "/opt/homebrew/bin/mise"),
                ]))
            {
                FindOnePassword = _ => Task.FromResult(new OnePasswordInstall(true, false, null)),
            },
            SetUpOnePassword = () => setUps++,
        };
        await using var window = await XamlHost.Open(shell, columns, rows);
        await XamlHost.Ui(() => shell.HandleKeyAsync(KeyPress.Of(',')));
        var screen = await window.WaitFor("app installed · op missing");

        // The form's row: its name, a dash for op's version, and what's installed, on one line after the backends.
        var y = screen.Find("app installed · op missing")!.Value.Y;
        var x = screen.FindIn(y, "1Password")!.Value;
        screen.FindIn(y, "—", x).Should().NotBeNull("no op, so no version");
        screen.Find("2026.12.0")!.Value.Y.Should().BeLessThan(y, "it comes after the backends, mise last of them");
        await XamlHost.Ui(() => shell.Settings!.Selected = shell.Settings.Rows.Single(r => r.Label == SettingsViewModel.OnePasswordLabel));
        // The help wraps at its pane's width, so only its start is looked for on one line.
        screen = await window.WaitFor("The 1Password CLI, op, isn't installed.");
        screen.Find("↵ (or i)").Should().NotBeNull("the help names the keys");
        screen.Find("↵ set up 1Password").Should().NotBeNull("the hint bar follows the row");
        // Wide, the Sections pane marks the row's own section; narrow there's no Sections pane.
        (screen.Find("› 1Password") is not null).Should().Be(wide);

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => setUps == 1, "↵ on the row to start the setup");
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, $"settings-1password-{name}.txt"), screen.Dump() + "\n");
        }
    }
}
