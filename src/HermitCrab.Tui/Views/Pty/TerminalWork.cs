using HermitCrab.Tui.Host;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>Where a <see cref="HandoffRequest"/> runs: in the TUI's terminal pane, or handed over to the plain terminal
/// (the TUI closes, the host runs it, and starts the TUI again).</summary>
public enum TerminalPlace
{
    Pane,
    Handoff,
}

/// <summary>Which way a request goes.</summary>
public static class TerminalRoute
{
    /// <summary>Set to <c>1</c>, nothing runs in the terminal pane: every install, uninstall, undo and setup hands the
    /// terminal over, as before the pane. For troubleshooting (docs/how-it-works.md).</summary>
    public const string NoPaneVariable = "HERMITCRAB_NO_PANE";

    /// <summary>Whether <see cref="NoPaneVariable"/> turns the pane off in this process.</summary>
    public static bool PaneTurnedOff => Environment.GetEnvironmentVariable(NoPaneVariable) == "1";

    /// <summary>The editor needs the whole terminal. 1Password setup runs in the parent so the next TUI and
    /// chezmoi inherit the updated PATH after installing op.</summary>
    public static TerminalPlace For(HandoffRequest request, bool paneTurnedOff) =>
        request.Edit is not null || request.OnePasswordSetup || paneTurnedOff ? TerminalPlace.Handoff : TerminalPlace.Pane;
}

/// <summary>
/// Runs what the TUI needs a terminal for (<see cref="HandoffRequest"/>: an install or fix from the Enter menu, an
/// uninstall, an undo, setting the machine up, installing mise) in its terminal pane, where the person sees it run and
/// answers its prompts, a password included, without leaving HermitCrab. The pane runs <c>hermitcrab --run-in-pane</c> on
/// the request, written to a file as a handoff's is, and that runs it exactly as the host runs a handoff, so the plans,
/// their output and the never-automatic gates are the same. When the pane can't be used (<see cref="TerminalRoute"/>, or
/// the pseudo-terminal won't start) the request is handed over instead.
/// </summary>
/// <param name="pane">The pane it runs in.</param>
/// <param name="handOver">Hand the terminal over for a request: the TUI closes and the host runs it.</param>
/// <param name="finished">What the pane's command found, once the person has closed the pane, with the request it ran:
/// the TUI applies it as it would after a handoff. Null when the command left no result (stopped, or failed first).</param>
/// <param name="say">The status line, kept with the pane: what's running, then how it went (<see cref="Running"/>,
/// <see cref="Exited"/>).</param>
internal sealed class TerminalWork(TerminalPane pane, Action<HandoffRequest> handOver, Func<HandoffRequest, TuiStart?, int?, Task> finished,
    Action<string, MessageTone>? say = null)
{
    /// <summary>What the status line says while the command runs: <paramref name="doing"/> (<c>Uninstalling ripgrep</c>)
    /// and the stop key.</summary>
    internal static string Running(string doing) => $"{doing} in the pane. ^] stops it.";

    /// <summary>What the status line says once the command has exited, its output still in the pane, and its tone: done or
    /// failed, with the exit code, and how to close the pane.</summary>
    internal static (string Text, MessageTone Tone) Exited(int code) => code == 0
        ? ("Done, exit 0. ↵ or esc closes the pane.", MessageTone.Ok)
        : ($"Failed, exit {code}. ↵ or esc closes the pane.", MessageTone.Failed);

    /// <summary>Whether the pane is turned off; the tests set it rather than the process's environment.</summary>
    internal Func<bool> PaneTurnedOff { get; set; } = () => TerminalRoute.PaneTurnedOff;

    /// <summary>The command the pane runs for a request file and a result file: this program, <c>--run-in-pane</c>. The
    /// tests put in one of their own, since a test host isn't hermitcrab.</summary>
    internal Func<string, string, (string App, IReadOnlyList<string> Args)> Command { get; set; } = SelfCommand;

    /// <summary>Run <paramref name="request"/> where it goes, titled <paramref name="title"/> in the pane, the status line
    /// saying <paramref name="doing"/> while it runs (the title when none is given).</summary>
    public async Task<TerminalPlace> RunAsync(HandoffRequest request, string title, string? doing = null)
    {
        if (TerminalRoute.For(request, PaneTurnedOff()) == TerminalPlace.Handoff)
        {
            handOver(request);
            return TerminalPlace.Handoff;
        }

        var folder = HandoffFile.CreateFolder();
        var requestFile = Path.Combine(folder, HandoffFile.Name);
        var resultFile = Path.Combine(folder, PaneResultFile.Name);
        HandoffFile.Write(requestFile, request);
        var (app, args) = Command(requestFile, resultFile);
        var started = await pane.RunAsync(title, app, args, code =>
        {
            var result = PaneResultFile.Read(resultFile);
            Remove(folder);
            _ = finished(request, result, code);
        }, code =>
        {
            var (text, tone) = Exited(code);
            say?.Invoke(text, tone);
        });
        if (started)
        {
            say?.Invoke(Running(doing ?? title), MessageTone.Plain);
            return TerminalPlace.Pane;
        }

        // Not on purpose, unlike the editor or the off switch: the TUI says so when it's back.
        Remove(folder);
        handOver(request with { PaneDidntStart = true });
        return TerminalPlace.Handoff;
    }

    /// <summary>This program, run again with <c>--run-in-pane</c>. Run as <c>dotnet hermitcrab.dll</c>, the process is
    /// dotnet, which needs the assembly named again (as the host does for the TUI child).</summary>
    internal static (string App, IReadOnlyList<string> Args) SelfCommand(string requestFile, string resultFile)
    {
        var self = Environment.ProcessPath ?? "hermitcrab";
        string[] prefix = Path.GetFileNameWithoutExtension(self) == "dotnet" ? [Path.Combine(AppContext.BaseDirectory, "hermitcrab.dll")] : [];
        return (self, [.. prefix, "--run-in-pane", requestFile, resultFile]);
    }

    private static void Remove(string folder)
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
