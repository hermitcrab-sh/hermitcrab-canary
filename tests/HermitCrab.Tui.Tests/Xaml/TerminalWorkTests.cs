using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Pty;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Where installs, uninstalls, undos and setup run (<see cref="TerminalWork"/>): in the terminal pane, which runs the
/// request through a command and reads back what it found once the person closes the pane; or handed over to the plain
/// terminal, for the editor, when the pane is turned off, and when the pseudo-terminal won't start. The command is a stand-in
/// here (a test host isn't hermitcrab): it shows the request it was given and writes a result as
/// <c>hermitcrab --run-in-pane</c> does.
/// </summary>
[TestClass]
public sealed class TerminalWorkTests
{
    private static readonly UninstallPlan Plan = new("ripgrep", "Homebrew formula ripgrep 14.1.1",
        [new UninstallCommand("brew", ["uninstall", "--formula", "ripgrep"])], []);

    private static readonly EditRequest Edit = new("/repo/hermitcrab.yaml", "hermitcrab.yaml", new EditorChoice("vi", "$EDITOR"));

    [TestMethod]
    [DataRow("uninstall", false, TerminalPlace.Pane)]
    [DataRow("setup", false, TerminalPlace.Pane)]
    [DataRow("fix", false, TerminalPlace.Pane)]
    [DataRow("edit", false, TerminalPlace.Handoff)]
    [DataRow("1password", false, TerminalPlace.Handoff)]
    [DataRow("uninstall", true, TerminalPlace.Handoff)]
    [DataRow("fix", true, TerminalPlace.Handoff)]
    public void The_editor_and_1password_use_the_parent_terminal_even_with_the_pane_on(string kind, bool off, TerminalPlace place)
    {
        TerminalRoute.For(Request(kind), off).Should().Be(place);
    }

    private static HandoffRequest Request(string kind) => kind switch
    {
        "uninstall" => new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true),
        "setup" => new HandoffRequest(SetupSource: "/repo"),
        "fix" => new HandoffRequest(Fix: new HandoffFix("/repo", ["ripgrep"])),
        "edit" => new HandoffRequest(Edit: Edit),
        "1password" => new HandoffRequest(OnePasswordSetup: true),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static Task<XamlHost.OpenWindow> Open() => XamlHost.Open(new ShellViewModel(StatusRig.Build().Status, () => { }), 100, 24);

    private sealed class Recorded
    {
        public List<HandoffRequest> HandedOver { get; } = [];

        public TaskCompletionSource<(HandoffRequest Request, TuiStart? Start, int? Code)> Finished { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<(string Request, string Result)> Commands { get; } = [];
    }

    /// <summary>A TerminalWork on the window's own pane, with a stand-in command running <paramref name="script"/>, given
    /// the request file as $1 and the result file as $2.</summary>
    private static Task<(TerminalWork Work, Recorded Recorded)> Work(XamlHost.OpenWindow window, string script, bool paneOff = false) =>
        XamlHost.Ui(() =>
        {
            var recorded = new Recorded();
            var pane = window.Window.FindControl<TerminalPane>("TerminalPane")!;
            var work = new TerminalWork(pane, recorded.HandedOver.Add, (request, start, code) =>
            {
                recorded.Finished.SetResult((request, start, code));
                return Task.CompletedTask;
            })
            {
                PaneTurnedOff = () => paneOff,
                Command = (request, result) =>
                {
                    recorded.Commands.Add((request, result));
                    return ("/bin/sh", ["-c", script, "stand-in", request, result]);
                },
            };
            return (work, recorded);
        });

    private static Task<TerminalPlace> Run(TerminalWork work, HandoffRequest request, string title) =>
        XamlHost.Ui(() => work.RunAsync(request, title)).Unwrap();

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_request_runs_in_the_pane_and_what_it_found_comes_back_once_the_person_closes_it()
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, """
            printf 'mode %s · ' "$(stat -c %a "$1" 2>/dev/null || stat -f %Lp "$1")"
            grep -o '"ConfirmedByPerson":true' "$1"
            printf '{"Source":null,"Lead":"Uninstalled ripgrep.","OfferRemove":"ripgrep","ShowSpec":null,"OpenSettings":false}' > "$2"
            """);

