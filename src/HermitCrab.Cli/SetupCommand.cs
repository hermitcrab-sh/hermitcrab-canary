using System.Runtime.InteropServices;
using HermitCrab.Engine;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Plain;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile] [--overwrite-local-changes] [--1password]</c>: a clean machine to set
/// up, in this terminal, with no TUI (<see cref="SetupRun"/>). Also what the TUI's host runs before the TUI starts and
/// when the TUI hands the terminal over to set the machine up.
/// </summary>
internal static class SetupCommand
{
    public static async Task<int> RunAsync(ITransport transport, IReadOnlyList<string> args)
    {
        if (Parse(args) is not { } options)
        {
            return 2;
        }

        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: true, next: "Next, setup sets up your spec repo.");
        host.Screen.ShowBanner();
        return await new SetupRun(transport, host).RunAsync(options);
    }

    /// <summary>Before the TUI: install what's missing of HermitCrab's own prerequisites, in this terminal where their
    /// installers can ask for a password, then, on a machine with no spec repo yet (at <paramref name="source"/>, or
    /// chezmoi's), ask whether to keep the setup on GitHub and sign in, until the person is signed in or says no. Says
    /// nothing when everything is there and nothing is asked. Otherwise waits for ↵ once it's done, so how it went, and
    /// what went wrong, is read before the TUI covers it.</summary>
    public static async Task BeforeTuiAsync(ITransport transport, string? source = null)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: true, next: "Next, HermitCrab opens and walks you through your first run.");
        var run = new SetupRun(transport, host);
        var ready = await run.PrerequisitesAsync(yes: false);
        if (ready)
        {
            await run.GitHubAsync(source, yes: false);
        }

        if (host.Said || host.Screen.ShowedAnything)
        {
            host.Pause(ready ? "Press ↵ to open HermitCrab." : "Press ↵ to open HermitCrab anyway.");
        }
    }

    /// <summary>What the guide's save step, or the welcome screen after a clone failed (<paramref name="forClone"/>), handed
    /// the terminal over for: install the GitHub CLI if it isn't here, asking first, and sign in with it. Returns what the
    /// screen it goes back to says first, and whether it's signed in.</summary>
    public static async Task<(string Lead, bool SignedIn)> SignInForTuiAsync(ITransport transport, bool waitForEnter = true, bool forClone = false)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        var account = await new SetupRun(transport, host).SignInToGitHubAsync(firstRun: false);
        if (waitForEnter)
        {
            host.Pause("Press ↵ to go back to HermitCrab.");
        }

        return account.Login is { } login
            ? ($"Signed in to GitHub as {login}.", true)
            : (forClone ? "Not signed in to GitHub." : "Not signed in to GitHub. Paste a URL instead, or tab to try again.", false);
    }

    /// <summary>What the TUI handed the terminal over for: set the machine up from the repo at <paramref name="source"/>,
    /// asking before applying, then wait for ↵ (<paramref name="waitForEnter"/>: in the TUI's terminal pane, the pane itself
    /// waits). Returns what the status screen should say first, and whether everything was set up.</summary>
    public static async Task<(string Lead, bool Done)> SetUpForTuiAsync(ITransport transport, string source, bool waitForEnter = true)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        Console.WriteLine();
        var run = new SetupRun(transport, host);
        var code = await run.MachineAsync(source, new SetupOptions(Source: source));
        if (waitForEnter)
        {
            host.Pause("Press ↵ to go back to HermitCrab.");
        }

        var lead = run.Outcome?.Summary ?? (run.CleanupSummary is not null || code == SetupRun.Done
            ? "Nothing to set up." : "Setup stopped before applying anything.");
        return (run.CleanupSummary is { } cleanup ? $"{lead} {cleanup}" : lead, code == SetupRun.Done);
    }

    public static async Task<bool> OnePasswordAsync(ITransport transport, bool waitForEnter, string? source = null, string? profile = null)
    {
        var target = await transport.DescribeAsync();
        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        var run = new SetupRun(transport, host);
        var ready = source is null ? await run.SetUpOnePasswordAsync() : await run.ResumeAfterOnePasswordAsync(source, profile);
        if (waitForEnter && (!ready || host.Asked))
        {
            host.Pause("Press ↵ to return to HermitCrab.");
        }

        return ready;
    }

    public static async Task<int> DebloatAsync(ITransport transport, string? source)
    {
        var target = await transport.DescribeAsync();
        if (target.Os != TargetOs.Windows || !target.HasDesktopSession || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Open hermitcrab debloat in an interactive Windows desktop terminal.");
            return SetupRun.Left;
        }

        var load = await Workspace.LoadAsync(transport, source);
        if (load.Workspace is not { } workspace)
        {
            foreach (var diagnostic in load.Diagnostics)
            {
                Console.Error.WriteLine(diagnostic);
            }

            return SetupRun.NoRepo;
        }

        using var host = new ConsoleSetupHost(target.Os, banner: false, next: null);
        var run = new SetupRun(transport, host);
        return await run.ReviewWindowsAppsAsync(workspace);
    }

    private static SetupOptions? Parse(IReadOnlyList<string> args)
    {
        string? repo = null, profile = null, source = null;
        bool yes = false, manage = false, overwrite = false, onePassword = false;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Count:
                    profile = args[++i];
                    break;
                case "--source" when i + 1 < args.Count:
                    source = args[++i];
                    break;
                case "--yes" or "-y":
                    yes = true;
                    break;
                case "--1password":
                    onePassword = true;
                    break;
                case "--manage-shell-profile":
                    manage = true;
                    break;
                case "--overwrite-local-changes":
                    overwrite = true;
                    break;
                case var flag when flag.StartsWith('-'):
                    return Fail($"Unknown option {flag}.");
                case var name when repo is null:
                    repo = name;
                    break;
                default:
                    return Fail("setup takes one repo.");
            }
        }

        return new SetupOptions(repo, profile, source, yes, manage, overwrite, onePassword);

        static SetupOptions? Fail(string error)
        {
            Console.Error.WriteLine($"{error} usage: hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile] [--overwrite-local-changes] [--1password]");
            return null;
        }
    }

    /// <summary>The terminal. Questions need one: piped or scripted, each is a no. The prerequisite step is its
    /// <see cref="PrerequisiteScreen"/>, whose installers' output goes to a <see cref="SetupLog"/>. What it says and asks
    /// is wrapped between words at the terminal's width (<see cref="TerminalLook.Wrap"/>), and left whole when piped; a
    /// command or a shell profile's line (<see cref="ISetupHost.SayWhole"/>) is never wrapped.</summary>
    private sealed class ConsoleSetupHost : ISetupHost, IDisposable
    {
        private readonly TerminalLook _look = TerminalLook.Detect();

        public ConsoleSetupHost(TargetOs os, bool banner, string? next) =>
            Screen = new(Console.Out, _look, os, AppVersion.Current, () => SetupLog.Open(os, DateTimeOffset.Now), next, banner);

        public PrerequisiteScreen Screen { get; }

        /// <summary>Something was said through <see cref="Say"/>.</summary>
        public bool Said { get; private set; }

        public IPrerequisiteView PrerequisiteView => Screen;

        public void Say(string text)
        {
            Said = true;
            Console.WriteLine(_look.Wrap(text));
        }

        // Too long for the terminal, it soft-wraps there and still copies as one line.
        public void SayWhole(string text)
        {
            Said = true;
            Console.WriteLine(text);
        }

        public bool Asked { get; private set; }

        public bool Confirm(string question)
        {
            Asked = true;
            if (Console.IsInputRedirected)
            {
                Console.WriteLine(_look.Wrap($"{question} No: there's no terminal to answer in; pass --yes."));
                return false;
            }

            Console.Write($"{_look.Wrap($"{question} [y/N]")} ");
            return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
        }

        public string? Choose(string question, IReadOnlyList<string> choices)
        {
            if (Console.IsInputRedirected)
            {
                return null;
            }

            Console.WriteLine(_look.Wrap(question));
            for (var i = 0; i < choices.Count; i++)
            {
                Console.WriteLine(_look.Wrap($"  {i + 1}. {choices[i]}"));
            }

            Console.Write($"Choose 1-{choices.Count}: ");
            return int.TryParse(Console.ReadLine()?.Trim(), out var n) && n >= 1 && n <= choices.Count ? choices[n - 1] : null;
        }

        public string? Path
        {
            get => Environment.GetEnvironmentVariable("PATH");
            set => Environment.SetEnvironmentVariable("PATH", value);
        }

        public bool HasTerminal => !Console.IsInputRedirected;

        // Beside the TUI's settings, so HERMITCRAB_PREFS_DIR (a test's throwaway folder) moves it too.
        private readonly SetupMemory _asked = new(System.IO.Path.Combine(
            PreferencesLocation.Resolve([], HermitCrabPreferences.AppFolder, HermitCrabPreferences.DirectoryVariable), SetupMemory.FileName));

        public bool OffersWindowsCleanup => true;

        public bool WasAsked(string question) => _asked.Has(question);

        public void RememberAsked(string question) => _asked.Add(question);

        // Ctrl+C reaches every process on the terminal: the command that has it stops, and this one carries on.
        public IDisposable? HoldInterrupts() => PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);

        public void Pause(string prompt)
        {
            if (!Console.IsInputRedirected)
            {
                Console.Write(_look.Wrap(prompt));
                Console.ReadLine();
            }
        }

        public void Dispose() => Screen.Dispose();
    }
}
