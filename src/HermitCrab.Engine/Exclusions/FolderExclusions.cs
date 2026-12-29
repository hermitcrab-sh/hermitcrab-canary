using System.Text.Json;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Exclusions;

/// <summary>What's kept out of backups, as far as it can be found.</summary>
/// <param name="Paths">Each path, sorted.</param>
/// <param name="Problem">Why some may be missing, in a sentence, or null when every place answered.</param>
public sealed record BackupList(IReadOnlyList<string> Paths, string? Problem);

/// <summary>
/// Folders kept out of Time Machine's backups and Spotlight's search on this Mac, for <c>hermitcrab exclude</c>.
///
/// <para>Time Machine's is the exclusion on the folder itself (<c>tmutil addexclusion</c>), which follows it when it's
/// moved and needs no administrator. The other kind, on a fixed path (<c>-p</c>), needs root and Full Disk Access, so
/// HermitCrab counts one that's there but never makes one.</para>
///
/// <para>Every change is read back: <c>tmutil removeexclusion</c> exits 0 for a folder that stays excluded by the one
/// above it, and Spotlight's functions are Apple's own (<see cref="MacSpotlightPrivacy"/>).</para>
/// </summary>
public sealed class FolderExclusions(ITransport transport, ISpotlightPrivacy spotlight) : IFolderExclusions
{
    private const string Tmutil = "/usr/bin/tmutil";

    private readonly BoundedCalls _calls = new("Spotlight didn't answer in time.");

    /// <summary>How long Spotlight may take: less than a setting's check gets, so its answer is what the person sees.</summary>
    public TimeSpan SpotlightTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <inheritdoc/>
    public Task<ExclusionResult> CheckAsync(string path, ExclusionKind kind, CancellationToken ct = default) =>
        AtAsync(path, kind, real => ReadAsync(path, real, kind, ct), ct);

    /// <inheritdoc/>
    public Task<ExclusionResult> SetAsync(string path, ExclusionKind kind, bool excluded, CancellationToken ct = default) =>
        AtAsync(path, kind, async real =>
        {
            var wanted = excluded ? ExclusionState.Excluded : ExclusionState.Included;
            var before = await ReadAsync(path, real, kind, ct).ConfigureAwait(false);
            if (before.State == wanted || before.State == ExclusionState.Unknown)
            {
                return before;
            }

            var problem = kind == ExclusionKind.Backup
                ? await SetBackupAsync(real, excluded, ct).ConfigureAwait(false)
                : await SetSearchAsync(real, excluded, ct).ConfigureAwait(false);
            var after = await ReadAsync(path, real, kind, ct).ConfigureAwait(false);
            if (after.State == wanted || after.State == ExclusionState.Unknown)
            {
                return after;
            }

            problem ??= excluded
                ? "macOS said it was done, but it isn't."
                : kind == ExclusionKind.Backup
                    ? "a folder above it, Time Machine's settings or macOS itself excludes it."
                    : "a folder above it is excluded.";
            return after with { Summary = $"{after.Summary.TrimEnd('.')} still: {problem}" };
        }, ct);

    /// <summary>
    /// What's kept out of backups. macOS keeps no list of it, since the exclusion is on each folder, so this puts one
    /// together: what Spotlight finds with the exclusion's mark, the fixed paths in Time Machine's settings, and the
    /// folders kept out of search that are excluded too, which Spotlight can't find. One further inside a folder that's
    /// kept out of search is missed.
    /// </summary>
    public async Task<BackupList> ListBackupAsync(CancellationToken ct = default)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();

        var found = await transport.RunAsync(
            CommandRequest.Of("/usr/bin/mdfind", "com_apple_backup_excludeItem == 'com.apple.backupd'") with { Timeout = SpotlightTimeout }, ct).ConfigureAwait(false);
        if (found.Ok)
        {
            paths.UnionWith(found.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }
        else
        {
            problems.Add($"Spotlight couldn't be searched for excluded folders: {ToolText.Line(found.Message("it said nothing."))}");
        }

        // No key, or no file, is no fixed paths: they're there once the first is added in System Settings.
        var settings = await transport.RunAsync(
            CommandRequest.Of("/usr/bin/plutil", "-extract", "SkipPaths", "json", "-o", "-", "/Library/Preferences/com.apple.TimeMachine.plist"), ct).ConfigureAwait(false);
        if (settings.Ok)
        {
            using var json = JsonDocument.Parse(settings.Stdout);
            paths.UnionWith(json.RootElement.EnumerateArray().Select(e => e.GetString()).OfType<string>());
        }
        else if (!Says(settings, "No value at that key path") && !Says(settings, "there is no such file"))
        {
            problems.Add($"Time Machine's settings couldn't be read for its fixed paths: {ToolText.Line(settings.Message("plutil said nothing."))}");
        }

        try
        {
            foreach (var path in await ListSearchAsync(ct).ConfigureAwait(false))
            {
                var backup = await CheckAsync(path, ExclusionKind.Backup, ct).ConfigureAwait(false);
                if (backup.State == ExclusionState.Excluded)
                {
                    paths.Add(path);
                }
                else if (backup.State == ExclusionState.Unknown)
                {
                    problems.Add(backup.Summary);
                }
            }
        }
        catch (SearchUnavailableException ex)
        {
            problems.Add(ex.Message);
        }

        return new([.. paths], problems.Count == 0 ? null : string.Join(' ', problems));
    }

