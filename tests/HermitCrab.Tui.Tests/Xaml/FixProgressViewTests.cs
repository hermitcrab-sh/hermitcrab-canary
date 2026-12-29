using Avalonia.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using HermitCrab.Ui.Tests;
using static HermitCrab.Tui.Tests.Xaml.Board.NarrowStatusViewTests;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// A fix as each layout draws it, with chezmoi apply held open: the row's spinner, and in the detail what is happening in
/// words with chezmoi's latest line, then how it ended, in its stage's colour. At 120 columns (wide), 80 (narrow), on the
/// board and in the compact detail.
/// </summary>
[TestClass]
public sealed class FixProgressViewTests
{
    private sealed class Held
    {
        private readonly TaskCompletionSource<CliResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CommandRequest? _request;

        public Task<CliResult> Run(CommandRequest request)
        {
            _request = request;
            _started.TrySetResult();
            return _result.Task;
        }

        public Task Started => _started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        public void Print(string line) => _request!.OnOutputLine!(line);

        public void Finish(CliResult result) => _result.TrySetResult(result);
    }

    private static async Task<(ShellViewModel Shell, StatusRig.Rig Rig, Held Apply)> Build(
        IReadOnlyList<CatalogItem>? items = null, TargetOs os = TargetOs.MacOS)
    {
        // On the UI thread: a dispatcher made first on the test's own thread would take Avalonia's UI thread from the host.
        var rig = await XamlHost.Ui(() => StatusRig.Build(ui: new AvaloniaDispatcher(), items: items, os: os));
        var apply = new Held();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"))
            .Hold(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"), apply.Run);
        await rig.Status.CheckAsync();
        var shell = await XamlHost.Ui(() => new ShellViewModel(rig.Status, () => { }));
        return (shell, rig, apply);
    }

    private static Task Press(XamlHost.OpenWindow window, char key) => XamlHost.Ui(() => window.Console.Type(key));

    // The item's row (or card) shows the shared spinner in place of its state's glyph.
    private static bool Spins(Screen screen, string id) =>
        screen.Rows.Any(r => BusySpinner.Frames.Any(f => r.Contains($"{f} {id}", StringComparison.Ordinal)));

    private static void FitsOnScreen(Screen screen, string text) =>
        screen.Rows.Should().Contain(r => r.Contains(text, StringComparison.Ordinal), $"`{text}` is drawn whole, within the screen");

    [TestMethod]
    public async Task Wide_the_row_spins_and_the_detail_says_what_chezmoi_is_doing_then_why_it_failed()
    {
        var (shell, rig, apply) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 40);
        await window.WaitFor("checked 0s ago");
        var colors = await Colors();

        await Press(window, 'f');
        await apply.Started;
        apply.Print("chezmoi: writing /Users/tester/.zshrc");
        // The pane is 36 columns: the line is cut short there, and the Log has it whole.
        var screen = await window.WaitFor(s => s.Find("chezmoi: writing /Users/tester…") is not null, "chezmoi's latest line in the detail");

        Spins(screen, ".zshrc").Should().BeTrue("the row spins");
        var doing = At(screen, "Fixing: chezmoi apply is");
        At(screen, "running, 0s so far.").Should().Be((doing.X, doing.Y + 1), "wrapped within the pane");
        BusySpinner.Frames.Should().Contain(screen.Row(doing.Y)[doing.X - 2].ToString(), "the detail's line spins with it");
        screen.Fg(doing.X, doing.Y).Should().Be(colors[Tokens.Neutral300]);
        At(screen, "chezmoi: writing").Y.Should().Be(doing.Y + 2, "right under what's happening, which wraps to two lines");

        apply.Finish(Results.Fail("chezmoi: /Users/tester/.zshrc: permission denied"));
        screen = await window.WaitFor(s => s.Find("chezmoi apply failed:") is not null && !Spins(s, ".zshrc"),
            "the outcome in the detail, and the row's glyph back");
        var failed = At(screen, "chezmoi apply failed:");
        screen.Row(failed.Y)[failed.X - 2].Should().Be('✗');
        screen.Fg(failed.X, failed.Y).Should().Be(colors[Tokens.MissingFg], "a failure reads in the failure colour");
        rig.Status.SelectedItem!.Id.Should().Be(".zshrc", "still drifted, it stays selected with its outcome");
    }

    [TestMethod]
    public async Task Narrow_at_80_columns_the_split_shows_the_fix_under_the_title_without_scrolling()
    {
        var (shell, rig, apply) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);
        var colors = await Colors();

        await Press(window, 'f');
        await apply.Started;
        apply.Print("chezmoi: writing /Users/tester/.zshrc");
        var screen = await window.WaitFor(s => s.Find("chezmoi: writing") is not null, "chezmoi's latest line in the split");

        Spins(screen, ".zshrc").Should().BeTrue();
        At(screen, "Fixing: chezmoi apply is running, 0s so far.").Y.Should().BeGreaterThan(At(screen, "chezmoi: writing").Y - 2,
            "within the split, without scrolling");
        FitsOnScreen(screen, "All of chezmoi's output goes to the Log (L).");

