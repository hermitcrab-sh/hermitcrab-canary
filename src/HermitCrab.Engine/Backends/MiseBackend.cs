using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks mise's tools with one <c>mise ls --global --json</c>: for every tool mise's global config asks for, the
/// version requested, the version it resolves to, and whether that's installed. mise answers for the config on disk;
/// the repo's config (<see cref="MiseConfigParser"/>) is what should be, so the two are compared:
/// <list type="bullet">
/// <item>Every version the repo's config asks for is requested on disk and installed: <b>ok</b>.</item>
/// <item>Requested but not installed, or not in the config on disk at all: <b>missing</b>.</item>
/// <item>The config on disk asks for another version than the repo's: <b>drifted</b>.</item>
/// </list>
/// The output shapes come from mise's docs and source, not a recording (see tests/…/Fixtures/mise).
///
/// <para>An installed tool also gets its <see cref="PackageVersion"/>, from <c>mise outdated --json</c>, read beside
/// the check: the newest version the config's request allows (<c>node = "22"</c> stops at 22.x), as
/// <c>mise upgrade</c> would install. That is information on an Ok item, never a state of its own.</para>
/// </summary>
public sealed class MiseBackend : IBackend
{
    /// <summary><c>mise ls</c> reads installs from disk; it may look up a version a request names but nothing installs.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(60);

    /// <summary><c>mise outdated</c> asks each tool's source for its versions, through mise's cache.</summary>
    public static readonly TimeSpan OutdatedTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long the check waits for versions after its own verdict is in; past this the items are
    /// reported without the newest version.</summary>
    public TimeSpan VersionsGrace { get; init; } = TimeSpan.FromSeconds(5);

    private static readonly Dictionary<string, string> QuietEnvironment = new()
    {
        ["NO_COLOR"] = "1",
    };

    public string Name => "mise";

    public bool Handles(CatalogItem item) => item is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Mise };

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var listed = items.Where(i => i.Native is not null).ToList();
        var results = items
            .Where(i => i.Native is null)
            .Select(i => new ItemResult(i, ItemState.CheckFailed,
                $"Not in mise's config (~/{MiseConfigParser.TargetPath}), so mise doesn't check it. Add it under [tools]."))
            .ToList();

        if (listed.Count == 0)
        {
            return results;
        }

        using var versionsStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var versions = OutdatedAsync(context, versionsStop.Token);
        // From the home directory, so a project's mise.toml where HermitCrab started doesn't come into it.
        var run = await Run(context, ["ls", "--global", "--json"], CheckTimeout, ct).ConfigureAwait(false);

        var outdated = await Task.WhenAny(versions, Task.Delay(VersionsGrace, ct)).ConfigureAwait(false) == versions
            ? await versions.ConfigureAwait(false)
            : null;
        await versionsStop.CancelAsync().ConfigureAwait(false);

        var list = MiseList.Parse(run);
        if (list.Failure is { } failure)
        {
            results.AddRange(BackendResults.AllFailed(listed, failure, run.Stderr.Trim() is { Length: > 0 } e ? e : null));
            return results;
        }

        results.AddRange(listed.Select(item => Judge(item, list, outdated)));
        return results;
    }

    internal static ItemResult Judge(CatalogItem item, MiseList list, MiseOutdated? outdated)
    {
        var entry = item.Native!;
        var requested = list.Find(entry.Id).Where(r => r.Requested is not null).ToList();
        if (requested.Count == 0)
        {
            return new ItemResult(item, ItemState.Missing,
                $"Not in mise's config on this machine (~/{MiseConfigParser.TargetPath}); a fix writes the repo's config and runs mise install.");
        }

        var wanted = entry.Requested;
        if (wanted.Count > 0 && wanted.FirstOrDefault(w => !requested.Any(r => r.Requested == w)) is not null)
        {
            return new ItemResult(item, ItemState.Drifted,
                $"mise's config here asks for {Versions(requested.Select(r => r.Requested!))}; the repo's asks for {Versions(wanted)}.");
        }

        var relevant = wanted.Count == 0 ? requested : [.. requested.Where(r => wanted.Contains(r.Requested!))];
        if (relevant.Where(r => !r.Installed).Select(r => r.Requested!).ToList() is { Count: > 0 } notInstalled)
        {
            return new ItemResult(item, ItemState.Missing, $"Not installed ({entry.Id} {Versions(notInstalled)} in mise's config).");
        }

        return new ItemResult(item, ItemState.Ok, "Installed.") { Version = Version(entry.Id, relevant[0].Version, outdated) };
    }

    // What mise outdated said, when it said anything: a tool it doesn't list is up to date, as far as mise knows.
    private static PackageVersion Version(string tool, string installed, MiseOutdated? outdated) =>
        outdated is null ? new PackageVersion(installed, null, false) { Index = "mise" }
        : outdated.Find(tool) is { } behind ? new PackageVersion(behind.Current ?? installed, behind.Latest, behind.Latest is not null) { Index = "mise" }
        : new PackageVersion(installed, installed, false) { Index = "mise" };

    private static string Versions(IEnumerable<string> versions) => string.Join(" and ", versions.Select(v => $"\"{v}\""));

    /// <summary>What <c>mise outdated --json</c> says, or null when mise couldn't say (offline, no mise, a fault):
    /// versions are extra, so their failure leaves the check alone.</summary>
    private static async Task<MiseOutdated?> OutdatedAsync(CheckContext context, CancellationToken ct)
    {
        try
        {
            var run = await Run(context, ["outdated", "--json"], OutdatedTimeout, ct).ConfigureAwait(false);
            return run.Ok ? MiseOutdated.Parse(run.Stdout) : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Task<CliResult> Run(CheckContext context, string[] args, TimeSpan timeout, CancellationToken ct) =>
        ToolLocator.RunAsync(context.Transport, ToolLocator.Mise(context.Target), mise =>
            new CommandRequest(mise, args)
            {
                WorkingDirectory = context.Target.HomeDirectory,
                Environment = QuietEnvironment,
                Timeout = timeout,
            }, ct);
}
