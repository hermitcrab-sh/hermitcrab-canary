using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Pty;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The terminal pane: a real command in a pseudo-terminal (Porta.Pty) drawn from XTerm.NET's buffer by Consolonia, in the
/// real window. Its output and colours (and a theme changed while it's up), typing and ↵ reaching a program that reads the
/// terminal, keys reaching it raw (Alt, F-keys, Esc), Ctrl+C as SIGINT, a resize, the stop key (asks first; SIGTERM, then
/// SIGKILL), redraws a frame at a time, and its exit code shown.
/// </summary>
[TestClass]
public sealed class TerminalPaneTests
{
    private static async Task<XamlHost.OpenWindow> Open(ushort columns = 100, ushort rows = 24)
    {
        var rig = StatusRig.Build();
        return await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), columns, rows);
    }

    private static Task Run(XamlHost.OpenWindow window, string script) =>
        XamlHost.Ui(() => ((ShellWindow)window.Window).RunInPaneAsync("probe", "/bin/sh", ["-c", script])).Unwrap();

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_commands_output_is_drawn_in_the_themes_colours_and_its_exit_code_shown()
    {
        await using var window = await Open();
        await Run(window, @"printf 'plain \033[31mred\033[0m \033[38;2;120;210;140mrgb\033[0m \033[34mblue\033[0m \033[95mpink\033[0m \033[1;34mbold\033[0m \033[38;5;21mcube\033[0m\n'; exit 3");

        var screen = await window.WaitFor("exited 3");
        var colors = await Colors();
        var line = screen.Find("plain red rgb blue pink bold cube") ?? throw new AssertFailedException(screen.Dump());
        screen.Fg(line.X, line.Y).Should().Be(colors[Tokens.Text]);
        screen.Fg(line.X + 6, line.Y).Should().Be(colors[Tokens.Ansi1], "ANSI red is the theme's Hc.Ansi1");
        screen.Fg(line.X + 10, line.Y).Should().Be(colors[Tokens.Ansi2], "an RGB colour is drawn as the nearest ANSI token");
        screen.Fg(line.X + 14, line.Y).Should().Be(colors[Tokens.Ansi4], "ANSI blue is Hc.Ansi4");
        screen.Fg(line.X + 19, line.Y).Should().Be(colors[Tokens.Ansi13], "SGR 95 is bright magenta, Hc.Ansi13");
        screen.Fg(line.X + 24, line.Y).Should().Be(colors[Tokens.Ansi12], "bold brightens blue to Hc.Ansi12, as xterm does");
        screen.Fg(line.X + 29, line.Y).Should().Be(colors[Tokens.Ansi4], "256-colour 21 (pure blue) is drawn as the nearest token, the blue");
        screen.Find("probe").Should().NotBeNull("the pane is titled with the command");
    }

    /// <summary>The theme's ANSI palette is a real one: 16 different colours, a blue and a magenta of its own rather than
    /// the accent, and each bright colour lighter than its normal one.</summary>
    [TestMethod]
    public void The_theme_has_sixteen_distinct_ansi_colours_with_its_own_blue_and_magenta_and_lighter_brights()
    {
        var ansi = Tokens.Ansi.Select(t => ThemeColors.Of(t) ?? throw new AssertFailedException($"{t} isn't in the theme")).ToList();

        ansi.Should().OnlyHaveUniqueItems();
        ansi[4].Should().NotBe(ThemeColors.Of(Tokens.Accent)!.Value, "blue is its own, not the accent");
        ansi[5].Should().NotBe(ThemeColors.Of(Tokens.Accent)!.Value);
        ansi[4].B.Should().BeGreaterThan(ansi[4].R, "blue is blue").And.BeGreaterThan(ansi[4].G);
        ansi[5].R.Should().BeGreaterThan(ansi[5].G, "magenta has more red and blue than green");
        ansi[5].B.Should().BeGreaterThan(ansi[5].G);
        static int Light((byte R, byte G, byte B) c) => c.R * 299 + c.G * 587 + c.B * 114;
        for (var i = 0; i < 8; i++)
        {
            Light(ansi[i + 8]).Should().BeGreaterThan(Light(ansi[i]), $"bright {i} is lighter than {i}");
        }
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Typing_and_enter_reach_a_program_reading_the_terminal_and_esc_closes_once_it_exits()
    {
        await using var window = await Open();
        // Echo off before the prompt, which is what the typing below waits for.
        await Run(window, "stty -echo; printf 'Password: '; read secret; stty echo; echo; echo \"got [$secret]\"");
        await window.WaitFor("Password:");

        await XamlHost.Ui(() =>
        {
            foreach (var c in "hunter2")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Enter);
        });

        var screen = await window.WaitFor("exited 0");
        screen.Find("got [hunter2]").Should().NotBeNull(screen.Dump());
        screen.Find("Password: hunter2").Should().BeNull("echo was off, as sudo turns it off");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor(s => s.Find("got [hunter2]") is null, "the pane to close");
    }

    /// <summary>A paste arrives as one text input with no keys behind it, and `[` then a letter in one burst looks like a
    /// leaked escape sequence to the shell's filter, which would drop both: in the pane, both reach the program.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_paste_and_a_bracket_typed_with_a_letter_reach_the_program()
    {
        await using var window = await Open();
        await Run(window, "read a; read b; echo \"got [$a] [$b]\"");
        await window.WaitFor("running");

        await XamlHost.Ui(() =>
        {
            window.Console.Paste("pasted words");
            window.Console.Press(Key.Enter);
            foreach (var c in "[a]")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Enter);
        });

        var screen = await window.WaitFor("exited 0");
        screen.Find("got [pasted words] [[a]]").Should().NotBeNull(screen.Dump());
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Ctrl_c_reaches_the_program_as_an_interrupt()
    {
        await using var window = await Open();
        await Run(window, "trap 'echo caught; exit 7' INT; echo ready; while :; do sleep 0.1; done");
        await window.WaitFor("ready");

        await XamlHost.Ui(() => window.Console.Press(Key.C, '\0', RawInputModifiers.Control));

        var screen = await window.WaitFor("exited 7");
        screen.Find("caught").Should().NotBeNull(screen.Dump());
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_resize_reaches_the_program()
    {
        await using var window = await Open(100, 24);
        await Run(window, "echo \"before $(stty size)\"; read x; echo \"after $(stty size)\"");
        var before = await window.WaitFor("before ");

        await window.Resize(80, 30);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));

        var screen = await window.WaitFor("exited 0");
        var sizeBefore = Words(before, "before ");
        var sizeAfter = Words(screen, "after ");
        sizeAfter.Should().NotBe(sizeBefore, screen.Dump());
        // The pty is the cells inside the pane: less the header, command and status rows (3), the pane's top margin
        // (1) and its frame (2) down; less the frame (2) and the surface's margin (2) across.
        sizeAfter.Should().Be($"{30 - 6} {80 - 4}", screen.Dump());
    }

    private static string Words(Screen screen, string label)
    {
        var at = screen.Find(label) ?? throw new AssertFailedException(screen.Dump());
        return screen.Row(at.Y)[(at.X + label.Length)..].Split('│')[0].Trim();
    }

    private static TerminalPane Pane(XamlHost.OpenWindow window) => window.Window.FindControl<TerminalPane>("TerminalPane")!;

    /// <summary>Ctrl+], as Consolonia reports the 0x1d a terminal sends for it: a key with no name, modifiers or symbol
    /// (<see cref="TerminalKeys.IsStop"/>).</summary>
    private static void Stop(TestConsole console) => console.Press(Key.None);

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_stop_key_asks_first_a_no_sends_the_command_nothing_and_a_yes_sends_sigterm()
    {
        await using var window = await Open();
        await Run(window, "trap 'echo got-term; exit 143' TERM; echo ready; read -r line; echo \"line=[$line]\"; while :; do sleep 0.1; done");
        await window.WaitFor("ready");

        await XamlHost.Ui(() => Stop(window.Console));
        await window.WaitFor("stop it? y stops it");
        await XamlHost.Ui(() =>
        {
            window.Console.Type('n');   // keeps it running, and goes no further
            foreach (var c in "ok")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Enter);
        });
        var screen = await window.WaitFor("line=[");
        screen.Find("line=[ok]").Should().NotBeNull("the n answered the question and never reached the command: " + screen.Dump());

        await XamlHost.Ui(() => Stop(window.Console));
        await window.WaitFor("stop it? y stops it");
        await XamlHost.Ui(() => window.Console.Type('y'));

        screen = await window.WaitFor("exited 143");
        screen.Find("got-term").Should().NotBeNull("SIGTERM came first, and the command could clean up");
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_command_that_ignores_sigterm_gets_sigkill_after_the_grace()
    {
        var grace = PtySession.StopGrace;
        PtySession.StopGrace = TimeSpan.FromMilliseconds(300);
        try
        {
            await using var window = await Open();
            await Run(window, "trap '' TERM; echo stubborn; while :; do sleep 0.1; done");
            await window.WaitFor("stubborn");

            await XamlHost.Ui(() => Stop(window.Console));
            await window.WaitFor("stop it?");
            await XamlHost.Ui(() => window.Console.Type('y'));

            await window.WaitFor("exited 137");
            (await XamlHost.Ui(() => Pane(window).ExitCode)).Should().Be(137, "killed by SIGKILL, as a shell reports it");
        }
        finally
        {
            PtySession.StopGrace = grace;
        }
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Keys_reach_the_command_raw_alt_b_a_function_key_and_esc_at_once()
    {
        await using var window = await Open();
        await Run(window, "stty raw -echo; dd bs=1 count=6 2>/dev/null | od -An -c; stty sane");
        await window.WaitFor("running");

        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.B, 'b', RawInputModifiers.Alt);
            window.Console.Press(Key.F1);
            window.Console.Press(Key.Escape, '\u001b');
        });

        var screen = await window.WaitFor("exited 0");
        var bytes = screen.Rows.Select(r => string.Join(' ', r.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            .FirstOrDefault(r => r.Contains("033"));
        bytes.Should().Contain("033 b 033 O P 033", "Alt+b is ESC b, F1 is ESC O P, and Esc arrives at once: " + screen.Dump());
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Chatty_output_is_drawn_a_frame_at_a_time()
    {
        var frame = TerminalSurface.FrameInterval;
        TerminalSurface.FrameInterval = TimeSpan.FromMilliseconds(100);
        try
        {
            await using var window = await Open();
            await Run(window, "i=0; while [ $i -lt 400 ]; do echo \"line $i\"; i=$((i+1)); sleep 0.002; done");
            var surface = await XamlHost.Ui(() => Pane(window).FindControl<TerminalSurface>("Surface")!);
            var before = await XamlHost.Ui(() => surface.Renders);
            var started = DateTime.UtcNow;

            // The session's exit, not the drawn "exited 0": a loaded runner can take longer than WaitFor's 5 s to run
            // the 400 sleeps, and the bound below scales with however long it took.
            var deadline = started + TimeSpan.FromSeconds(15);
            int? code;
            while ((code = await XamlHost.Ui(() => Pane(window).ExitCode)) is null && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            var elapsed = DateTime.UtcNow - started;
            var renders = await XamlHost.Ui(() => surface.Renders) - before;
            code.Should().Be(0, $"the command finishes within 15 s (it took {elapsed.TotalMilliseconds:F0} ms)");
            renders.Should().BeLessThanOrEqualTo((int)(elapsed / TerminalSurface.FrameInterval) + 4,
                $"400 lines over {elapsed.TotalMilliseconds:F0} ms are drawn at most once a frame");
        }
        finally
        {
            TerminalSurface.FrameInterval = frame;
        }
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_theme_changed_while_the_pane_is_up_reaches_its_output()
    {
        await using var window = await Open();
        await Run(window, @"printf 'plain \033[31mred\033[0m\n'; sleep 30");
        var screen = await window.WaitFor("plain red");
        var colors = await Colors();
        var at = screen.Find("plain red")!.Value;
        screen.Fg(at.X + 6, at.Y).Should().Be(colors[Tokens.Ansi1]);

        var original = await XamlHost.Ui(() => Application.Current!.Resources[Tokens.Ansi1]);
        try
        {
            // Another theme's red: here, the theme's own blue brush standing in for it.
            await XamlHost.Ui(() => Application.Current!.Resources[Tokens.Ansi1] = Application.Current.Resources[Tokens.Ansi4]);

            await window.WaitFor(s => s.Find("plain red") is { } p && s.Fg(p.X + 6, p.Y) == colors[Tokens.Ansi4], "the red text in the new colour");
        }
        finally
        {
            await XamlHost.Ui(() => Application.Current!.Resources[Tokens.Ansi1] = original);
            await XamlHost.Ui(() => Pane(window).Close());
        }
    }

    /// <summary>At 80 columns and in the compact layout (under 60) the pane keeps its title, its caption whole (the stop
    /// question is the longest) and its frame.</summary>
    [TestMethod]
    [DataRow((ushort)80, (ushort)24)]
    [DataRow((ushort)56, (ushort)20)]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_pane_fits_at_80_columns_and_in_the_compact_layout(ushort columns, ushort rows)
    {
        await using var window = await Open(columns, rows);
        await XamlHost.Ui(() => ((ShellWindow)window.Window).RunInPaneAsync("Install ripgrep", "/bin/sh",
            ["-c", "echo ready; while :; do sleep 0.1; done"])).Unwrap();
        var screen = await window.WaitFor("ready");
        Console.WriteLine(screen.Dump());
        screen.Find("Install ripgrep").Should().NotBeNull(screen.Dump());
        screen.Find("running").Should().NotBeNull(screen.Dump());
        screen.Find("^] stop").Should().NotBeNull(screen.Dump());

        await XamlHost.Ui(() => Stop(window.Console));
        screen = await window.WaitFor("y stops it");
        Console.WriteLine(screen.Dump());
        screen.Find("stop it? y stops it · any other key keeps it running").Should().NotBeNull("the question is whole: " + screen.Dump());

        await XamlHost.Ui(() => window.Console.Type('y'));
        screen = await window.WaitFor("exited");
        Console.WriteLine(screen.Dump());
        screen.Rows.Should().Contain(r => r.TrimEnd().EndsWith('┐'), "the frame is drawn: " + screen.Dump());
    }

    /// <summary>While the pseudo-terminal is starting, esc and ↵ go nowhere: closing then would leave the command (an
    /// uninstall waiting on sudo, say) to start in a hidden pane nobody can answer.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Keys_while_the_pane_starts_dont_close_it_and_leave_the_command_unseen()
    {
        var start = TerminalPane.Start;
        TerminalPane.Start = async (app, args, cols, rows) =>
        {
            await Task.Delay(600);
            return await PtySession.StartAsync(app, args, cols, rows);
        };
        try
        {
            await using var window = await Open();
            var running = XamlHost.Ui(() => ((ShellWindow)window.Window).RunInPaneAsync("probe", "/bin/sh", ["-c", "echo started; sleep 30"])).Unwrap();
            await window.WaitFor("starting");

            await XamlHost.Ui(() =>
            {
                window.Console.Press(Key.Escape, '\u001b');
                window.Console.Press(Key.Enter);
            });
            await running;

            var screen = await window.WaitFor("started");
            screen.Find("running").Should().NotBeNull("the pane stayed up and the command runs in it: " + screen.Dump());
            await XamlHost.Ui(() => Pane(window).Close());
        }
        finally
        {
            TerminalPane.Start = start;
        }
    }

    /// <summary>A command that asks for bracketed paste (CSI ? 2004 h, as shells and editors do) gets a paste wrapped in
    /// ESC [ 200 ~ and ESC [ 201 ~, so it can tell pasted text from typing; one that doesn't gets the text as it is.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_paste_is_bracketed_when_the_command_asked_for_bracketed_paste()
    {
        await using var window = await Open();
        await Run(window, "printf '\\033[?2004h'; stty raw -echo; dd bs=1 count=15 2>/dev/null | od -An -c; stty sane");
        await window.WaitFor("running");

        await XamlHost.Ui(() => window.Console.Paste("abc"));

        var screen = await window.WaitFor("exited 0");
        var bytes = string.Join(' ', screen.Rows.Where(r => r.Contains("033")).SelectMany(r => r.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        bytes.Should().Contain("033 [ 2 0 0 ~ a b c 033 [ 2 0 1 ~", "the paste arrives bracketed: " + screen.Dump());
    }

    /// <summary>A stop ends everything the command started, not only the command: a child that ignores SIGTERM, still
    /// running after the command itself has exited, gets SIGKILL with the rest after the grace.</summary>
    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_stop_kills_a_child_that_ignored_sigterm_after_the_command_exited()
    {
        var grace = PtySession.StopGrace;
        PtySession.StopGrace = TimeSpan.FromMilliseconds(500);
        var pid = 0;
        try
        {
            await using var window = await Open();
            // The child ignores SIGHUP too, as a nohup'd one does: otherwise the hangup the command's exit sends its group
            // would end it anyway, and the test couldn't tell whether the stop waited for the group.
            await Run(window, "trap 'exit 143' TERM; (trap '' TERM HUP; while :; do sleep 0.1; done) & echo \"child=$!\"; wait");
            var screen = await window.WaitFor("child=");
            var at = screen.Find("child=")!.Value;
            pid = int.Parse(new string(screen.Row(at.Y)[(at.X + 6)..].TakeWhile(char.IsDigit).ToArray()));

            await XamlHost.Ui(() => Stop(window.Console));
            await window.WaitFor("stop it?");
            await XamlHost.Ui(() => window.Console.Type('y'));

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
            while (Alive(pid) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            Alive(pid).Should().BeFalse($"the child {pid}, which ignored SIGTERM, was killed with the rest of the group");
            await XamlHost.Ui(() => Pane(window).Close());
        }
        finally
        {
            PtySession.StopGrace = grace;
            // A failed run mustn't leave a child that ignores TERM and HUP looping on the machine.
            if (pid > 0 && Alive(pid))
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById(pid);
                    process.Kill();
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                }
            }
        }

        static bool Alive(int pid)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
