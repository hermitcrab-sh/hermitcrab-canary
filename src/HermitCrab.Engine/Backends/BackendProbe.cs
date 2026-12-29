using System.Text.RegularExpressions;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>One tool HermitCrab drives, as found on the target (Settings › Backends).</summary>
/// <param name="Name"><c>chezmoi</c>, <c>brew</c>, <c>winget</c>, <c>mise</c>.</param>
/// <param name="Applies">Whether this OS uses it at all (no Homebrew on Windows, no WinGet elsewhere).</param>
/// <param name="Version">Its version (<c>2.52.1</c>), or null when it isn't there.</param>
/// <param name="Path">Where it was found, or why it wasn't.</param>
public sealed record BackendStatus(string Name, bool Applies, string? Version, string Path)
{
    public bool Found => Version is not null;
}

/// <summary>Finds chezmoi, Homebrew, WinGet and mise on the target, with their versions and paths, looking where
/// the checks themselves look (<see cref="ToolLocator"/>), so what Settings shows is what a check would run.</summary>
public static partial class BackendProbe
{
    public static async Task<IReadOnlyList<BackendStatus>> ProbeAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        var windows = target.Os == TargetOs.Windows;
        var chezmoi = ProbeOneAsync(transport, target, "chezmoi", ToolLocator.Chezmoi(target), applies: true, ct);
        var brew = ProbeOneAsync(transport, target, "brew", ToolLocator.Brew, applies: !windows, ct);
        var winget = ProbeOneAsync(transport, target, "winget", ["winget"], applies: windows, ct);
        var mise = ProbeOneAsync(transport, target, "mise", ToolLocator.Mise(target), applies: true, ct);
        return await Task.WhenAll(chezmoi, brew, winget, mise).ConfigureAwait(false);
    }

    /// <summary>Find mise alone, as <see cref="ProbeAsync"/> does: after installing it. <paramref name="also"/>: more places
    /// to try after the usual ones, such as the folders of a PATH read afresh.</summary>
    public static Task<BackendStatus> ProbeMiseAsync(ITransport transport, TargetInfo target, IEnumerable<string>? also = null, CancellationToken ct = default) =>
        ProbeOneAsync(transport, target, "mise", [.. ToolLocator.Mise(target), .. also ?? []], applies: true, ct);

    private static async Task<BackendStatus> ProbeOneAsync(
        ITransport transport, TargetInfo target, string name, IReadOnlyList<string> candidates, bool applies, CancellationToken ct)
    {
        if (!applies)
        {
            return new BackendStatus(name, false, null, $"not used on {target.Os switch { TargetOs.MacOS => "macOS", TargetOs.Windows => "Windows", _ => "Linux" }}");
        }

        foreach (var exe in candidates)
        {
            var result = await transport.RunAsync(new CommandRequest(exe, ["--version"]) { Timeout = TimeSpan.FromSeconds(20) }, ct).ConfigureAwait(false);
            if (result.Failure == Processes.CliFailure.NotStarted)
            {
                continue;
            }

            var version = Version().Match(result.Stdout + result.Stderr) is { Success: true } m ? m.Value : "?";
            return new BackendStatus(name, true, version, await ResolveAsync(transport, target, exe, ct).ConfigureAwait(false));
        }

        return new BackendStatus(name, true, null, "not found");
    }

    // A bare name ran from PATH; ask the shell where that is, as the design shows a full path.
    private static async Task<string> ResolveAsync(ITransport transport, TargetInfo target, string exe, CancellationToken ct)
    {
        if (exe.Contains('/') || exe.Contains('\\'))
        {
            return exe;
        }

        var request = target.Os == TargetOs.Windows
            ? new CommandRequest("where.exe", [exe])
            : new CommandRequest("/bin/sh", ["-c", $"command -v {exe}"]);
        var found = await transport.RunAsync(request with { Timeout = TimeSpan.FromSeconds(10) }, ct).ConfigureAwait(false);
        return found.Ok && found.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() is { } path
            ? path
            : exe;
    }

    [GeneratedRegex(@"\d+\.\d+(\.\d+)?")]
    private static partial Regex Version();
}
