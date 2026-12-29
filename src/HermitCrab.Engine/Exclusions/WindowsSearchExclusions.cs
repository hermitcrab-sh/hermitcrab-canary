namespace HermitCrab.Engine.Exclusions;

/// <summary>
/// Folders kept out of Windows Search on this machine, for <c>hermitcrab exclude</c>: the rules Indexing Options shows,
/// which need no administrator.
///
/// <para>Search only: File History's own exclusions are for an API Microsoft has deprecated, and aren't done yet.</para>
/// </summary>
public sealed class WindowsSearchExclusions(IWindowsSearch search) : IFolderExclusions
{
    private readonly BoundedCalls _calls = new("Windows Search didn't answer in time.");

    /// <summary>How long Windows Search may take for one answer: less than a setting's check gets.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <inheritdoc/>
    public Task<ExclusionResult> CheckAsync(string path, ExclusionKind kind, CancellationToken ct = default) =>
        AtAsync(path, kind, folder => ReadAsync(path, folder, ct), ct);

    /// <inheritdoc/>
    public Task<ExclusionResult> SetAsync(string path, ExclusionKind kind, bool excluded, CancellationToken ct = default) =>
        AtAsync(path, kind, async folder =>
        {
            var wanted = excluded ? ExclusionState.Excluded : ExclusionState.Included;
            var before = await ReadAsync(path, folder, ct).ConfigureAwait(false);
            if (before.State == wanted)
            {
                return before;
            }

            // A folder that's out for another reason has no rule of its own to take away.
            if (excluded || (await ListAsync(ct).ConfigureAwait(false)).Any(r => !r.IsDefault && r.Path.Equals(folder, StringComparison.OrdinalIgnoreCase)))
            {
                await CallAsync(s => { s.Set(folder, excluded); return true; }, ct).ConfigureAwait(false);
            }

            var after = await ReadAsync(path, folder, ct).ConfigureAwait(false);
            return (excluded, after.State == wanted) switch
            {
                (true, true) => after,
                (true, false) => after with { Summary = $"{path} is included in Windows Search still: Windows said it was done, but it isn't." },
                (false, false) => after with { Summary = $"{path} is excluded from Windows Search still: a folder above it is excluded, or it's somewhere Windows Search doesn't index." },

                // Seen on Windows Server 2025: with the rule gone, the running service went on ignoring the folder, new files
                // and all. An include rule, a reindex and its changed-items sink made no difference; restarting it did.
                (false, true) => after with { Summary = $"{after.Summary} Its files can stay out until Windows restarts (or its Windows Search service does), and those already in it until they change after that." },
            };
        }, ct);

    /// <summary>Every rule that keeps a place out, Windows' own included. Throws
    /// <see cref="SearchUnavailableException"/> when Windows can't be asked.</summary>
    public Task<IReadOnlyList<WindowsSearchRule>> ListAsync(CancellationToken ct = default) => CallAsync(s => s.Excluded(), ct);

    private async Task<ExclusionResult> AtAsync(string path, ExclusionKind kind, Func<string, Task<ExclusionResult>> then, CancellationToken ct)
    {
        if (kind != ExclusionKind.Search)
        {
            return new(path, kind, ExclusionState.Unknown, $"{path}: HermitCrab can't keep folders out of backups on Windows yet.");
        }

        try
        {
            return await CallAsync(s => s.Find(path), ct).ConfigureAwait(false) is { } folder
                ? await then(folder).ConfigureAwait(false)
                : new(path, kind, ExclusionState.NotThere, $"{path} isn't a folder that's there, so it can't be excluded from Windows Search.");
        }
        catch (SearchUnavailableException ex)
        {
            return new(path, kind, ExclusionState.Unknown, $"{path}: {ex.Message}");
        }
    }

    private async Task<ExclusionResult> ReadAsync(string path, string folder, CancellationToken ct) =>
        await CallAsync(s => s.Indexes(folder), ct).ConfigureAwait(false)
            ? new(path, ExclusionKind.Search, ExclusionState.Included, $"{path} is included in Windows Search.")
            : new(path, ExclusionKind.Search, ExclusionState.Excluded, $"{path} is excluded from Windows Search.");

    private Task<T> CallAsync<T>(Func<IWindowsSearch, T> call, CancellationToken ct) =>
        _calls.RunAsync(() => call(search), Timeout, ct);
}
