using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab --run-in-pane REQUEST RESULT</c>: what the TUI runs in its terminal pane, a pseudo-terminal it draws.
/// Not for people, so not in the usage. It runs the <see cref="HandoffRequest"/> the TUI wrote, exactly as the host runs
/// a handoff (<see cref="HandoffLoop.HandOverAsync"/>, so an uninstall or undo still needs a person's yes), writes the
/// <see cref="TuiStart"/> the host would have started the TUI with to <c>RESULT</c>, and exits 0 when it did what was asked.
/// </summary>
internal static class PaneCommand
{
    public static async Task<int> RunAsync(ITransport transport, string requestFile, string resultFile)
    {
        var (request, problem) = HandoffFile.Take(requestFile);
        if (request is null)
        {
            await Console.Error.WriteLineAsync($"Nothing was run: {problem ?? "there was no request"}.");
            return 2;
        }

        var handoffs = new Handoffs(transport, waitForEnter: false);
        var start = await new HandoffLoop((_, _) => Task.FromResult(0), handoffs, Console.Error).HandOverAsync(null, request);
        PaneResultFile.Write(resultFile, start);
        // An uninstall or undo nobody confirmed ran nothing: not a success.
        var refused = request is { ConfirmedByPerson: false } and ({ Uninstall: not null } or { Undo: not null });
        return refused ? 1 : handoffs.ExitCode;
    }
}
