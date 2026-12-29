using System.Globalization;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>Manual steps and wishes: nothing to run, only whether someone ticked them in this machine's fleet
/// file. Ticked is <see cref="ItemState.Ok"/>; not yet ticked is <see cref="ItemState.Manual"/>, which waits on
/// a person rather than on a fix.</summary>
public sealed class ManualBackend : IBackend
{
    public string Name => "manual";

    public bool Handles(CatalogItem item) => item.Kind is ItemKind.Manual or ItemKind.Wish;

    public Task<IReadOnlyList<ItemResult>> CheckAsync(
        IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
    {
        IReadOnlyList<ItemResult> results = [.. items.Select(item =>
            context.Fleet.Manual.TryGetValue(item.Id, out var tick)
                ? new ItemResult(item, ItemState.Ok, tick.On is { } on
                    ? $"Done on {on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}."
                    : "Done.")
                : new ItemResult(item, ItemState.Manual, item.Kind == ItemKind.Wish
                    ? "Not automated yet; tick it once it's done by hand."
                    : "Not done on this machine yet."))];
        return Task.FromResult(results);
    }
}
