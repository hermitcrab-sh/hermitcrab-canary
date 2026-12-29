using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Log;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The Log (<c>L</c>) on a focusable Consolonia <see cref="ScrollViewer"/>: the empty Log, following new output,
/// scrolling back with j/k, PgUp, g and the mouse wheel (and staying put while scrolled back), G to the end and
/// following again, and the colours of each kind of line.
/// </summary>
[TestClass]
public sealed class LogViewTests
{
    /// <summary>The body holds 36 lines at 156×42: the pane from row 2 to row 39, less its frame.</summary>
    private const int Shown = 36;

    /// <summary>The first and last rows of the pane's body.</summary>
    private const int Top = 3;
    private const int Bottom = Top + Shown - 1;

    private static async Task<ShellViewModel> Build()
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""));
        await rig.Status.CheckAsync();
        rig.Status.Log.Lines.Clear();   // whatever the check logged; each test writes its own
        return new ShellViewModel(rig.Status, () => { });
    }

    /// <summary>Every kind of line the Log colours: a rule, errors and warnings, a diff, plain output, and lines
    /// too long for the pane (a context line is cut, an added one ends in …).</summary>
    private static IEnumerable<string> Lines(int count) => Enumerable.Range(1, count).Select(i => (i % 9) switch
    {
        0 => $"── chezmoi apply · run {i} ──",
        1 => $"error: run {i} failed",
        2 => $"Warning: run {i} skipped a file",
        3 => $"--- a/.zshrc {i}",
        4 => $"@@ -{i},2 +{i},2 @@",
        5 => $"-alias ll=\"ls -la\" {i}",
        6 => $"+alias ll=\"eza -la --git\" {i} {new string('x', 200)}",
        7 => $" context {i} {new string('y', 200)}",
        _ => $"line {i}",
    });

    private static Task Append(ShellViewModel shell, IEnumerable<string> lines) => XamlHost.Ui(() =>
    {
        foreach (var line in lines)
        {
            shell.Status.Log.Append(line);
        }
    });

    private static async Task<XamlHost.OpenWindow> OpenLog(ShellViewModel shell, string title)
    {
        var window = await XamlHost.Open(shell);
        try
        {
            await window.WaitFor("checked 0s ago");
            await XamlHost.Ui(() => window.Console.Type('L'));
            await window.WaitFor(title);
            return window;
        }
        catch
        {
            await window.DisposeAsync();   // or the next test waits on this window for ever
            throw;
        }
    }

    /// <summary>The text of the pane's last body row, without its frame and the scroll bar in its last column.</summary>
    private static string Last(Screen screen) => screen.Row(Bottom)[1..^2].TrimEnd();

    private static string First(Screen screen) => screen.Row(Top)[1..^2].TrimEnd();

    /// <summary>The pane's last body row is log line <paramref name="n"/> (every line carries its number).</summary>
    private static bool EndsAt(Screen screen, int n) => Regex.IsMatch(screen.Row(Bottom), $@"(?<!\d){n}(?!\d)");

    [TestMethod]
    public async Task The_empty_log_says_what_will_print_there()
    {
        var shell = await Build();
        await using var window = await OpenLog(shell, "Nothing yet. Fixes and dry runs print here.");

        var screen = await window.Settled();
        shell.View.Should().Be(ShellView.Log);
        screen.Find("┌─ Log · 0 lines ─").Should().NotBeNull();
        screen.Row(2).TrimEnd().Should().EndWith(" j/k scroll · G end · esc back ─┐");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) == Scroller(window)).Result, "the scroll viewer to have the keys");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.View == ShellView.Status, "esc to go back to Status");
        await window.WaitFor("[3] Items · 6");
    }

    [TestMethod]
    public async Task The_log_follows_new_output_at_the_bottom()
    {
        var shell = await Build();
        await Append(shell, ["the first line"]);
        await using var window = await OpenLog(shell, "Log · 1 line ");
        var colors = await Colors();

        var screen = await window.Settled();
        First(screen).Should().Be(" the first line");

        await Append(shell, Lines(60));
        screen = await window.WaitFor(s => s.Find("Log · 61 lines") is not null && EndsAt(s, 60), "the end in view");
        screen.Find("the first line").Should().BeNull("it has scrolled off the top");

        // Each kind of line in its colour.
        var error = At(screen, "error: run 55 failed");
        screen.Fg(error.X, error.Y).Should().Be(colors[Tokens.DriftedFg]);
        var rule = At(screen, "── chezmoi apply · run 54 ──");
        screen.Fg(rule.X, rule.Y).Should().Be(colors[Tokens.Neutral600]);
        var added = At(screen, "+alias ll=\"eza -la --git\" 51");
        screen.Fg(added.X, added.Y).Should().Be(colors[Tokens.DiffAddFg]);
        screen.Bg(added.X, added.Y).Should().Be(colors[Tokens.DiffAddBg]);
        screen.Row(added.Y)[..^2].TrimEnd().Should().EndWith("…", "an added line too long for the pane is ellipsed");
        screen.Row(added.Y)[^2].Should().BeOneOf(['░', '█', '▴', '▾'], "the scroll bar, while there's more than fits");
        var plain = At(screen, "line 53");
        screen.Fg(plain.X, plain.Y).Should().Be(colors[Tokens.Neutral300]);

        await Append(shell, Lines(70).Skip(60));
        screen = await window.WaitFor(s => s.Find("Log · 71 lines") is not null && EndsAt(s, 70), "still at the end after more output");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
    }

    [TestMethod]
    public async Task J_k_PgUp_g_and_G_scroll_it_and_it_stays_put_while_scrolled_back()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await OpenLog(shell, "Log · 80 lines");
        await window.WaitFor(s => Last(s) == " line 80", "the end");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Type('k');
        });
        await window.WaitFor(s => EndsAt(s, 77), "three k: three lines up");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(s => EndsAt(s, 78), "j: one line down");

        // New output while scrolled back doesn't move the view.
        var before = await window.Settled();
        await Append(shell, ["line 81"]);
        var after = await window.WaitFor("Log · 81 lines");
        Last(after).Should().Be(Last(before), "scrolled back, the Log stays where it is");

        await XamlHost.Ui(() => window.Console.Press(Key.PageUp));
        await window.WaitFor(s => EndsAt(s, 78 - Shown), "PgUp: a page up");

        await XamlHost.Ui(() => window.Console.Type('g'));
        var top = await window.WaitFor(s => First(s) == " error: run 1 failed", "g: the top");
        top.Find("line 80").Should().BeNull();

        await XamlHost.Ui(() => window.Console.Type('G'));
        await window.WaitFor(s => Last(s) == " line 81", "G: the end");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue("back at the end, it follows again");
        await Append(shell, ["line 82"]);
        await window.WaitFor(s => Last(s) == " line 82", "following new output again");
    }

    [TestMethod]
    public async Task The_mouse_wheel_scrolls_it()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await OpenLog(shell, "Log · 80 lines");
        await window.WaitFor(s => Last(s) == " line 80", "the end");

        await XamlHost.Ui(() => window.Console.Wheel(40, 20, 1));
        var up = await window.WaitFor(s => Last(s) != " line 80", "the wheel to scroll up");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeFalse();
        up.Find("line 80").Should().BeNull();

        await XamlHost.Ui(() => window.Console.Wheel(40, 20, -50));
        await window.WaitFor(s => Last(s) == " line 80", "the wheel back down to the end");
        (await XamlHost.Ui(() => View(window).IsFollowing)).Should().BeTrue();
    }

    /// <summary>The overlays are drawn over the Log too; the Log has the keys again once they close.</summary>
    [TestMethod]
    public async Task Help_opens_over_the_log()
    {
        var shell = await Build();
        await Append(shell, Lines(80));
        await using var window = await OpenLog(shell, "Log · 80 lines");

        await XamlHost.Ui(() => window.Console.Type('?'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Help, "? over the Log");
        await window.WaitFor("Log · 80 lines");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "esc to close help");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) == Scroller(window)).Result, "the scroll viewer to have the keys");
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(s => EndsAt(s, 79), "k scrolls the Log");
    }

    private static LogView View(XamlHost.OpenWindow window) => window.Window.GetVisualDescendants().OfType<LogView>().Single();

    private static ScrollViewer Scroller(XamlHost.OpenWindow window) => View(window).FindControl<ScrollViewer>("Scroller")!;

    private static Control? Focused(XamlHost.OpenWindow window) => window.Window.FocusManager?.GetFocusedElement() as Control;
}
