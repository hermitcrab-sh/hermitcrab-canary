using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks a <c>setting</c> by running its own <c>check</c> command from the spec repo: exit 0 means the setting
/// is in place, any other exit code means it has drifted. A check that can't run at all (no shell, a timeout)
/// is <see cref="ItemState.CheckFailed"/>, never drift. The check must actually compare: a bare
/// <c>hidutil property --get UserKeyMapping</c> exits 0 whatever the mapping is.
/// </summary>
public sealed class SettingBackend : IBackend
{
    /// <summary>Settings are quick queries; one that takes longer than this is hung.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    public string Name => "setting";

    public bool Handles(CatalogItem item) => item.Kind == ItemKind.Setting;

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        // One at a time: settings checks are cheap, and several `defaults` or registry writers racing each other
        // is a worse failure than a slower check.
        var results = new List<ItemResult>(items.Count);
        foreach (var item in items)
        {
            results.Add(await CheckOneAsync(item, context, ct).ConfigureAwait(false));
        }

        return results;
    }

    private static async Task<ItemResult> CheckOneAsync(CatalogItem item, CheckContext context, CancellationToken ct)
    {
        // One only a person can change waits on them (manual), rather than being drift a fix could put right.
        if (item.Item.SetupWait || item.ByHand is not null)
        {
            return await Checker.CheckSetupAsync(new ItemResult(item, ItemState.Ok, "The check passed."), context, ct).ConfigureAwait(false);
        }

        var script = item.Item.Check!;
        var result = await ShellCommand.RunAsync(context, script, CheckTimeout, ct).ConfigureAwait(false);
        var output = string.Join('\n', new[] { result.Stdout.Trim(), result.Stderr.Trim() }.Where(s => s.Length > 0));
        var detail = output.Length > 0 ? $"$ {script}\n{output}" : $"$ {script}";

        return result.Failure switch
        {
            CliFailure.None => new ItemResult(item, ItemState.Ok, "The check passed.") { Detail = detail },
            // A built-in administrator setting is drifted, and waits on an administrator's approval, as official Python's
            // MSI does: setup names it without failing, and only its own yes in HermitCrab sets it.
            CliFailure.ExitCode when result.ExitCode == 1 && MachineSetting.Matches(item.Item, context.Target.Os) =>
                new ItemResult(item, ItemState.Drifted, MachineSetting.NotInPlace) { Detail = detail, NeedsPerson = PersonNeeded.Administrator },
            CliFailure.ExitCode => new ItemResult(item, ItemState.Drifted,
                BackendResults.FirstLine(output) is { Length: > 0 } said
                    ? $"The check exited {result.ExitCode}: {said}"
                    : $"The check exited {result.ExitCode}.") { Detail = detail },
            _ => new ItemResult(item, ItemState.CheckFailed, BackendResults.Why(result, "The check")) { Detail = detail },
        };
    }
}
