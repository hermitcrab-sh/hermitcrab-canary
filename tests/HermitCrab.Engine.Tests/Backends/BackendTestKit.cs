using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Backends;

internal static class BackendTestKit
{
    public const string Repo = "/repo";

    public static CheckContext Context(FakeTransport transport, FleetState? fleet = null) =>
        new(transport, transport.Target, Repo, fleet ?? new FleetState(transport.Target.Hostname));

    public static CatalogItem Item(SpecItem item, NativeEntry? native = null) => new(item, native) { InSpec = true };

    public static IReadOnlyList<CatalogItem> BuildCatalog(string specYaml, params NativeSource[] sources) =>
        ItemCatalog.Build(SpecLoader.Parse(specYaml).Spec ?? throw new AssertFailedException("spec didn't parse"), sources).Items;

    public static Dictionary<string, (ItemState State, string Summary)> ById(IEnumerable<ItemResult> results) =>
        results.ToDictionary(r => r.Id, r => (r.State, r.Summary));
}

/// <summary>A <see cref="FakeTransport"/> whose commands matching <c>hang</c> wait until released or cancelled, for
/// checking that a backend neither waits on nor abandons an optional command.</summary>
internal sealed class HangingTransport(FakeTransport inner, Func<CommandRequest, bool> hang) : ITransport
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A hanging command's token was cancelled: whoever started it stopped it.</summary>
    public bool HungCommandCancelled => Release.Task.IsCanceled;

    public Task<TargetInfo> DescribeAsync(CancellationToken ct = default) => inner.DescribeAsync(ct);

    public async Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default)
    {
        if (!hang(request))
        {
            return await inner.RunAsync(request, ct);
        }

        // One callback records cancellation and ends the wait, so neither can race the other.
        using var _ = ct.Register(() => Release.TrySetCanceled(ct));
        Started.TrySetResult();
        await Release.Task;
        return await inner.RunAsync(request, ct);
    }

    /// <summary>Make file reads fail as a permission error does, except the spec repo's own files.</summary>
    public bool ReadThrows { get; init; }

    public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) =>
        ReadThrows && !path.StartsWith(BackendTestKit.Repo, StringComparison.Ordinal)
            ? throw new UnauthorizedAccessException($"Access to {path} is denied.")
            : inner.ReadFileAsync(path, ct);

    public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

    public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
}
