using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Search;

namespace HermitCrab.Engine.Catalog;

/// <summary>
/// Homebrew's index for the detail pane's homepages (<see cref="ItemPages.WantsBrewIndex"/>) when nothing has cached it
/// yet: a freshly set-up PC, say, where only the package search would download it. It's fetched through
/// <see cref="BrewSearchSource"/>'s own download and cache, so a later search finds it cached, at most once per instance
/// and machine: <see cref="Shared"/> is the app's, so once a session. Nothing waits on it, and a failure shows nothing.
/// WinGet's manifests are never fetched for browsing: the ones pairing cached are enough.
/// </summary>
public sealed class BrewIndexWarmer(IIndexDownloader downloader, TimeProvider clock)
{
    /// <summary>The app's, over HTTPS.</summary>
    public static BrewIndexWarmer Shared { get; } = new(HttpIndexDownloader.Shared, TimeProvider.System);

    private readonly Dictionary<string, Task<bool>> _loads = new(StringComparer.Ordinal);

    /// <summary>Fetch and cache the index for <paramref name="context"/>'s machine the first time it's asked; every
    /// later call gets the same task, whether it worked or not. True when the index is cached now.</summary>
    public Task<bool> LoadAsync(CheckContext context)
    {
        var source = new BrewSearchSource(context.Transport, context.Target, downloader, clock);
        lock (_loads)
        {
            if (!_loads.TryGetValue(source.CachePath, out var load))
            {
                load = Task.Run(() => LoadCoreAsync(source));
                _loads[source.CachePath] = load;
            }

            return load;
        }
    }

    // A refresh that failed, or a fresh index it couldn't save, leaves nothing for the pane to read.
    private static async Task<bool> LoadCoreAsync(BrewSearchSource source)
    {
        try
        {
            var (file, message) = await source.LoadIndexAsync(CancellationToken.None).ConfigureAwait(false);
            return file is not null && message is null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or HttpRequestException)
        {
            return false;
        }
    }
}
