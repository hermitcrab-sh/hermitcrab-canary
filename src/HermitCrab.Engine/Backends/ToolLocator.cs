using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Runs a tool that may not be on PATH. An SSH login's PATH usually lacks Homebrew's prefix and
/// <c>~/.local/bin</c>, so <c>brew</c> or <c>chezmoi</c> alone can fail to start on a machine that has them.
/// Each candidate is tried in turn until one starts; the result of the first that started is returned, or the
/// last "not started" when none did.
/// </summary>
internal static class ToolLocator
{
    public static IReadOnlyList<string> Brew { get; } =
        ["brew", "/opt/homebrew/bin/brew", "/usr/local/bin/brew", "/home/linuxbrew/.linuxbrew/bin/brew"];

    /// <summary>mas, the Mac App Store's command line, comes from Homebrew.</summary>
    public static IReadOnlyList<string> Mas { get; } = ["mas", "/opt/homebrew/bin/mas", "/usr/local/bin/mas"];

    public static IReadOnlyList<string> Chezmoi(TargetInfo target) => target.Os == TargetOs.Windows
        ? ["chezmoi"]
        : ["chezmoi", "/opt/homebrew/bin/chezmoi", "/usr/local/bin/chezmoi",
            $"{target.HomeDirectory}/.local/bin/chezmoi", $"{target.HomeDirectory}/bin/chezmoi"];

    /// <summary>mise's installer puts it in <c>~/.local/bin</c> on every OS; Homebrew in its prefix; winget in its Links
    /// folder or its package's own (<see cref="WingetPackage"/>), which are on a new shell's PATH but not on that of a
    /// process started before it installed mise; Scoop on PATH.</summary>
    public static IReadOnlyList<string> Mise(TargetInfo target) => target.Os == TargetOs.Windows
        ? ["mise", $"{target.HomeDirectory}\\.local\\bin\\mise.exe", $"{target.HomeDirectory}\\AppData\\Local\\Microsoft\\WinGet\\Links\\mise.exe",
            WingetPackage(target, "jdx.mise", "mise\\bin\\mise.exe")]
        : ["mise", $"{target.HomeDirectory}/.local/bin/mise", "/opt/homebrew/bin/mise", "/usr/local/bin/mise",
            "/home/linuxbrew/.linuxbrew/bin/mise", $"{target.HomeDirectory}/.cargo/bin/mise"];

    /// <summary>fnm comes through Homebrew on a Mac, its install script's <c>~/.local/share/fnm</c> on Linux, cargo, or
    /// WinGet's links or package folder on Windows.</summary>
    public static IReadOnlyList<string> Fnm(TargetInfo target) => target.Os == TargetOs.Windows
        ? ["fnm", $"{target.HomeDirectory}\\AppData\\Local\\Microsoft\\WinGet\\Links\\fnm.exe", WingetPackage(target, "Schniz.fnm", "fnm.exe")]
        : ["fnm", "/opt/homebrew/bin/fnm", "/usr/local/bin/fnm", "/home/linuxbrew/.linuxbrew/bin/fnm",
            $"{target.HomeDirectory}/.local/share/fnm/fnm", $"{target.HomeDirectory}/.cargo/bin/fnm"];

    /// <summary>WinGet's GitHub.cli installs to Program Files, which is on a new shell's PATH but not on that of a process
    /// started before it.</summary>
    public static IReadOnlyList<string> Gh(TargetInfo target) => target.Os == TargetOs.Windows
        ? ["gh", @"C:\Program Files\GitHub CLI\gh.exe"]
        : ["gh", "/opt/homebrew/bin/gh", "/usr/local/bin/gh", "/home/linuxbrew/.linuxbrew/bin/gh"];

    /// <summary>Where WinGet unpacks a portable package from its winget source, <paramref name="file"/> inside it. It links
    /// the tool into its Links folder when it can make a symlink there (an administrator, or Developer Mode); otherwise it
    /// puts this folder on the user's PATH instead.</summary>
    public static string WingetPackage(TargetInfo target, string id, string file) =>
        $"{target.HomeDirectory}\\AppData\\Local\\Microsoft\\WinGet\\Packages\\{id}_Microsoft.Winget.Source_8wekyb3d8bbwe\\{file}";

    public static async Task<CliResult> RunAsync(
        ITransport transport, IReadOnlyList<string> candidates, Func<string, CommandRequest> request, CancellationToken ct)
    {
        CliResult result = default;
        foreach (var exe in candidates)
        {
            result = await transport.RunAsync(request(exe), ct).ConfigureAwait(false);
            if (result.Failure != CliFailure.NotStarted)
            {
                break;
            }
        }

        return result;
    }
}
