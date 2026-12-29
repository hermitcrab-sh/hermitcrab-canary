using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Overlays;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The overlays (<c>Views/Overlays</c>) over the wide Status screen: Popups built from Consolonia's controls
/// (a TextBox and a ListBox for the palette, a ListBox on the <c>:</c> line's TextBox for the completions, a
/// ScrollViewer and Buttons for the fix confirmation, a ScrollViewer for the help). Opened, used and closed with
/// keys and clicks through Consolonia's input path, and checked for behaviour (what runs, where keyboard focus is)
/// and the design's tokens.
/// </summary>
[TestClass]
public sealed class OverlayViewTests
{
    private static void Ctrl(TestConsole console, char c) => console.Press(Key.A + (c - 'a'), '\0', RawInputModifiers.Control);

    private static void Type(TestConsole console, string text)
    {
        foreach (var c in text)
        {
            if (c == ' ')
            {
                console.Press(Key.Space, ' ');
            }
            else
            {
                console.Type(c);
            }
        }
    }

    // ── ^p palette ───────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task The_palette_takes_focus_in_its_query_filters_as_it_is_typed_and_esc_gives_focus_back()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => Ctrl(window.Console, 'p'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Palette, "^p to open the palette");
        await FocusIn<PalettePopup, TextBox>(window, "the palette's query box to take focus");

        await XamlHost.Ui(() => Type(window.Console, "fix"));
        await window.WaitFor("› fix");
        shell.Palette!.Query.Should().Be("fix", "what's typed went into the text box and on to Avalloy's palette");
        shell.Status.Items.Should().NotContain(i => i.IsBusy, "f typed into the query is a letter, not a fix");
        shell.Palette.Results.Should().OnlyContain(r => r.Label.Contains('F', StringComparison.OrdinalIgnoreCase));

        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor(_ => shell.Palette?.SelectedIndex == 1, "↓ to move the selection");
        (await XamlHost.Ui(() => List<PalettePopup>(window).SelectedIndex)).Should().Be(1, "the list follows the palette's selection");
        await FocusIn<PalettePopup, TextBox>(window, "the query box to keep the focus");

        await XamlHost.Ui(() => window.Console.Press(Key.Back, '\b'));
        await window.WaitFor(_ => shell.Palette?.Query == "fi", "Backspace to delete in the query box");

