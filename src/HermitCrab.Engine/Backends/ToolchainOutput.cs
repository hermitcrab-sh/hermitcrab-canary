using System.Text.RegularExpressions;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// What <c>fnm list</c> says: one line per version, <c>* v24.16.0 default</c>, its aliases after it joined by
/// <c>", "</c>, and a <c>* system</c> line for a Node fnm didn't install. Every line starts with <c>*</c>; which one is
/// current is only colour, and only on a terminal. It works without <c>fnm env</c>, which <c>fnm current</c> needs.
/// Recorded with fnm 1.39.0 (tests/…/Fixtures/fnm).
/// </summary>
/// <param name="Versions">The versions fnm installed, without the <c>v</c>; <c>system</c> isn't one.</param>
/// <param name="Default">The version the <c>default</c> alias points at, or null when none does.</param>
/// <param name="Failure">Why there's no answer at all, or null when there is one.</param>
public sealed record FnmList(IReadOnlyList<string> Versions, string? Default, string? Failure)
{
    /// <summary>fnm isn't installed here at all.</summary>
    public bool Absent { get; init; }

    public static FnmList Parse(CliResult result)
    {
        if (!result.Ok)
        {
            return new([], null, BackendResults.Why(result, "fnm")) { Absent = result.Failure == CliFailure.NotStarted };
        }

        var versions = new List<string>();
        string? defaultVersion = null;
        foreach (var line in result.Stdout.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith("* ", StringComparison.Ordinal))
            {
                continue;
            }

            var words = line[2..].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words[0] == "system")
            {
                continue;
            }

            var version = ToolchainVersions.Bare(words[0]);
            versions.Add(version);
            if (words.Skip(1).Contains("default", StringComparer.Ordinal))
            {
                defaultVersion = version;
            }
        }

        return new(versions, defaultVersion, null);
    }
}

/// <summary>What one install's probe (a command from the runtime catalog) found.</summary>
/// <param name="Versions">Each line's version; empty when it isn't there.</param>
/// <param name="Absent">Why it isn't there, when it isn't: its command doesn't exist, or said so.</param>
/// <param name="Failure">Why there's no answer at all (a timeout), or null.</param>
public sealed record ProbeResult(IReadOnlyList<string> Versions, string? Absent, string? Failure)
{
    public bool Found => Versions.Count > 0;

    /// <summary>The probe's own tool isn't there to ask, as against one that answered it has none.</summary>
    public bool ToolMissing { get; init; }

    /// <summary>A command that can't start isn't there; one that exits non-zero has said it isn't (pkgutil's "No receipt");
    /// one that hangs hasn't said anything.</summary>
    public static ProbeResult Parse(CliResult result, string executable, string pattern) => result.Failure switch
    {
        CliFailure.NotStarted => new([], $"{executable} isn't there", null) { ToolMissing = true },
        CliFailure.ExitCode => new([], BackendResults.FirstLine(result.Message($"{executable} exited {result.ExitCode}")), null),
        CliFailure.None => Read(result.Stdout, pattern) is { Count: > 0 } found ? new(found, null, null) : new([], $"{executable} lists none", null),
        _ => new([], null, BackendResults.Why(result, executable)),
    };

    private static List<string> Read(string output, string pattern)
    {
        var regex = new Regex(pattern, RegexOptions.Multiline);
        return [.. output.Split('\n', StringSplitOptions.TrimEntries)
            .Select(line => regex.Match(line))
            .Where(m => m.Success && m.Groups.Count > 1)
            .Select(m => PackageVersion.Printable(m.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)];
    }
}

/// <summary><c>brew list --formula --versions</c> and <c>--cask --versions</c>: <c>name version…</c> per line, the
/// versions being the installed keg directories (<c>3.13.18_1</c>), or just the name for a cask with no version.</summary>
public static class BrewList
{
    public static IReadOnlyList<(string Name, IReadOnlyList<string> Versions)> Parse(string output) =>
        [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(words => (words[0], (IReadOnlyList<string>)[.. words.Skip(1).Select(PackageVersion.Printable)]))];

    /// <summary>Whether a Homebrew name matches a catalog pattern, where <c>*</c> stands for any text.</summary>
    public static bool Matches(string name, string pattern) =>
        Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + "$");
}

/// <summary>Every copy of a command on PATH, in order, each with where its links lead.</summary>
public static class PathLookup
{
    /// <summary>The unix lookup prints <c>path TAB resolved</c> per line; <c>where.exe</c> just the path. A command
    /// that's nowhere prints nothing (<c>which</c> exits 1, which the pipe swallows).</summary>
    public static IReadOnlyList<(string Path, string Resolved)> Parse(string output) =>
        [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .Select(parts => (parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : parts[0]))];
}

/// <summary>How a toolchain's version is matched against what an installer reports.</summary>
public static class ToolchainVersions
{
    /// <summary>Whether an installed <paramref name="version"/> is what <paramref name="requested"/> asks for: the same,
    /// or within it, dotted (<c>24</c> takes <c>24.16.0</c>, <c>3.14</c> takes <c>3.14.0</c>) or dashed (<c>stable</c>
    /// takes <c>stable-aarch64-apple-darwin</c>). <c>24</c> doesn't take <c>240.1</c>.</summary>
    public static bool Matches(string version, string requested)
    {
        var bare = Bare(version);
        var wanted = Bare(requested);
        return bare == wanted
            || bare.StartsWith(wanted + ".", StringComparison.Ordinal)
            || bare.StartsWith(wanted + "-", StringComparison.Ordinal);
    }

    /// <summary>A version without the <c>v</c> fnm and Node put in front.</summary>
    public static string Bare(string version) =>
        version.Length > 1 && version[0] == 'v' && char.IsAsciiDigit(version[1]) ? version[1..] : version;
}
