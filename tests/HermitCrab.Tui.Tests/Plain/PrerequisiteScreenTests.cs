using System.Text.RegularExpressions;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Plain;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Tests.Plain;

/// <summary>
/// The prerequisite step in the plain terminal, drawn into a <see cref="StringWriter"/> as a terminal of a given look,
/// through the real <see cref="SetupRun"/> with scripted installers: the banner, the checklist, the live line, the log,
/// the failure tail, and what it draws without colour, without Unicode, without a terminal and on a narrow one.
/// </summary>
[TestClass]
public sealed partial class PrerequisiteScreenTests
{
    /// <summary>A clean Mac whose Homebrew installer prints <paramref name="installerLines"/> lines, then exits
    /// <paramref name="installerExit"/>; brew install chezmoi prints two.</summary>
    private static FakeTransport CleanMac(int installerLines = 3, int installerExit = 0)
    {
        bool brew = false, chezmoi = false;
        var said = string.Join('\n', Enumerable.Range(1, installerLines).Select(i => $"==> installer line {i}")) + "\n";
        return new FakeTransport()
            .Expect("sudo", ["-v"], Results.Ok())
            .Expect(c => c.Executable == "/bin/bash" && c.Arguments[^1].Contains("install.sh"),
                _ => { brew = installerExit == 0; return installerExit == 0 ? Results.Ok(said) : Results.Fail("", installerExit, said); })
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew" && c.Arguments.SequenceEqual(["install", "chezmoi"]),
                _ => { chezmoi = true; return Results.Ok("==> Fetching chezmoi\n==> Pouring chezmoi--2.73.3.arm64_tahoe.bottle.tar.gz\n"); })
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew" && c.Arguments[0] == "--version", _ => brew ? Results.Ok("Homebrew 4.6.0\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew" && c.Arguments[0] == "--prefix", _ => brew ? Results.Ok("/opt/homebrew\n") : Results.NotStarted())
            .Expect("xcode-select", ["-p"], _ => brew ? Results.Ok("/Library/Developer/CommandLineTools\n") : Results.Fail("xcode-select: error", 2))
            .Expect("git", ["--version"], _ => brew ? Results.Ok("git version 2.50.1 (Apple Git-155)\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/chezmoi" && c.Arguments[0] == "--version", _ => chezmoi ? Results.Ok("chezmoi version v2.73.3\n") : Results.NotStarted())
            .Expect(c => c.Executable == "/bin/sh" && c.Arguments[1].Contains("test -w"), Results.Ok())
            .Expect(c => c.Executable is "brew" or "chezmoi", Results.NotStarted())   // the installer doesn't put them on this PATH
            .Expect(c => c.Arguments is ["--version"] or ["--prefix"] or ["-s"], Results.NotStarted());
    }

    private sealed class Host(PrerequisiteScreen screen, TextWriter terminal) : ISetupHost
    {
        public List<string> Asked { get; } = [];

        public void Say(string text) => terminal.WriteLine(text);

        public bool Confirm(string question)
        {
            Asked.Add(question);
            terminal.WriteLine($"{question} [y/N] y");
            return true;
        }

        public string? Choose(string question, IReadOnlyList<string> choices) => null;

        public string? Path { get; set; } = "/usr/bin:/bin";

        public bool HasTerminal => true;

        public IPrerequisiteView PrerequisiteView => screen;
    }

