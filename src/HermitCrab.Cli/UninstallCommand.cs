using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

/// <summary>
/// What the TUI hands the terminal over for when a person picks Uninstall for one item and confirms it there: the
/// commands run here, in the plain terminal, where an uninstaller's question or a password prompt can reach them. There's
/// no <c>hermitcrab uninstall</c> and no flag for it, and nothing else calls this: uninstalling is never automated.
/// </summary>
internal static class UninstallCommand
{
    /// <summary>Show what runs, run it (the person said yes in the TUI, where No was the default, before it closed), then
    /// wait for ↵ (<paramref name="waitForEnter"/>: in the TUI's terminal pane, the pane itself waits). Returns what the
    /// status screen should say first, and whether it was uninstalled.</summary>
    public static async Task<(string Lead, bool Uninstalled)> RunForTuiAsync(ITransport transport, UninstallPlan plan, bool waitForEnter = true)
    {
        Console.WriteLine();
        Console.WriteLine($"== Uninstalling {plan.ItemId}");
        Console.WriteLine(plan.What);
        foreach (var command in plan.Commands)
        {
            Console.WriteLine($"  {command.Display}");
        }

        Console.WriteLine();
        var outcome = await Uninstaller.RunAsync(transport, plan, confirmedByPerson: true);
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
            ? (plan.InSpec ? $"Uninstalled {plan.ItemId}. It's still in the spec, so the next apply would install it again." : $"Uninstalled {plan.ItemId}.", true)
            : (outcome.Summary, false);
    }
}
