using Avalonia.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// "Not in setup" as Consolonia draws it: a States line and a closed group at the end of the list in the wide layout
/// (120 columns, its narrowest), the list and its split at 80, the compact layout's menu, and the board's line. The scan
/// is a fake, answered before the window opens.
/// </summary>
[TestClass]
public sealed class NotInSetupViewTests
{
    private static InstalledScanResult Installed() => new(
    [
        new InstalledToolScan(InstalledScan.Homebrew,
        [
            new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "git")),
            new InstalledPackage(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep")) { Version = "15.2.0", Homepage = "https://github.com/BurntSushi/ripgrep" },
            new InstalledPackage(new PackageRef(PackageSourceKind.BrewCask, "firefox")) { Version = "151.0" },
        ]),
    ]);

    private static CatalogItem Staged(CatalogItem item, int stage) => item with { Item = item.Item with { Stage = stage } };

    // The rig's six, ghostty and caps-to-escape in stage 10, so the list has a stage column.
    private static IReadOnlyList<CatalogItem> WithStages() =>
        [StatusRig.Zshrc, Staged(StatusRig.Caps, 10), Staged(StatusRig.Ghostty, 10), StatusRig.Dock, StatusRig.Signin, StatusRig.Git];

    private static async Task<ShellViewModel> Build(bool scan = true, IReadOnlyList<CatalogItem>? items = null, GroupBy groupBy = GroupBy.State)
    {
        var rig = StatusRig.Build(items: items);
        rig.Status.Options = rig.Status.Options with { GroupBy = groupBy };
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        rig.Status.EnableNotInSetup(_ => Task.FromResult(Installed()));
        if (scan)
        {
            await rig.Status.CheckAsync();
            await rig.Status.NotInSetupLoading;
        }

        await rig.Status.Detail.ShowAsync(rig.Status.SelectedItem);
        // The host's hooks, as fakes: nothing is added or uninstalled.
        return new ShellViewModel(rig.Status, () => { }) { AddInstalled = _ => { }, Uninstall = _ => { } };
    }

    private static Task Select(ShellViewModel shell, string? id) => XamlHost.Ui(() =>
    {
        var status = shell.Status;
        var group = status.NotInSetupGroup!;
        status.Selected = group;
        status.Expand();
        if (id is not null)
        {
            status.Selected = group.Rows.OfType<NotInSetupItemViewModel>().Single(r => r.Id == id);
        }
    });

    [TestMethod]
    public async Task At_120_states_has_its_two_lines_and_the_list_ends_with_its_closed_group()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 42);
        var screen = await window.WaitFor("Not in setup (2)");
        var colors = await Colors();

        shell.Layout.Should().Be(LayoutMode.Wide);
        Row(screen, "+ not in setup").Should().MatchRegex(@"│ \+ not in setup +2 │");
        Row(screen, "− left out").Should().MatchRegex(@"│ − left out +0 │");
        Row(screen, "✓ ok").Should().MatchRegex(@"│ ✓ ok +1 │", "the states keep their counts");
        At(screen, "┌─ [2] Repo ─").Y.Should().Be(At(screen, "┌─ [1] States ─").Y + 9, "States is two lines taller");
        var header = At(screen, "▸ Not in setup (2)");
        header.Y.Should().BeGreaterThan(At(screen, "▸ Ok (1)").Y, "it ends the list");
        screen.Row(header.Y - 1)[header.X..(header.X + 20)].Trim().Should().BeEmpty("a blank line before it, as before every group");
        screen.Fg(header.X, header.Y).Should().Be(colors[Tokens.Accent200]);
        screen.Find("ripgrep").Should().BeNull("it starts closed");
        screen.Find("[3] Items · 6").Should().NotBeNull("the items' count is the spec's");

        await Select(shell, "ripgrep");
        screen = await window.WaitFor("[4] ripgrep");

        Row(screen, "▾ Not in setup (2)");
        Row(screen, "+ firefox").Should().MatchRegex(@"\+ firefox +cask +brew");
        Row(screen, "+ ripgrep").Should().MatchRegex(@"\+ ripgrep +formula +brew");
        Row(screen, "installed by").Should().Contain("installed by  Homebrew formula");
        At(screen, "version       15.2.0");
        At(screen, "homepage      https://github.com/");
        At(screen, "BurntSushi/ripgrep");   // the pane wraps it
        At(screen, "setup         not in it");
        At(screen, "Installed here, but not in the");   // the pane wraps the rest
    }

    [TestMethod]
    public async Task While_the_package_managers_are_asked_it_says_so()
    {
        var shell = await Build(scan: false);
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 42);
        var screen = await window.WaitFor("Not in setup (looking…)");

        Row(screen, "+ not in setup").Should().MatchRegex(@"│ \+ not in setup +… │");
    }

    [TestMethod]
    public async Task At_80_the_list_has_its_rows_and_the_split_says_what_installed_it()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow list");
        await Select(shell, "ripgrep");
        var screen = await window.WaitFor("ripgrep + not in setup");

        shell.Layout.Should().Be(LayoutMode.Narrow);
        Row(screen, "ripgrep + not in setup").Should().Contain("ripgrep + not in setup  formula · brew");
        Row(screen, "+ firefox").Should().MatchRegex(@"\+ firefox +brew", "no kind column in the narrow list");
        Row(screen, "installed by").Should().Contain("Homebrew formula");
        screen.Rows.Should().OnlyContain(r => r.Length <= 80);
    }

    [TestMethod]
    public async Task At_120_grouped_by_stage_it_follows_no_stage_with_a_blank_stage_and_the_kind_and_backend_in_line()
    {
        var shell = await Build(items: WithStages(), groupBy: GroupBy.Stage);
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 42);
        await window.WaitFor("Not in setup (2)");
        await Select(shell, "ripgrep");
        var screen = await window.WaitFor("[4] ripgrep");

        At(screen, "▾ Not in setup (2)").Y.Should().BeGreaterThan(At(screen, "No stage (4)").Y, "it ends the list, after the items with no stage");
        var ghostty = Row(screen, "✗ ghostty");
        ghostty.Should().MatchRegex(@"✗ ghostty +s10 package +brew", "the list has its short stage column");
        var ripgrep = Row(screen, "+ ripgrep");
        ripgrep.Should().MatchRegex(@"\+ ripgrep +formula +brew").And.NotContain("s10", "it has no stage");
        ripgrep.IndexOf("formula", StringComparison.Ordinal).Should().Be(ghostty.IndexOf("package", StringComparison.Ordinal), "the kind column");
        ripgrep.IndexOf(" brew", ripgrep.IndexOf("ripgrep", StringComparison.Ordinal), StringComparison.Ordinal)
            .Should().Be(ghostty.IndexOf(" brew", ghostty.IndexOf("ghostty", StringComparison.Ordinal), StringComparison.Ordinal), "the backend column");
    }

    [TestMethod]
    public async Task At_80_beside_the_stage_column_its_rows_have_no_stage_and_the_backend_in_line()
    {
        var shell = await Build(items: WithStages());
        // Tall enough that ghostty, in stage 10, is still on screen with the group open below it.
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 40);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow list");
        await Select(shell, "ripgrep");
        var screen = await window.WaitFor("ripgrep + not in setup");

        var ghostty = Row(screen, "✗ ghostty");
        ghostty.Should().MatchRegex(@"✗ ghostty +stage 10 brew", "the stage in full at 80");
        var ripgrep = Row(screen, "+ ripgrep");
        ripgrep.Should().MatchRegex(@"\+ ripgrep +brew").And.NotContain("stage");
        ripgrep.IndexOf(" brew", ripgrep.IndexOf("ripgrep", StringComparison.Ordinal), StringComparison.Ordinal)
            .Should().Be(ghostty.IndexOf(" brew", ghostty.IndexOf("ghostty", StringComparison.Ordinal), StringComparison.Ordinal), "the backend column");
        screen.Rows.Should().OnlyContain(r => r.Length <= 80);
    }

    [TestMethod]
    public async Task In_the_compact_layout_enter_on_one_opens_its_menu()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell, columns: 50, rows: 20);
        await window.WaitFor(s => s.Width == 50 && s.Find("? keys") is not null, "the compact list");
        await Select(shell, "ripgrep");
        await window.WaitFor("+ ripgrep");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var screen = await window.WaitFor("Add to the setup");

        shell.Layout.Should().Be(LayoutMode.Compact);
        At(screen, "Leave it out on this machine");
        At(screen, "Uninstall");
        At(screen, "Details");
    }

    [TestMethod]
    public async Task The_board_has_no_column_for_it_but_a_line_under_the_drawer()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the Status screen");
        await XamlHost.Ui(() => window.Console.Type('v'));
        var screen = await window.WaitFor("h/l column");
        screen = await window.WaitFor("+ not in setup: 2");

        Row(screen, "+ not in setup: 2").Should().Contain("+ not in setup: 2, left out here: 0. v shows them in the list.");
        screen.Row(23).TrimEnd().Should().EndWith("? help", "the hint bar is still the last line");
    }
}
