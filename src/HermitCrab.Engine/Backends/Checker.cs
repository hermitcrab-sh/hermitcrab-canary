using System.Runtime.CompilerServices;
using System.Threading.Channels;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>
/// Checks every item in a catalog and streams the verdicts as they arrive.
/// <list type="number">
/// <item>Items that can't be checked on this target, or whose tool is turned off, become "can't check here" first,
/// without running anything.</item>
/// <item>Every other item goes to the one backend that <see cref="IBackend.Handles"/> it. Backends run in
/// parallel, so a slow <c>brew bundle check</c> doesn't hold up the setting checks.</item>
/// <item>Results stream back as each backend finishes, which is what lets a TUI fill in while the check runs.</item>
/// </list>
/// Every item gets exactly one result. A backend that throws, or forgets an item, produces
/// <see cref="ItemState.CheckFailed"/> results rather than losing items from the list.
/// </summary>
public sealed class Checker(IReadOnlyList<IBackend> backends)
{
    /// <summary>The backends that ship with the engine.</summary>
    public static Checker Default() =>
        new([new ChezmoiBackend(), new SettingBackend(), new ManualBackend(), new BrewBackend(), new WingetBackend(), new MiseBackend(), new ToolchainBackend(), new FolderBackend(), new FontBackend()]);

    /// <summary>Check <paramref name="items"/> and yield one result per item, in the order they finish. Stopping
    /// the enumeration early cancels the checks still running.</summary>
    public async IAsyncEnumerable<ItemResult> CheckAsync(
        IReadOnlyList<CatalogItem> items,
        CheckContext context,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var groups = new Dictionary<IBackend, List<CatalogItem>>(ReferenceEqualityComparer.Instance);
        foreach (var item in items)
        {
            if (Applicability.CantCheckHere(item, context.Target, context.Profile) is { } cantCheck)
            {
                yield return cantCheck;
                continue;
            }

            if (BackendSwitches.TurnedOff(item, context) is { } turnedOff)
            {
                yield return turnedOff;
                continue;
            }

            // A recipe the library hasn't got, or that has nothing for this package here, leaves its setup with no check.
            if (item.RecipeProblem is { } noRecipe)
            {
                yield return new ItemResult(item, ItemState.CheckFailed, noRecipe);
                continue;
            }

            if (backends.FirstOrDefault(b => b.Handles(item)) is not { } backend)
            {
                yield return new ItemResult(item, ItemState.CheckFailed, $"HermitCrab can't check {Name(item.Kind)} items yet.");
                continue;
            }

            if (!groups.TryGetValue(backend, out var group))
            {
                groups[backend] = group = [];
            }

            group.Add(item);
        }

        if (groups.Count == 0)
        {
            yield break;
        }

        // Linked so that a consumer who stops reading early (breaks out of the loop) stops the tools too,
        // rather than leaving them running unobserved.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = Channel.CreateUnbounded<ItemResult>(new UnboundedChannelOptions { SingleReader = true });
        var running = groups.Select(g => RunAsync(g.Key, g.Value, context, channel.Writer, stop.Token)).ToList();
        _ = Task.WhenAll(running).ContinueWith(
            t => channel.Writer.TryComplete(t.Exception?.GetBaseException()),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        try
        {
            await foreach (var result in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return result;
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Check everything and return the results grouped the way a status list shows them: by
    /// <see cref="ItemStates.DisplayOrder"/>, then by id.</summary>
    public async Task<IReadOnlyList<ItemResult>> CheckAllAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        var results = new List<ItemResult>(items.Count);
        await foreach (var result in CheckAsync(items, context, ct).ConfigureAwait(false))
        {
            results.Add(result);
        }

        return [.. results
            .OrderBy(r => IndexOf(r.State))
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)];
    }

    private static async Task RunAsync(
        IBackend backend, List<CatalogItem> items, CheckContext context, ChannelWriter<ItemResult> writer, CancellationToken ct)
    {
        IReadOnlyList<ItemResult> results;
        try
        {
            results = await backend.CheckAsync(items, context, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            // A bug in a backend is still a check that produced no answer; the user sees which tool and why.
            results = BackendResults.AllFailed(items, $"The {backend.Name} check crashed: {ex.Message}", ex.ToString());
        }

        // Hold the backend to its contract: one result per item it was given, and none for items it wasn't.
        var answered = new HashSet<CatalogItem>(ReferenceEqualityComparer.Instance);
        var pending = new List<ItemResult>();
        foreach (var result in results)
        {
            if (items.Contains(result.Item, ReferenceEqualityComparer.Instance) && answered.Add(result.Item))
            {
                if (result is { State: ItemState.Ok, Item.Kind: ItemKind.Package, Item.SetupCheck: not null })
                {
                    pending.Add(result);
                }
                else
                {
                    await writer.WriteAsync(result, ct).ConfigureAwait(false);
                }
            }
        }

        foreach (var item in items.Where(i => !answered.Contains(i)))
        {
            await writer.WriteAsync(
                new ItemResult(item, ItemState.CheckFailed, $"The {backend.Name} check gave no answer for this item."), ct).ConfigureAwait(false);
        }

        foreach (var package in pending)
        {
            var verdict = await CheckSetupAsync(package, context, ct).ConfigureAwait(false);
            await writer.WriteAsync(verdict, ct).ConfigureAwait(false);
        }
    }

    internal static async Task<ItemResult> CheckSetupAsync(ItemResult package, CheckContext context, CancellationToken ct)
    {
        Processes.CliResult check;
        try
        {
            check = await ShellCommand.RunAsync(context, package.Item.SetupCheck!, SettingBackend.CheckTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return package with { State = ItemState.CheckFailed, Summary = $"Setup check failed: {BackendResults.FirstLine(ex.Message)}" };
        }

        if (check.Ok)
        {
            var summary = package.Item.Kind == ItemKind.Package ? "Installed and set up." : "Set up.";
            return package.State == ItemState.Ok ? package : package with { State = ItemState.Ok, Summary = summary };
        }

        if (check.ExitCode == 1)
        {
            var instruction = check.Message(package.Item.ByHand?.Instructions ?? package.Item.Item.Note ?? package.Item.Recipe?.Instructions ?? "Finish setup in the app.");
            var prefix = package.Item.Kind == ItemKind.Package ? "Installed. " : "";
            return package with { State = ItemState.Manual, Summary = prefix + BackendResults.FirstLine(instruction) };
        }

        return package with { State = ItemState.CheckFailed, Summary = $"Setup check: {BackendResults.Why(check, "The setup check")}" };
    }

    private static int IndexOf(ItemState state)
    {
        var index = 0;
        foreach (var s in ItemStates.DisplayOrder)
        {
            if (s == state)
            {
                return index;
            }

            index++;
        }

        return index;
    }

    private static string Name(ItemKind kind) => kind.ToString().ToLowerInvariant();
}
