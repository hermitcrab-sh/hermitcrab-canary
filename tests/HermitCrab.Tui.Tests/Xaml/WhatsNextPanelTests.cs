using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>What's next, drawn in the Items pane: where a new user can't miss it, and only when nothing needs fixing.</summary>
[TestClass]
public sealed class WhatsNextPanelTests
{
    private static readonly IReadOnlyList<WhatsNextRow>? Fresh = WhatsNext.For(3, false, new RepoState(true, 2, null));

    [TestMethod]
    public async Task All_clear_shows_it_above_the_list_and_g_opens_the_guide()
    {
        var rig = StatusRig.Build(items: [StatusRig.Git]);
        await rig.Status.CheckAsync();
        var opened = 0;
        var shell = new ShellViewModel(rig.Status, () => { }) { OpenGuide = () => opened++, NextSteps = Fresh };
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("What's next");

        screen.Find("3 found on this machine").Should().NotBeNull();
        screen.Find("2 file(s) not committed").Should().NotBeNull();
        screen.Find("a  Add packages, toolchains or settings  ").Should().NotBeNull("the whole name, before its detail");
        screen.Find("What's next")!.Value.Y.Should().BeLessThan(screen.Find("▸ Ok (1)")!.Value.Y);

        await XamlHost.Ui(() => window.Console.Type('g'));
        await window.WaitFor(_ => opened == 1, "g to open the guide");
    }

    private static async Task<Screen> At(ushort columns, ushort rows)
    {
        var rig = StatusRig.Build(items: [StatusRig.Git]);
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { NextSteps = WhatsNext.For(3, false, new RepoState(true, 6, null), notRightHere: 2) };
        await using var window = await XamlHost.Open(shell, columns, rows);
        await window.WaitFor(s => s.Width == columns && s.Find("What's next") is not null, $"What's next at {columns} columns");
        return await window.Settled();
    }

    /// <summary>The text under <paramref name="text"/>'s row, from its column.</summary>
    private static string Under(Screen screen, string text) =>
        screen.Find(text) is { } at ? screen.Row(at.Y + 1)[at.X..] : throw new AssertFailedException($"no `{text}`:\n{screen.Dump()}");

    private static string RowOf(Screen screen, string text) =>
        screen.Find(text) is { } at ? screen.Row(at.Y) : throw new AssertFailedException($"no `{text}`:\n{screen.Dump()}");

    /// <summary>Found trying preview.20: at 120 columns the Items pane is 48 wide, which left each detail 5 cells
    /// (<c>6 fi…</c>). Each detail goes under what to do instead, where it has the row.</summary>
    [TestMethod]
    public async Task At_120_columns_each_detail_is_under_what_to_do_and_reads_in_full()
    {
        var screen = await At(120, 36);

        Under(screen, "Set up this machine").Should().StartWith("2 item(s) not right yet ", screen.Dump());
        Under(screen, "Add your dotfiles").Should().StartWith("3 found on this machine ");
        Under(screen, "Save this repo").Should().StartWith("6 file(s) not committed ");
        Under(screen, "Set up another machine").Should().StartWith("after you've pushed ");
        Under(screen, "Add packages, toolchains or settings").Should().StartWith("search your package managers, or add");
        RowOf(screen, "Save this repo").Should().NotContain("…", "nothing is cut short beside it");
        screen.Find("▸ Ok (1)").Should().NotBeNull("the list still has its room under the panel");
    }

    [TestMethod]
    public async Task The_narrow_layout_at_60_columns_puts_the_detail_under_where_the_list_keeps_its_room()
    {
        var screen = await At(60, 40);

        Under(screen, "Set up this machine").Should().StartWith("2 item(s) not right yet ", screen.Dump());
        Under(screen, "Add packages, toolchains or settings").Should().StartWith("search your package managers");
        screen.Find("▸ Ok (1)").Should().NotBeNull();
    }

    /// <summary>At 60×24 the narrow layout's list has about 11 rows: five steps a line taller each would push every
    /// item out of sight, so each detail stays beside its step, cut short, as before.</summary>
    [TestMethod]
    public async Task On_a_short_narrow_terminal_each_detail_stays_beside_and_the_list_stays_in_sight()
    {
        var screen = await At(60, 24);

        RowOf(screen, "Save this repo").Should().Contain("Save this repo                        6 file", screen.Dump());
        screen.Find("▸ Ok (1)").Should().NotBeNull("the list isn't pushed out by the panel");
    }

    [TestMethod]
    public async Task With_room_beside_it_each_detail_stays_on_its_row()
    {
        foreach (var (columns, rows) in new (ushort, ushort)[] { (XamlHost.Columns, XamlHost.Rows), (100, 30) })
        {
            var screen = await At(columns, rows);

            RowOf(screen, "Save this repo").Should().Contain("Save this repo                        6 file(s) not committed", screen.Dump());
            RowOf(screen, "Set up this machine").Should().Contain("2 item(s) not right yet");
            Under(screen, "Add your dotfiles").Should().NotStartWith("3 found", $"one line each at {columns} columns");
        }
    }

    [TestMethod]
    public async Task It_stays_out_of_the_way_while_something_needs_fixing()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { NextSteps = Fresh };
        await using var window = await XamlHost.Open(shell);

        var screen = await window.WaitFor("ghostty");

        screen.Find("What's next").Should().BeNull();
    }

    [TestMethod]
    public async Task With_nothing_left_to_suggest_it_isnt_there()
    {
        var rig = StatusRig.Build(items: [StatusRig.Git]);
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }));

        var screen = await window.WaitFor("Ok (1)");

        screen.Find("What's next").Should().BeNull();
    }
}
