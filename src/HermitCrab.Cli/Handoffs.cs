using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui;
using HermitCrab.Tui.Host;

namespace HermitCrab.Cli;

/// <summary>
/// What runs with a terminal for the TUI: setting up, uninstalling, undoing, editing, installing mise and the Enter
/// menu's fix (SetupCommand, UninstallCommand, UndoCommand, EditCommand, MiseCommand, FixCommand). The same code either
/// way: in the TUI's terminal pane (<see cref="PaneCommand"/>), where the pane shows the exit code and waits itself, or
/// in the plain terminal once the TUI child has exited (<see cref="TuiCommand"/>), where each waits for ↵.
/// </summary>
internal sealed class Handoffs(ITransport transport, bool waitForEnter) : IHandoffs
{
    /// <summary>0 when the last one did what it was asked, 1 when it didn't: the pane shows it as the exit code.</summary>
    public int ExitCode { get; private set; }

    public async Task<string> SetUpAsync(string source)
    {
        var (lead, done) = await SetupCommand.SetUpForTuiAsync(transport, source, waitForEnter);
        ExitCode = done ? 0 : 1;
        return lead;
    }

    public async Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan)
    {
        var result = await UninstallCommand.RunForTuiAsync(transport, plan, waitForEnter);
        ExitCode = result.Uninstalled ? 0 : 1;
        return result;
    }

    public async Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan)
    {
        var result = await UndoCommand.RunForTuiAsync(transport, plan, waitForEnter);
        ExitCode = result.Undone ? 0 : 1;
        return result;
    }

    public Task<string> EditAsync(EditRequest edit) => EditCommand.RunForTuiAsync(transport, edit);

    public async Task<string> InstallMiseAsync(string source)
    {
        var (lead, installed) = await MiseCommand.RunForTuiAsync(transport, source, waitForEnter);
        ExitCode = installed ? 0 : 1;
        return lead;
    }

    public async Task<string> FixAsync(HandoffFix fix)
    {
        var (lead, done) = await FixCommand.RunForTuiAsync(transport, fix, waitForEnter);
        ExitCode = done ? 0 : 1;
        return lead;
    }

    public async Task<string> SetUpOnePasswordAsync(string? source, string? profile)
    {
        var ready = await SetupCommand.OnePasswordAsync(transport, waitForEnter, source, profile);
        ExitCode = ready ? 0 : 1;
        return source is null ? ready ? "1Password CLI is ready." : "1Password setup paused."
            : ready ? "1Password is ready and the repo is initialized." : "Repo initialization paused.";
    }

    public async Task<string> SignInToGitHubAsync(bool forClone = false)
    {
        var (lead, signedIn) = await SetupCommand.SignInForTuiAsync(transport, waitForEnter, forClone);
        ExitCode = signedIn ? 0 : 1;
        return lead;
    }
}
