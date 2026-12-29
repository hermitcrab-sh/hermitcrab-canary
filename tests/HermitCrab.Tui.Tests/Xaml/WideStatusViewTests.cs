using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;
using Avalonia.VisualTree;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The wide Status screen on Consolonia's controls, as Consolonia renders it into a <see cref="TestConsole"/>, over
/// a six-item machine (<see cref="StatusRig"/>). These check behaviour and the design: the panes are a ListBox, a
/// TreeView and ScrollViewers that take keyboard focus, keys reach them through Consolonia's input path, and the
/// colours that carry meaning (selection, focus, state) are the design's tokens.
/// </summary>
[TestClass]
public sealed class WideStatusViewTests
{
    private const string Diff =
        "--- a/.zshrc\n+++ b/.zshrc\n@@ -1,2 +1,2 @@\n eval \"$(starship init zsh)\"\n-alias ll=\"ls -la\"\n+alias ll=\"eza -la --git\"\n";

    /// <param name="chezmoiState">Answer chezmoi's <c>managed</c> and <c>dump</c>, so a fix path reads as a real one
    /// rather than the fake transport's long "no rule for …" error.</param>
    internal static async Task<(ShellViewModel Shell, StatusRig.Rig Rig)> Build(string diff = Diff, bool chezmoiState = true,
        SessionKind session = SessionKind.Desktop)
    {
        var rig = StatusRig.Build(session: session);
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(diff));
        if (chezmoiState)
        {
            rig.Transport.Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
                .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        }

