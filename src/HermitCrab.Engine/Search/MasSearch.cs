using System.Globalization;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>
/// <c>mas search &lt;query&gt;</c>: the Mac App Store's own search (Apple's iTunes Search API, which mas asks), in its
/// order, so an app whose description matches comes back too. Each is a <c>mas</c> line for the Brewfile, which
/// Homebrew installs with mas. What's installed comes from one <c>mas list</c>. Without mas, the results say how to get
/// it. Only on a Mac: the App Store has nothing for the others.
/// </summary>
public sealed class MasSearchSource(ITransport transport) : IPackageSource
{
    private readonly Lock _gate = new();
    private Task<IReadOnlySet<long>?>? _installed;

    /// <summary>How the results name it, and what a list's matching (<see cref="PackageMatcher"/>) knows it by.</summary>
    public const string SourceName = "App Store";

    public string Name => SourceName;

    /// <summary>mas looks up each result's store page for the macOS it needs, so a search can take a while.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(45);

    public Task WarmAsync(CancellationToken ct = default) => Installed().WaitAsync(ct);

    public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
    {
        if (BrewSearchSource.CommandQuery(query) is not { } text)
        {
            return new SourceResult(Name, SearchOutcome.Answered, []);
        }

        var run = await MasAsync(["search", text], ct).ConfigureAwait(false);
        if (run.Failure == CliFailure.NotStarted)
        {
            return SourceResult.Unavailable(Name, "mas isn't installed here, so the App Store wasn't searched. brew install mas installs it.");
        }

        if (MasOutput.NothingFound(run))
        {
            return new SourceResult(Name, SearchOutcome.Answered, []);
        }

        if (!run.Ok)
        {
            return SourceResult.Failed(Name, $"mas search failed: {BackendResults.Why(run, "mas")}");
        }

        var installed = await Installed().WaitAsync(ct).ConfigureAwait(false);
        return new SourceResult(Name, SearchOutcome.Answered,
            [.. MasOutput.Parse(run.Stdout).Select(h => h with { Installed = installed?.Contains(h.Ref.AppStoreId!.Value) })]);
    }

    private Task<IReadOnlySet<long>?> Installed()
    {
        lock (_gate)
        {
            return _installed ??= ListInstalledAsync();
        }
    }

    private async Task<IReadOnlySet<long>?> ListInstalledAsync()
    {
        var run = await MasAsync(["list"], CancellationToken.None).ConfigureAwait(false);
        return run.Ok ? MasOutput.Parse(run.Stdout).Select(h => h.Ref.AppStoreId!.Value).ToHashSet() : null;
    }

    private Task<CliResult> MasAsync(IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(transport, ToolLocator.Mas, exe => new CommandRequest(exe, arguments) { Timeout = Timeout }, ct);
}

/// <summary>
/// What <c>mas search</c> and <c>mas list</c> print: an app per line, its store number, its name and its version in
/// brackets, padded into columns (<c>497799835  Xcode  (26.2)</c>). mas 6 pads them itself; mas 7 prints JSON that its
/// wrapper script lines up with <c>column</c>, to the same effect. Constructed from mas's source, not recorded.
/// </summary>
public static partial class MasOutput
{
    /// <summary>Each line that's an app, in mas's order; any other line is left out.</summary>
    public static IReadOnlyList<PackageHit> Parse(string output)
    {
        var hits = new List<PackageHit>();
        foreach (var line in output.Split('\n'))
        {
            if (Line().Match(line.TrimEnd('\r')) is not { Success: true } match
                || !long.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || id <= 0
                // An invisible formatting character (a left-to-right mark) would otherwise be shown as '?'.
                || SearchText.Clean(FormatCharacter().Replace(match.Groups["name"].Value, "")) is not { } name)
            {
                continue;
            }

            hits.Add(new PackageHit(new PackageRef(PackageSourceKind.MasApp, name) { AppStoreId = id }, name)
            {
                Version = SearchText.Clean(match.Groups["version"].Value),
                Homepage = string.Create(CultureInfo.InvariantCulture, $"https://apps.apple.com/app/id{id}"),
            });
        }

        return hits;
    }

    /// <summary>mas's answer when nothing matches: an error saying so, and nothing listed.</summary>
    public static bool NothingFound(CliResult run) =>
        !run.Ok && run.Failure != CliFailure.NotStarted && run.Stderr.Contains("No apps found", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\p{Cf}")]
    private static partial Regex FormatCharacter();

    // The name is everything between the number and the last bracketed part, which is the version.
    [GeneratedRegex(@"^\s*(?<id>\d+)\s+(?<name>\S.*?)\s+\((?<version>[^()]*)\)\s*$")]
    private static partial Regex Line();
}