        rig.Backend.Answers[".zshrc"] = (ItemState.Drifted, "Still differs from the source.", null);
        apply.Finish(Results.Ok());
        screen = await window.WaitFor(s => s.Find("chezmoi apply finished, but") is not null, "the outcome in the split");
        var still = At(screen, "chezmoi apply finished, but");
        screen.Row(still.Y)[still.X - 2].Should().Be('~');
        screen.Fg(still.X, still.Y).Should().Be(colors[Tokens.DriftedFg]);
        screen.Rows.Should().Contain(r => r.Contains("still drifted: Still differs", StringComparison.Ordinal), "what's still wrong, wrapped within 80 columns");
    }

    /// <summary>Beside the stage column (#36): the spinner takes the glyph's cell, and the stage keeps its own, in full at 80
    /// columns and short at 120.</summary>
    [TestMethod]
    [DataRow((ushort)80, (ushort)24, @"\.zshrc +stage 10 chezmoi")]
    [DataRow((ushort)120, (ushort)40, @"\.zshrc +s10 dotfile +chezmoi")]
    public async Task The_spinner_fits_beside_the_stage(ushort columns, ushort rows, string row)
    {
        var zshrc = StatusRig.Zshrc with { Item = StatusRig.Zshrc.Item with { Stage = 10 } };
        var (shell, _, apply) = await Build([zshrc, StatusRig.Caps, StatusRig.Ghostty, StatusRig.Dock, StatusRig.Signin, StatusRig.Git]);
        await using var window = await XamlHost.Open(shell, columns, rows);
        await window.WaitFor(s => s.Width == columns && s.Find("~ .zshrc") is not null, $"the {columns}-column list");

        await Press(window, 'f');
        await apply.Started;
        var screen = await window.WaitFor(s => Spins(s, ".zshrc"), "the row to spin");

        var spinning = screen.Rows.Single(r => BusySpinner.Frames.Any(f => r.Contains($"{f} .zshrc", StringComparison.Ordinal)));
        spinning.Should().MatchRegex(row, "the stage and the rest of the row are where they were");
        apply.Finish(Results.Ok());
    }

    [TestMethod]
    public async Task On_the_board_the_card_spins_and_the_drawer_says_what_is_happening()
    {
        var (shell, _, apply) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 120, rows: 40);
        await window.WaitFor("checked 0s ago");
        await Press(window, 'v');
        await window.WaitFor("h/l column");

        await Press(window, 'f');
        await apply.Started;
        var screen = await window.WaitFor("Fixing: chezmoi apply is running");

        Spins(screen, ".zshrc").Should().BeTrue("the card's glyph is the spinner");
        FitsOnScreen(screen, "All of chezmoi's output goes to the Log (L).");

        apply.Finish(Results.Fail("chezmoi: permission denied"));
        await window.WaitFor("chezmoi apply failed: chezmoi: permission denied");
    }

    [TestMethod]
    public async Task Compact_the_row_spins_and_the_detail_over_the_body_shows_the_fix()
    {
        var (shell, _, apply) = await Build();
        await using var window = await XamlHost.Open(shell, columns: 50, rows: 14);
        await NarrowScreen(window, 50);

        await Press(window, 'f');
        await apply.Started;
        var screen = await window.WaitFor(s => Spins(s, ".zshrc"), "the row to spin");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Detail, "Enter to open the detail");
        screen = await window.WaitFor("Fixing: chezmoi apply is");
        screen.Width.Should().Be(50);

        apply.Finish(Results.Ok());
    }

    [TestMethod]
    public async Task F_on_an_item_it_cant_fix_says_why_in_the_detail_at_80_and_120_columns()
    {
        foreach (var columns in new ushort[] { 80, 120 })
        {
            var (shell, rig, _) = await Build();
            await using var window = await XamlHost.Open(shell, columns: columns, rows: 30);
            await window.WaitFor(s => s.Width == columns && s.Find("1password-signin") is not null, $"{columns} columns");
            var colors = await Colors();
            await XamlHost.Ui(() => rig.Status.Select(rig.Status.Find("1password-signin")!));

            await Press(window, 'f');
            var screen = await window.WaitFor("⊘ Nothing to fix: only a person");

            var why = At(screen, "⊘ Nothing to fix: only a person");
            screen.Fg(why.X + 2, why.Y).Should().Be(colors[Tokens.CantCheckFg], $"at {columns}");
        }
    }

    [TestMethod]
    public async Task An_administrator_settings_fix_line_says_f_asks_Windows_for_approval()
    {
        var choice = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == "windows-long-paths-on");
        var item = StatusRig.Catalog(new SpecItem("long-paths", ItemKind.Setting) { Tweak = choice.Id, Check = choice.Check });
        var (shell, rig, _) = await Build(items: [item], os: TargetOs.Windows);
        rig.Backend.Answers["long-paths"] = (ItemState.Drifted, MachineSettingNotInPlace, null);
        await rig.Status.CheckAsync();
        await using var window = await XamlHost.Open(shell, columns: 80, rows: 24);
        await NarrowScreen(window, 80);

        await window.WaitFor("fix: f asks Windows for administrator approval");
    }

    private const string MachineSettingNotInPlace = MachineSetting.NotInPlace;
}