    /// <summary>A clock that moves on a fifth of a second each time it's read, so every line of output is past the
    /// screen's redraw interval.</summary>
    private sealed class Stepping : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 4, 10, 15, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now += TimeSpan.FromMilliseconds(200);
    }

    private sealed record Run(string Screen, string Log, bool Ready, List<string> Asked, FakeTransport Transport);

    private static async Task<Run> SetUp(TerminalLook look, FakeTransport? transport = null, TargetOs os = TargetOs.MacOS)
    {
        transport ??= CleanMac();
        var terminal = new StringWriter();
        var log = new StringWriter();
        using var screen = new PrerequisiteScreen(terminal, look, os, "0.1.0",
            () => new SetupLog(log, "~/Library/Logs/hermitcrab/setup-20261204-101500.log"), "Next, HermitCrab opens.", time: new Stepping(), ticking: false);
        var host = new Host(screen, terminal);

        var ready = await new SetupRun(transport, host).PrerequisitesAsync(yes: false);

        return new Run(terminal.ToString(), log.ToString(), ready, host.Asked, transport);
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Escapes();

    // Every frame the screen drew, one after another: escapes dropped, nothing drawn over. For what was ever on screen.
    private static string Plain(string screen) => Escapes().Replace(screen, "").Replace("\r", "");

    private static IEnumerable<string> Lines(string screen) => Plain(screen).Split('\n');

    [GeneratedRegex(@"\x1B\[([0-9;?]*)([A-Za-z])")]
    private static partial Regex Csi();

    /// <summary>What the terminal shows once it's all drawn: a small terminal that moves its cursor and erases as the
    /// screen asks (carriage return, line feed, cursor up, erase to the end of the line or the screen; colours ignored),
    /// so a redraw that missed its place leaves its stale lines here, where <see cref="Plain"/> can't see them.</summary>
    private static List<string> Shown(string screen)
    {
        var rows = new List<System.Text.StringBuilder> { new() };
        int row = 0, col = 0;
        for (var i = 0; i < screen.Length; i++)
        {
            if (screen[i] == '\e' && Csi().Match(screen, i) is { Success: true } csi && csi.Index == i)
            {
                var n = int.TryParse(csi.Groups[1].Value, out var count) ? count : 1;
                switch (csi.Groups[2].Value)
                {
                    case "A":
                        row = Math.Max(0, row - n);
                        break;
                    case "K":
                        rows[row].Length = Math.Min(rows[row].Length, col);
                        break;
                    case "J":
                        rows[row].Length = Math.Min(rows[row].Length, col);
                        rows.RemoveRange(row + 1, rows.Count - row - 1);
                        break;
                }

                i += csi.Length - 1;
                continue;
            }

            switch (screen[i])
            {
                case '\r':
                    col = 0;
                    break;
                case '\n':
                    // A terminal's output processing (onlcr) makes it a new line at the left.
                    row++;
                    col = 0;
                    while (rows.Count <= row)
                    {
                        rows.Add(new());
                    }

                    break;
                default:
                    var line = rows[row];
                    if (line.Length <= col)
                    {
                        line.Append(' ', col - line.Length).Append(screen[i]);
                    }
                    else
                    {
                        line[col] = screen[i];
                    }

                    col++;
                    break;
            }
        }

        return [.. rows.Select(r => r.ToString().TrimEnd())];
    }

    [TestMethod]
    public void The_little_terminal_draws_over_what_the_cursor_goes_back_to()
    {
        Shown("one\ntwo\nthree\n\r\e[2Atwo again\e[K\n\e[J").Should().Equal("one", "two again", "");
    }

    [TestMethod]
    public void The_banner_is_a_crab_beside_the_name_the_version_and_a_welcome_in_at_most_five_lines()
    {
        var lines = Banner.Lines(TerminalLook.Fixed(100), "0.1.0", TargetOs.MacOS);

        lines.Count.Should().BeLessThanOrEqualTo(5);
        lines[0].Should().Contain(@"(\/)", "claws on top");
        lines[1].Should().EndWith("HermitCrab 0.1.0");
        lines[2].Should().EndWith("Let's get this Mac set up.");
        lines[1].IndexOf("HermitCrab", StringComparison.Ordinal).Should().Be(lines[2].IndexOf("Let's", StringComparison.Ordinal), "the words line up beside the crab");
        Banner.Welcome(TargetOs.Windows).Should().Be("Let's get this PC set up.");
    }

    [TestMethod]
    public void Without_unicode_the_crab_is_ascii_and_on_a_narrow_terminal_the_words_stand_alone()
    {
        Banner.Lines(TerminalLook.Fixed(100, unicode: false), "0.1.0", TargetOs.MacOS)
            .Should().OnlyContain(l => l.All(c => c < 128));
        Banner.Lines(TerminalLook.Fixed(30), "0.1.0", TargetOs.MacOS)
            .Should().Equal("HermitCrab 0.1.0", "Let's get this Mac set up.");
    }

    [TestMethod]
    public async Task Before_anything_installs_the_checklist_says_what_and_why_and_the_question_says_the_password_comes_once()
    {
        var run = await SetUp(TerminalLook.Fixed(100));

        var lines = Lines(run.Screen).ToList();
        var plan = lines.SkipWhile(l => !l.StartsWith("What HermitCrab needs first", StringComparison.Ordinal)).Skip(1).Take(3).ToList();
        plan.Should().Equal(
            "  ○ Homebrew  to install           installs your apps and command-line tools",
            "  ○ git       comes with Homebrew  fetches your setup repo",
            "  ○ chezmoi   to install           applies your dotfiles and setup scripts");
        run.Asked.Should().Equal("Install Homebrew, git and chezmoi now? Your Mac will ask for your password once.");
    }

    /// <summary>sudo asks with the terminal; everything after it is collected, so the installers' own output never
    /// reaches the screen, only their latest line while each runs, and all of it reaches the log.</summary>
    [TestMethod]
    public async Task Sudo_gets_the_terminal_and_the_installers_output_goes_to_the_log_not_the_screen()
    {
        var run = await SetUp(TerminalLook.Fixed(100), CleanMac(installerLines: 40));

        var sudo = run.Transport.Calls.Single(c => c.Executable == "sudo" && c.Arguments is ["-v"]);
        sudo.Interactive.Should().BeTrue();
        var installer = run.Transport.Calls.Single(c => c.Executable == "/bin/bash" && c.Arguments[^1].Contains("install.sh"));
        installer.Interactive.Should().BeFalse();
        installer.OnOutputLine.Should().NotBeNull();
        installer.Environment.Should().Contain("NONINTERACTIVE", "1");

        Plain(run.Screen).Should().Contain("To install Homebrew, sudo asks for your password once:");
        Plain(run.Screen).IndexOf("sudo asks", StringComparison.Ordinal).Should().BeLessThan(Plain(run.Screen).IndexOf("installing", StringComparison.Ordinal),
            "the prompt comes before the checklist is drawn under it");
        run.Log.Should().Contain("==> installer line 1\n").And.Contain("==> installer line 40\n").And.Contain("== ").And.Contain("Homebrew: sudo -v");
        Lines(run.Screen).Where(l => l.Contains("installer line", StringComparison.Ordinal)).Should()
            .OnlyContain(l => l.StartsWith("      ==> ", StringComparison.Ordinal), "an installer's line is only ever the live line, drawn over by the next");
    }

    [TestMethod]
    public void An_interactive_cask_shows_its_command_without_promising_a_sudo_prompt()
    {
        var terminal = new StringWriter();
        using var screen = new PrerequisiteScreen(terminal, TerminalLook.Fixed(100), TargetOs.MacOS, "0.1.0",
            () => null, null, ticking: false);
        var install = new InstallCommand("brew install --cask 1password", ["brew"], ["install", "--cask", "1password"]) { UsesTerminal = true };
        var app = new Prerequisite("1Password", PrerequisiteState.Missing, "Through Homebrew.", [install]);
        screen.Plan("Set up 1Password", new PrerequisitePlan([app]));
        screen.Starting(app, install);

        Plain(terminal.ToString()).Should().Contain(install.Shown).And.NotContain("sudo asks");
    }

    [TestMethod]
    public async Task It_finishes_with_every_prerequisite_ready_and_what_happens_next()
    {
        var run = await SetUp(TerminalLook.Fixed(100));

        run.Ready.Should().BeTrue();
        var shown = Shown(run.Screen);
        var end = shown.SkipWhile(l => !l.StartsWith("  To install Homebrew", StringComparison.Ordinal)).Skip(1).ToList();
        end.Should().StartWith([
            "  ✓ Homebrew  installed",
            "  ✓ git       installed",
            "  ✓ chezmoi   installed",
            "",
            "  All set: Homebrew, git and chezmoi are ready.",
            "  Next, HermitCrab opens.",
            "  The installers' output is in ~/Library/Logs/hermitcrab/setup-20261204-101500.log",
        ], "every redraw landed on the one before, so the checklist is on screen once, with no live line left under it");
    }

    /// <summary>The block is drawn over itself: each redraw goes up as many lines as the last one drew, so nothing
    /// scrolls away, and a line too long for the terminal is cut rather than wrapped.</summary>
    [TestMethod]
    public async Task While_installing_the_checklist_is_redrawn_in_place_with_a_live_line()
    {
        var run = await SetUp(TerminalLook.Fixed(50));

        run.Screen.Should().Contain("\e[5A", "three rows, the live line and the log's path");
        Plain(run.Screen).Should().Contain("      ==> Pouring chezmoi--2.73.3.arm64_tahoe.bo…\n",
            "the latest line, cut to the terminal's width");
        Lines(run.Screen).Where(l => !l.StartsWith("Install ", StringComparison.Ordinal) && !l.StartsWith("  The installers' output", StringComparison.Ordinal)).Should()
            .OnlyContain(l => l.Length <= 49, "a line that wrapped would throw the redraw out (the question is the host's, above it; the log's path is printed whole, after the last redraw)");
        Shown(run.Screen).Should().ContainSingle(l => l.StartsWith("  ✓ chezmoi", StringComparison.Ordinal), "nothing wrapped, so the redraws stayed in place");
    }

    [TestMethod]
    public async Task A_failed_install_shows_its_last_fifteen_lines_and_where_the_rest_is()
    {
        var run = await SetUp(TerminalLook.Fixed(200), CleanMac(installerLines: 40, installerExit: 1));

        run.Ready.Should().BeFalse();
        var text = Plain(run.Screen);
        Shown(run.Screen).SkipWhile(l => !l.StartsWith("  To install Homebrew", StringComparison.Ordinal)).Skip(1).Take(4).Should()
            .Equal("  ✗ Homebrew  failed", "  ✗ git       failed", "  ✗ chezmoi   failed", "");
        text.Should().Contain($"  Homebrew didn't install: `{Prerequisites.HomebrewInstaller}` failed: ==> installer line 40");
        var tail = Lines(run.Screen).Where(l => l.StartsWith("  │ ", StringComparison.Ordinal)).ToList();
        tail.Should().Equal(Enumerable.Range(26, 15).Select(i => $"  │ ==> installer line {i}"));
        text.Should().Contain("  git didn't install: it comes with Homebrew, which didn't install.\n")
            .And.Contain("  chezmoi didn't install: it installs through Homebrew, which didn't install.\n");
        text.Should().Contain("Everything the installers said is in ~/Library/Logs/hermitcrab/setup-20261204-101500.log");
        text.Should().NotContain("All set");
        run.Log.Should().Contain("==> installer line 1\n", "the log has all of it");
    }

    /// <summary>A Windows with WinGet, git and chezmoi and WinGet's configuration off. <c>winget configure --enable</c>
    /// ends with E_ABORT, as it can; it turns the feature on when <paramref name="turnsOn"/>.</summary>
    private static FakeTransport WindowsWithConfigureOff(bool turnsOn)
    {
        var on = false;
        var transport = new FakeTransport
        {
            Target = new TargetInfo(TargetOs.Windows, "Windows 11", "x64", "winbox", "tester", @"C:\Users\tester", SessionKind.Desktop, "Fake."),
        };
        return transport
            .Expect("winget", ["configure", "list"], _ => on ? Results.Ok() : Results.Fail("Extended features are not enabled.", Prerequisites.WingetPackageIsStub))
            .Expect("winget", ["configure", "--enable"], _ => { on = turnsOn; return Results.Fail("Operation aborted", unchecked((int)0x80004004)); })
            .Expect(c => c.Arguments is ["--version"], Results.Ok("1.0\n"))
            .Expect("powershell", [], Results.Ok(@"C:\Windows" + "\n"));
    }

    [TestMethod]
    public async Task Winget_configure_is_turned_on_not_installed()
    {
        var run = await SetUp(TerminalLook.Fixed(100), WindowsWithConfigureOff(turnsOn: true), TargetOs.Windows);

        run.Ready.Should().BeTrue();
        run.Asked.Should().Equal("Turn on WinGet configure now? Turning on WinGet configure can take several minutes.");
        Lines(run.Screen).Should().Contain(l => l.Contains("○ WinGet configure") && l.Contains("to turn on") && l.EndsWith("checks and installs your WinGet packages", StringComparison.Ordinal));
        Shown(run.Screen).Should().Contain(l => l.StartsWith("  ✓ WinGet configure", StringComparison.Ordinal) && l.EndsWith("turned on", StringComparison.Ordinal));
        Plain(run.Screen).Should().NotContain("WinGet configure didn't", "E_ABORT with the feature on is a success");
    }

    [TestMethod]
    public async Task Winget_configure_that_stays_off_says_so_and_setup_goes_on()
    {
        var run = await SetUp(TerminalLook.Fixed(200), WindowsWithConfigureOff(turnsOn: false), TargetOs.Windows);

        run.Ready.Should().BeTrue("git and chezmoi are here");
        Plain(run.Screen).Should().Contain("  WinGet configure didn't turn on: `winget configure --enable` ended with: Operation aborted, and it still isn't on.");
    }

    [TestMethod]
    public async Task Without_a_terminal_there_are_no_escapes_or_redraws_just_a_line_for_each_change()
    {
        var run = await SetUp(TerminalLook.Fixed(100, live: false));

        run.Screen.Should().NotContain("\e").And.NotContain("\r");
        run.Screen.Should().Contain("  Installing Homebrew…\n").And.Contain("  Installing chezmoi…\n");
        run.Screen.Should().Contain("  ✓ chezmoi   installed\n").And.NotContain("Pouring", "there's no live line");
    }

    [TestMethod]
    public async Task With_colour_each_mark_is_its_tokens_colour_and_with_no_color_there_is_none()
    {
        var coloured = await SetUp(TerminalLook.Fixed(100, colors: ColorDepth.TrueColor));
        var (r, g, b) = ThemeColors.Of(Tokens.OkFg)!.Value;
        coloured.Screen.Should().Contain($"\e[38;2;{r};{g};{b}m  ✓ ");

        var palette = await SetUp(TerminalLook.Fixed(100, colors: ColorDepth.Palette256));
        palette.Screen.Should().Contain($"\e[38;5;{TerminalLook.Palette(r, g, b)}m  ✓ ");

        var look = TerminalLook.Detect(v => v switch { "NO_COLOR" => "1", "TERM" => "xterm-256color", "LANG" => "en_US.UTF-8", _ => null },
            outputIsTerminal: true, windows: false, utf8CodePage: false, () => 100);
        var plain = await SetUp(look);
        plain.Screen.Should().NotContain("\e[38").And.NotContain("\e[1m");
        plain.Screen.Should().Contain("\e[5A", "NO_COLOR turns colour off, not the redraw");
    }

    /// <summary>Found by Riley: the plain terminal's background is the user's, white in Terminal.app's default profile,
    /// where Nocturne's near-white text would all but vanish. Text keeps the terminal's own colour.</summary>
    [TestMethod]
    public void Text_keeps_the_terminals_own_colour_and_only_marks_and_states_take_the_themes()
    {
        var look = TerminalLook.Fixed(100, colors: ColorDepth.TrueColor);

        look.Paint(Tokens.Text, "HermitCrab", bold: true).Should().Be("\e[1mHermitCrab\e[0m");
        look.Paint(Tokens.Neutral300, "Let's get this Mac set up.").Should().Be("Let's get this Mac set up.");
        look.Paint(Tokens.Neutral500, "the log").Should().Be("\e[2mthe log\e[0m", "the dimmer neutrals are dim, not grey");
        look.Paint(Tokens.MissingFg, "failed").Should().StartWith("\e[38;2;");
        look.Paint(Tokens.Brand, "(\\/)").Should().StartWith("\e[38;2;");
    }

    [TestMethod]
    public async Task Without_unicode_the_marks_are_ascii()
    {
        var run = await SetUp(TerminalLook.Fixed(100, unicode: false));

        Plain(run.Screen).Should().Contain("  + chezmoi   installed").And.Contain("  - git       comes with Homebrew");
        Plain(run.Screen).Where(c => c > 127).Should().BeEmpty();
        Plain(run.Screen).Where(c => char.IsControl(c) && c != '\n').Should().BeEmpty("a tab would push the row right");
    }

    [TestMethod]
    public void Without_unicode_the_crab_is_ascii()
    {
        Banner.Lines(TerminalLook.Fixed(100, unicode: false), "0.2.0", TargetOs.Windows)
            .SelectMany(l => l).Should().OnlyContain(c => c >= ' ' && c < 127);
    }

    /// <summary>Homebrew for a Linux Brewfile is offered after the repo step, so what came next then has already come.</summary>
    [TestMethod]
    public void What_happens_next_is_said_after_the_first_plan_only()
    {
        var terminal = new StringWriter();
        using var screen = new PrerequisiteScreen(terminal, TerminalLook.Fixed(100, live: false), TargetOs.Linux, "0.1.0", () => null,
            "Next, setup sets up your spec repo.", banner: false, ticking: false);
        var here = new PrerequisitePlan([new Prerequisite(Prerequisites.Git, PrerequisiteState.Present, "git version 2.47.2", [])]);

        foreach (var title in new[] { "What HermitCrab needs first", "Homebrew, for the Brewfile's Linux packages" })
        {
            screen.Plan(title, here);
            screen.Finished(here, new PrerequisiteOutcome(here, [], null));
        }

        terminal.ToString().Split("Next, setup").Length.Should().Be(2, "it's said once");
    }

    [TestMethod]
    public void The_terminal_look_is_read_from_the_environment()
    {
        static TerminalLook Look(bool terminal, params (string, string)[] env) =>
            TerminalLook.Detect(v => env.FirstOrDefault(e => e.Item1 == v).Item2, terminal, windows: false, utf8CodePage: false, () => 0);

        Look(true, ("TERM", "xterm-256color"), ("LANG", "en_US.UTF-8")).Should().Match<TerminalLook>(l => l.Live && l.Colors == ColorDepth.Palette256 && l.Unicode);
        Look(true, ("TERM", "xterm-256color"), ("COLORTERM", "truecolor")).Colors.Should().Be(ColorDepth.TrueColor);
        Look(true, ("TERM", "xterm-256color"), ("LANG", "C")).Unicode.Should().BeFalse();
        Look(true, ("TERM", "xterm"), ("LC_ALL", "C"), ("LANG", "en_US.UTF-8")).Unicode.Should().BeFalse("LC_ALL comes first");
        Look(true, ("TERM", "dumb")).Should().Match<TerminalLook>(l => !l.Live && l.Colors == ColorDepth.None);
        Look(false, ("TERM", "xterm-256color")).Should().Match<TerminalLook>(l => !l.Live && l.Colors == ColorDepth.None);
        Look(true, ("TERM", "xterm-256color"), ("NO_COLOR", "")).Colors.Should().Be(ColorDepth.Palette256, "an empty NO_COLOR doesn't count");
        Look(true, ("TERM", "xterm")).Should().Match<TerminalLook>(l => l.Live && l.Colors == ColorDepth.None, "a TERM that doesn't say 256 colours gets none, and still the redraw");
        Look(true, ("TERM", "linux"), ("COLORTERM", "truecolor")).Colors.Should().Be(ColorDepth.TrueColor);
        TerminalLook.Detect(v => v == "WT_SESSION" ? "1" : null, true, windows: true, utf8CodePage: false, () => 0).Colors.Should().Be(ColorDepth.TrueColor, "Windows Terminal sets no TERM");
        Look(true).Width().Should().Be(80, "a terminal that can't say its width");
    }

    /// <summary>Windows PowerShell in Windows Terminal starts on code page 437, where ✓ best-fits to √ and ○ to a tab:
    /// Windows Terminal alone doesn't make the marks Unicode, the code page in effect does.</summary>
    [TestMethod]
    public void On_windows_unicode_is_the_code_page_in_effect()
    {
        static TerminalLook Look(bool utf8CodePage, params (string, string)[] env) =>
            TerminalLook.Detect(v => env.FirstOrDefault(e => e.Item1 == v).Item2, true, windows: true, utf8CodePage, () => 0);

        Look(utf8CodePage: false, ("WT_SESSION", "1")).Should().Match<TerminalLook>(l => !l.Unicode && l.Live && l.Colors == ColorDepth.TrueColor,
            "Windows Terminal still takes the escapes and the colour, on any code page");
        Look(utf8CodePage: true, ("WT_SESSION", "1")).Unicode.Should().BeTrue();
        Look(utf8CodePage: true).Unicode.Should().BeTrue("the console host shows UTF-8 too");
        Look(utf8CodePage: false).Unicode.Should().BeFalse();
        Look(utf8CodePage: false, ("LANG", "en_US.UTF-8")).Unicode.Should().BeFalse("on Windows the locale doesn't say what the console encodes");
    }

    [TestMethod]
    public void An_installers_line_is_read_as_its_terminal_would_have_drawn_it()
    {
        PrerequisiteScreen.Clean("\e[1;34m==>\e[0m \e[1mDownloading\e[0m").Should().Be("==> Downloading");
        PrerequisiteScreen.Clean("#        12.5%\r##########   60.0%\r").Should().Be("##########   60.0%");
        PrerequisiteScreen.Clean("\t\a").Should().BeEmpty();
    }

    [TestMethod]
    public void Theme_colours_map_to_the_nearest_of_the_256()
    {
        TerminalLook.Palette(0, 0, 0).Should().Be(16);
        TerminalLook.Palette(255, 255, 255).Should().Be(231);
        TerminalLook.Palette(255, 0, 0).Should().Be(196);
        TerminalLook.Palette(128, 128, 128).Should().Be(244);
    }

    /// <summary>The log's path is the line a person copies, so it's never cut, however narrow the terminal.</summary>
    [TestMethod]
    public async Task The_log_path_at_the_end_is_whole_on_a_narrow_terminal()
    {
        var run = await SetUp(TerminalLook.Fixed(40));

        Plain(run.Screen).Should().Contain("  The installers' output is in ~/Library/Logs/hermitcrab/setup-20261204-101500.log\n");
    }

    [TestMethod]
    public async Task On_a_terminal_narrower_than_a_row_each_row_is_cut_to_it()
    {
        var run = await SetUp(TerminalLook.Fixed(12));

        var shown = Shown(run.Screen);
        shown.Skip(shown.FindLastIndex(l => l.Contains("Homebr", StringComparison.Ordinal))).Take(3)
            .Should().Equal("  ✓ Homebr…", "  ✓ git   …", "  ✓ chezmo…");
    }

    [TestMethod]
    public void Two_runs_in_the_same_second_get_a_log_each()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hermitcrab-logs-{Guid.NewGuid():N}");
        var now = new DateTimeOffset(2026, 12, 4, 10, 15, 0, TimeSpan.Zero);
        try
        {
            using var first = SetupLog.Open(folder, "/nowhere", TargetOs.MacOS, now)!;
            using var second = SetupLog.Open(folder, "/nowhere", TargetOs.MacOS, now)!;
            first.Writer.Write("first");

            second.Path.Should().NotBe(first.Path).And.EndWith("-2.log");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void The_log_folder_is_each_oss_own_place_for_logs()
    {
        SetupLog.Folder(TargetOs.MacOS, _ => null, "/Users/me").Should().Be("/Users/me/Library/Logs/hermitcrab");
        SetupLog.Folder(TargetOs.Linux, _ => null, "/home/me").Should().Be("/home/me/.local/state/hermitcrab/logs");
        SetupLog.Shown("/Users/me/Library/Logs/hermitcrab/setup-1.log", "/Users/me", TargetOs.MacOS).Should().Be("~/Library/Logs/hermitcrab/setup-1.log");
    }
}