        await rig.Status.CheckAsync();
        await rig.Status.Detail.ShowAsync(rig.Status.SelectedItem);
        return (new ShellViewModel(rig.Status, () => { }), rig);
    }

    [TestMethod]
    public async Task The_wide_screen_has_the_designs_panes_groups_and_status_bar()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("checked 0s ago");

        screen.Row(0).Should().StartWith(" test-mac local ~2 ✗1   + host");
        screen.Row(0).TrimEnd().Should().EndWith("Status  Spec  Log  Settings");
        At(screen, "┌─ [1] States ─").X.Should().Be(0);
        At(screen, "┌─ [2] Repo ─").X.Should().Be(0);
        At(screen, "┌─ [3] Items · 6 ─").X.Should().Be(ScreenLayout.LeftWidth + 1);
        At(screen, "┌─ [4] .zshrc ─").X.Should().Be(156 - ScreenLayout.RightWidth);
        At(screen, "┌─ [5] chezmoi diff ─").X.Should().Be(156 - ScreenLayout.RightWidth);
        Row(screen, "[3] Items").Should().Contain(" list board v ─┐");

        var headers = new[] { "▾ Drifted (2)", "▾ Missing (1)", "▾ Can't check here (1)", "▾ Manual (1)", "▸ Ok (1)" }.Select(h => At(screen, h)).ToList();
        headers.Select(h => h.Y).Should().BeInAscendingOrder();
        foreach (var (x, y) in headers.Skip(1))
        {
            screen.Row(y - 1)[x..(x + 20)].Trim().Should().BeEmpty("a blank line comes before every group but the first");
        }

        screen.Find("✓ git").Should().BeNull("Ok is collapsed, so its item isn't listed");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +dotfile +chezmoi");
        Row(screen, "Brewfile").Should().MatchRegex(@"Brewfile +✗ │", "a file's worst state at the pane's right");
        Within(screen, ".zshrc", 0, ScreenLayout.LeftWidth).X.Should().BeGreaterThan(At(screen, "dotfiles/").X, "a dotfile sits inside its folder");

        var bar = screen.Row(41);
        bar.Should().StartWith(" LOCAL   test-mac · ");
        bar.Should().Contain("main@4f2a1c · checked 0s ago");
        // c edit comes early so 80 columns show it; at 156 the bar ends at : cmd, ^p palette and [ ] views cut.
        bar.TrimEnd().Should().EndWith("f fix  F fix all  ␣ tick  c edit  o home  v board  L log  s save  : cmd");
    }

    [TestMethod]
    public async Task The_selected_row_is_accent_and_state_is_glyph_plus_color()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        var screen = await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        var (x, y) = At(screen, "~ .zshrc");
        screen.Fg(x, y).Should().Be(colors[Tokens.DriftedFg], "the glyph is in its state's colour");
        screen.Fg(x + 2, y).Should().Be(colors[Tokens.Accent100], "the selected id is accent-100");
        screen.Bg(x + 2, y).Should().Be(colors[Tokens.Accent900], "the selected row is shaded");
        screen.Bg(x - 1, y).Should().Be(colors[Tokens.Accent900], "the band runs the pane's full width");
        screen.Fg(At(screen, "dotfile   chezmoi").X, y).Should().Be(colors[Tokens.Accent300], "kind and backend are accent-300");
        var (dx, dy) = At(screen, "~ caps-to-escape");
        screen.Fg(dx + 2, dy).Should().Be(colors[Tokens.Neutral200]);
        screen.Bg(dx + 2, dy).Should().Be(colors[Tokens.Bg]);
        var cant = At(screen, "⊘ dock-autohide");
        screen.Fg(cant.X + 2, cant.Y).Should().Be(colors[Tokens.Neutral500], "a can't-check row is neutral-500");

        var items = At(screen, "┌─ [3] Items");
        screen.Fg(items.X, items.Y).Should().Be(colors[Tokens.Accent], "Items has focus");
        screen.Fg(items.X + 3, items.Y).Should().Be(colors[Tokens.Accent300], "and its title is accent-300");
        var states = At(screen, "┌─ [1] States");
        screen.Fg(states.X, states.Y).Should().Be(colors[Tokens.Neutral800]);
        var drifted = At(screen, "~ drifted");
        screen.Bg(drifted.X, drifted.Y).Should().Be(colors[Tokens.Bg], "States shades its selection only while it has focus");

        var file = Within(screen, ".zshrc", 0, ScreenLayout.LeftWidth);
        screen.Bg(file.X, file.Y).Should().Be(colors[Tokens.Accent900], "the file behind the selected item is the tree's selection");
        screen.Fg(file.X, file.Y).Should().Be(colors[Tokens.Accent200]);

        var add = At(screen, "+alias ll=");
        screen.Fg(add.X, add.Y).Should().Be(colors[Tokens.DiffAddFg]);
        screen.Bg(add.X, add.Y).Should().Be(colors[Tokens.DiffAddBg]);
        screen.Fg(0, 41).Should().Be(colors[Tokens.LocalFg], "the mode badge");
        var tab = At(screen, "Status  Spec");
        screen.Fg(tab.X, tab.Y).Should().Be(colors[Tokens.Accent200], "the current view's tab");
        var log = At(screen, "Log  Settings");
        screen.Fg(tab.X + 8, tab.Y).Should().Be(screen.Fg(log.X, log.Y), "Spec is a tab you can open, drawn as Log is");
        screen.Bg(1, 0).Should().Be(colors[Tokens.Accent900], "the active machine's tab");
    }

    [TestMethod]
    public async Task The_panes_are_consolonias_controls()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() =>
        {
            var wide = Wide(window);
            var items = wide.ControlFor(Pane.Items).Should().BeOfType<ListBox>().Subject;
            items.ItemsSource.Should().BeSameAs(shell.Status.Rows);
            items.SelectedItem.Should().BeSameAs(shell.Status.Selected);
            wide.ControlFor(Pane.States).Should().BeOfType<ListBox>().Which.ItemsSource.Should().BeSameAs(shell.Status.StateLines);
            wide.ControlFor(Pane.Repo).Should().BeOfType<TreeView>().Which.ItemsSource.Should().BeSameAs(shell.Status.Repo.Nodes);
            wide.ControlFor(Pane.Detail).Should().BeOfType<ScrollViewer>().Which.Focusable.Should().BeTrue();
            wide.ControlFor(Pane.Diff).Should().BeOfType<ScrollViewer>().Which.Focusable.Should().BeTrue();
            window.Window.GetVisualDescendants().OfType<TabStrip>().Should().HaveCount(2, "machines and views");
            window.Window.GetVisualDescendants().OfType<TextBox>().Should().HaveCountGreaterThanOrEqualTo(2, "the : and / lines");
            Focused(window).Should().Match<Control>(c => InPane(window, Pane.Items, c), "the list has the keys from the start");
        });
    }

    [TestMethod]
    public async Task Keyboard_focus_and_the_focused_pane_move_together()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        (string Name, Action<TestConsole> Press, Pane Pane, string Title)[] steps =
        [
            ("Tab", c => c.Press(Key.Tab), Pane.Detail, "[4] .zshrc"),
            ("Tab", c => c.Press(Key.Tab), Pane.Diff, "[5] chezmoi diff"),
            ("Tab wraps", c => c.Press(Key.Tab), Pane.States, "[1] States"),
            ("Shift+Tab", c => c.Press(Key.Tab, '\0', RawInputModifiers.Shift), Pane.Diff, "[5] chezmoi diff"),
            ("2", c => c.Type('2'), Pane.Repo, "[2] Repo"),
            ("3", c => c.Type('3'), Pane.Items, "[3] Items"),
            ("Enter on a dotfile", c => c.Press(Key.Enter, '\r'), Pane.Diff, "[5] chezmoi diff"),
            ("Escape", c => c.Press(Key.Escape, '\u001b'), Pane.Items, "[3] Items"),
        ];

        foreach (var (name, press, pane, title) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            // Escape is held back by LeakedEscapeFilter until the next tick, as in a terminal.
            await window.WaitFor(_ => shell.Focus == pane, $"`{name}` to focus {pane}");
            var focused = await XamlHost.Ui(() => InPane(window, pane, Focused(window)));
            focused.Should().BeTrue($"after `{name}` keyboard focus is in {pane}'s control");
            var screen = await window.Settled();
            var at = At(screen, title);
            screen.Fg(at.X - 3, at.Y).Should().Be(colors[Tokens.Accent], $"after `{name}` {pane} has the accent border");
        }
    }

    [TestMethod]
    public async Task Arrows_and_j_k_move_the_lists_selection_and_h_l_fold_a_group()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();
        var rows = shell.Status.Rows;

        (string Name, Action<TestConsole> Press, string Selected)[] steps =
        [
            ("j", c => c.Type('j'), "caps-to-escape"),
            ("Down", c => c.Press(Key.Down), "[Missing]"),
            ("k", c => c.Type('k'), "caps-to-escape"),
            ("PageDown", c => c.Press(Key.PageDown), "[Ok]"),
            ("Home", c => c.Press(Key.Home), "[Drifted]"),
            ("h folds", c => c.Type('h'), "[Drifted]"),
            ("j past the fold", c => c.Type('j'), "[Missing]"),
            ("k, l unfolds", c => { c.Type('k'); c.Type('l'); }, "[Drifted]"),
            ("End", c => c.Press(Key.End), "[Ok]"),
        ];

        foreach (var (name, press, selected) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            await window.WaitFor(_ => Describe(shell.Status.Selected) == selected, $"`{name}` to select {selected}");
            var list = await XamlHost.Ui(() => (ListBox)Wide(window).ControlFor(Pane.Items));
            (await XamlHost.Ui(() => list.SelectedItem)).Should().BeSameAs(shell.Status.Selected, $"after `{name}` the ListBox agrees");
            var focusedRow = await XamlHost.Ui(() => list.ItemFromContainer((Control)Focused(window)!));
            focusedRow.Should().BeSameAs(shell.Status.Selected, $"after `{name}` the selected row has the keys");
            var screen = await window.Settled();
            var text = selected.StartsWith('[') ? ((HermitCrab.Ui.Status.GroupViewModel)shell.Status.Selected!).Header : selected;
            var at = InItems(screen, text);
            screen.Bg(at.X, at.Y).Should().Be(colors[Tokens.Accent900], $"after `{name}` {selected} is shaded");
        }

        shell.Status.Rows.Should().BeSameAs(rows);
        (await window.Settled()).Find("▾ Drifted (2)").Should().NotBeNull("l unfolded it");
    }

    [TestMethod]
    public async Task The_states_list_jumps_between_groups_and_the_repo_tree_selects_a_files_item()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await XamlHost.Ui(() => { window.Console.Type('1'); window.Console.Type('j'); });
        await window.WaitFor(_ => Describe(shell.Status.Selected) == "[Missing]", "j in States to select Missing's header");
        var screen = await window.Settled();
        var missing = At(screen, "✗ missing");
        screen.Bg(missing.X, missing.Y).Should().Be(colors[Tokens.Accent900], "with focus, States shades its selection");

        // From .zshrc in the tree: up to dotfiles/ (its folder; the selection stays), up to the Brewfile (ghostty).
        await XamlHost.Ui(() => window.Console.Type('3'));
        await XamlHost.Ui(() => window.Console.Press(Key.Home));
        await window.WaitFor(_ => Describe(shell.Status.Selected) == "[Drifted]", "Home");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == ".zshrc", "back on .zshrc");
        await XamlHost.Ui(() => { window.Console.Type('2'); window.Console.Type('k'); });
        await window.WaitFor(_ => shell.Status.Repo.Selected?.Name == "dotfiles/", "k in the tree to its folder");
        shell.Status.SelectedItem!.Id.Should().Be(".zshrc", "the folder holds the selected item already");

        await XamlHost.Ui(() => window.Console.Type('h'));
        await window.WaitFor(_ => shell.Status.Repo.Nodes.Single(n => n.Name == "dotfiles/").IsExpanded == false, "h to fold dotfiles/");
        (await window.Settled()).Find("▸ dotfiles/").Should().NotBeNull();

        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "ghostty", "k to the Brewfile, which selects ghostty");
        shell.Focus.Should().Be(Pane.Repo, "the tree keeps the keys");
        At(await window.Settled(), "┌─ [4] ghostty").Should().NotBeNull();
    }

    [TestMethod]
    public async Task Clicking_a_pane_focuses_it_and_clicking_a_row_selects_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        var screen = await window.WaitFor("checked 0s ago");

        var ghostty = At(screen, "✗ ghostty");
        await XamlHost.Ui(() => window.Console.Click(ghostty.X + 4, ghostty.Y));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "ghostty", "a click on ghostty's row");
        shell.Focus.Should().Be(Pane.Items);

        var diff = At(await window.WaitFor("[5] Plan"), "[5] Plan");
        await XamlHost.Ui(() => window.Console.Click(diff.X + 2, diff.Y + 3));
        await window.WaitFor(_ => shell.Focus == Pane.Diff, "a click in the diff pane");
        (await XamlHost.Ui(() => InPane(window, Pane.Diff, Focused(window)))).Should().BeTrue();

        var manual = At(screen, "☐ manual");
        await XamlHost.Ui(() => window.Console.Click(manual.X + 3, manual.Y));
        await window.WaitFor(_ => shell.Focus == Pane.States, "a click in States");
        await window.WaitFor(_ => Describe(shell.Status.Selected) == "[Manual]", "which selects Manual's header");
    }

    [TestMethod]
    public async Task A_view_tab_click_switches_the_view()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        var screen = await window.WaitFor("checked 0s ago");

        var log = At(screen, "Log  Settings");
        await XamlHost.Ui(() => window.Console.Click(log.X + 1, log.Y));
        await window.WaitFor(_ => shell.View == ShellView.Log, "a click on the Log tab");

        var spec = At(screen, "Spec  Log");
        await XamlHost.Ui(() => window.Console.Click(spec.X + 1, spec.Y));
        await window.WaitFor(_ => shell.View == ShellView.Spec, "a click on the Spec tab");
    }

    [TestMethod]
    public async Task A_long_diff_scrolls_in_its_scroll_viewer_and_says_where_it_is()
    {
        var long_ = "--- a/.zshrc\n+++ b/.zshrc\n@@ -1,40 +1,40 @@\n"
            + string.Concat(Enumerable.Range(1, 40).Select(i => $" line {i}\n"));
        var (shell, _) = await Build(long_);
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor(" line 1");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('5');
            for (var i = 0; i < 5; i++)
            {
                window.Console.Type('j');
            }
        });
        var screen = await window.WaitFor("6–");
        screen.Find("+++ b/.zshrc").Should().BeNull("five lines scrolled off the top: the three header lines, then lines 1 and 2");
        screen.Find(" line 2 ").Should().BeNull();
        screen.Find(" line 3 ").Should().NotBeNull();
        screen.Find("▴").Should().NotBeNull("Consolonia's scroll bar shows there's more");
        shell.Status.SelectedItem!.Id.Should().Be(".zshrc", "j scrolled the diff, not the list");

        for (var i = 0; i < 5; i++)
        {
            await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
        }

        await window.WaitFor(" line 40");
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(s => s.Find(" line 40") is null, "k to scroll up one line");

        // Another item goes back to the top.
        await XamlHost.Ui(() => { window.Console.Type('3'); window.Console.Type('j'); window.Console.Type('k'); });
        await window.WaitFor("+++ b/.zshrc");
    }

    [TestMethod]
    public async Task The_command_line_is_a_text_box_with_the_keys_while_it_is_open()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type(':'));
        await window.WaitFor(_ => shell.Overlay == Overlay.CommandLine, ": to open the line");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox).Result, "the text box to take focus");

        await XamlHost.Ui(() => { foreach (var c in "fix g") { window.Console.Type(c); } });
        await window.WaitFor(":fix ghostty");
        shell.CommandLine.Text.Should().Be("fix g", "what's typed went into the text box and back to the view model");
        shell.Status.Items.Should().NotContain(i => i.IsBusy, "f typed into the line is a letter, not a fix");

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => shell.CommandLine.Text == "fix ghostty ", "Tab to accept the completion");
        await XamlHost.Ui(() => window.Console.Type('x'));
        await window.WaitFor(_ => shell.CommandLine.Text == "fix ghostty x", "typing after it, at the end");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "Esc to close it");
        await window.WaitFor(_ => XamlHost.Ui(() => InPane(window, Pane.Items, Focused(window))).Result, "the list to have the keys again");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j to move the list, not type");
    }

    /// <summary>Shift+End in a terminal whose terminfo lacks it arrives as <c>[1;2F</c> (docs/consolonia-findings.md,
    /// finding 2). In a text box it must not type, and on the list its <c>F</c> must not fix a group.</summary>
    [TestMethod]
    public async Task A_leaked_escape_sequence_types_nothing_and_fixes_nothing()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");

        await XamlHost.Ui(() => window.Console.Type(':'));
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox).Result, "the text box to take focus");
        await XamlHost.Ui(() => { foreach (var c in "[1;2F") { window.Console.Type(c); } });
        await Task.Delay(250);   // past LeakedEscapeFilter's window and a timer tick
        await window.Settled();
        shell.CommandLine.Text.Should().BeEmpty("the whole sequence is dropped before it reaches the text box");

        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor(_ => shell.CommandLine.Text == "[", "a [ typed on its own arrives, a moment late");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "Esc to close the line");
        await XamlHost.Ui(() => { foreach (var c in "[1;2F") { window.Console.Type(c); } });
        await Task.Delay(250);
        await window.Settled();
        shell.Status.Items.Should().NotContain(i => i.IsBusy, "no group fix ran");
        shell.Status.Message.Should().BeNull();
    }

    /// <summary>The spike's bug: with a ListBox bound to the selection, results streaming in reordered the list
    /// and knocked the selection off the top row, or onto nothing.</summary>
    [TestMethod]
    public async Task Through_the_list_the_selection_stays_on_the_top_row_until_the_user_moves_it()
    {
        var rig = StatusRig.Build(ui: new AvaloniaDispatcher());
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(Diff))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        var shell = await XamlHost.Ui(() => new ShellViewModel(rig.Status, () => { }));
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("[3] Items · 6");

        await rig.Status.CheckAsync([rig.Status.Find("1password-signin")!]);
        await window.WaitFor("☐ 1password-signin");
        await window.WaitFor(_ => rig.Status.SelectedItem?.Id == "1password-signin", "the only row to be selected");

        await rig.Status.CheckAsync();
        await window.WaitFor("checked 0s ago");
        await window.WaitFor(_ => rig.Status.SelectedItem?.Id == ".zshrc", "the selection to follow the top of the list");
        (await XamlHost.Ui(() => ((ListBox)Wide(window).ControlFor(Pane.Items)).SelectedItem)).Should().BeSameAs(rig.Status.Selected);

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Status.SelectedItem?.Id == "caps-to-escape", "j, the user's move");

        // ghostty leaves Missing (the group above the selection's moves), then caps-to-escape itself changes group.
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();
        await window.Settled();
        rig.Status.SelectedItem!.Id.Should().Be("caps-to-escape", "the user's choice survives the list moving");

        rig.Backend.Answers["caps-to-escape"] = (ItemState.CheckFailed, "hidutil didn't answer.", null);
        await rig.Status.CheckAsync();
        await window.WaitFor(_ => rig.Status.SelectedItem?.Group == HermitCrab.Ui.Status.DisplayGroup.CantCheck, "it to move to Can't check");
        var list = await XamlHost.Ui(() => (ListBox)Wide(window).ControlFor(Pane.Items));
        (await XamlHost.Ui(() => list.SelectedItem)).Should().BeSameAs(rig.Status.Selected, "the ListBox moved with it");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Status.SelectedItem?.Id == "dock-autohide", "and j moves on from its new place");
    }

    /// <summary><c>Selected</c> is raised again for the same row when <c>SyncRows</c> puts back a selection the list
    /// dropped while its rows moved. That isn't a new selection, so the diff stays where it was scrolled (cubic's review
    /// of #6: it jumped to the top). The notice is raised here as SyncRows raises it, since which row moves when a list
    /// drops its selection is the control's business.</summary>
    [TestMethod]
    public async Task Selected_raised_again_for_the_same_row_keeps_its_diff_scrolled()
    {
        var long_ = "--- a/.zshrc\n+++ b/.zshrc\n@@ -1,40 +1,40 @@\n"
            + string.Concat(Enumerable.Range(1, 40).Select(i => $" line {i}\n"));
        var (shell, rig) = await Build(long_);
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor(" line 1");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('5');
            for (var i = 0; i < 5; i++)
            {
                window.Console.Type('j');
            }
        });
        await window.WaitFor("6–");

        var raise = typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).GetMethod("OnPropertyChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, [typeof(string)])!;
        await XamlHost.Ui(() => raise.Invoke(rig.Status, [nameof(HermitCrab.Ui.Status.StatusViewModel.Selected)]));
        var screen = await window.Settled();

        rig.Status.SelectedItem!.Id.Should().Be(".zshrc");
        screen.Find("6–").Should().NotBeNull($"the diff stays scrolled:\n{screen.Dump()}");
        screen.Find("+++ b/.zshrc").Should().BeNull();
    }

    /// <summary>Avalonia's text layout breaks a long word after a hyphen (Unicode line breaking), not only at
    /// spaces (docs/consolonia-findings.md, "Word wrap"). Pinned so a change is seen.</summary>
    [TestMethod]
    public async Task Wrapping_breaks_a_long_word_after_a_hyphen()
    {
        var (shell, rig) = await Build(chezmoiState: false);
        rig.Status.MoveSelection(1);   // caps-to-escape: its fix path is the fake transport's long error
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("rule for `chezmoi --source /repo --no-");
        screen.Find("tty managed --include=scripts --path-").Should().NotBeNull();
    }

    /// <summary>Over SSH, a can't-check group says it needs a local session, but only when that is why: a brew
    /// package that can't be checked for another reason would make it untrue.</summary>
    [TestMethod]
    public async Task Over_ssh_a_cant_check_group_says_it_needs_a_local_session_only_when_that_is_why()
    {
        var rig = StatusRig.Build(session: SessionKind.Ssh, ui: new AvaloniaDispatcher());
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(Diff));
        rig.Backend.Answers["dock-autohide"] = (ItemState.CantCheckHere, "Needs a logged-in desktop session.", null);
        var shell = await XamlHost.Ui(() => new ShellViewModel(rig.Status, () => { }));
        await using var window = await XamlHost.Open(shell);
        await rig.Status.CheckAsync();

        var screen = await window.WaitFor("▾ Can't check here (1) — needs local session");
        screen.Row(41).Should().StartWith(" SSH ");

        rig.Backend.Answers["git"] = (ItemState.CantCheckHere, "Homebrew isn't on this machine.", null);
        await rig.Status.CheckAsync();
        screen = await window.WaitFor("▾ Can't check here (2)");
        Row(screen, "▾ Can't check here (2)").Should().NotContain("needs local session");
    }

    // ── Reading the window ───────────────────────────────────────────────────────────────────────────────

    private static WideStatusView Wide(XamlHost.OpenWindow window) =>
        window.Window.GetVisualDescendants().OfType<WideStatusView>().Single();

    /// <summary>The control with keyboard focus. Call on the UI thread.</summary>
    private static Control? Focused(XamlHost.OpenWindow window) => window.Window.FocusManager?.GetFocusedElement() as Control;

    /// <summary><paramref name="control"/> is in <paramref name="pane"/>'s control. Call on the UI thread.</summary>
    private static bool InPane(XamlHost.OpenWindow window, Pane pane, Control? control)
    {
        var owner = Wide(window).ControlFor(pane);
        return control is not null && (ReferenceEquals(owner, control) || owner.IsVisualAncestorOf(control));
    }

    /// <summary>Where <paramref name="text"/> is in the <c>[3] Items</c> pane (not the detail's title).</summary>
    private static (int X, int Y) InItems(Screen screen, string text) =>
        Within(screen, text, ScreenLayout.LeftWidth, screen.Width - ScreenLayout.RightWidthFor(screen.Width));

    /// <summary>Where <paramref name="text"/> first starts between columns <paramref name="from"/> and
    /// <paramref name="to"/>, top to bottom.</summary>
    private static (int X, int Y) Within(Screen screen, string text, int from, int to)
    {
        for (var y = 0; y < screen.Height; y++)
        {
            if (screen.FindIn(y, text, from) is { } at && at < to)
            {
                return (at, y);
            }
        }

        throw new AssertFailedException($"`{text}` isn't between columns {from} and {to}:\n{screen.Dump()}");
    }

    private static string Describe(HermitCrab.Ui.Status.IStatusRow? row) => row switch
    {
        HermitCrab.Ui.Status.GroupViewModel g => $"[{g.Group}]",
        HermitCrab.Ui.Status.ItemViewModel i => i.Id,
        _ => "nothing",
    };

    internal static Task<Dictionary<string, Color>> Colors() => XamlHost.Ui(() =>
        Tokens.All.ToDictionary(t => t, t => ((ISolidColorBrush)Theme.Brush(t)).Color));

    internal static string Row(Screen screen, string containing) => screen.Rows.Single(r => r.Contains(containing, StringComparison.Ordinal));

    internal static (int X, int Y) At(Screen screen, string text) =>
        screen.Find(text) ?? throw new AssertFailedException($"`{text}` isn't on screen:\n{screen.Dump()}");

    /// <summary>A host name of wide characters takes twice the cells it has characters; the hints are budgeted in cells,
    /// so near the edge they drop rather than run into the left side (cubic's review of #4).</summary>
    [TestMethod]
    public async Task A_wide_host_name_never_runs_into_the_key_hints()
    {
        var rig = StatusRig.Build(host: "中文中文中文-mac");
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(Diff))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { });
        await using var window = await XamlHost.Open(shell, columns: 139, rows: 30);
        var end = await XamlHost.Ui(() => Words.Width("checked 0s ago"));

        for (ushort columns = 139; columns <= 148; columns++)
        {
            await window.Resize(columns, 30);
            var screen = await window.WaitFor(s => s.Width == columns && s.Find("main@4f2a1c") is not null, $"the status bar at {columns}");
            screen = await window.Settled();
            var left = screen.FindIn(29, "checked 0s ago");
            left.Should().NotBeNull($"the left side is whole at {columns} columns:\n{screen.Row(29)}");
            if (screen.FindIn(29, "f fix") is { } hints)
            {
                hints.Should().BeGreaterThanOrEqualTo(left!.Value + end + 2, $"the hints keep clear at {columns} columns:\n{screen.Row(29)}");
            }
        }
    }
}