        await XamlHost.Ui(() => Type(window.Console, "zzzz"));
        await window.WaitFor("No command matches.");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "Esc to close it");
        await window.WaitFor(s => s.Find("No command matches.") is null, "the popup to go");
        await FocusInItems(window, "the list to have the keys again");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j to move the list, not type");
    }

    [TestMethod]
    public async Task The_palette_shows_its_query_count_rows_and_footer_in_the_designs_colours()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => { Ctrl(window.Console, 'p'); Type(window.Console, "fix"); });
        var screen = await window.WaitFor(s => s.Find("› fix") is { } at && s.Row(at.Y).Contains(" of ", StringComparison.Ordinal), "`› fix` and its count");
        Row(screen, "› fix").Should().MatchRegex($@"│ › fix +{shell.Palette!.Results.Count} of {shell.Commands.Count - 1} │");
        screen.Find("Fixes run via chezmoi apply · ↵ run · ⇥ dry-run").Should().NotBeNull();

        var frame = At(screen, "› fix");
        screen.Fg(frame.X - 2, frame.Y).Should().Be(colors[Tokens.Accent], "the palette's border is the accent");
        screen.Bg(frame.X, frame.Y).Should().Be(colors[Tokens.Surface], "the palette is on the surface colour");
        screen.Row(frame.Y + 1)[(frame.X + 2)..(frame.X + 10)].Should().Be("────────", "a rule under the query");
        screen.Fg(frame.X + 2, frame.Y + 1).Should().Be(colors[Tokens.Neutral800]);

        var (x, y) = At(screen, "Fix selected · .zshrc");
        y.Should().Be(frame.Y + 2, "the list starts under the rule");
        screen.Bg(x, y).Should().Be(colors[Tokens.Accent900], "the first match is selected");
        screen.Fg(x, y).Should().Be(colors[Tokens.Accent300], "F matches the query");
        screen.Fg(x + 4, y).Should().Be(colors[Tokens.Accent100], "s, unmatched, is the selected row's text");
        var (fx, fy) = At(screen, "Fix all ·");
        screen.Fg(fx, fy).Should().Be(colors[Tokens.Accent300], "F matches on an unselected row too");
        screen.Fg(fx + 4, fy).Should().Be(colors[Tokens.Neutral200], "an unselected row's text");
    }

    /// <summary>↵ runs the selected command: Keys and commands opens the help, which takes the focus, and any key
    /// closes it and gives the focus back.</summary>
    [TestMethod]
    public async Task Enter_in_the_palette_runs_the_command_and_the_help_takes_focus_until_a_key_closes_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => { Ctrl(window.Console, 'p'); Type(window.Console, "keys and"); });
        await window.WaitFor(_ => shell.Palette?.Results.Count == 1, "one match");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Help, "↵ to run Keys and commands");
        var screen = await window.WaitFor("any key closes");
        Row(screen, "┌─ Keys ─").Should().Contain("any key closes");
        screen.Find("command palette").Should().NotBeNull("every command with a key is listed");
        await FocusIn<HelpDialog, ScrollViewer>(window, "the help to take focus");

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "any key to close it");
        await window.WaitFor(s => s.Find("any key closes") is null, "the popup to go");
        shell.Status.SelectedItem?.Id.Should().Be(".zshrc", "the key that closes the help does nothing else");
        await FocusInItems(window, "the list to have the keys again");
    }

    [TestMethod]
    public async Task Help_opens_with_question_mark()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('?'));
        await window.WaitFor("any key closes");
        await FocusIn<HelpDialog, ScrollViewer>(window, "the help to take focus");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "Esc to close it too");
    }

    [TestMethod]
    public async Task Clicking_a_palette_row_runs_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => Ctrl(window.Console, 'p'));
        var screen = await window.WaitFor("Keys and commands");
        var (x, y) = At(screen, "Keys and commands");
        await XamlHost.Ui(() => window.Console.Click(x + 2, y));
        await window.WaitFor(_ => shell.Overlay == Overlay.Help, "the click to run Keys and commands");
    }

    /// <summary>Shift+End in a terminal whose terminfo lacks it arrives as <c>[1;2F</c> (docs/consolonia-findings.md,
    /// finding 2): it must not type into the palette's query.</summary>
    [TestMethod]
    public async Task A_leaked_escape_sequence_types_nothing_into_the_palette()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => Ctrl(window.Console, 'p'));
        await FocusIn<PalettePopup, TextBox>(window, "the query box to take focus");
        await XamlHost.Ui(() => Type(window.Console, "[1;2F"));
        await Task.Delay(250);   // past LeakedEscapeFilter's window and a timer tick
        await window.Settled();
        shell.Palette!.Query.Should().BeEmpty("the whole sequence is dropped before it reaches the text box");
        (await XamlHost.Ui(() => Query(window).Text ?? "")).Should().BeEmpty();
        shell.Overlay.Should().Be(Overlay.Palette);

        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor(_ => shell.Palette?.Query == "[", "a [ typed on its own arrives, a moment late");
    }

    // ── : completions ────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task The_completions_sit_on_the_command_line_where_the_word_starts_and_follow_the_keys()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => Type(window.Console, ":fix g"));
        var screen = await window.WaitFor("⇥ complete · ↑↓ choose · ^p for all commands");
        shell.CommandLine.Completions.Select(c => c.Text).Should().Equal(["ghostty", "git", "1password-signin"], "ids starting with g first, missing before ok");

        // The popup sits just above the line, and its candidates start at the word being typed (`g`, column 5).
        var footer = At(screen, "⇥ complete · ↑↓ choose · ^p for all commands");
        screen.Row(footer.Y + 1)[footer.X - 2].Should().Be('└', "the popup's bottom edge is the row above the line");
        (footer.Y + 2).Should().Be(40, "the command line");
        var gy = At(screen, "package · brew · ✗").Y;
        var gx = screen.FindIn(gy, "ghostty") ?? -1;
        gx.Should().Be(5, "the candidate lines up with the word typed");
        screen.Fg(gx - 2, gy).Should().Be(colors[Tokens.Neutral700], "a popup's border is neutral-700");
        Row(screen, "package · brew · ✗").Should().MatchRegex(@"│ ghostty +package · brew · ✗ │");
        screen.Fg(gx, gy).Should().Be(colors[Tokens.Accent300], "g matches the word typed");
        screen.Bg(gx, gy).Should().Be(colors[Tokens.Accent900], "the selected row");
        var cross = At(screen, "package · brew · ✗").X + "package · brew · ".Length;
        screen.Fg(cross, gy).Should().Be(colors[Tokens.MissingFg], "the glyph in its state's colour");
        screen.Find("git").Should().NotBeNull();
        Row(screen, "│ git").Should().NotContain("✓", "an ok item shows no glyph");
        await FocusOnTheLine(window);

        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor(_ => shell.CommandLine.SelectedIndex == 1, "↓ to choose git");
        (await XamlHost.Ui(() => List<CompletionPopup>(window).SelectedIndex)).Should().Be(1, "the list follows");
        // A frame can catch the popup mid-redraw, without the row yet: that's "not yet", not a failure.
        screen = await window.WaitFor(s => s.Find("│ git") is { } git && s.Bg(git.X + 2, git.Y) == colors[Tokens.Accent900],
            "git's row to be selected");
        await XamlHost.Ui(() => window.Console.Press(Key.Up));
        await window.WaitFor(_ => shell.CommandLine.SelectedIndex == 0, "↑ to choose ghostty again");

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => shell.CommandLine.Text == "fix ghostty ", "⇥ to accept it");
        await FocusOnTheLine(window);

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "Esc to close the line");
        await window.WaitFor(s => s.Find("⇥ complete") is null, "the popup to go");
        await FocusInItems(window, "the list to have the keys again");
    }

    [TestMethod]
    public async Task Clicking_a_completion_puts_it_on_the_line()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => Type(window.Console, ":fix g"));
        var screen = await window.WaitFor("⇥ complete");
        var (x, y) = At(screen, "│ git");
        await XamlHost.Ui(() => window.Console.Click(x + 3, y));
        await window.WaitFor(_ => shell.CommandLine.Text == "fix git ", "the click to accept git");
        await FocusOnTheLine(window);
        await XamlHost.Ui(() => window.Console.Type('x'));
        await window.WaitFor(_ => shell.CommandLine.Text == "fix git x", "typing to carry on in the line");
    }

    [TestMethod]
    public async Task Enter_on_the_command_line_runs_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => Type(window.Console, ":help"));
        await window.WaitFor(_ => shell.CommandLine.Text == "help", "help typed");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Help, "↵ to run it");
        await window.WaitFor("any key closes");
    }

    // ── / filter ─────────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task The_filter_line_takes_the_typing_and_esc_clears_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('/'));
        await window.WaitFor("text, state:drifted, kind:dotfile, backend:brew, stage:10; -word excludes · ↵ keep · esc clear");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox { Name: "Filter" }).Result, "the filter box to take focus");
        await XamlHost.Ui(() => Type(window.Console, "-state:ok kind:package"));
        await window.WaitFor(_ => shell.FilterText == "-state:ok kind:package", "the filter typed");
        var screen = await window.WaitFor("▾ Missing (1 of 1)");
        screen.Row(40).Should().StartWith("/ -state:ok kind:package", "the line shows what was typed");
        Row(screen, "[3] Items").Should().Contain("/ filter: -state:ok kind:package", "the pane shows the filter");
        screen.Find("▾ Drifted").Should().BeNull("no drifted package");
        screen.Find("~ .zshrc").Should().BeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "↵ to keep it");
        shell.Status.Filter.IsEmpty.Should().BeFalse();
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Status.Filter.IsEmpty, "Esc to clear it");
        screen = await window.WaitFor("~ .zshrc");
        Row(screen, "[3] Items").Should().Contain("list board v", "the pane's caption is back");
    }

    // ── Fix confirmation ─────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task The_confirmation_titles_the_fix_takes_focus_and_y_applies_it()
    {
        var (shell, rig) = await FixableOnlyZshrc();
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), Results.Ok("wrote ~/.zshrc\n"));
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => window.Console.Type('A'));
        var screen = await window.WaitFor("Fix all · 1 item");
        Row(screen, "Fix all · 1 item").Should().Contain("┌─ Fix all · 1 item ─");
        var title = At(screen, "Fix all · 1 item");
        screen.Fg(title.X - 2, title.Y).Should().Be(colors[Tokens.Accent], "a dialog's border is the accent");
        screen.Find("chezmoi apply will:").Should().NotBeNull();
        screen.Find("• Overwrite ~/.zshrc").Should().NotBeNull();
        var add = At(screen, "+export EDITOR=vim");
        screen.Bg(add.X, add.Y).Should().Be(colors[Tokens.DiffAddBg]);
        screen.Bg(add.X + 30, add.Y).Should().Be(colors[Tokens.DiffAddBg], "an added line is shaded the dialog's width");
        var (yx, yy) = At(screen, "y apply");
        screen.Fg(yx, yy).Should().Be(colors[Tokens.Accent200], "the answer's key, as every key hint");
        screen.Fg(yx + 2, yy).Should().Be(colors[Tokens.Neutral400]);
        screen.Find("n cancel").Should().NotBeNull();
        await FocusIn<ConfirmDialog, ScrollViewer>(window, "the plan to take focus");

        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor(_ => rig.Transport.Calls.Any(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run")), "the fix to run");
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "the confirmation to close");
        await window.WaitFor(s => s.Find("y apply") is null, "the popup to go");
        await FocusInItems(window, "the list to have the keys again");
    }

    [TestMethod]
    public async Task Fix_all_asks_first_and_n_or_esc_cancels()
    {
        var (shell, rig) = await FixableOnlyZshrc();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('A'));
        await window.WaitFor("y apply");
        await XamlHost.Ui(() => window.Console.Type('n'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "n to cancel");
        rig.Status.Message.Should().Be("Fix all cancelled; nothing changed.");

        await XamlHost.Ui(() => window.Console.Type('A'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Confirm, "A to ask again");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "Esc to cancel");
        await window.WaitFor(s => s.Find("y apply") is null, "the popup to go");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));
        await FocusInItems(window, "the list to have the keys again");
    }

    /// <summary>Each click waits for its dialog to be open and drawn: a click on a frame still showing the last
    /// dialog lands on nothing.</summary>
    [TestMethod]
    public async Task The_answer_buttons_cancel_and_apply_when_clicked()
    {
        var (shell, rig) = await FixableOnlyZshrc();
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), Results.Ok("wrote ~/.zshrc\n"));
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('A'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Confirm, "A to ask");
        var screen = await window.WaitFor("n cancel");
        var (nx, ny) = At(screen, "n cancel");
        await XamlHost.Ui(() => window.Console.Click(nx + 2, ny));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "the cancel button to cancel");
        rig.Status.Message.Should().Be("Fix all cancelled; nothing changed.");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));

        await window.WaitFor(s => s.Find("n cancel") is null, "the dialog to go");
        await XamlHost.Ui(() => window.Console.Type('A'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Confirm, "A to ask again");
        screen = await window.WaitFor("y apply");
        var (yx, yy) = At(screen, "y apply");
        await XamlHost.Ui(() => window.Console.Click(yx + 2, yy));
        await window.WaitFor(_ => rig.Transport.Calls.Any(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run")), "the apply button to run the fix");
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "the confirmation to close");
    }

    /// <summary>A dry run longer than the dialog scrolls in it, and the caption says where it is.</summary>
    [TestMethod]
    public async Task A_long_dry_run_scrolls_in_the_dialog()
    {
        var preview = string.Concat(Enumerable.Range(1, 60).Select(i => $"+line {i}\n"));
        var (shell, _) = await FixableOnlyZshrc(preview);
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type('A'));
        var screen = await window.WaitFor(s => s.Find("Fix all · 1 item") is { } at && s.Row(at.Y).Contains("/63", StringComparison.Ordinal), "the caption");
        Row(screen, "Fix all · 1 item").Should().MatchRegex(@"1–\d+/63", "the plan, a blank line and 60 lines of dry run");
        screen.Find("+line 1 ").Should().NotBeNull();
        screen.Find("+line 60").Should().BeNull();
        await FocusIn<ConfirmDialog, ScrollViewer>(window, "the plan to take focus");

        await XamlHost.Ui(() => { window.Console.Type('j'); window.Console.Press(Key.Down); });
        await window.WaitFor(s => s.Find("Fix all · 1 item") is { } at && s.Row(at.Y).Contains(" 3–", StringComparison.Ordinal), "j and ↓ to scroll two lines");
        await XamlHost.Ui(() => window.Console.Press(Key.End));
        screen = await window.WaitFor("+line 60");
        Row(screen, "Fix all · 1 item").Should().MatchRegex(@"\d+–63/63");
        shell.Overlay.Should().Be(Overlay.Confirm, "scrolling answers nothing");
        shell.Status.SelectedItem?.Id.Should().Be(".zshrc", "nor moves the list");
    }

    // ── Reading the window ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The control with keyboard focus. Call on the UI thread.</summary>
    private static Control? Focused(XamlHost.OpenWindow window) => window.Window.FocusManager?.GetFocusedElement() as Control;

    private static Task FocusIn<TOverlay, TControl>(XamlHost.OpenWindow window, string what)
        where TOverlay : Control where TControl : Control =>
        window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TControl c && c.FindLogicalAncestorOfType<TOverlay>() is not null).Result, what);

    private static Task FocusOnTheLine(XamlHost.OpenWindow window) =>
        window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox { Name: "CommandLine" }).Result, "the command line to keep the focus");

    private static Task FocusInItems(XamlHost.OpenWindow window, string what) =>
        window.WaitFor(_ => XamlHost.Ui(() =>
        {
            var list = window.Window.GetVisualDescendants().OfType<WideStatusView>().Single().ControlFor(Pane.Items);
            return Focused(window) is { } focused && (ReferenceEquals(list, focused) || list.IsVisualAncestorOf(focused));
        }).Result, what);

    private static ListBox List<TOverlay>(XamlHost.OpenWindow window) where TOverlay : OverlayPopup =>
        window.Window.GetVisualDescendants().OfType<TOverlay>().Single().GetLogicalDescendants().OfType<ListBox>().Single();

    private static TextBox Query(XamlHost.OpenWindow window) =>
        window.Window.GetVisualDescendants().OfType<PalettePopup>().Single().GetLogicalDescendants().OfType<TextBox>().Single();

    private static string Row(Screen screen, string containing) => screen.Row(At(screen, containing).Y);

    /// <summary>Only the dotfile is fixable, so Fix all plans one item.</summary>
    private static async Task<(ShellViewModel Shell, StatusRig.Rig Rig)> FixableOnlyZshrc(string preview = "+export EDITOR=vim\n")
    {
        var (shell, rig) = await Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok(preview));
        rig.Backend.Answers["caps-to-escape"] = (Engine.Status.ItemState.Ok, "fine", null);
        rig.Backend.Answers["ghostty"] = (Engine.Status.ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();
        return (shell, rig);
    }

    /// <summary>The ghost completion sits in the cells after the typed text, which a wide character takes two of
    /// (cubic's review of #6: it was indented by characters, so a CJK prefix put it over the text).</summary>
    [TestMethod]
    public async Task The_ghost_completion_is_indented_by_cells_not_characters()
    {
        var margin = await XamlHost.Ui(() => (Avalonia.Thickness)CommandRow.Indent.Convert(
            "fix 中", typeof(Avalonia.Thickness), null, System.Globalization.CultureInfo.InvariantCulture)!);

        margin.Left.Should().Be(6, "`fix ` takes four cells and 中 two");
    }

    /// <summary>A click on the palette's scroll bar bubbles to the list as a tap; only a tap on a row runs the
    /// selected command, which can be a fix (cubic's review of #9).</summary>
    [TestMethod]
    public async Task A_click_on_the_palettes_scroll_bar_runs_nothing()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, rows: 20);   // a palette with more commands than rows
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => Ctrl(window.Console, 'p'));
        var screen = await window.WaitFor("Fix selected · .zshrc");
        var frame = At(screen, "Fix selected · .zshrc");
        var bar = Enumerable.Range(frame.Y, screen.Height - frame.Y)
            .Select(y => (X: screen.FindIn(y, "▴", frame.X) ?? -1, Y: y))
            .First(p => p.X >= 0 && p.X < frame.X + 66);
        await XamlHost.Ui(() => window.Console.Click(bar.X, bar.Y + 2));   // the track, under the arrow
        await Task.Delay(300);
        await window.Settled();

        shell.Overlay.Should().Be(Overlay.Palette, "nothing ran: the palette is still open");
        shell.Status.PendingFix.Should().BeNull();
    }
}
