using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views;
using HermitCrab.Tui.Views.Status;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The Items list's stage column as Consolonia draws it: <c>stage 10</c> where the list has room, <c>s10</c> where it
/// hasn't, nothing for an item without a stage, and no column at all, taking no room, when no item has a stage. The id
/// keeps its room first, so the column goes before the id gets short. Also the stage on the board's cards and in the
/// detail pane.
/// </summary>
[TestClass]
public sealed class StageColumnViewTests
{
    private static CatalogItem Staged(CatalogItem item, int stage) => item with { Item = item.Item with { Stage = stage } };

    // The rig's six, ghostty and caps-to-escape in stage 10.
    private static IReadOnlyList<CatalogItem> WithStages() =>
        [StatusRig.Zshrc, Staged(StatusRig.Caps, 10), Staged(StatusRig.Ghostty, 10), StatusRig.Dock, StatusRig.Signin, StatusRig.Git];

    private static async Task<ShellViewModel> Build(IReadOnlyList<CatalogItem>? items)
    {
        var rig = StatusRig.Build(items: items);
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        await rig.Status.CheckAsync();
        await rig.Status.Detail.ShowAsync(rig.Status.SelectedItem);
        return new ShellViewModel(rig.Status, () => { });
    }

    private static async Task<(Screen Screen, ShellViewModel Shell)> Open(IReadOnlyList<CatalogItem>? items, ushort columns, ushort rows, Func<XamlHost.OpenWindow, Task>? then = null)
    {
        var shell = await Build(items);
        await using var window = await XamlHost.Open(shell, columns, rows);
        await window.WaitFor(s => s.Width == columns && s.Find("~ .zshrc") is not null, $"the {columns}-column list");
        if (then is not null)
        {
            await then(window);
        }

        return (await window.Settled(), shell);
    }

    private static int StageX(Screen screen, string row, string stage) =>
        Row(screen, row).IndexOf(stage, StringComparison.Ordinal) is var x and >= 0 ? x : throw new AssertFailedException($"no `{stage}` on `{row}`:\n{screen.Dump()}");

    [TestMethod]
    public async Task At_80_columns_the_stage_is_in_full_between_the_id_and_the_backend()
    {
        var (screen, _) = await Open(WithStages(), 80, 24);

        Row(screen, "✗ ghostty").Should().MatchRegex(@"✗ ghostty +stage 10 brew\s*[░▓█]?\s*$", "no kind column at 80, the stage left of the backend");
        Row(screen, "~ caps-to-escape").Should().MatchRegex(@"~ caps-to-escape +stage 10 hidutil");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +chezmoi").And.NotContain("stage", "an item without a stage shows nothing there");
        StageX(screen, "~ caps-to-escape", "stage 10").Should().Be(StageX(screen, "✗ ghostty", "stage 10"), "a column, not a word after the id");
        (StageX(screen, "✗ ghostty", "stage 10") - At(screen, "✗ ghostty").X - 2).Should().BeGreaterThanOrEqualTo(ItemsList.IdRoomBesideFullStage, "the id keeps its room");
    }

    [TestMethod]
    public async Task At_120_columns_the_stage_is_short_beside_the_kind()
    {
        var (screen, _) = await Open(WithStages(), 120, 42);

        Row(screen, "✗ ghostty").Should().MatchRegex(@"✗ ghostty +s10 package +brew");
        Row(screen, "~ caps-to-escape").Should().MatchRegex(@"~ caps-to-escape +s10 setting +hidutil");
        Row(screen, "~ .zshrc").Should().MatchRegex(@"~ \.zshrc +dotfile +chezmoi").And.NotContain("s10");
        screen.Find("stage 10").Should().BeNull("the detail pane is showing .zshrc, and the list has no room for the full label");
        (StageX(screen, "✗ ghostty", "s10") - At(screen, "✗ ghostty").X - 2).Should().BeGreaterThanOrEqualTo(ItemsList.IdRoomBesideShortStage);
    }

    [TestMethod]
    public async Task At_the_widest_the_stage_is_in_full_beside_the_kind()
    {
        var (screen, _) = await Open(WithStages(), 156, 42);

        Row(screen, "✗ ghostty").Should().MatchRegex(@"✗ ghostty +stage 10 package +brew");
    }

