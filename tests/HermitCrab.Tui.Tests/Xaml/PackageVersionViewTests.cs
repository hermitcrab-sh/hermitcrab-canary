using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.Board.NarrowStatusViewTests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// A package with an update available, as each layout draws it: a ↑ in the update colour beside its id in the
/// Items list (wide and narrow share it) and on its board card, and its installed and newest versions in the detail.
/// It stays in its state's group: an update is a mark, not a state.
/// </summary>
[TestClass]
public sealed class PackageVersionViewTests
{
    private static async Task<ShellViewModel> Build(ItemState ghostty = ItemState.Ok, PackageVersion? version = null)
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        rig.Backend.Answers["ghostty"] = (ghostty, ghostty == ItemState.Ok ? "Installed." : "Installed at 1.2.0; the configuration pins 1.1.0.", null);
        rig.Backend.Versions["ghostty"] = version ?? new PackageVersion("1.2.0", "1.3.0", true) { Index = "Homebrew" };
        rig.Backend.Versions["git"] = new PackageVersion("2.52.0", "2.52.0", false) { Index = "Homebrew" };
        await rig.Status.CheckAsync();
        return new ShellViewModel(rig.Status, () => { });
    }

    private static string DetailRow(Screen screen, string containing) =>
        screen.Rows.First(r => r.Contains(containing, StringComparison.Ordinal));

    private static Task Select(ShellViewModel shell, string id) =>
        XamlHost.Ui(() => shell.Status.Select(shell.Status.Items.Single(i => i.Id == id)));

    [TestMethod]
    public async Task The_wide_list_marks_only_the_package_with_an_update_and_its_detail_gives_both_versions()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        await Select(shell, "ghostty");
        var screen = await window.WaitFor("newest");
        var colors = await Colors();

        Row(screen, "✓ ghostty").Should().MatchRegex(@"✓ ghostty +↑ package +brew", "the mark sits between the id and the kind");
        Row(screen, "✓ git").Should().MatchRegex(@"✓ git +package +brew").And.NotContain("↑", "git is up to date");
        var mark = At(screen, "↑ package");
        screen.Fg(mark.X, mark.Y).Should().Be(colors[Tokens.UpdateFg]);
        screen.Fg(At(screen, "✓ ghostty").X, mark.Y).Should().Be(colors[Tokens.OkFg], "it stays an ok item");

        // The plan pane below the detail repeats installed and newest, so these read the detail's, the first.
        DetailRow(screen, "installed ").Should().Contain("installed 1.2.0");
        DetailRow(screen, "newest ").Should().Contain("newest    ↑ 1.3.0 · update available");
        var newest = At(screen, "↑ 1.3.0");
        screen.Fg(newest.X, newest.Y).Should().Be(colors[Tokens.UpdateFg], "the newest version is in the update colour");
        DetailRow(screen, "as of ").Should().Contain("as of     Homebrew's index as of its", "the rest wraps onto the next line");
    }

    [TestMethod]
    public async Task The_narrow_list_has_the_mark_and_its_detail_the_versions()
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);
        await Select(shell, "ghostty");
        var screen = await window.WaitFor(s => s.Find("version: ") is not null && s.Find("✓ ghostty") is not null,
            "the detail and the list scrolled to the selection");
        var colors = await Colors();

        screen.Row(At(screen, "✓ ghostty").Y).Should().MatchRegex(@"✓ ghostty +↑ brew");
        Row(screen, "version: ").Should().Contain("version: 1.2.0 → 1.3.0 ↑ update available");
        var note = At(screen, "↑ update available");
        screen.Fg(note.X, note.Y).Should().Be(colors[Tokens.UpdateFg]);
        Row(screen, "as of: ").Should().Contain("as of: Homebrew's index as of its last brew update", "how fresh newest is");
    }

    [TestMethod]
    public async Task A_version_too_long_for_the_narrow_detail_is_trimmed_and_the_mark_stays_in_sight()
    {
        var shell = await Build(version: new PackageVersion(
            "1.2.10,4751581200121856,arm64-sonoma", "1.5.3,6604829099950080,arm64-sonoma", true) { Index = "Homebrew" });
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);
        await Select(shell, "ghostty");
        var screen = await window.WaitFor(s => s.Find("version: ") is not null && s.Find("✓ ghostty") is not null,
            "the detail and the list scrolled to the selection");

        Row(screen, "version: ").Should().Contain("…", "the version is trimmed");
        Row(screen, "version: ").TrimEnd().Should().EndWith("↑ update available", "the version gives way, not the mark");
    }

    [TestMethod]
    public async Task A_board_card_has_the_mark_and_the_drawer_the_versions()
    {
        var shell = await Build(ghostty: ItemState.Drifted);   // ok items are only counted on the board
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("checked 0s ago");
        await Select(shell, "ghostty");
        await XamlHost.Ui(() => window.Console.Type('v'));
        var screen = await window.WaitFor("h/l column");
        var colors = await Colors();

        var card = At(screen, "~ ghostty");
        var meta = screen.Row(card.Y + 1);
        meta.Should().MatchRegex(@"package · brew +↑", "the mark ends the card's second line");
        var mark = (X: meta.IndexOf('↑', card.X), Y: card.Y + 1);
        screen.Fg(mark.X, mark.Y).Should().Be(colors[Tokens.UpdateFg]);
        screen.Find("~ .zshrc").Should().NotBeNull();
        screen.Row(At(screen, "~ .zshrc").Y + 1).Should().NotContain("↑", "a dotfile has no versions");

        Row(screen, "installed ").Should().Contain("installed 1.2.0");
        Row(screen, "newest ").Should().Contain("newest    1.3.0 · update available", "the drawer's keys are ten wide, so values line up");
        Row(screen, "as of ").Should().Contain("as of     Homebrew's index");
        Row(screen, "installed ").IndexOf("1.2.0").Should().Be(Row(screen, "newest ").IndexOf("1.3.0"), "installed and newest values start in one column");
    }
}