        (await Run(work, new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true), "Uninstall ripgrep")).Should().Be(TerminalPlace.Pane);

        var screen = await window.WaitFor("exited 0");
        screen.Find("Uninstall ripgrep").Should().NotBeNull("the pane is titled with what runs");
        screen.Find("mode 600 · \"ConfirmedByPerson\":true").Should().NotBeNull(screen.Dump());
        recorded.Finished.Task.IsCompleted.Should().BeFalse("the output stays until the person closes the pane");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        var (request, start, code) = await recorded.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        request.Uninstall.Should().Be(Plan);
        start.Should().Be(new TuiStart(null, "Uninstalled ripgrep.", OfferRemove: "ripgrep"));
        code.Should().Be(0);
        recorded.HandedOver.Should().BeEmpty();
        Directory.Exists(Path.GetDirectoryName(recorded.Commands.Single().Request)).Should().BeFalse("the request's folder is removed");
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_command_that_fails_shows_its_exit_code_and_the_TUI_gets_it_with_no_result()
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, "echo 'brew: no such formula'; exit 4");

        await Run(work, new HandoffRequest(SetupSource: "/repo"), "Set up this machine");

        var screen = await window.WaitFor("exited 4");
        screen.Find("brew: no such formula").Should().NotBeNull("the output stays on screen");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        var (_, start, code) = await recorded.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        start.Should().BeNull();
        code.Should().Be(4);
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task When_the_pseudo_terminal_wont_start_the_request_is_handed_over()
    {
        await using var window = await Open();
        var (work, recorded) = await Work(window, "exit 0");
        var start = TerminalPane.Start;
        TerminalPane.Start = (_, _, _, _) => throw new DllNotFoundException("Unable to load shared library 'libporta_pty'");
        try
        {
            var request = new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true);

            (await Run(work, request, "Uninstall ripgrep")).Should().Be(TerminalPlace.Handoff);

            recorded.HandedOver.Should().Equal(request with { PaneDidntStart = true });
            (await XamlHost.Ui(() => window.Window.FindControl<TerminalPane>("TerminalPane")!.IsVisible)).Should().BeFalse();
            Directory.Exists(Path.GetDirectoryName(recorded.Commands.Single().Request)).Should().BeFalse();
        }
        finally
        {
            TerminalPane.Start = start;
        }
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_editor_and_a_turned_off_pane_hand_over_without_starting_anything()
    {
        await using var window = await Open();
        var (on, onRecorded) = await Work(window, "exit 0");
        var (off, offRecorded) = await Work(window, "exit 0", paneOff: true);
        var uninstall = new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true);

        (await Run(on, new HandoffRequest(Edit: Edit), "Edit")).Should().Be(TerminalPlace.Handoff);
        (await Run(off, uninstall, "Uninstall ripgrep")).Should().Be(TerminalPlace.Handoff);

        onRecorded.HandedOver.Should().ContainSingle(r => r.Edit != null);
        offRecorded.HandedOver.Should().Equal(uninstall);
        onRecorded.Commands.Should().BeEmpty();
        offRecorded.Commands.Should().BeEmpty();
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task After_a_fix_in_the_pane_the_status_line_says_how_it_went()
    {
        await using var window = await Open();
        var shell = (ShellWindow)window.Window;
        await XamlHost.Ui(() => shell.Work.Command = (_, result) =>
            ("/bin/sh", ["-c", """printf '{"Source":null,"Lead":"Installed ripgrep.","OfferRemove":null,"ShowSpec":null,"OpenSettings":false}' > "$1"; echo installing""", "stand-in", result]));

        await Run(shell.Work, new HandoffRequest(Fix: new HandoffFix("/repo", ["git"])), "Install git");
        await window.WaitFor("exited 0");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));

        await window.WaitFor("Installed ripgrep.");
    }

    /// <summary>The host's answers to a handoff, for reading the lead the TUI comes back with.</summary>
    private sealed class Leads : IHandoffs
    {
        public Task<string> SetUpAsync(string source) => Task.FromResult("Set up.");

        public Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan) => Task.FromResult(($"Uninstalled {plan.ItemId}.", true));

        public Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan) => Task.FromResult(($"Undid {plan.ItemId}.", true));

        public Task<string> EditAsync(EditRequest edit) => Task.FromResult("Back from the editor.");

        public Task<string> InstallMiseAsync(string source) => Task.FromResult("mise is installed.");

        public Task<string> FixAsync(HandoffFix fix) => Task.FromResult("Fixed.");


        public Task<string> SetUpOnePasswordAsync(string? source, string? profile) => Task.FromResult("1Password CLI is ready.");

        public Task<string> SignInToGitHubAsync(bool forClone = false) => Task.FromResult("Signed in to GitHub as tester.");
    }

    /// <summary>When the pane can't start, the work runs in the plain terminal, and the status line says so first when the
    /// TUI is back. The editor and the off switch hand over on purpose, and say nothing of the kind.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Only_a_pane_that_couldnt_start_says_so_when_the_TUI_is_back()
    {
        await using var window = await Open();
        var (on, onRecorded) = await Work(window, "exit 0");
        var (off, offRecorded) = await Work(window, "exit 0", paneOff: true);
        var uninstall = new HandoffRequest(Uninstall: Plan, ConfirmedByPerson: true);
        var start = TerminalPane.Start;
        TerminalPane.Start = (_, _, _, _) => throw new DllNotFoundException("Unable to load shared library 'libporta_pty'");
        try
        {
            await Run(on, uninstall, "Uninstall ripgrep");
        }
        finally
        {
            TerminalPane.Start = start;
        }

        await Run(on, new HandoffRequest(Edit: Edit), "Edit");
        await Run(off, uninstall, "Uninstall ripgrep");

        var host = new HandoffLoop((_, _) => Task.FromResult(0), new Leads(), TextWriter.Null);
        var failed = await host.HandOverAsync(null, onRecorded.HandedOver[0]);
        var editor = await host.HandOverAsync(null, onRecorded.HandedOver[1]);
        var turnedOff = await host.HandOverAsync(null, offRecorded.HandedOver.Single());

        failed.Lead.Should().Be("The pane couldn't start, so this ran in the terminal. Uninstalled ripgrep.");
        failed.OfferRemove.Should().Be("ripgrep", "the rest of what the TUI comes back with is unchanged");
        HandoffLoop.PaneDidntStartNote.Length.Should().BeLessThan(80, "the note fits the status line at 80 columns");
        editor.Lead.Should().Be("Back from the editor.");
        turnedOff.Lead.Should().Be("Uninstalled ripgrep.");
    }

    /// <summary>A fix run through the window's own <see cref="ShellWindow.Work"/>, its stand-in command running
    /// <paramref name="script"/> with the result file as $1, the status line saying <paramref name="before"/> until then.</summary>
    private static async Task<(XamlHost.OpenWindow Window, ShellWindow Shell)> FixInPane(string script, ushort columns = 100, ushort rows = 24,
        string? before = null)
    {
        var window = await XamlHost.Open(new ShellViewModel(StatusRig.Build().Status, () => { }), columns, rows);
        var shell = (ShellWindow)window.Window;
        await XamlHost.Ui(() =>
        {
            shell.Work.Command = (_, result) => ("/bin/sh", ["-c", script, "stand-in", result]);
            shell.Shell!.Status.Message = before;
        });
        await XamlHost.Ui(() => shell.Work.RunAsync(new HandoffRequest(Fix: new HandoffFix("/repo", ["git"])), "Install git", "Installing git")).Unwrap();
        return (window, shell);
    }

    /// <summary>The status line keeps with the pane: what's running, then how it went in ok's green, then, once the pane
    /// is closed, what the command came back with, in the plain colour. Never the message from before it ran.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_status_line_says_what_runs_then_that_it_worked_then_what_it_came_back_with()
    {
        var (window, shell) = await FixInPane("""
            echo working; read -r go
            printf '{"Source":null,"Lead":"Installed git.","OfferRemove":null,"ShowSpec":null,"OpenSettings":false}' > "$1"
            """, before: "Checked 12 items.");   // what the status line said before it ran
        await using var _ = window;

        var screen = await window.WaitFor("Installing git in the pane. ^] stops it.");
        screen.Find("Checked 12 items.").Should().BeNull("the status line says what's running now");
        var colors = await Colors();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));   // let the stand-in finish

        screen = await window.WaitFor("Done, exit 0. ↵ or esc closes the pane.");
        var done = screen.Find("Done, exit 0.")!.Value;
        screen.Fg(done.X, done.Y).Should().Be(colors[Tokens.OkFg], "a command that worked is said in ok's green, as the caption is");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter));   // close the pane
        screen = await window.WaitFor("Installed git.");
        var lead = screen.Find("Installed git.")!.Value;
        screen.Fg(lead.X, lead.Y).Should().Be(colors[Tokens.Neutral400], "what it came back with is plain again");
        screen.Find("Done, exit 0.").Should().BeNull("the pane's line went with the pane");
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_command_that_failed_is_said_in_red_with_its_exit_code_and_the_close_says_it_left_no_result()
    {
        var (window, _) = await FixInPane("echo 'brew: no such formula'; exit 4");
        await using var _w = window;
        var colors = await Colors();

        var screen = await window.WaitFor("Failed, exit 4. ↵ or esc closes the pane.");
        var failed = screen.Find("Failed, exit 4.")!.Value;
        screen.Fg(failed.X, failed.Y).Should().Be(colors[Tokens.MissingFg], "a failure is said in missing's red, as the caption is");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        screen = await window.WaitFor("It stopped with exit code 4 before saying how it went.");
        screen.Find("Failed, exit 4.").Should().BeNull();
    }

    /// <summary>The running and exit lines fit the status line whole at 80 columns and in the compact layout.</summary>
    [TestMethod]
    [DataRow((ushort)80, (ushort)24)]
    [DataRow((ushort)56, (ushort)20)]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_status_lines_fit_at_80_columns_and_in_the_compact_layout(ushort columns, ushort rows)
    {
        var (window, _) = await FixInPane("read -r go; exit 127", columns, rows);
        await using var _w = window;

        await window.WaitFor(TerminalWork.Running("Installing git"));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor(TerminalWork.Exited(127).Text);
        TerminalWork.Exited(0).Text.Length.Should().BeLessThan(columns - 2);
    }
}
