using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

/// <summary>
/// What the TUI hands the terminal over for when a person picks Undo for one setting and confirms it there, as
/// <see cref="UninstallCommand"/> is for an uninstall. There's no <c>hermitcrab undo</c> and no flag for it, and nothing
/// else calls this: undoing a setting is never automated.
/// </summary>
internal static class UndoCommand
{
    /// <summary>Show what runs, run it (the person said yes in the TUI, where No was the default, before it closed), then
    /// wait for ↵ (<paramref name="waitForEnter"/>: in the TUI's terminal pane, the pane itself waits). Returns what the
    /// status screen should say first, and whether it was undone.</summary>
    public static async Task<(string Lead, bool Undone)> RunForTuiAsync(ITransport transport, UndoPlan plan, bool waitForEnter = true)
    {
        Console.WriteLine();
        Console.WriteLine($"== Undoing {plan.ItemId}");
        Console.WriteLine(plan.What);
        foreach (var command in plan.Shown)
        {
            Console.WriteLine($"  {command.Display}");
        }

        Console.WriteLine();
        var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);
        Console.WriteLine();
        Console.WriteLine(outcome.Summary);
        // What the question kept behind i: other copies left in place and how to remove them, where a value came from.
        foreach (var note in plan.Notes)
        {
            Console.WriteLine($"  {note}");
        }

        if (waitForEnter && !Console.IsInputRedirected)
        {
            Console.Write("Press ↵ to go back to HermitCrab.");
            Console.ReadLine();
        }

        return outcome.Ok
            ? ($"{outcome.Summary} It's still in the spec, so the next apply would set it again.", true)
            : (outcome.Summary, false);
    }
}
