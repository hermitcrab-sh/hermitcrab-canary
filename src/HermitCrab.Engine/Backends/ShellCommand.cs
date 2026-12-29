using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Runs a spec's own command string (a setting check or package setup) through the target's shell — the one place a
/// command string, rather than an argument list, is executed, because the spec author wrote it for a shell.
/// macOS and Linux use <c>/bin/sh -c</c>; Windows uses PowerShell, since settings there live in the registry
/// and PowerShell is how anyone scripts that.
/// </summary>
public static class ShellCommand
{
    internal static async Task<CliResult> RunAsync(CheckContext context, string script, TimeSpan timeout, CancellationToken ct,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var request = For(context.Target, script) with
        {
            WorkingDirectory = context.SourceDirectory,
            Timeout = timeout,
            Environment = environment,
        };

        var result = await context.Transport.RunAsync(request, ct).ConfigureAwait(false);
        if (result.Failure == CliFailure.NotStarted && context.Target.Os == Transport.TargetOs.Windows)
        {
            result = await context.Transport.RunAsync(
                WindowsPowerShellFallback(script) with { WorkingDirectory = request.WorkingDirectory, Timeout = timeout, Environment = environment },
                ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>The shell invocation for <paramref name="script"/> on <paramref name="target"/>.</summary>
    public static CommandRequest For(TargetInfo target, string script) => target.Os == TargetOs.Windows
        ? PowerShell("pwsh", script)
        : CommandRequest.Of("/bin/sh", "-c", script);

    /// <summary>Windows PowerShell, for a box without PowerShell 7: every Windows has it.</summary>
    internal static CommandRequest WindowsPowerShellFallback(string script) => PowerShell("powershell.exe", script);

    // -OutputFormat Text: with redirected streams, PowerShell otherwise writes Write-Host and warnings to stderr
    // as "#< CLIXML" blobs instead of text. -NonInteractive: a check that prompts must fail, not hang.
    private static CommandRequest PowerShell(string exe, string script) =>
        CommandRequest.Of(exe, "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-Command", script);
}
