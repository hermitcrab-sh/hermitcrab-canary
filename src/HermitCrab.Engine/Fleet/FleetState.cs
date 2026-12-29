using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Fleet;

/// <summary>A manual step or wish someone ticked on this machine.</summary>
/// <param name="On">When, if the file says; a hand-edited <c>done</c> has no date.</param>
public sealed record ManualTick(DateOnly? On);

/// <summary>One item's last recorded result.</summary>
/// <param name="State">What the check found.</param>
/// <param name="At">When, if that differs from the file's <see cref="FleetState.CheckedAt"/>. Null means "as of
/// <c>checked</c>", which is true of everything the latest check recorded; only a result carried forward from an
/// earlier check has its own time. Keeping it null otherwise means re-checking doesn't rewrite every line.</param>
public sealed record RecordedResult(ItemState State, DateTimeOffset? At = null);

/// <summary>
/// Where one machine stands: <c>fleet/&lt;hostname&gt;.yaml</c> beside the spec. The spec says what every
/// machine should have; this says which manual steps are done here and what the last check found. Immutable —
/// each change returns a new state for <see cref="FleetFile.SaveAsync"/>.
/// </summary>
/// <param name="Host">The machine's normalized name, as in the file name.</param>
public sealed record FleetState(string Host)
{
    public IReadOnlyDictionary<string, ManualTick> Manual { get; init; } = new Dictionary<string, ManualTick>();

    /// <summary>When <see cref="Results"/> were recorded.</summary>
    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>The last recorded result per item id. States only: summaries carry volatile tool output that
    /// would make every check a noisy Git diff.</summary>
    public IReadOnlyDictionary<string, RecordedResult> Results { get; init; } = new Dictionary<string, RecordedResult>();

    /// <summary>The item's last recorded result and when it was found, or null if it has none.</summary>
    public (ItemState State, DateTimeOffset? At)? LastResult(string id) =>
        Results.TryGetValue(id, out var result) ? (result.State, result.At ?? CheckedAt) : null;

    public bool IsTicked(string id) => Manual.ContainsKey(id);

    /// <summary>Packages installed here that the spec doesn't have and a person chose to leave out on this machine, each
    /// as <c>NotInSetup.KeyOf</c> names it (<c>cask:firefox</c>). They don't count as "not in setup", and come back when
    /// taken out of here.</summary>
    public IReadOnlySet<string> LeftOut { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public FleetState LeaveOut(string key) => this with { LeftOut = new HashSet<string>(LeftOut, StringComparer.Ordinal) { key } };

    public FleetState BringBack(string key)
    {
        var left = new HashSet<string>(LeftOut, StringComparer.Ordinal);
        left.Remove(key);
        return this with { LeftOut = left };
    }

    public FleetState Tick(string id, DateOnly on) =>
        this with { Manual = new Dictionary<string, ManualTick>(Manual) { [id] = new ManualTick(on) } };

    public FleetState Untick(string id)
    {
        var manual = new Dictionary<string, ManualTick>(Manual);
        manual.Remove(id);
        return this with { Manual = manual };
    }

    /// <summary>
    /// Record this check's results. Items not in it drop out. One exception keeps the design's "last local
    /// result": a <see cref="ItemState.CantCheckHere"/> never overwrites an earlier real result. Checked over SSH,
    /// a Dock setting says "can't check here", but the file keeps the <c>ok</c> found in the last desktop session,
    /// with that session's time.
    /// </summary>
    public FleetState WithResults(IEnumerable<ItemResult> results, DateTimeOffset at)
    {
        var recorded = new Dictionary<string, RecordedResult>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            recorded[result.Id] =
                result.State == ItemState.CantCheckHere
                && Results.TryGetValue(result.Id, out var earlier)
                && earlier.State != ItemState.CantCheckHere
                    ? earlier with { At = earlier.At ?? CheckedAt }
                    : new RecordedResult(result.State);
        }

        return this with { CheckedAt = at, Results = recorded };
    }

    /// <summary>Whether recording <paramref name="other"/> would change anything but the timestamp — so a caller
    /// can skip rewriting (and re-committing) a file whose only change would be <see cref="CheckedAt"/>.</summary>
    public bool SameAs(FleetState other) =>
        Host == other.Host
        && Same(Manual, other.Manual)
        && Same(Results, other.Results)
        && LeftOut.SetEquals(other.LeftOut);

    private static bool Same<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var v) && EqualityComparer<T>.Default.Equals(pair.Value, v));
}
