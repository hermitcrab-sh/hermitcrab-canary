using System.Text.Json;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks <c>folder</c> items, on Windows (the catalog makes every one Windows only): a known folder against where
/// Windows records it, read in one PowerShell run for them all (<see cref="WindowsFolders.CheckScript"/>), and Dropbox's
/// against the folder its <c>info.json</c> names, for either of its accounts.
/// </summary>
public sealed class FolderBackend : IBackend
{
    /// <summary>A registry read; one that takes longer than this is hung.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    public string Name => "folders";

    public bool Handles(CatalogItem item) => item.Kind == ItemKind.Folder;

    public async Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var script = WindowsFolders.CheckScript();
        var request = ShellCommand.For(context.Target, script) with { Timeout = CheckTimeout };
        var run = await context.Transport.RunAsync(request, ct).ConfigureAwait(false);
        if (run.Failure == CliFailure.NotStarted)
        {
            run = await context.Transport.RunAsync(ShellCommand.WindowsPowerShellFallback(script) with { Timeout = CheckTimeout }, ct).ConfigureAwait(false);
        }

        if (!run.Ok)
        {
            return BackendResults.AllFailed(items, $"Couldn't read where Windows' folders are: {BackendResults.Why(run, "PowerShell")}", run.Stdout + run.Stderr);
        }

        var paths = WindowsFolders.ParseCheck(run.Stdout);
        var results = new List<ItemResult>(items.Count);
        foreach (var item in items)
        {
            results.Add(item.Item.Folder == WindowsFolders.Dropbox
                ? await DropboxAsync(item, paths.GetValueOrDefault("LOCALAPPDATA"), context, ct).ConfigureAwait(false)
                : Known(item, paths));
        }

        return results;
    }

    private static ItemResult Known(CatalogItem item, IReadOnlyDictionary<string, string> paths)
    {
        var wanted = item.Item.Path!;
        var display = WindowsFolders.Display(item.Item.Folder);
        var now = paths.GetValueOrDefault(item.Item.Folder!);
        var detail = $"Windows has it at: {(now is { Length: > 0 } ? now : "(nowhere)")}\nThe spec puts it at: {wanted}";
        return now switch
        {
            null => new ItemResult(item, ItemState.CheckFailed, $"Windows' answer had no line for {display}.") { Detail = detail },
            "" => new ItemResult(item, ItemState.Drifted, $"Windows has no record of where {display} is; the spec puts it at {wanted}.") { Detail = detail },
            _ when WindowsFolders.SamePath(now, wanted) => new ItemResult(item, ItemState.Ok, $"{display} is {wanted}.") { Detail = detail },
            _ => new ItemResult(item, ItemState.Drifted, $"{display} is {now}, not {wanted}.") { Detail = detail },
        };
    }

    // Dropbox writes info.json when an account signs in, with each account's folder: "personal" and "business".
    private static async Task<ItemResult> DropboxAsync(CatalogItem item, string? localAppData, CheckContext context, CancellationToken ct)
    {
        var wanted = item.Item.Path!;
        var file = BackendResults.Combine(
            localAppData is { Length: > 0 } ? localAppData : BackendResults.Combine(context.Target.HomeDirectory, "AppData/Local", context.Target),
            "Dropbox/info.json", context.Target);
        var text = await context.Transport.ReadFileAsync(file, ct).ConfigureAwait(false);
        if (text is null)
        {
            return new ItemResult(item, ItemState.Missing, $"Dropbox isn't signed in here: there's no {file}.")
            {
                Detail = $"The spec puts Dropbox's folder at {wanted}.",
            };
        }

        var found = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var account in document.RootElement.EnumerateObject())
                {
                    if (account.Value.ValueKind == JsonValueKind.Object
                        && account.Value.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String
                        && path.GetString() is { Length: > 0 } at)
                    {
                        found.Add(at);
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            return new ItemResult(item, ItemState.CheckFailed, $"Couldn't read {file}: {ex.Message}");
        }

        var detail = $"Dropbox's folder{(found.Count == 1 ? " is" : "s are")}: {(found.Count == 0 ? "(none)" : string.Join(", ", found))}\nThe spec puts it at: {wanted}";
        return found.Any(f => WindowsFolders.SamePath(f, wanted))
            ? new ItemResult(item, ItemState.Ok, $"Dropbox's folder is {wanted}.") { Detail = detail }
            : found.Count == 0
                ? new ItemResult(item, ItemState.Missing, $"{file} names no Dropbox folder; the spec puts it at {wanted}.") { Detail = detail }
                : new ItemResult(item, ItemState.Drifted, $"Dropbox's folder is {string.Join(" and ", found)}, not {wanted}.") { Detail = detail };
    }
}
