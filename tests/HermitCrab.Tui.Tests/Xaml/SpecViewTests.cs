using Avalonia.Input;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The Spec view drawn over <see cref="SpecRig"/>'s repo: <c>]</c> from Status opens it on the Status selection's
/// Brewfile line, the files grouped and marked in <c>[1] Files</c> and the file numbered in <c>[2]</c>; wide side by
/// side, narrow stacked, compact one pane at a time. Asserts on text and the view model, not on one frame's colours.
/// With <c>HERMITCRAB_CAPTURE_DIR</c> set, each layout's screen is written there as text, for a pull request.
/// </summary>
[TestClass]
public sealed class SpecViewTests
{
    private static async Task<(ShellViewModel Shell, XamlHost.OpenWindow Window)> OpenSpec(ushort columns, ushort rows, StatusRig.Rig? rig = null)
    {
        rig ??= SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));
        var window = await XamlHost.Open(shell, columns, rows);
        try
        {
            await window.WaitFor(s => s.Find("ripgrep") is not null && s.Find(" LOCAL ") is not null, "the status screen");
            await XamlHost.Ui(() => window.Console.Type(']'));
            await window.WaitFor(s => s.Find("[1] Files") is not null && s.Find("Packages") is not null, "the Spec view");
            return (shell, window);
        }
        catch
        {
            await window.DisposeAsync();
            throw;
        }
    }

    private static void Capture(string name, Screen screen)
    {
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, name + ".txt"), screen.Dump() + "\n");
        }
    }

    [TestMethod]
    public async Task Wide_shows_the_files_beside_the_selections_brewfile_at_its_line()
    {
        var (shell, window) = await OpenSpec(156, 42);
        await using var open = window;

        var screen = await window.WaitFor("[2] Brewfile");
        Capture("spec-wide", screen);

        shell.View.Should().Be(ShellView.Spec);
        var files = screen.Find("[1] Files")!.Value;
        var file = screen.Find("[2] Brewfile")!.Value;
        file.Y.Should().Be(files.Y, "the two panes sit side by side");
        file.X.Should().BeGreaterThan(files.X + 30);
        foreach (var text in new[] { "Spec", "hermitcrab.yaml", "Packages", "Brewfile.work", "Brewfile.home", "configuration.dsc.yaml", "mise", "config.toml", "chezmoi scripts", "✓ applies here · + new · ~ changed" })
        {
            screen.Find(text).Should().NotBeNull($"`{text}` is in the files pane:\n{screen.Dump()}");
        }

        RowOf(screen, "configuration.dsc.yaml").Should().MatchRegex(@"configuration\.dsc\.yaml\s+shared\s", "the 40-column tree keeps the name whole beside its tag");
        RowOf(screen, "install-packages.ps1").Should().MatchRegex(@"install-packages\.ps1\s+shared\s");
        RowOf(screen, "Brewfile.work").Should().MatchRegex(@"Brewfile\.work\s+work ✓");
        screen.Find("3 + brew \"ripgrep\"").Should().NotBeNull($"line 3 is numbered and marked uncommitted:\n{screen.Dump()}");
        screen.Find("1   tap \"homebrew/bundle\"").Should().NotBeNull();
        screen.Find("1 line changed, not committed").Should().NotBeNull();
        shell.Spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(3);
        shell.Hints(shell.Layout).Select(h => h.Key).Should().Contain(["e", "[ ]", "esc"]);
    }

    [TestMethod]
    public async Task Narrow_puts_the_files_over_the_file()
    {
        var (shell, window) = await OpenSpec(90, 36);
        await using var open = window;

        var screen = await window.WaitFor("[2] Brewfile");
        Capture("spec-narrow", screen);

        screen.Find("[2] Brewfile")!.Value.Y.Should().BeGreaterThan(screen.Find("[1] Files")!.Value.Y + 3, $"stacked:\n{screen.Dump()}");
        screen.Find("3 + brew \"ripgrep\"").Should().NotBeNull($"{screen.Dump()}");

        // Folded, the tree is shorter, and so is its pane.
        var before = screen.Find("[2] Brewfile")!.Value.Y;
        await XamlHost.Ui(() =>
        {
            foreach (var group in shell.Spec.Nodes)
            {
                group.IsExpanded = false;
            }
        });
        screen = await window.WaitFor(s => s.Find("[2] Brewfile") is { } at && at.Y < before, "the files pane to shrink to the folded tree");
        screen.Find("[2] Brewfile")!.Value.Y.Should().Be(2 + 5 + 3, $"the root and five groups (Machines last, for the fleet file the check wrote), framed:\n{screen.Dump()}");
    }

    [TestMethod]
    public async Task Compact_shows_one_pane_at_a_time_and_enter_and_esc_go_between_them()
    {
        var (shell, window) = await OpenSpec(50, 24);
        await using var open = window;

        var screen = await window.Settled();
        Capture("spec-compact-files", screen);
        screen.Find("[2]").Should().BeNull($"the files alone:\n{screen.Dump()}");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        screen = await window.WaitFor("[2] Brewfile");
        Capture("spec-compact-file", screen);
        shell.Spec.Focus.Should().Be(SpecPane.Content);
        screen.Find("[1] Files").Should().BeNull($"the file alone:\n{screen.Dump()}");
        screen.Find("3 + brew \"ripgrep\"").Should().NotBeNull();

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor("[1] Files");
        shell.Spec.Focus.Should().Be(SpecPane.Files);
    }

    [TestMethod]
    public async Task Open_bracket_goes_back_to_status()
    {
        var (shell, window) = await OpenSpec(156, 42);
        await using var open = window;

        await XamlHost.Ui(() => window.Console.Type('['));
        await window.WaitFor(_ => shell.View == ShellView.Status, "[ to go back to Status, once the escape filter lets it through");
        await window.WaitFor("[3] Items");
    }

    // The row of the files pane that names `label`, as drawn.
    private static string RowOf(Screen screen, string label) =>
        screen.Rows.Single(r => System.Text.RegularExpressions.Regex.IsMatch(r, $@"\s{System.Text.RegularExpressions.Regex.Escape(label)}\s"));

    [TestMethod]
    public async Task At_80_columns_each_file_has_its_profile_tag_whole_beside_its_mark_and_the_filter_on_the_border()
    {
        var (shell, window) = await OpenSpec(80, 36, SpecRig.BuildProfiles());
        await using var open = window;

        var screen = await window.WaitFor("p profile: all");
        Capture("spec-profiles-80", screen);

        shell.Layout.Should().Be(LayoutMode.Narrow);
        RowOf(screen, "Brewfile.work").Should().MatchRegex(@"Brewfile\.work\s+work ✓", $"the tag and the mark, whole:\n{screen.Dump()}");
        RowOf(screen, "Brewfile.home").Should().MatchRegex(@"Brewfile\.home\s+home\s");
        RowOf(screen, "hermitcrab.yaml").Should().MatchRegex(@"hermitcrab\.yaml\s+shared ✓");
        screen.Find("[1] Files")!.Value.Y.Should().Be(screen.Find("p profile: all")!.Value.Y, "the filter is on the files pane's top border");

        await XamlHost.Ui(() => window.Console.Type('p'));
        await XamlHost.Ui(() => window.Console.Type('p'));
        screen = await window.WaitFor("p profile: work (this machine)");
        screen.Find("Brewfile.home").Should().BeNull($"home's Brewfile isn't work's:\n{screen.Dump()}");
        screen.Find("Brewfile.work").Should().NotBeNull();
    }

    [TestMethod]
    public async Task Compact_keeps_the_tags_and_the_filter_and_tags_an_items_first_line()
    {
        var (shell, window) = await OpenSpec(50, 24, SpecRig.BuildProfiles());
        await using var open = window;

        var screen = await window.WaitFor("p profile: all");
        Capture("spec-profiles-compact", screen);
        shell.Layout.Should().Be(LayoutMode.Compact);
        RowOf(screen, "Brewfile.work").Should().MatchRegex(@"Brewfile\.work\s+work ✓", $"{screen.Dump()}");
        RowOf(screen, "caps-to-escape.sh").Should().MatchRegex(@"caps-to-escape\.sh\s+home\s");

        await XamlHost.Ui(() => shell.Spec.SelectAsync(shell.Spec.Nodes.SelectMany(n => n.Children).Single(n => n.Label == "hermitcrab.yaml")));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        screen = await window.WaitFor("[2] hermitcrab.yaml");
        Capture("spec-profiles-compact-file", screen);
        screen.Rows.Single(r => r.Contains("- id: docker", StringComparison.Ordinal)).Should().MatchRegex(@"- id: docker\s+work\s", $"{screen.Dump()}");
        screen.Rows.Single(r => r.Contains("- id: ripgrep", StringComparison.Ordinal)).Should().NotContain("shared", "a line is tagged only for other profiles than its file");
    }

    [TestMethod]
    public async Task Without_profiles_the_files_have_no_tags_and_the_pane_no_filter()
    {
        var (_, window) = await OpenSpec(80, 36, SpecRig.BuildWithoutProfiles());
        await using var open = window;

        var screen = await window.WaitFor("[2] Brewfile");

        screen.Find("shared").Should().BeNull($"no tags:\n{screen.Dump()}");
        screen.Find("profile:").Should().BeNull();
        screen.Rows.Should().Contain(r => System.Text.RegularExpressions.Regex.IsMatch(r, @"\sBrewfile\s+~"), "the mark alone beside the name");
    }
}