    [TestMethod]
    public async Task Without_stages_the_rows_are_as_they_were_at_80_and_120()
    {
        var (narrow, _) = await Open(null, 80, 24);
        Row(narrow, "✗ ghostty").Should().MatchRegex(@"✗ ghostty +brew\s*[░▓█]?\s*$");
        narrow.Find("stage").Should().BeNull();
        narrow.Find("s10").Should().BeNull();

        var (wide, _) = await Open(null, 120, 42);
        Row(wide, "✗ ghostty").Should().MatchRegex(@"✗ ghostty +package +brew");
        wide.Find("stage").Should().BeNull();
    }

    // A manual step whose id is longer than any list here: it's cut where its room ends.
    private static readonly CatalogItem Long = StatusRig.Catalog(new HermitCrab.Engine.Spec.SpecItem(
        "sign-in-to-every-account-this-machine-needs-before-anything-else-runs-on-it", HermitCrab.Engine.Spec.ItemKind.Manual));

    [TestMethod]
    public async Task Without_stages_the_column_takes_no_room()
    {
        foreach (var (columns, rows, width) in new (ushort, ushort, int)[] { (80, 48, "stage 10".Length + 1), (120, 48, "s10".Length + 1) })
        {
            var (staged, _) = await Open([.. WithStages(), Long], columns, rows);
            var (plain, _) = await Open([StatusRig.Zshrc, StatusRig.Caps, StatusRig.Ghostty, StatusRig.Dock, StatusRig.Signin, StatusRig.Git, Long], columns, rows);

            int Cut(Screen screen) => Row(screen, "☐ sign-in-to-every").IndexOf('…', StringComparison.Ordinal);
            Cut(plain).Should().BeGreaterThan(0, $"the long id is cut:\n{plain.Dump()}");
            Cut(staged).Should().Be(Cut(plain) - width, $"at {columns} the stage column is {width} cells with its gap, even on a row without a stage, and the id has them back without stages");
        }
    }

    [TestMethod]
    public async Task Where_the_id_would_get_too_short_the_column_goes()
    {
        // At 120 a linked item makes the backend column 13 wide; the id keeps its room and the stage goes.
        var aws = new CatalogItem(new HermitCrab.Engine.Spec.SpecItem("awscli", HermitCrab.Engine.Spec.ItemKind.Package)
        {
            Backend = HermitCrab.Engine.Spec.PackageBackend.Brew,
            Stage = 10,
        }, new NativeEntry("awscli")) { InSpec = true, Linked = new CatalogItem(new HermitCrab.Engine.Spec.SpecItem("Amazon.AWSCLI", HermitCrab.Engine.Spec.ItemKind.Package) { Backend = HermitCrab.Engine.Spec.PackageBackend.Winget }, null) };
        var (screen, _) = await Open([.. WithStages(), aws], 120, 42);

        Row(screen, "✗ ghostty").Should().MatchRegex(@"✗ ghostty +package +brew").And.NotContain("s10");
        screen.Find("stage 10").Should().BeNull();
    }

    [TestMethod]
    public async Task The_detail_pane_has_the_stage_line()
    {
        var (screen, _) = await Open(WithStages(), 156, 42, async window =>
        {
            await XamlHost.Ui(() => window.Console.Type('j'));   // caps-to-escape
            await window.WaitFor("[4] caps-to-escape");
        });

        var detail = 156 - ScreenLayout.RightWidth;
        screen.Rows.Where(r => r.Length > detail).Select(r => r.Substring(detail)).Should().Contain(r => System.Text.RegularExpressions.Regex.IsMatch(r, @"stage +10"), screen.Dump());
    }

    [TestMethod]
    public async Task The_boards_cards_show_the_stage_at_80_and_at_the_widest()
    {
        foreach (var columns in new ushort[] { 80, 156 })
        {
            var (screen, shell) = await Open(WithStages(), columns, columns < 120 ? (ushort)24 : (ushort)42, async window =>
            {
                await XamlHost.Ui(() => window.Console.Type('v'));
                await window.WaitFor("h/l column");
            });

            shell.Board.Should().BeTrue();
            var ghostty = At(screen, "✗ ghostty");
            screen.Row(ghostty.Y + 1).Should().Contain("stage 10", $"the card's second line ends with its stage at {columns}");
            var zshrc = At(screen, "~ .zshrc");
            zshrc.Y.Should().Be(ghostty.Y, "the first card of the column before");
            screen.Row(zshrc.Y + 1)[zshrc.X..ghostty.X].Should().NotContain("stage", "a card without a stage has none");
        }
    }
}