    /// <summary>Every folder kept out of search.</summary>
    public Task<IReadOnlyList<string>> ListSearchAsync(CancellationToken ct = default) => SpotlightAsync(s => s.List(), ct);

    // The path as the disk has it: links followed and its real upper and lower case, which is how Spotlight's list has it.
    private async Task<ExclusionResult> AtAsync(string path, ExclusionKind kind, Func<string, Task<ExclusionResult>> then, CancellationToken ct)
    {
        try
        {
            var found = await RealPathAsync(path, ct).ConfigureAwait(false);
            if (found.Ok)
            {
                return await then(found.Stdout.TrimEnd('\n')).ConfigureAwait(false);
            }

            return Says(found, "No such file or directory") || Says(found, "Not a directory")
                ? new(path, kind, ExclusionState.NotThere, $"{path} isn't there, so it can't be excluded from {Name(kind)}.")
                : new(path, kind, ExclusionState.Unknown, $"{path} couldn't be looked up: {ToolText.Line(found.Message("realpath said nothing."))}");
        }
        catch (SearchUnavailableException ex)
        {
            return new(path, kind, ExclusionState.Unknown, $"{path}: {ex.Message}");
        }
    }

    private Task<CliResult> RealPathAsync(string path, CancellationToken ct) =>
        transport.RunAsync(CommandRequest.Of("/bin/realpath", "--", path), ct);

    // These tools exit 1 for every failure, so which one it was is only in what they say.
    private static bool Says(CliResult result, string words) =>
        result.Failure == CliFailure.ExitCode && result.Stderr.Contains(words, StringComparison.Ordinal);

    private async Task<ExclusionResult> ReadAsync(string path, string real, ExclusionKind kind, CancellationToken ct)
    {
        bool excluded;
        if (kind == ExclusionKind.Search)
        {
            var list = await ListSearchAsync(ct).ConfigureAwait(false);
            excluded = await EntryForAsync(list, real, orAbove: true, ct).ConfigureAwait(false) is not null;
        }
        else
        {
            // It exits 0 whatever the answer, which is the word it starts with.
            var said = await transport.RunAsync(CommandRequest.Of(Tmutil, "isexcluded", real), ct).ConfigureAwait(false);
            if (!said.Ok || !(said.Stdout.StartsWith("[Excluded]", StringComparison.Ordinal) || said.Stdout.StartsWith("[Included]", StringComparison.Ordinal)))
            {
                return new(path, kind, ExclusionState.Unknown, $"{path}: tmutil didn't say: {ToolText.Line(said.Message("it printed nothing."))}");
            }

            excluded = said.Stdout.StartsWith("[Excluded]", StringComparison.Ordinal);
        }

        return excluded
            ? new(path, kind, ExclusionState.Excluded, $"{path} is excluded from {Name(kind)}.")
            : new(path, kind, ExclusionState.Included, $"{path} is included in {Name(kind)}.");
    }

    private async Task<string?> SetBackupAsync(string real, bool excluded, CancellationToken ct)
    {
        var result = await transport.RunAsync(CommandRequest.Of(Tmutil, excluded ? "addexclusion" : "removeexclusion", real), ct).ConfigureAwait(false);
        return result.Ok ? null : ToolText.Line(result.Message($"tmutil exited {result.ExitCode}."));
    }

    private async Task<string?> SetSearchAsync(string real, bool excluded, CancellationToken ct)
    {
        var path = real;
        if (!excluded)
        {
            // Off under the name the list has it by; one that's only covered by a folder above isn't on it.
            var list = await ListSearchAsync(ct).ConfigureAwait(false);
            if (await EntryForAsync(list, real, orAbove: false, ct).ConfigureAwait(false) is not { } entry)
            {
                return null;
            }

            path = entry;
        }

        var status = await SpotlightAsync(s => s.Set(path, excluded), ct).ConfigureAwait(false);
        return status == 0 ? null : $"Spotlight refused it (status {status}).";
    }

    // The entry that is this folder, or, with orAbove, one above it. An entry can name the folder through a link, as
    // ~/Dropbox does, so one that doesn't match as written is resolved too.
    private async Task<string?> EntryForAsync(IReadOnlyList<string> list, string real, bool orAbove, CancellationToken ct)
    {
        bool Covers(string entry) =>
            entry == real || (orAbove && real.StartsWith(entry.TrimEnd('/') + "/", StringComparison.Ordinal));

        if (list.FirstOrDefault(Covers) is { } written)
        {
            return written;
        }

        foreach (var entry in list)
        {
            var resolved = await RealPathAsync(entry, ct).ConfigureAwait(false);
            if (resolved.Ok && Covers(resolved.Stdout.TrimEnd('\n')))
            {
                return entry;
            }

            // One that's gone, or another person's, says nothing about this folder; no answer at all might have.
            if (resolved is { Ok: false, Failure: not CliFailure.ExitCode })
            {
                throw new SearchUnavailableException($"{entry}, on Spotlight's privacy list, couldn't be looked up: {ToolText.Line(resolved.Message("realpath said nothing."))}");
            }
        }

        return null;
    }

    private Task<T> SpotlightAsync<T>(Func<ISpotlightPrivacy, T> call, CancellationToken ct) =>
        _calls.RunAsync(() => call(spotlight), SpotlightTimeout, ct);

    private static string Name(ExclusionKind kind) => kind == ExclusionKind.Backup ? "Time Machine backups" : "Spotlight search";
}
