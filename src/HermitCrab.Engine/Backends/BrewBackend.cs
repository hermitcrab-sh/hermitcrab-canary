using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks Homebrew packages with one <c>brew bundle check --verbose --no-upgrade</c> over the Brewfile, and another
/// over this machine's profile's <c>Brewfile.&lt;profile&gt;</c> when it has packages there. Output
/// recorded on a real Mac is in tests/…/Fixtures/brew.
///
/// <para><b>Outdated is not drift.</b> <c>--no-upgrade</c> asks only "is it installed". Without it, brew reports
/// an outdated package with the same line as a missing one, and a Brewfile doesn't pin versions, so being
/// behind the latest release isn't a departure from the spec.</para>
///
/// <para>An installed package also gets its <see cref="PackageVersion"/>, from <see cref="BrewInfo"/>: the version
/// installed, the newest Homebrew knows of, and whether an update is available. That is information on an Ok item,
/// never a state of its own.</para>
/// </summary>
public sealed class BrewBackend(string brewfileName = "Brewfile") : IBackend
{
    /// <summary><c>brew bundle check</c> walks every installed keg; a large machine takes several seconds.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(120);

    /// <summary><c>brew info --installed</c> reads every installed keg's metadata; about a second on a Mac with 200.</summary>
    public static readonly TimeSpan InfoTimeout = TimeSpan.FromSeconds(60);

    /// <summary>How long the check waits for versions after its own verdict is in. <c>brew info</c> normally
    /// finishes first (a second against several); past this the items are reported without versions.</summary>
    public TimeSpan VersionsGrace { get; init; } = TimeSpan.FromSeconds(5);

    private static readonly Dictionary<string, string> QuietEnvironment = new()
    {
        ["HOMEBREW_NO_AUTO_UPDATE"] = "1", // a check must not update Homebrew itself
        ["HOMEBREW_NO_ENV_HINTS"] = "1",
        ["HOMEBREW_NO_COLOR"] = "1",
    };

    public string Name => "brew";

    public bool Handles(CatalogItem item) => item is { Kind: ItemKind.Package, Item.Backend: PackageBackend.Brew };

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var listed = items.Where(i => i.Native is not null).ToList();
        var results = items
            .Where(i => i.Native is null)
            .Select(i => new ItemResult(i, ItemState.CheckFailed,
                $"Not in the {brewfileName}, so brew bundle doesn't check it. Add it to the {brewfileName}."))
            .ToList();

        if (listed.Count == 0)
        {
            return results;
        }

        // The shared Brewfile and this machine's profile's (Brewfile.<profile>) are checked one run each. Versions
        // are the machine's, not a file's, so they're read once, beside the checks, for every file's packages, and
        // stopped once every file has its verdict.
        using var versionsStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var versions = VersionsAsync(context, versionsStop.Token);
        var checks = listed.GroupBy(i => i.Native!.File ?? brewfileName).Select(g => CheckFileAsync(g.Key, [.. g], versions, VersionsGrace, context, ct));
        foreach (var checkedFile in await Task.WhenAll(checks).ConfigureAwait(false))
        {
            results.AddRange(checkedFile);
        }

