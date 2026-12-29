using HermitCrab.Cli;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Plain;
using HermitCrab.Ui.Settings;

// On Windows, the console on UTF-8 before anything is written, and back as it was when this process ends.
using var codePage = ConsoleCodePage.UseUtf8();
var transport = new LocalTransport();

// Library updates, before anything reads the library: for every command, and the TUI. A command says what they say on
// stderr, out of the way of output a script reads. With no command, the TUI child writes it in its Log, and the TUI's
// host only while its child isn't running (TuiCommand): a line from a check finishing late would land on top of a TUI.
var (libraryUpdatesOn, libraryUpdatesNote) = HermitCrabPreferences.PeekLibraryUpdates();
var libraryUpdates = LibraryUpdater.Start(libraryUpdatesOn, libraryUpdatesNote);
if (args is not ([] or ["--source", _]))
{
    libraryUpdates.Report(note => Console.Error.WriteLine(note));
}

// On Windows, typed answers shown and ended by Enter in this console before anything asks in it: an earlier TUI, an
// older HermitCrab or another program may have left them off. Not in the TUI child or the terminal pane's command, whose
// console is Consolonia's or the pane's own.
if (Environment.GetEnvironmentVariable(TuiHost.RequestVariable) is not { Length: > 0 } && args is not ["--run-in-pane", ..])
{
    ConsoleModes.RepairInput();
}

switch (args)
{
    // The TUI child this program starts for itself (TuiCommand): it runs the TUI and nothing else, and writes what it
    // closed for to the file the host named.
    case [] or ["--source", _] when Environment.GetEnvironmentVariable(TuiHost.RequestVariable) is { Length: > 0 } requestFile:
        return TuiHost.RunChild(args is [_, var childSource] ? childSource : null, requestFile);

    // No command opens the TUI, but only in a terminal: piped or scripted, a full-screen app would sit waiting.
    case [] or ["--source", _] when !Console.IsInputRedirected && !Console.IsOutputRedirected:
        return await TuiCommand.RunAsync(transport, args is [_, var source] ? source : null);

    // What the TUI runs in its terminal pane: one handoff request, run as the host would run it (PaneCommand). Not for
    // people, so not in the usage.
    case ["--run-in-pane", var request, var result]:
        return await PaneCommand.RunAsync(transport, request, result);

    case ["1password"]:
        return await SetupCommand.OnePasswordAsync(transport, waitForEnter: false) ? 0 : 1;

    case ["debloat"]:
        return await SetupCommand.DebloatAsync(transport, null);

    case ["debloat", "--source", var cleanupSource]:
        return await SetupCommand.DebloatAsync(transport, cleanupSource);

    case ["setup", .. var rest]:
        return await SetupCommand.RunAsync(transport, rest);

    case ["status", .. var rest]:
        return await StatusCommand.RunAsync(transport, Options.Parse(rest));

    case ["prompt"] or ["prompt", "--verbose"]:
        Console.WriteLine(AuditPrompt.Create(verbose: args.Length == 2));
        return 0;

    case ["fix", .. var rest]:
        return await FixCommand.RunAsync(transport, Options.Parse(rest));

    case ["exclude", .. var rest]:
        return await ExcludeCommand.RunAsync(transport, rest);

    case ["reset", .. var rest]:
        return await ResetCommand.RunAsync(transport, rest);

    case ["--version"]:
        Console.WriteLine($"hermitcrab {AppVersion.Current}");
        return 0;

    case ["info"]:
    {
        var target = await transport.DescribeAsync();
        Console.WriteLine($"Host:     {target.Hostname}");
        Console.WriteLine($"OS:       {target.OsName} ({target.Os}, {target.Arch})");
        Console.WriteLine($"User:     {target.User}");
        Console.WriteLine($"Home:     {target.HomeDirectory}");
        Console.WriteLine($"Session:  {target.Session}. {target.SessionDetail}");
        return 0;
    }

    case ["validate", .. var rest] when rest.Length <= 1:
    {
        var path = rest.Length == 1 ? rest[0] : SpecLoader.FileName;
        var result = await SpecLoader.LoadAsync(transport, path);
        foreach (var diagnostic in result.Diagnostics)
        {
            Console.Error.WriteLine($"{result.Source}:{diagnostic}");
        }

        if (result.Spec is null)
        {
            return 1;
        }

        Console.WriteLine($"{result.Source}: {result.Spec.Items.Count} items, no errors.");
        return 0;
    }

    default:
        Console.Error.WriteLine("""
            usage: hermitcrab [--source DIR]                 (opens the TUI)
                   hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile]
                                    [--overwrite-local-changes] [--1password]
                   hermitcrab debloat [--source DIR]         (review Windows apps and automatic cleanup)
                   hermitcrab 1password                       (check access or sign in without applying a repo)
                   hermitcrab status [--source DIR] [--json [--verbose]]
                   hermitcrab prompt [--verbose]                (prints an audit prompt for an agent)
                   hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
                   hermitcrab exclude (check | add | remove) FOLDER... [--backup | --search]   (macOS; Windows: --search only)
                   hermitcrab exclude list [--backup | --search] [--all]
                   hermitcrab reset [--yes [--discard-changes]]   (start over: this computer back to the first run)
                   hermitcrab info
                   hermitcrab --version
                   hermitcrab validate [path/to/hermitcrab.yaml]

            --1password guides interactive 1Password setup before loading the repo (macOS and Windows, without --yes).
            Verbose JSON can include sensitive file diffs, check commands and output.
            status exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
            checked, and 2 when the spec repo can't be loaded. setup exits 0 when everything is set up but
            manual steps, items for other machines, and items that wait on an administrator (which its summary
            names, with the commands to run), 1 when something else is left, and 2 when the repo can't be got.
            reset deletes chezmoi's source (the local repo), its config file and state, its cache, and HermitCrab's
            cache and preferences, after showing each path and asking (No by default). It keeps everything else in
            chezmoi's config folder, the keys chezmoi's config names, installed apps, the dotfiles in your home folder,
            and what's saved for undoing settings, and touches nothing on GitHub. It asks the remote whether it still
            has every commit here; with work in the local repo that may exist nowhere else, or a remote that can't
            confirm it, you type the word reset, and --yes refuses unless --discard-changes is given too. It exits
            0 when done or there's nothing to clear, and 1 when it stopped, was refused or didn't finish.
            """);
        return 2;
}
