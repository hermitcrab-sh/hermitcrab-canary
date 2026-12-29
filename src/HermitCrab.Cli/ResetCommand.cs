using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Plain;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab reset [--yes [--discard-changes]]</c>: put this computer back to where HermitCrab's first run begins
/// (<see cref="StartOver"/>). It shows what's deleted and what stays, then asks, No by default; with work that may exist
/// nowhere else, the person types the word. Only ever this computer.
/// </summary>
internal static class ResetCommand
{
    public const string Usage = "usage: hermitcrab reset [--yes [--discard-changes]]";

    public static async Task<int> RunAsync(ITransport transport, IReadOnlyList<string> args)
    {
        bool yes = false, discard = false;
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--yes" or "-y":
                    yes = true;
                    break;
                case "--discard-changes":
                    discard = true;
                    break;
                default:
                    Console.Error.WriteLine($"{(arg.StartsWith('-') ? $"Unknown option {arg}." : "reset takes no arguments: it's only ever for this computer.")} {Usage}");
                    return 2;
            }
        }

        return await ResetAsync(transport, yes, discard);
    }

    /// <summary>0 when it's done or there was nothing to clear, 1 when it stopped, was refused, declined or didn't finish.</summary>
    private static async Task<int> ResetAsync(ITransport transport, bool yes, bool discard)
    {
        var look = TerminalLook.Detect();
        var target = await transport.DescribeAsync();
        Console.WriteLine();
        Console.WriteLine("== Start over on this computer");
        Say(look, "This puts this computer back to where HermitCrab's first run begins. Checking what's here…");
        Console.WriteLine();

        var plan = await StartOver.PlanAsync(transport, OwnFiles(), Stays(target));
        foreach (var line in StartOver.Describe(plan))
        {
            Say(look, line);
        }

        Console.WriteLine();
        var decision = StartOver.Decide(plan, yes, discard, hasTerminal: !Console.IsInputRedirected);
        if (decision.Refusal is { } refusal)
        {
            Say(look, refusal);
            return 1;
        }

        if (!decision.Go)
        {
            return 0;
        }

        if (decision.Ask != ResetAsk.None)
        {
            Console.Write($"{look.Wrap(StartOver.Question(decision.Ask))} ");
            if (!StartOver.Accepts(decision.Ask, Console.ReadLine()))
            {
                Say(look, "Nothing was changed.");
                return 1;
            }

            Console.WriteLine();
        }

        // Agreed to lose it: the word typed, or --yes with --discard-changes. A plain y, or --yes alone, agreed to nothing
        // being lost, so work that turns up in the meantime stops it.
        var outcome = await StartOver.RunAsync(transport, plan, discardUnsaved: decision.Ask == ResetAsk.TypeWord || (yes && discard));
        foreach (var line in StartOver.Done(outcome))
        {
            Say(look, line);
        }

        return outcome.Ok ? 0 : 1;
    }

    /// <summary>HermitCrab's files beside its preferences: the preferences, and the setup questions it asks once. The undo
    /// values saved there too on a Mac stay.</summary>
    private static IReadOnlyList<OwnFile> OwnFiles()
    {
        var folder = PreferencesLocation.Resolve([], HermitCrabPreferences.AppFolder, HermitCrabPreferences.DirectoryVariable);
        return
        [
            new(Path.Combine(folder, "preferences.json"), "HermitCrab's settings, the spec repo's place among them"),
            new(Path.Combine(folder, SetupMemory.FileName), "the setup questions HermitCrab asks only once on a computer"),
        ];
    }

    private static IReadOnlyList<string> Stays(TargetInfo target) =>
        [$"HermitCrab's setup logs, in {SetupLog.Folder(target.Os, Environment.GetEnvironmentVariable, target.HomeDirectory)}."];

    // A path someone may copy stays whole, in a line of its own or inside a sentence; sentences wrap between words, and an
    // item ("  - …") goes on under its own text.
    private static void Say(TerminalLook look, string line)
    {
        if (line.TrimStart() is { Length: > 1 } t && (t[0] is '/' or '~' || t[1] == ':'))
        {
            Console.WriteLine(line);
            return;
        }

        const string item = "  - ";
        var isItem = line.StartsWith(item, StringComparison.Ordinal);
        var wrapped = look.Wrap(StartOver.KeepPathsWhole(isItem ? new string(' ', item.Length) + line[item.Length..] : line));
        Console.WriteLine((isItem ? item + wrapped[item.Length..] : wrapped).Replace(StartOver.NoBreakSpace, ' '));
    }
}
