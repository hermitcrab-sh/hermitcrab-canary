using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Board;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.Board.NarrowStatusViewTests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml.Board;

/// <summary>
/// The board view (<c>v</c>, design 1c, screenshot 05) on Consolonia's controls: a <see cref="ListBox"/> of cards per
/// state column, each card a bordered <see cref="ListBoxItem"/>. These check behaviour and the design: ↑↓ j/k move within the focused column's list, h/l between columns, and keyboard focus is
/// on the selected card.
/// </summary>
[TestClass]
public sealed class BoardViewTests
{
    private static async Task<Screen> OpenBoard(XamlHost.OpenWindow window, ShellViewModel shell)
    {
        await window.WaitFor(s => s.Width == shell.Columns && (s.Find("? keys") is not null || s.Find("checked 0s ago") is not null), "the Status screen");
        await XamlHost.Ui(() => window.Console.Type('v'));
        await window.WaitFor(_ => shell.Board, "v to open the board");
        return await window.WaitFor("h/l column");
    }

    [TestMethod]
    public async Task The_board_has_a_list_of_cards_per_state_a_drawer_and_the_ok_count_in_the_header()
    {
        var (shell, _) = await Build();
        shell.Status.Options = shell.Status.Options with { CommitTicks = true };   // the column's hint says so only when it does
        await using var window = await XamlHost.Open(shell);
        var screen = await OpenBoard(window, shell);
        var colors = await Colors();

        screen.Row(0).Should().StartWith(" test-mac  6 items · 1 ok · 17%  █");
        screen.Row(0).TrimEnd().Should().EndWith("Status  Spec  Log  Settings");
        var tab = At(screen, "Status  Spec");
        screen.Fg(tab.X, tab.Y).Should().Be(colors[Tokens.Accent200], "the board's view tabs are a TabStrip, Status selected");
        screen.Find("[3] Items").Should().BeNull("the board replaces the list");

        var drifted = At(screen, "─ ~ Drifted 2 ─");
        screen.Fg(drifted.X + 2, drifted.Y).Should().Be(colors[Tokens.DriftedFg], "a column's title is in its state's colour");
        screen.Fg(drifted.X - 1, drifted.Y).Should().Be(colors[Tokens.Accent], "the column holding the selection has focus");
        var missing = At(screen, "─ ✗ Missing 1 ─");
        screen.Fg(missing.X - 1, missing.Y).Should().Be(colors[Tokens.Neutral800]);
        At(screen, "─ ⊘ Can't check here 1 ─");
        At(screen, "─ ☐ Manual 1 ─");
        screen.Find("Ok 1").Should().BeNull("ok items are only counted");

        // A card: a bordered box of two lines, the selected one accent-600 on the accent-900 band.
        var card = At(screen, "~ .zshrc");
        screen.Bg(card.X, card.Y).Should().Be(colors[Tokens.Accent900], "the selected card is shaded");
        screen.Fg(card.X + 2, card.Y).Should().Be(colors[Tokens.Accent100], "its id is accent-100");
        screen.Row(card.Y)[card.X - 2].Should().Be('│');
        screen.Fg(card.X - 2, card.Y).Should().Be(colors[Tokens.Accent600], "and its border accent-600");
        screen.Bg(card.X - 2, card.Y).Should().Be(colors[Tokens.Bg], "the band is inside the border, not under it");
        screen.Row(card.Y - 1)[card.X - 2].Should().Be('┌', "a card is a Border: square corners (finding 4)");
        screen.Row(card.Y + 1).Should().Contain("dotfile · chezmoi");
        screen.Row(card.Y + 2)[card.X - 2].Should().Be('└');
        var other = At(screen, "~ caps-to-escape");
        screen.Fg(other.X - 2, other.Y).Should().Be(colors[Tokens.Neutral800], "an unselected card's border is neutral-800");
        screen.Bg(other.X + 2, other.Y).Should().Be(colors[Tokens.Bg]);
        var cant = At(screen, "⊘ dock-autohide");
        screen.Fg(cant.X - 2, cant.Y).Should().Be(colors[Tokens.Neutral700], "a can't-check card's border is dimmer (solid: finding 10)");
        screen.Fg(cant.X + 2, cant.Y).Should().Be(colors[Tokens.Neutral500], "and its text dimmed");

        Row(screen, "F fix column").Should().NotBeNull();
        Row(screen, "␣ tick · commits to fleet/").Should().NotBeNull();
        At(screen, "─ .zshrc ─");
        screen.Find("Shell setup.").Should().NotBeNull("the drawer shows the selected card's note");
        screen.Row(41).TrimEnd().Should().EndWith("h/l column · j/k card · f fix · ^p palette · ? help");

        await XamlHost.Ui(() =>
        {
            var board = Board(window);
            foreach (var group in ShellViewModel.BoardColumns)
            {
                board.ColumnFor(group).List.Items.Cast<ItemViewModel>().Should().Equal(shell.Cards(group), $"{group}'s list holds its cards");
            }

            board.ColumnFor(DisplayGroup.Drifted).List.SelectedItem.Should().BeSameAs(shell.Status.Selected);
            board.ColumnFor(DisplayGroup.Missing).List.SelectedItem.Should().BeNull("only the selection's column has one");
            Focused(window).Should().BeOfType<ListBoxItem>().Which.DataContext.Should().BeSameAs(shell.Status.Selected,
                "keyboard focus is on the selected card");
            window.Window.GetVisualDescendants().OfType<BoardHeader>().Single().GetVisualDescendants().OfType<TabStrip>()
                .Should().ContainSingle();
        });
    }

