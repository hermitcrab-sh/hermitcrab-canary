using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Cli;

/// <summary>
/// What the TUI hands the terminal over for when a person chooses Install mise in Settings and says yes: mise is in the
/// spec by then, and chezmoi apply runs the script that installs it here, in the plain terminal, where an installer's
/// prompt can reach them (<see cref="MiseInstall"/>). Nothing else calls this.
/// </summary>
internal static class MiseCommand
{
    /// <summary>Show what runs, run it, say where mise is now, then wait for ↵ (<paramref name="waitForEnter"/>: in the TUI's
    /// terminal pane, the pane itself waits). Returns what HermitCrab should say first, and whether mise was installed.</summary>
    public static async Task<(string Lead, bool Installed)> RunForTuiAsync(ITransport transport, string source, bool waitForEnter = true)
    {
        Console.WriteLine();
        Console.WriteLine("== Installing mise");
        var workspace = await StatusCommand.LoadAsync(transport, source, quiet: true);
        if (workspace is null)
        {
            return ("mise wasn't installed: the spec repo couldn't be loaded.", false);
        }

        var outcome = await MiseInstall.InstallAsync(workspace.Context, command => Console.WriteLine($"  {command}"));
        Console.WriteLine();
        Console.WriteLine(outcome.Summary);
        if (waitForEnter && !Console.IsInputRedirected)
        {
            Console.Write("Press ↵ to go back to HermitCrab.");
            Console.ReadLine();
        }

        return (outcome.Summary, outcome.Ok);
    }
}
