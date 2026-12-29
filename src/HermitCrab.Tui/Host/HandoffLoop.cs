using HermitCrab.Engine.Setup;

namespace HermitCrab.Tui.Host;

/// <summary>How the TUI child starts: the spec repo named by <c>--source</c>, what its status screen says first, the item
/// just uninstalled or undone to offer removing from the spec, the spec repo file to open the Spec view at, whether to
/// open on Settings, whether to open the guide's save step (after signing in to GitHub from it), and the repo to put back in
/// the welcome screen's clone field (after signing in to GitHub from there).</summary>
public sealed record TuiStart(
    string? Source, string? Lead = null, string? OfferRemove = null, string? ShowSpec = null, bool OpenSettings = false, bool OpenSave = false, string? CloneRepo = null);

/// <summary>What the host runs in the plain terminal once the TUI child has exited, each returning what the TUI it starts
/// again says first (HermitCrab.Cli's SetupCommand, UninstallCommand, UndoCommand, EditCommand and MiseCommand).</summary>
public interface IHandoffs
{
    Task<string> SetUpAsync(string source);

    Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan);

    Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan);

    Task<string> EditAsync(EditRequest edit);

    Task<string> InstallMiseAsync(string source);

    Task<string> FixAsync(HandoffFix fix);

    /// <summary>Install the GitHub CLI if needed, and sign in with it; returns what the save step says first, or the
    /// welcome screen when <paramref name="forClone"/>.</summary>
    Task<string> SignInToGitHubAsync(bool forClone = false);

    Task<string> SetUpOnePasswordAsync(string? source, string? profile);
}

/// <summary>
/// The host side of the TUI: it never runs the TUI itself. It starts it as a child process, and when the child exits
/// having asked for the terminal (<see cref="HandoffRequest"/>), runs that here, on a terminal nothing of the TUI's is
/// still reading, and starts the child again. When the child exits with nothing asked, the host exits with its code.
/// </summary>
/// <param name="runTui">Start the TUI child and wait for it: how it starts, and the file it writes its request to. Returns
/// its exit code.</param>
public sealed class HandoffLoop(Func<TuiStart, string, Task<int>> runTui, IHandoffs handoffs, TextWriter error)
{
    public async Task<int> RunAsync(string? source)
    {
        var folder = HandoffFile.CreateFolder();
        try
        {
            var start = new TuiStart(source);
            var path = Path.Combine(folder, HandoffFile.Name);
            while (true)
            {
                var code = await runTui(start, path);
                var (request, problem) = HandoffFile.Take(path);
                if (problem is not null)
                {
                    await error.WriteLineAsync($"HermitCrab's TUI left a request the host couldn't read ({problem}); nothing was run.");
                }

                // A TUI that failed or was killed didn't finish asking for anything, whatever it left behind.
                if (code != 0 || request is null)
                {
                    return code;
                }

                start = await HandOverAsync(source, request);
            }
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Run what <paramref name="request"/> asks for. An uninstall or undo runs only when a person confirmed it in
    /// the TUI: nothing else ever asks for one, and a request without that is refused with nothing run. The host runs it
    /// here after the TUI child exits; <c>hermitcrab --run-in-pane</c> runs it in the TUI's terminal pane.</summary>
    public async Task<TuiStart> HandOverAsync(string? source, HandoffRequest request) =>
        Noted(request, await RunAsync(source, request));

    /// <summary>What the status line says first when the work was handed over because the terminal pane couldn't start:
    /// it ran in the plain terminal instead of in HermitCrab. Short enough for 80 columns with room to spare.</summary>
    public const string PaneDidntStartNote = "The pane couldn't start, so this ran in the terminal.";

    /// <summary><paramref name="start"/>, with <see cref="PaneDidntStartNote"/> before its lead when the pane couldn't
    /// start. Not for the editor or <c>HERMITCRAB_NO_PANE=1</c>, which hand over on purpose.</summary>
    internal static TuiStart Noted(HandoffRequest request, TuiStart start) =>
        request.PaneDidntStart
            ? start with { Lead = start.Lead is { Length: > 0 } lead ? $"{PaneDidntStartNote} {lead}" : PaneDidntStartNote }
            : start;

    private async Task<TuiStart> RunAsync(string? source, HandoffRequest request)
    {
        switch (request)
        {
            case { OnePasswordSetup: true }:
                return new TuiStart(source, await handoffs.SetUpOnePasswordAsync(request.ResumeInitSource, request.ResumeProfile));

            case { SetupSource: { } setup }:
                return new TuiStart(source, await handoffs.SetUpAsync(setup));

            case { Edit: { } edit }:
                return new TuiStart(source, await handoffs.EditAsync(edit), ShowSpec: edit.RepoPath);

            // mise is in the spec by then; Settings, opened again, finds the backends afresh and shows how it went.
            case { MiseInstallSource: { } mise }:
                return new TuiStart(source, await handoffs.InstallMiseAsync(mise), OpenSettings: true);

            case { Fix: { } fix }:
                return new TuiStart(source, await handoffs.FixAsync(fix));

            // Back to the save step it came from, which finds the account afresh.
            case { GitHubSignIn: true, CloneAfterSignIn: { } repo }:
                return new TuiStart(source, await handoffs.SignInToGitHubAsync(forClone: true), CloneRepo: repo);

            case { GitHubSignIn: true }:
                return new TuiStart(source, await handoffs.SignInToGitHubAsync(), OpenSave: true);

            case { Uninstall: { } plan, ConfirmedByPerson: true }:
            {
                var (lead, uninstalled) = await handoffs.UninstallAsync(plan);
                return new TuiStart(source, lead, uninstalled ? plan.ItemId : null);
            }

            case { Uninstall: { } plan }:
                return new TuiStart(source, $"Nothing was uninstalled: {plan.ItemId} is uninstalled only when a person picks it and says yes.");

            case { Undo: { } plan, ConfirmedByPerson: true }:
            {
                var (lead, undone) = await handoffs.UndoAsync(plan);
                return new TuiStart(source, lead, undone ? plan.ItemId : null);
            }

            case { Undo: { } plan }:
                return new TuiStart(source, $"Nothing was undone: {plan.ItemId} is undone only when a person picks it and says yes.");

            default:
                return new TuiStart(source);
        }
    }
}
