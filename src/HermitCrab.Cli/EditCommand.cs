using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;

namespace HermitCrab.Cli;

/// <summary>The Spec view's <c>e</c>, once the TUI has handed the terminal over: the file opens in the person's editor
/// here, where a terminal editor can draw, and the TUI starts again on the Spec view with the spec read again.</summary>
internal static class EditCommand
{
    /// <summary>Open the file and wait for the editor to close. Returns what the TUI's status screen says first.</summary>
    public static async Task<string> RunForTuiAsync(ITransport transport, EditRequest edit)
    {
        var target = await transport.DescribeAsync();
        var run = await transport.RunAsync(Editor.Request(edit.Editor, edit.Path, target.Os));
        return run switch
        {
            _ when Editor.DidntStart(run, target.Os) => $"Couldn't start {edit.Editor.Command} ({edit.Editor.From}). The file is at {edit.Path}",
            { Ok: true } => $"Back from {edit.Editor.Command}: read {edit.RepoPath} and the rest of the spec again.",
            _ => $"{edit.Editor.Command} exited with code {run.ExitCode?.ToString() ?? "?"}; read {edit.RepoPath} and the rest of the spec again.",
        };
    }
}
