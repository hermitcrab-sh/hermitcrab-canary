using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

/// <summary>
/// <c>winget search &lt;query&gt;</c>, which matches the query anywhere in a package's name, id, moniker, tags or
/// commands, across every source winget has (<c>winget</c>, and <c>msstore</c> when it's set up). winget 1.29 has no
/// structured output for it, so the table is read as <c>winget list</c>'s is (<see cref="WingetSearchOutput"/>).
/// What's installed comes from one <c>winget list</c>. Results from <c>winget</c>'s own source come first.
/// </summary>
public sealed class WingetSearchSource(ITransport transport) : IPackageSource
{
    /// <summary>winget sorts its best matches first; past this many the rest are the query in a tag.</summary>
    internal const int Count = 50;

    private readonly Lock _gate = new();
    private Task<IReadOnlySet<string>?>? _installed;

    public string Name => "WinGet";

    /// <summary>A search may refresh a source's index first.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(45);

    public Task WarmAsync(CancellationToken ct = default) => Installed().WaitAsync(ct);

    public async Task<SourceResult> SearchAsync(string query, CancellationToken ct = default)
    {
        if (BrewSearchSource.CommandQuery(query) is not { } text)
        {
            return new SourceResult(Name, SearchOutcome.Answered, []);
        }

        var run = await transport.RunAsync(new CommandRequest("winget",
            ["search", "--query", text, "--count", $"{Count}", "--accept-source-agreements", "--disable-interactivity"]) { Timeout = Timeout }, ct).ConfigureAwait(false);
        if (run.Failure == CliFailure.NotStarted)
        {
            return SourceResult.Unavailable(Name, "winget isn't installed here (App Installer, from the Microsoft Store).");
        }

        var hits = WingetSearchOutput.Parse(run.Stdout);
        if (hits is null)
        {
            return WingetSearchOutput.NothingFound(run)
                ? new SourceResult(Name, SearchOutcome.Answered, [])
                : SourceResult.Failed(Name, run.Ok
                    ? "winget's table couldn't be read: only English headers are."
                    : $"winget search failed: {BackendResults.Why(run, "winget")}");
        }

        // winget's own source first, each source in winget's order: what's from another (the Store) can't be added, so
        // it never comes before, or is highlighted ahead of, what can (PackageRef.FromOtherWingetSource).
        var installed = await Installed().WaitAsync(ct).ConfigureAwait(false);
        return new SourceResult(Name, SearchOutcome.Answered,
            [.. hits.OrderBy(h => h.Ref.FromOtherWingetSource).Select(h => h with { Installed = installed?.Contains(h.Id) })]);
    }

    private Task<IReadOnlySet<string>?> Installed()
    {
        lock (_gate)
        {
            return _installed ??= ListInstalledAsync();
        }
    }

    private async Task<IReadOnlySet<string>?> ListInstalledAsync()
    {
        var run = await transport.RunAsync(new CommandRequest("winget",
            ["list", "--accept-source-agreements", "--disable-interactivity"]) { Timeout = Timeout }).ConfigureAwait(false);
        return WingetList.Parse(run.Stdout)?.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The table <c>winget search</c> prints: Name, Id, Version, Match, Source (recorded in tests/…/Fixtures/winget).
/// Redirected, winget sizes each column to its longest cell and cuts nothing short. Match is empty when the name or
/// id matched; Source is left out when <c>--source</c> names one. An msstore package's version is <c>Unknown</c>.
/// </summary>
public static class WingetSearchOutput
{
    /// <summary>winget's code for "No package found matching input criteria."</summary>
    internal const int NoPackageFound = unchecked((int)0x8A150014);

    /// <summary>What it found, in winget's order; null when there's no table this can read.</summary>
    public static IReadOnlyList<PackageHit>? Parse(string output)
    {
        if (WingetTable.Read(output, "Id", "Version") is not { } table)
        {
            return null;
        }

        var hits = new List<PackageHit>();
        foreach (var row in table.Rows)
        {
            if (table.Cell(row, "Id") is not { } id || table.Cell(row, "Name") is not { } name)
            {
                continue;
            }

            var version = table.Cell(row, "Version");
            var source = table.Cell(row, "Source") ?? "winget";
            if (new[] { id, name, version, source }.Any(WingetTable.IsCut))
            {
                continue;   // a cut-off id can't be written to the configuration
            }

            hits.Add(new PackageHit(new PackageRef(PackageSourceKind.Winget, id) { Channel = source }, name)
            {
                Version = version is null or "Unknown" ? null : version,
                // winget search shows no description; its Match column says why the package is here.
                Description = table.Cell(row, "Match") is { } match ? $"Matched by {match}" : null,
            });
        }

        return hits;
    }

    /// <summary>winget's answer when nothing matches: no table, and its own exit code for it.</summary>
    public static bool NothingFound(CliResult run) =>
        run.ExitCode == NoPackageFound || run.Stdout.Contains("No package found matching input criteria.", StringComparison.Ordinal);
}
