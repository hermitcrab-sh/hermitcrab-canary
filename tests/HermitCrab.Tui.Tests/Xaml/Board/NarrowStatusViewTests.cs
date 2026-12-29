using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views;
using HermitCrab.Tui.Views.Board;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml.Board;

/// <summary>
/// The narrow Status screen (60–119 columns, design 2a screenshot 02) and the compact one (under 60) on
/// Consolonia's controls: the wide screen's Items <see cref="ListBox"/> without the kind column, and the detail as a
/// focusable scroll viewer under Consolonia's <c>LineSeparator</c>. These check behaviour and the design: keys reach the controls through Consolonia's input path, and selection and focus
/// survive the breakpoints, crossed by resizing the test console as a terminal resizes.
/// </summary>
[TestClass]
public sealed class NarrowStatusViewTests
{
    private const int Split = 24 - 2 - ScreenLayout.NarrowDetailHeight;

    [TestMethod]
    public async Task Narrow_is_the_items_list_over_a_detail_split()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        var screen = await NarrowScreen(window, 80);
        var colors = await Colors();

        shell.Layout.Should().Be(LayoutMode.Narrow);
        screen.Find("[1] States").Should().BeNull();
        screen.Find("[2] Repo").Should().BeNull();
        screen.Find("[3] Items").Should().BeNull("the list is unframed");
        screen.Row(0).Should().StartWith(" test ~2 ✗1 ", "narrow tabs shorten the host, as the design's `mini` does");
        screen.Row(0).TrimEnd().Should().EndWith("Status", "the view tabs show the current one alone");
        screen.Row(1).Trim().Should().BeEmpty("a blank row above the list");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +chezmoi\s*[░▓█]?\s*$", "narrow lists glyph, id and backend only")
            .And.NotContain("dotfile", "no kind column");
        var zshrc = At(screen, "~ .zshrc");
        screen.Bg(zshrc.X + 2, zshrc.Y).Should().Be(colors[Tokens.Accent900], "the selected row is the accent-900 band");

        screen.Row(Split).Should().Be(new string('─', 80), "the split's rule runs the full width");
        screen.Fg(0, Split).Should().Be(colors[Tokens.Neutral800], "and is neutral-800 while the list has focus");
        screen.Row(Split + 1).Should().StartWith(" .zshrc ~ drifted  dotfile · chezmoi");
        screen.Row(Split + 2).Should().StartWith(" ~ Differs from the source; chezmoi apply would change it.", "why it needs attention comes first");
        screen.Row(Split + 3).Should().StartWith(" # Shell setup.");
        screen.Row(23).TrimEnd().Should().EndWith("f fix · : cmd · ? keys · c edit");
        screen.Row(23).Should().StartWith(" LOCAL   test-mac ").And.NotContain("checked", "narrow drops the OS and how long ago");

