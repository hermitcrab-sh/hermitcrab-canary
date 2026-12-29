using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks dotfiles with one <c>chezmoi status --exclude=scripts</c> over the spec repo, which is chezmoi's
/// source. chezmoi exits 0 whether or not anything has drifted, so the verdict comes from each line's second
/// status letter: what <c>chezmoi apply</c> would do now. Output recorded on a real Mac is in
/// tests/…/Fixtures/chezmoi.
///
/// <para>The diff for one file is NOT part of the check: <see cref="DiffAsync"/> fetches it when a detail pane
/// asks, so a status of hundreds of files doesn't run hundreds of diffs.</para>
/// </summary>
public sealed class ChezmoiBackend : IBackend
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public string Name => "chezmoi";

    public bool Handles(CatalogItem item) => item.Kind == ItemKind.Dotfile;

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var managed = items.Where(i => i.Native is not null).ToList();
        var results = items
            .Where(i => i.Native is null)
            .Select(i => new ItemResult(i, ItemState.CheckFailed,
                $"chezmoi doesn't manage {i.Item.Path}. Add it with `chezmoi add {i.Item.Path}`."))
            .ToList();

        if (managed.Count == 0)
        {
            return results;
        }

        var run = await RunAsync(context, ["status", "--exclude=scripts"], ct).ConfigureAwait(false);
        if (OnePassword.NeededBy(run))
        {
            // Its stderr can name the secret's vault and item, so it isn't kept as the detail.
            results.AddRange(managed.Select(i => new ItemResult(i, ItemState.CheckFailed, OnePassword.TemplateNeedsIt(context.Target)) { NeedsOnePassword = true }));
            return results;
        }

        if (!run.Ok)
        {
            var why = run.Failure == CliFailure.ExitCode
                ? BackendResults.FirstLine(run.Message("chezmoi status failed."))
                : BackendResults.Why(run, "chezmoi");
            results.AddRange(BackendResults.AllFailed(managed, why, run.Stderr.Trim() is { Length: > 0 } e ? e : null));
            return results;
        }

        var pending = ChezmoiStatus.Parse(run.Stdout);
        foreach (var item in managed)
        {
            results.Add(pending.TryGetValue(item.Native!.Id, out var action)
                ? Judge(item, action)
                : new ItemResult(item, ItemState.Ok, "Matches the source."));
        }

        return results;
    }

    /// <summary>What <c>chezmoi apply</c> would change in this one file, as a diff (<c>-</c> on disk, <c>+</c> after
    /// apply). Null when chezmoi can't say.</summary>
    public static async Task<string?> DiffAsync(CatalogItem item, CheckContext context, CancellationToken ct = default)
    {
        if (item.Kind != ItemKind.Dotfile || item.Native is null)
        {
            return null;
        }

        var path = BackendResults.Combine(context.Target.HomeDirectory, item.Native.Id, context.Target);
        var run = await RunAsync(context, ["--no-pager", "diff", path], ct).ConfigureAwait(false);
        return run.Ok ? run.Stdout : null;
    }

    /// <summary>The files chezmoi manages, for the catalog: <c>chezmoi managed --include=files,symlinks</c>.
    /// Null, with the reason, when chezmoi can't answer.</summary>
    public static async Task<(NativeSource? Source, string? Failure)> LoadManagedAsync(CheckContext context, CancellationToken ct = default)
    {
        var run = await RunAsync(context, ["managed", "--include=files,symlinks"], ct).ConfigureAwait(false);
        return run.Ok
            ? (ChezmoiManagedParser.Parse(run.Stdout), null)
            : (null, Failure(run, context, "chezmoi managed failed."));
    }

    /// <summary>What chezmoi would write to a managed file here: <c>chezmoi cat</c>, with a template rendered for this
    /// machine (its OS, its profile). <paramref name="relativePath"/> is under the home directory, forward slashes.
    /// Null, with the reason, when chezmoi can't say.</summary>
    public static async Task<(string? Text, string? Failure)> CatAsync(CheckContext context, string relativePath, CancellationToken ct = default)
    {
        var path = BackendResults.Combine(context.Target.HomeDirectory, relativePath, context.Target);
        var run = await RunAsync(context, ["cat", path], ct).ConfigureAwait(false);
        return run.Ok
            ? (run.Stdout, null)
            : (null, Failure(run, context, "chezmoi cat failed."));
    }

    // chezmoi's own words, or, when a template needed 1Password, plain ones that don't repeat the secret's reference.
    private static string Failure(CliResult run, CheckContext context, string fallback) =>
        OnePassword.NeededBy(run) ? OnePassword.TemplateNeedsIt(context.Target)
        : run.Failure == CliFailure.ExitCode ? BackendResults.FirstLine(run.Message(fallback))
        : BackendResults.Why(run, "chezmoi");

    private static ItemResult Judge(CatalogItem item, char action) => action switch
    {
        'A' => new ItemResult(item, ItemState.Missing, "Not on disk; chezmoi apply would create it."),
        'M' => new ItemResult(item, ItemState.Drifted, "Differs from the source; chezmoi apply would change it."),
        'D' => new ItemResult(item, ItemState.Drifted, "chezmoi apply would delete it."),
        _ => new ItemResult(item, ItemState.Drifted, $"chezmoi reports a pending change ({action})."),
    };

    private static Task<CliResult> RunAsync(CheckContext context, string[] args, CancellationToken ct) =>
        ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target), exe =>
            new CommandRequest(exe, ["--source", context.SourceDirectory, "--no-tty", .. args])
            {
                Timeout = Timeout,
            }, ct);
}

/// <summary>Reads <c>chezmoi status</c>: two status letters, a space, then the path relative to home.</summary>
public static class ChezmoiStatus
{
    /// <summary>Path → what <c>chezmoi apply</c> would do to it (the SECOND letter: <c>A</c>, <c>M</c>, <c>D</c>,
    /// <c>R</c>). Lines whose second letter is a space aren't pending, so they're left out, and so are scripts.</summary>
    public static IReadOnlyDictionary<string, char> Parse(string output)
    {
        var pending = new Dictionary<string, char>(StringComparer.Ordinal);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 4 || line[2] != ' ')
            {
                continue;
            }

            var action = line[1];
            if (action is ' ' or 'R')
            {
                continue;
            }

            pending[DotfilePaths.Normalize(line[3..])] = action;
        }

        return pending;
    }
}