    /// <summary>j/k move within the focused column's list (the control's keys), h/l between columns (the shell's), and
    /// keyboard focus follows the selection; esc goes back to the list with the selection kept.</summary>
    [TestMethod]
    public async Task Keys_move_between_cards_in_a_columns_list_and_between_columns()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        await OpenBoard(window, shell);

        (string Name, Action<TestConsole> Press, string Selected, DisplayGroup Column)[] steps =
        [
            ("j", c => c.Type('j'), "caps-to-escape", DisplayGroup.Drifted),
            ("j at the bottom", c => c.Type('j'), "caps-to-escape", DisplayGroup.Drifted),
            ("Up", c => c.Press(Key.Up), ".zshrc", DisplayGroup.Drifted),
            ("End", c => c.Press(Key.End), "caps-to-escape", DisplayGroup.Drifted),
            ("l", c => c.Type('l'), "ghostty", DisplayGroup.Missing),
            ("Right", c => c.Press(Key.Right), "dock-autohide", DisplayGroup.CantCheck),
            ("l to Manual", c => c.Type('l'), "1password-signin", DisplayGroup.Manual),
            ("l at the end", c => c.Type('l'), "1password-signin", DisplayGroup.Manual),
            ("h h h", c => { c.Type('h'); c.Type('h'); c.Type('h'); }, ".zshrc", DisplayGroup.Drifted),
            ("k at the top", c => c.Type('k'), ".zshrc", DisplayGroup.Drifted),
        ];