        await XamlHost.Ui(() =>
        {
            var narrow = Narrow(window);
            var list = narrow.ControlFor(Pane.Items).Should().BeOfType<ListBox>().Subject;
            list.ItemsSource.Should().BeSameAs(shell.Status.Rows);
            list.SelectedItem.Should().BeSameAs(shell.Status.Selected);
            narrow.ControlFor(Pane.Detail).Should().BeOfType<ScrollViewer>().Which.Focusable.Should().BeTrue();
            InNarrow(window, Pane.Items, Focused(window)).Should().BeTrue("the list has the keys from the start");
        });
    }

    [TestMethod]
    public async Task Tab_focuses_the_split_which_takes_the_accent_and_scrolls_itself()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);
        var colors = await Colors();

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => shell.Focus == Pane.Detail, "Tab to focus the detail");
        (await XamlHost.Ui(() => InNarrow(window, Pane.Detail, Focused(window)))).Should().BeTrue("the split's scroll viewer has the keys");
        var screen = await window.Settled();
        screen.Fg(0, Split).Should().Be(colors[Tokens.Accent], "the focused split's rule is the accent");

        // The split holds the title, the note, the summary, the fix, then the diff: more than its 8 rows.
        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
        });
        await window.WaitFor(_ => Offset(window) == 2, "two j to scroll the split two lines");
        screen = await window.Settled();
        screen.Row(Split + 1).Should().NotContain("drifted", "the title line scrolled away");
        shell.Status.SelectedItem!.Id.Should().Be(".zshrc", "j scrolled the detail, not the list");

        await XamlHost.Ui(() =>
        {
            for (var i = 0; i < 30; i++)
            {
                window.Console.Type('j');
            }
        });
        await window.WaitFor("+alias ll=");
        var end = Offset(window);
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => Offset(window) == end - 1, "k at the end scrolls up one line at once");

        await XamlHost.Ui(() => window.Console.Press(Key.Tab, '\0', RawInputModifiers.Shift));
        await window.WaitFor(_ => shell.Focus == Pane.Items, "Shift+Tab back to the list");
        (await XamlHost.Ui(() => InNarrow(window, Pane.Items, Focused(window)))).Should().BeTrue();
        screen = await window.Settled();
        screen.Fg(0, Split).Should().Be(colors[Tokens.Neutral800]);

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j on the list moves the selection");
        await window.WaitFor(_ => Offset(window) == 0, "a new selection shows the split from its top");
    }

    /// <summary>The list moves its own selection, the view model follows, and the split shows the new selection
    /// from its top.</summary>
    [TestMethod]
    public async Task The_list_moves_its_selection_and_the_split_follows_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 100, rows: 30);
        await NarrowScreen(window, 100);
        var split = 30 - 2 - ScreenLayout.NarrowDetailHeight;

        (string Name, Action<TestConsole> Press, Func<ShellViewModel, bool> Took)[] steps =
        [
            ("j", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "caps-to-escape"),
            ("Down to a group", c => c.Press(Key.Down), s => s.Status.Selected is GroupViewModel { Group: DisplayGroup.Missing }),
            ("j into Missing", c => c.Type('j'), s => s.Status.SelectedItem?.Id == "ghostty"),
            ("h folds", c => { c.Type('k'); c.Type('h'); }, s => s.Status.SelectedGroup is { Group: DisplayGroup.Missing, IsExpanded: false }),
            ("l unfolds", c => c.Type('l'), s => s.Status.SelectedGroup is { IsExpanded: true }),
            ("End", c => c.Press(Key.End), s => s.Status.Selected is GroupViewModel { Group: DisplayGroup.Ok }),
            ("Home", c => c.Press(Key.Home), s => s.Status.Selected is GroupViewModel { Group: DisplayGroup.Drifted }),
        ];

        foreach (var (name, press, took) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            await window.WaitFor(_ => took(shell), $"`{name}` to take effect");
            var list = await XamlHost.Ui(() => (ListBox)Narrow(window).ControlFor(Pane.Items));
            (await XamlHost.Ui(() => list.SelectedItem)).Should().BeSameAs(shell.Status.Selected, $"after `{name}` the list shows the selection");
            (await XamlHost.Ui(() => InNarrow(window, Pane.Items, Focused(window)))).Should().BeTrue($"after `{name}` the list keeps the keys");
        }

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == ".zshrc", "j to .zshrc");
        var screen = await window.WaitFor(s => s.Row(split + 1).StartsWith(" .zshrc ~ drifted", StringComparison.Ordinal), "the split to show .zshrc");
        screen.Find("Shell setup.").Should().NotBeNull();
    }

    [TestMethod]
    public async Task A_short_terminal_scrolls_the_list_to_keep_the_selection_on_screen()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 14);
        await window.WaitFor(s => s.Width == 80 && s.Height == 14 && s.Find("? keys") is not null, "an 80×14 frame");

        await XamlHost.Ui(() => window.Console.Press(Key.End));
        var screen = await window.WaitFor("▸ Ok (1)");
        screen.Find("▾ Drifted (2)").Should().BeNull("the top scrolled away");
        shell.Status.Selected.Should().BeOfType<GroupViewModel>().Which.Group.Should().Be(DisplayGroup.Ok);
    }

    [TestMethod]
    public async Task Compact_shows_the_list_alone_and_enter_opens_the_detail_over_the_body()
    {
        var (shell, _) = await Build();
        // Short enough that the detail doesn't fit, so it has something to scroll.
        await using var window = await XamlHost.Open(shell, columns: 50, rows: 14);
        var screen = await NarrowScreen(window, 50);
        var colors = await Colors();

        shell.Layout.Should().Be(LayoutMode.Compact);
        screen.Find("─────").Should().BeNull("compact has no detail split");
        screen.Find("Shell setup.").Should().BeNull();
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +chezmoi\s*[░▓█]?\s*$").And.NotContain("dotfile");

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j to caps-to-escape");
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == ".zshrc", "k back to .zshrc");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Detail, "Enter to open the detail");
        screen = await window.WaitFor(s => s.Find("Shell setup.") is not null, "the detail over the body");
        screen.Row(1).Should().Be(new string('─', 50), "the detail takes the whole body, under its rule");
        screen.Fg(0, 1).Should().Be(colors[Tokens.Accent], "and has focus");
        screen.Row(2).Should().StartWith(" .zshrc ~ drifted");
        screen.Find("▾ Drifted").Should().BeNull("the list is hidden while the detail is open");
        (await XamlHost.Ui(() => ReferenceEquals(Focused(window), Narrow(window).ControlFor(Pane.Detail)))).Should().BeTrue(
            "the detail's scroll viewer has the keys");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Press(Key.PageDown);
        });
        await window.WaitFor(_ => Offset(window) > 1, "j and PgDn to scroll the detail");
        shell.Status.SelectedItem!.Id.Should().Be(".zshrc", "the keys scrolled the detail, not the list");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "esc to close it");
        await window.WaitFor("▾ Drifted");
        (await XamlHost.Ui(() => InNarrow(window, Pane.Items, Focused(window)))).Should().BeTrue("the list has the keys back");

        // Opened again on the same item, it's back at its top, not where it was scrolled to.
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Detail, "Enter to open the detail again");
        screen = await window.WaitFor(s => s.Row(2).StartsWith(" .zshrc ~ drifted", StringComparison.Ordinal), "the detail at its top");
        Offset(window).Should().Be(0, "it reopens at its top");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "esc to close it again");
        await window.WaitFor("▾ Drifted");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j moves from where the list was");
    }

    [TestMethod]
    public async Task While_checking_the_narrow_status_bar_shows_the_spinner_after_the_host()
    {
        var (shell, rig) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);

        await XamlHost.Ui(() => rig.Status.IsChecking = true);
        var screen = await window.WaitFor("checking…");
        screen.Row(23).Should().MatchRegex(@"^ LOCAL   test-mac  . checking…");
    }

    /// <summary>Resizing across 120 and 60 columns switches layout in one window, and the selection, the focused pane
    /// and keyboard focus come along: the list control in each layout shows the same row and has the keys.</summary>
    [TestMethod]
    public async Task Resizing_across_the_breakpoints_keeps_the_selection_and_focus()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
            window.Console.Type('j');
        });
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "ghostty", "j j j to ghostty");

        (ushort Columns, ushort Rows, LayoutMode Layout)[] sizes =
        [
            (119, 30, LayoutMode.Narrow),
            (60, 24, LayoutMode.Narrow),
            (59, 24, LayoutMode.Compact),
            (80, 24, LayoutMode.Narrow),
            (120, 30, LayoutMode.Wide),
            (50, 20, LayoutMode.Compact),
        ];
        foreach (var (columns, rows, layout) in sizes)
        {
            await window.Resize(columns, rows);
            await window.WaitFor(_ => shell.Layout == layout, $"the {layout} layout at {columns}×{rows}");
            var screen = await window.WaitFor(s => s.Width == columns && s.Find("✗ ghostty") is not null, $"ghostty on screen at {columns}×{rows}");
            shell.Status.SelectedItem?.Id.Should().Be("ghostty", $"the selection survives {columns}×{rows}");
            var focused = await XamlHost.Ui(() => Focused(window)?.DataContext);
            focused.Should().BeSameAs(shell.Status.Selected, $"at {columns}×{rows} keyboard focus is on the selected row");
            var at = At(screen, "✗ ghostty");
            screen.Bg(at.X + 2, at.Y).Should().Be((await Colors())[Tokens.Accent900], $"at {columns}×{rows} the row is shaded");
        }

        // And the keys still move from there.
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => shell.Status.Selected is GroupViewModel { Group: DisplayGroup.Missing }, "k from ghostty to its group");
    }

    [TestMethod]
    public async Task Focus_on_a_pane_the_narrow_layout_hides_moves_to_the_list()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        await XamlHost.Ui(() => window.Console.Type('1'));
        await window.WaitFor(_ => shell.Focus == Pane.States, "1 to focus States");

        await window.Resize(80, 24);
        await window.WaitFor(_ => shell.Focus == Pane.Items, "focus to move to the list");
        await window.WaitFor(_ => XamlHost.Ui(() => InNarrow(window, Pane.Items, Focused(window))).Result, "keyboard focus in the narrow list");

        // The split's focus, too, goes back to the list in compact, which has no split.
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => shell.Focus == Pane.Detail, "Tab to the split");
        await window.Resize(50, 20);
        await window.WaitFor(_ => shell.Focus == Pane.Items, "focus back to the list in compact");
        await window.WaitFor(_ => XamlHost.Ui(() => InNarrow(window, Pane.Items, Focused(window))).Result, "keyboard focus in the compact list");
    }

    [TestMethod]
    public async Task Clicking_the_split_focuses_it_and_clicking_a_row_selects_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        var screen = await NarrowScreen(window, 80);

        await XamlHost.Ui(() => window.Console.Click(10, Split + 4));
        await window.WaitFor(_ => shell.Focus == Pane.Detail, "a click on the split to focus it");

        var ghostty = At(screen, "✗ ghostty");
        await XamlHost.Ui(() => window.Console.Click(ghostty.X + 4, ghostty.Y));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "ghostty" && shell.Focus == Pane.Items, "a click on ghostty to select it");
    }

    // ── Reading the window ───────────────────────────────────────────────────────────────────────────────

    internal static Task<Screen> NarrowScreen(XamlHost.OpenWindow window, int columns) =>
        window.WaitFor(s => s.Width == columns && s.Find("? keys") is not null, $"the {columns}-column screen");

    private static NarrowStatusView Narrow(XamlHost.OpenWindow window) =>
        window.Window.GetVisualDescendants().OfType<NarrowStatusView>().Single();

    /// <summary>The control with keyboard focus. Call on the UI thread.</summary>
    internal static Control? Focused(XamlHost.OpenWindow window) => window.Window.FocusManager?.GetFocusedElement() as Control;

    /// <summary><paramref name="control"/> is in the narrow screen's control for <paramref name="pane"/>. Call on the
    /// UI thread.</summary>
    private static bool InNarrow(XamlHost.OpenWindow window, Pane pane, Control? control)
    {
        var owner = Narrow(window).ControlFor(pane);
        return control is not null && (ReferenceEquals(owner, control) || owner.IsVisualAncestorOf(control));
    }

    /// <summary>How far the detail's scroll viewer is scrolled, in lines.</summary>
    /// <summary>The narrow split keeps its place when <c>Selected</c> is raised again for the same row, as SyncRows
    /// raises it when it puts back a selection the list dropped (cubic's review of #6).</summary>
    [TestMethod]
    public async Task The_split_keeps_its_place_when_the_same_row_is_raised_again()
    {
        var (shell, rig) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => shell.Focus == Pane.Detail, "Tab to focus the detail");
        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
        });
        await window.WaitFor(_ => Offset(window) == 2, "two j to scroll the split two lines");

        var raise = typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).GetMethod("OnPropertyChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, [typeof(string)])!;
        await XamlHost.Ui(() => raise.Invoke(rig.Status, [nameof(StatusViewModel.Selected)]));
        await window.Settled();

        Offset(window).Should().Be(2, "the same row, so the split stays where it was scrolled");
    }

    private static int Offset(XamlHost.OpenWindow window) =>
        XamlHost.Ui(() => (int)((ScrollViewer)Narrow(window).ControlFor(Pane.Detail)).Offset.Y).Result;
}