        await versionsStop.CancelAsync().ConfigureAwait(false);
        return results;
    }

    private static async Task<IReadOnlyList<ItemResult>> CheckFileAsync(
        string name, IReadOnlyList<CatalogItem> listed, Task<BrewInfo?> versions, TimeSpan grace, CheckContext context, CancellationToken ct)
    {
        var brewfile = BackendResults.Combine(context.SourceDirectory, name, context.Target);
        var run = await ToolLocator.RunAsync(context.Transport, ToolLocator.Brew, brew =>
            new CommandRequest(brew, ["bundle", "check", "--verbose", "--no-upgrade", $"--file={brewfile}"])
            {
                WorkingDirectory = context.SourceDirectory,
                Environment = QuietEnvironment,
                // It asks brew services whether an entry with start_service or restart_service is started.
                RemovedEnvironment = InstalledScan.NotUnderTmux,
                Timeout = CheckTimeout,
            }, ct).ConfigureAwait(false);

        // The verdict never waits out brew info's own timeout: versions get a short grace once it's in, then are left out.
        var info = await Task.WhenAny(versions, Task.Delay(grace, ct)).ConfigureAwait(false) == versions
            ? await versions.ConfigureAwait(false)
            : null;

        var verdict = BrewBundleCheck.Parse(run);
        if (verdict.Failure is { } failure)
        {
            return BackendResults.AllFailed(listed, failure, run.Stderr.Trim() is { Length: > 0 } e ? e : null);
        }

        return [.. listed.Select(item => verdict.IsMissing(item.Native!)
            ? new ItemResult(item, ItemState.Missing, $"Not installed ({Describe(item.Native!)} in the {name}).")
            : new ItemResult(item, ItemState.Ok, "Installed.") { Version = info?.Find(item.Native!) })];
    }

    /// <summary>Every installed package's versions, read beside the check (it takes about a second, the check
    /// several), or null when brew couldn't say: versions are extra, so their failure leaves the check alone.</summary>
    private static async Task<BrewInfo?> VersionsAsync(CheckContext context, CancellationToken ct)
    {
        try
        {
            var info = ToolLocator.RunAsync(context.Transport, ToolLocator.Brew, brew =>
                new CommandRequest(brew, ["info", "--json=v2", "--installed"])
                {
                    Environment = QuietEnvironment,
                    Timeout = InfoTimeout,
                }, ct);
            var index = context.Transport.RunAsync(BrewIndex.Request(QuietEnvironment), ct);

            var parsed = await info.ConfigureAwait(false) is { Ok: true } run ? BrewInfo.Parse(run.Stdout) : null;
            var updatedAt = BrewIndex.Parse(await index.ConfigureAwait(false));
            return parsed?.WithIndexUpdatedAt(updatedAt);
        }
        catch (OperationCanceledException)
        {
            return null;   // stopped after the grace ran out, or the whole check was cancelled
        }
        catch (Exception)
        {
            return null;   // a fault in optional data never turns the check's own verdict into "check failed"
        }
    }

    private static string Describe(NativeEntry entry) => entry.Subtype is { } kind ? $"{kind} \"{entry.Id}\"" : $"\"{entry.Id}\"";
}

/// <summary>What one <c>brew bundle check --verbose</c> said.</summary>
/// <param name="Unsatisfied">The subject of each <c>→ … needs to be installed</c> line, e.g. "Formula cowsay".</param>
/// <param name="Failure">Why there's no verdict at all, or null when there is one.</param>
public sealed record BrewBundleCheck(IReadOnlyList<string> Unsatisfied, string? Failure)
{
    private const string Arrow = "→ ";
    private const string Needs = " needs to be ";

    /// <summary>
    /// Exit 0 is "all satisfied". Exit 1 WITH <c>→</c> lines lists what's missing. Any other outcome, including
    /// exit 1 with no <c>→</c> lines (an invalid or missing Brewfile), means nothing was checked. Lines other than
    /// the arrows are ignored, because brew mixes in warnings about the machine's own kegs.
    /// </summary>
    public static BrewBundleCheck Parse(CliResult result)
    {
        if (result.Failure is not (CliFailure.None or CliFailure.ExitCode))
        {
            return new([], BackendResults.Why(result, "brew"));
        }

        var unsatisfied = (result.Stderr + "\n" + result.Stdout)
            .Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(Arrow, StringComparison.Ordinal) && line.Contains(Needs, StringComparison.Ordinal))
            .Select(line => line[Arrow.Length..line.IndexOf(Needs, StringComparison.Ordinal)])
            .ToList();

        if (result.Ok || unsatisfied.Count > 0)
        {
            return new(unsatisfied, null);
        }

        var error = (result.Stderr + "\n" + result.Stdout)
            .Split('\n', StringSplitOptions.TrimEntries)
            .FirstOrDefault(line => line.StartsWith("Error:", StringComparison.Ordinal));
        return new([], error ?? BackendResults.Why(result, "brew bundle check"));
    }

    /// <summary>Whether brew listed <paramref name="entry"/> as missing. Brew prefixes the name with its type
    /// ("Formula", "Cask", "App") and may print a tap-qualified name in full or short, so match on the end.</summary>
    public bool IsMissing(NativeEntry entry)
    {
        var shortName = entry.Id[(entry.Id.LastIndexOf('/') + 1)..];
        return Unsatisfied.Any(subject =>
            subject.EndsWith(" " + entry.Id, StringComparison.OrdinalIgnoreCase)
            || subject.EndsWith(" " + shortName, StringComparison.OrdinalIgnoreCase));
    }
}
