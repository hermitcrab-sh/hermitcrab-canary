using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks WinGet packages against the WinGet configuration file in two steps, because the spike on a real box
/// showed neither is enough alone:
/// <list type="number">
/// <item><c>winget configure test</c> says, per resource, whether the system matches. It does NOT say why: a
/// missing package and a wrong version read the same.</item>
/// <item>Only if something doesn't match, <c>winget export --include-versions</c> says what's installed, which
/// splits "not in state" into <see cref="ItemState.Missing"/> (absent) and <see cref="ItemState.Drifted"/>
/// (present, at the wrong version).</item>
/// </list>
/// Beside the test, <c>winget list</c> gives each installed package's version and any newer one its sources have
/// (<see cref="WingetList"/>). That is information only: an update available is never a state.
/// </summary>
public sealed class WingetBackend(string configurationName = "configuration.dsc.yaml") : IBackend
{
    /// <summary>The first <c>configure test</c> on a box downloads the WinGet DSC module from the PowerShell
    /// Gallery, which is slow.</summary>
    public static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan ExportTimeout = TimeSpan.FromMinutes(2);

    /// <summary><c>winget list</c> took half a second on a box with 94 packages; it may refresh a source first.</summary>
    public static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(1);

    /// <summary>How long the check waits for <c>winget list</c> once its verdicts are in; past this the items are
    /// reported without versions, as <see cref="BrewBackend.VersionsGrace"/> does for Homebrew.</summary>
    public TimeSpan ListGrace { get; init; } = TimeSpan.FromSeconds(5);

    // Two configure runs at once contend for the same DSC module, and toolchains WinGet installs are checked by a second
    // WingetBackend beside the packages' one.
    private static readonly SemaphoreSlim ConfigureGate = new(1, 1);

    public string Name => "winget";

