using Avalonia.Input;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The Enter menu, the yes-or-no before a removal, and pane [5]'s plan, as Consolonia draws them on the wide screen.
/// They assert on the text and the view model, not on colours. Each writes what it drew to
/// <c>HERMITCRAB_CAPTURE_DIR</c> when that's set, for a person to read.
/// </summary>
[TestClass]
public sealed class ItemMenuViewTests
{
    private static void Capture(Screen screen, string name)
    {
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, name + ".txt"), screen.Dump() + "\n");
        }
    }

    private static async Task<(ShellViewModel Shell, XamlHost.OpenWindow Window)> Open()
    {
        var (shell, _) = await WideStatusViewTests.Build();
        shell.RemoveItem = _ => Task.CompletedTask;
        var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        return (shell, window);
    }

    [TestMethod]
    public async Task Enter_on_a_package_draws_its_menu_and_escape_takes_it_away()
    {
        var (shell, window) = await Open();
        await using var _ = window;
        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find("ghostty")!));

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        var screen = await window.WaitFor("Remove from the spec…");

        shell.Overlay.Should().Be(Overlay.Menu);
        screen.Find("─ ghostty ─").Should().NotBeNull("the menu is titled with the item");
        screen.Find("Check it again").Should().NotBeNull();
        screen.Find("↵ or its key runs it · esc closes").Should().NotBeNull();
        Capture(screen, "enter-menu-ghostty");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(s => shell.Overlay == Overlay.None && s.Find("Remove from the spec…") is null, "esc to close the menu");
    }

    [TestMethod]
    public async Task Backspace_draws_the_question_with_what_stays_and_no_as_the_default()
    {
        var (shell, window) = await Open();
        await using var _ = window;
        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find("ghostty")!));

        await XamlHost.Ui(() => window.Console.Press(Key.Back, '\b'));
        var screen = await window.WaitFor("Remove ghostty from your spec?");

        screen.Find("It stays installed on this Mac.").Should().NotBeNull();
        screen.Find("n no (default)").Should().NotBeNull();
        screen.Find("y remove").Should().NotBeNull();
        Capture(screen, "remove-question-ghostty");
    }

    [TestMethod]
    public async Task Pane_5_shows_a_packages_plan_and_a_dotfiles_diff()
    {
        var (shell, window) = await Open();
        await using var _ = window;

        var screen = await window.WaitFor("[5] chezmoi diff");
        screen.Find("eza -la --git").Should().NotBeNull("the selected .zshrc shows its diff");

        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find("ghostty")!));
        screen = await window.WaitFor("[5] Plan");
        screen.Find("[5] chezmoi diff").Should().BeNull("the pane's title follows what it shows");
        screen.Find("Brewfile · cask \"ghostty\"").Should().NotBeNull();
        screen.Find("Only dotfiles have a chezmoi diff.").Should().BeNull();
        Capture(screen, "plan-pane-ghostty");

        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find(".zshrc")!));
        await window.WaitFor("[5] chezmoi diff");
    }
}