        foreach (var (name, press, selected, column) in steps)
        {
            await XamlHost.Ui(() => press(window.Console));
            await window.WaitFor(_ => shell.Status.SelectedItem?.Id == selected && shell.BoardColumn == ShellViewModel.BoardColumns.ToList().IndexOf(column),
                $"`{name}` to select {selected}");
            await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is ListBoxItem { DataContext: ItemViewModel { Id: var id } } item
                && id == selected && Board(window).ColumnFor(column).List.IsVisualAncestorOf(item)).Result,
                $"after `{name}` keyboard focus on {selected}'s card in {column}");
            var screen = await window.Settled();
            var card = At(screen, $" {selected}");
            screen.Bg(card.X + 1, card.Y).Should().Be((await Colors())[Tokens.Accent900], $"after `{name}` {selected}'s card is shaded");
        }

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => !shell.Board, "esc back to the list");
        await window.WaitFor("[3] Items · 6");
        shell.Status.SelectedItem?.Id.Should().Be(".zshrc", "the selection is kept");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window)?.DataContext).Result == shell.Status.Selected, "the list has the keys on it");
    }

    [TestMethod]
    public async Task Clicking_a_card_selects_it()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell);
        var screen = await OpenBoard(window, shell);

        var manual = At(screen, "1password-signin");
        await XamlHost.Ui(() => window.Console.Click(manual.X + 2, manual.Y));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "1password-signin", "a click on the card to select it");
        screen = await window.WaitFor(s => s.Find("─ 1password-signin ─") is not null, "the drawer to follow");
        var colors = await Colors();
        var title = At(screen, "─ ☐ Manual 1 ─");
        screen.Fg(title.X - 1, title.Y).Should().Be(colors[Tokens.Accent], "its column has focus");
        await XamlHost.Ui(() => window.Console.Type('h'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "dock-autohide", "h from there to Can't check");
    }

    [TestMethod]
    public async Task The_drawer_shows_expected_and_got_for_a_setting()
    {
        var (shell, rig) = await Build();
        rig.Backend.Answers["caps-to-escape"] = (Engine.Status.ItemState.Drifted, "Caps Lock isn't mapped.", "(\n)");
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell);
        await OpenBoard(window, shell);
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "caps-to-escape", "j to caps-to-escape");
        await XamlHost.Ui(() => rig.Status.Detail.ShowAsync(rig.Status.SelectedItem));

        var screen = await window.WaitFor("check     hidutil property --get UserKeyMapping");
        var colors = await Colors();
        var expected = At(screen, "{ Src: 0x700000039");
        screen.Fg(expected.X, expected.Y).Should().Be(colors[Tokens.OkFg], "what the check expected is green");
        At(screen, "got");
        At(screen, "─ caps-to-escape ─");
    }

    [TestMethod]
    public async Task The_narrow_board_fits_four_columns_in_80()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        var screen = await OpenBoard(window, shell);

        var titles = new[] { "─ ~ Drift", "─ ✗ Missi", "─ ⊘ Can'", "─ ☐ Manu" }.Select(t => At(screen, t)).ToList();
        titles.Select(t => t.Y).Distinct().Should().ContainSingle("four columns side by side");
        titles.Select(t => t.X).Should().BeInAscendingOrder();
        At(screen, "~ .zshrc");
        screen.Row(23).TrimEnd().Should().EndWith("? help");
    }

    [TestMethod]
    public async Task A_column_with_more_cards_than_fit_scrolls_to_keep_the_selection_on_screen()
    {
        var (shell, rig) = await Build();
        foreach (var id in new[] { "git", "ghostty", "dock-autohide" })
        {
            rig.Backend.Answers[id] = (Engine.Status.ItemState.Drifted, "Not as the spec says.", null);
        }

        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell, columns: 156, rows: 24);
        var screen = await OpenBoard(window, shell);
        At(screen, "─ ~ Drifted 5 ─");
        var last = shell.Cards(DisplayGroup.Drifted)[^1].Id;
        screen.Find(last).Should().BeNull($"the 20-row board doesn't fit all five cards, so {last} is below");

        await XamlHost.Ui(() => window.Console.Press(Key.End));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == last, $"End to {last}");
        screen = await window.WaitFor(last);
        screen.Find("~ .zshrc").Should().BeNull("the column scrolled");

        await XamlHost.Ui(() => window.Console.Press(Key.Home));
        await window.WaitFor("~ .zshrc");
    }

    [TestMethod]
    public async Task Narrowing_the_board_under_60_columns_goes_back_to_the_list()
    {
        var (shell, _) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await OpenBoard(window, shell);
        await XamlHost.Ui(() => window.Console.Type('l'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "ghostty", "l to ghostty");

        await window.Resize(50, 20);
        await window.WaitFor(_ => !shell.Board && shell.Layout == LayoutMode.Compact, "the board to close at 50 columns");
        await window.WaitFor("✗ ghostty");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window)?.DataContext).Result == shell.Status.Selected,
            "the compact list has the keys on ghostty");
    }

    [TestMethod]
    public async Task An_empty_column_selected_says_so_in_the_drawer()
    {
        var (shell, rig) = await Build();
        rig.Backend.Answers["ghostty"] = (Engine.Status.ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell);
        await OpenBoard(window, shell);

        await XamlHost.Ui(() => window.Console.Type('l'));
        await window.WaitFor(_ => shell.Status.Selected is GroupViewModel { Group: DisplayGroup.Missing }, "l to the empty Missing column");
        var screen = await window.WaitFor("Nothing in this column.");
        var title = At(screen, "─ ✗ Missing 0 ─");
        screen.Fg(title.X - 1, title.Y).Should().Be((await Colors())[Tokens.Accent], "the empty column has focus");
        await window.WaitFor(_ => XamlHost.Ui(() => ReferenceEquals(Focused(window), Board(window).ColumnFor(DisplayGroup.Missing).List)).Result,
            "keyboard focus on the empty column's list");

        await XamlHost.Ui(() => window.Console.Type('l'));
        await window.WaitFor(_ => shell.Status.SelectedItem?.Id == "dock-autohide", "l on past it");
    }

    private static BoardView Board(XamlHost.OpenWindow window) =>
        window.Window.GetVisualDescendants().OfType<BoardView>().Single();

    /// <summary>One drifted and one missing item at 82 columns: the bar has 19 cells, and each state rounded on its own
    /// took 10 (half to even), so the green came out -1 and drawing it threw (cubic's review of #5).</summary>
    [TestMethod]
    public async Task The_header_bar_fits_one_drifted_and_one_missing_item_at_82_columns()
    {
        var rig = StatusRig.Build(items: [StatusRig.Zshrc, StatusRig.Ghostty]);
        await rig.Status.CheckAsync();
        rig.Status.CountOf(DisplayGroup.Drifted).Should().Be(1);
        rig.Status.CountOf(DisplayGroup.Missing).Should().Be(1);

        var (ok, drifted, missing, track) = BoardMath.Bar(rig.Status, 82);

        (ok, drifted, missing).Should().Be((0, 9, 10), "the larger rounding gives a cell back");
        (ok + drifted + missing + track).Should().Be(19, "the bar's width");
        foreach (var part in new[] { "ok", "drifted", "missing", "track" })
        {
            LayoutMultiConverters.BoardBar.Invoking(c => c.Convert([rig.Status, 82], typeof(string), part, System.Globalization.CultureInfo.InvariantCulture))
                .Should().NotThrow(part);
        }
    }
}