    public bool Handles(CatalogItem item) => item is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Winget };

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        // The shared configuration and this machine's profile's (configuration.<profile>.dsc.yaml), one at a time:
        // two winget configure runs at once would contend for the same DSC module. `winget list` is the machine's,
        // so it runs once, started beside the first test that needs it, and is cancelled on every way out, so winget
        // isn't left running when its answer isn't needed.
        using var listStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<CliResult>? list = null;
        Task<CliResult> List() => list ??= context.Transport.RunAsync(new CommandRequest("winget",
            ["list", "--accept-source-agreements", "--disable-interactivity"]) { Timeout = ListTimeout }, listStop.Token);

        try
        {
            var results = new List<ItemResult>();
            foreach (var file in items.GroupBy(i => i.Native?.File ?? configurationName))
            {
                results.AddRange(await CheckFileAsync(file.Key, [.. file], List, ListGrace, context, ct).ConfigureAwait(false));
            }

            return results;
        }
        finally
        {
            await listStop.CancelAsync().ConfigureAwait(false);
        }
    }

    private static async Task<IReadOnlyList<ItemResult>> CheckFileAsync(
        string configurationName, IReadOnlyList<CatalogItem> items, Func<Task<CliResult>> listAsync, TimeSpan grace, CheckContext context, CancellationToken ct)
    {
        var path = BackendResults.Combine(context.SourceDirectory, configurationName, context.Target);
        var yaml = await context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (yaml is null)
        {
            return BackendResults.AllFailed(items, $"No {configurationName} in the spec repo.");
        }

        var configuration = WingetConfigurationParser.Parse(yaml);
        if (configuration.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } broken)
        {
            return BackendResults.AllFailed(items, $"{configurationName} can't be read: {broken}");
        }

        var results = new List<ItemResult>();
        var resources = new List<(CatalogItem Item, WingetPackageResource Resource)>();
        foreach (var item in items)
        {
            var resource = configuration.Packages.FirstOrDefault(p => string.Equals(p.PackageId, item.Id, StringComparison.OrdinalIgnoreCase));
            if (resource is null)
            {
                results.Add(new ItemResult(item, ItemState.CheckFailed,
                    $"Not in {configurationName}, so winget doesn't check it. Add a WinGetPackage resource for it."));
            }
            else if (resource.ResourceId is null)
            {
                results.Add(new ItemResult(item, ItemState.CheckFailed,
                    $"Its WinGetPackage resource in {configurationName} has no `id`, so its verdict can't be found."));
            }
            else
            {
                resources.Add((item, resource));
            }
        }

        if (resources.Count == 0)
        {
            return results;
        }

        var list = listAsync();
        CliResult test;
        await ConfigureGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            test = await context.Transport.RunAsync(new CommandRequest("winget",
                ["configure", "test", "-f", path, "--accept-configuration-agreements", "--disable-interactivity"])
            {
                WorkingDirectory = context.SourceDirectory,
                Timeout = TestTimeout,
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            ConfigureGate.Release();
        }

        var verdicts = test.Failure is CliFailure.None or CliFailure.ExitCode
            ? WingetConfigureTest.Parse(test.Stdout + "\n" + test.Stderr)
            : new Dictionary<string, bool>();

        if (verdicts.Count == 0)
        {
            // The first line of the output is only the first resource's header; the reason comes after the agreement.
            var why = test.Failure is not (CliFailure.None or CliFailure.ExitCode) ? BackendResults.Why(test, "winget")
                : WingetConfigureTest.Failure(test.Stdout + "\n" + test.Stderr) switch
                {
                    WingetConfigureTest.NeedsSignedInDesktop => WingetConfigureTest.NeedsSignedInDesktop,
                    { } reason => $"winget configure test gave no verdicts: {BackendResults.FirstLine(reason)}",
                    null => "winget configure test gave no verdicts: no output",
                };
            results.AddRange(BackendResults.AllFailed(resources.Select(r => r.Item), why, test.Message("") is { Length: > 0 } said ? said : null));
            return results;
        }

        var installed = verdicts.Values.Any(inState => !inState)
            ? await ExportAsync(context, ct).ConfigureAwait(false)
            : null;

        // The verdicts never wait out winget list's own timeout: versions get a short grace, then are left out.
        var listed = await Task.WhenAny(list, Task.Delay(grace, ct)).ConfigureAwait(false) == list
            && await list.ConfigureAwait(false) is { Ok: true } run
                ? WingetList.Parse(run.Stdout)
                : null;
        foreach (var (item, resource) in resources)
        {
            var result = Judge(item, resource, verdicts, installed);
            results.Add(result.State is ItemState.Ok or ItemState.Drifted && listed?.GetValueOrDefault(resource.PackageId) is { } package
                ? result with { Version = Version(package) }
                : result);
        }

        return results;
    }

    /// <summary>A package winget's sources know and has nothing newer for is at the newest; one no source knows
    /// has no newest at all.</summary>
    internal static PackageVersion Version(WingetListed package) =>
        new(package.Version, package.Available ?? (package.Source is null ? null : package.Version), package.Available is not null)
        {
            Index = "winget",
        };

    internal static ItemResult Judge(
        CatalogItem item,
        WingetPackageResource resource,
        IReadOnlyDictionary<string, bool> verdicts,
        IReadOnlyDictionary<string, string>? installed)
    {
        if (!verdicts.TryGetValue(resource.ResourceId!, out var inState))
        {
            return new ItemResult(item, ItemState.CheckFailed, $"winget configure test said nothing about resource `{resource.ResourceId}`.");
        }

        if (inState)
        {
            return new ItemResult(item, ItemState.Ok, "Installed as configured.");
        }

        if (installed is null)
        {
            // configure test was clear that it doesn't match; only the reason is unknown.
            return new ItemResult(item, ItemState.Drifted,
                "Doesn't match the configuration (winget export failed, so missing and wrong-version can't be told apart).");
        }

        if (!installed.TryGetValue(resource.PackageId, out var version))
        {
            return new ItemResult(item, ItemState.Missing, "Not installed.");
        }

        return new ItemResult(item, ItemState.Drifted, resource.Version is { } wanted
            ? $"Installed at {version}; the configuration pins {wanted}."
            : $"Installed at {version}, but winget says it doesn't match the configuration.");
    }

    private static async Task<IReadOnlyDictionary<string, string>?> ExportAsync(CheckContext context, CancellationToken ct)
    {
        var file = BackendResults.Combine(context.Target.TempDirectory, $"hermitcrab-winget-{Guid.NewGuid():N}.json", context.Target);
        try
        {
            var export = await context.Transport.RunAsync(new CommandRequest("winget",
                ["export", "-o", file, "--include-versions", "--accept-source-agreements", "--disable-interactivity"])
            {
                Timeout = ExportTimeout,
            }, ct).ConfigureAwait(false);

            return export.Ok && await context.Transport.ReadFileAsync(file, ct).ConfigureAwait(false) is { } json
                ? WingetExport.Parse(json)
                : null;
        }
        finally
        {
            await context.Transport.DeleteFileAsync(file, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
