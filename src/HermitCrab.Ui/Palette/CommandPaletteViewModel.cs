// Copied from Avalloy.Base 0.23.0 (Avalloy.Commands.CommandPaletteViewModel, PaletteItem and PaletteOptions, without
// the command registry and keymap sources or the Avalonia key handler; MIT, (c) John Campion), so HermitCrab builds
// from public packages alone.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HermitCrab.Ui.Palette;

/// <summary>One row in a command palette — a named target (pane, action, file, command) with a glyph
/// and a hint (shortcut / path / category), plus the action it runs.
/// <para>Everything past <see cref="Label"/>, <see cref="Hint"/>, <see cref="Glyph"/>, <see cref="Run"/> and
/// <see cref="Group"/> is opt-in: left at its default, a row looks and behaves as it always has.</para></summary>
public sealed class PaletteItem
{
    /// <summary>How many of <see cref="Hints"/> the row prints; the rest are counted ("+2") and listed
    /// in <see cref="HintTip"/>.</summary>
    public const int ShownHints = 2;

    public required string Label { get; init; }

    /// <summary>Right-aligned secondary text: a shortcut, a path, a category. Searched alongside
    /// <see cref="Label"/>, so typing a folder name finds files under it.</summary>
    public string Hint { get; init; } = "";

    /// <summary>Several right-aligned hints — every shortcut that fires the row, in the app's own notation
    /// (⌘D, ⌃A H), first the one to show first. When set it replaces <see cref="Hint"/> on screen: the first
    /// <see cref="ShownHints"/> are printed, then "+N". Unlike <see cref="Hint"/> these are NOT searched —
    /// they are key labels, and "d" matching every row bound to ⌘D is noise.</summary>
    public IReadOnlyList<string> Hints { get; init; } = [];

    /// <summary>Quiet text right after the label (a category, a scope). Shown, not searched.</summary>
    public string Detail { get; init; } = "";

    /// <summary>Icon-pack glyph role, resolved by <c>GlyphIcon</c>. Defaults to the run affordance.</summary>
    public string Glyph { get; init; } = "Enter";

    public required Action Run { get; init; }

    /// <summary>Lower groups sort first (e.g. 0 = panes/actions, 1 = files), so fixed commands stay on
    /// top once a query narrows the list.</summary>
    public int Group { get; init; }

    /// <summary>False lists the row but greys it out: keyboard selection skips it, clicking and Enter do
    /// nothing, it sorts below the enabled rows, and assistive technology reports it unavailable.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>Why a disabled row is disabled ("not in Confetty yet"), printed beside it and read out.</summary>
    public string Note { get; init; } = "";

    /// <summary>Identity for <see cref="PaletteOptions.Recent"/> — a command name, or name plus parameter
    /// for one row per parameter. Null falls back to <see cref="Label"/>; see <see cref="RecentKey"/>.</summary>
    public string? Key { get; init; }

    /// <summary>The key recents are matched on: <see cref="Key"/>, else <see cref="Label"/>.</summary>
    public string RecentKey => Key ?? Label;

    /// <summary>What the row prints on the right: <see cref="Hint"/>, or the first <see cref="ShownHints"/>
    /// of <see cref="Hints"/> and a count of the rest.</summary>
    public string HintText => Hints.Count switch
    {
        0 => Hint,
        <= ShownHints => string.Join("  ", Hints),
        _ => $"{string.Join("  ", Hints.Take(ShownHints))}  +{Hints.Count - ShownHints}",
    };

    /// <summary>Every hint, one per line, when the row cannot print them all; otherwise null, for no tooltip.</summary>
    public string? HintTip => Hints.Count > ShownHints ? string.Join("\n", Hints) : null;

    /// <summary>The row's text that only exists when there is a <see cref="Detail"/> — the label's suffix.</summary>
    public string DetailSuffix => string.IsNullOrEmpty(Detail) ? "" : "  " + Detail;

    public double RowOpacity => IsEnabled ? 1.0 : 0.45;

    /// <summary>What assistive technology reads for the row: label, detail, every hint, and the note.</summary>
    public string AccessibleName => string.Join(", ",
        new[] { Label, Detail }
            .Concat(Hints.Count > 0 ? Hints : [Hint])
            .Append(Note)
            .Where(s => !string.IsNullOrEmpty(s)));
}

/// <summary>
/// Opt-in palette behaviour; <c>new PaletteOptions()</c> is the palette as it always was.
/// </summary>
public sealed class PaletteOptions
{
    /// <summary>The original cap on rendered rows.</summary>
    public const int DefaultMaxResults = 40;

    /// <summary>How a query matches and orders rows. <see cref="PaletteMatching.Subsequence"/> by default.</summary>
    public PaletteMatching Matching { get; init; } = PaletteMatching.Subsequence;

    /// <summary>Cap on rendered rows, applied AFTER ranking, so the best matches are the ones kept.</summary>
    public int MaxResults { get; init; } = DefaultMaxResults;

    /// <summary>Recently used <see cref="PaletteItem.RecentKey"/>s, most recent first. With an empty query
    /// they float to the top in this order; with a query they break ties between equal matches. Empty by
    /// default — the palette only orders by recency when it is told what was recent.</summary>
    public IReadOnlyList<string> Recent { get; init; } = [];

    /// <summary>Called with a row when the palette runs it (after closing, before <see cref="PaletteItem.Run"/>)
    /// — where the app records it.</summary>
    public Action<PaletteItem>? Used { get; init; }
}

/// <summary>
/// A filtered, keyboard-driven list over a fixed set of <see cref="PaletteItem"/>: type to narrow,
/// ↑↓ to move, Enter to run. HermitCrab's view is <c>Views/Overlays/PalettePopup</c> in HermitCrab.Tui.
///
/// <para>It takes items rather than a command registry, so the same control serves a full command palette
/// and a SCOPED picker ("Move to Project…", "Change type to…") over a handful of one kind of thing.</para>
///
/// <para>Scoped callers must pass their own <see cref="Placeholder"/>: the global prompt is a claim
/// about what the box searches, and left on a picker of four stitch types it names three things that
/// aren't in the list.</para>
///
/// <para>Disabled rows, several hints, recents and scored ranking are all opt-in, through
/// <see cref="PaletteItem"/>'s optional fields and <see cref="PaletteOptions"/>.</para>
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    /// <summary>What a full command palette searches — the default, so the global caller states nothing.</summary>
    public const string GlobalPlaceholder = "Search panes, files, actions…";

    private readonly IReadOnlyList<PaletteItem> _all;
    private readonly Action _close;
    private readonly PaletteOptions _options;
    private readonly Dictionary<string, int> _recency = new(StringComparer.Ordinal);

    public CommandPaletteViewModel(IReadOnlyList<PaletteItem> items, Action close, string? placeholder = null)
        : this(items, close, new PaletteOptions(), placeholder)
    {
    }

    /// <summary>A palette with the opt-in behaviour of <paramref name="options"/>.
    /// <para>A factory rather than a constructor overload ON PURPOSE: beside the original
    /// <c>(items, close, string? placeholder)</c>, an overload taking a <see cref="PaletteOptions"/> in the
    /// third position leaves an app's <c>new CommandPaletteViewModel(items, close, null)</c> one overload rule
    /// away from binding to the wrong constructor.</para></summary>
    public static CommandPaletteViewModel Create(
        IReadOnlyList<PaletteItem> items, Action close, PaletteOptions options, string? placeholder = null)
        => new(items, close, options, placeholder);

    private CommandPaletteViewModel(IReadOnlyList<PaletteItem> items, Action close, PaletteOptions options, string? placeholder)
    {
        _all = items;
        _close = close;
        _options = options;
        for (var i = 0; i < options.Recent.Count; i++)
            _recency.TryAdd(options.Recent[i], i);
        Placeholder = string.IsNullOrWhiteSpace(placeholder) ? GlobalPlaceholder : placeholder;
        Filter();
    }

    /// <summary>Prompt in the search box — what THIS palette is a list of.</summary>
    public string Placeholder { get; }

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private int _selectedIndex;

    public ObservableCollection<PaletteItem> Results { get; } = [];

    partial void OnQueryChanged(string value) => Filter();

    // The cap is a picker's, not a browser's: past a screenful, narrowing the query beats scrolling, and an
    // unbounded list makes an empty query as expensive as the whole index. Ranking runs first, so the cap
    // keeps the best rows. Every sort key below is constant across rows that use no opt-in field (all
    // enabled, nothing recent), and OrderBy is stable, so such a list orders exactly as it always has.
    private void Filter()
    {
        var q = Query.Trim();
        var empty = string.IsNullOrEmpty(q);
        var cap = Math.Max(0, _options.MaxResults);

        Results.Clear();
        if (empty && _recency.Count == 0)
        {
            // Nothing to rank: the caller's order with disabled rows after the enabled ones. Kept lazy so the
            // cap stops the read — opening a palette over a large list (every file in a tree) reads a
            // screenful, not the whole list, exactly as before rows could be disabled.
            foreach (var i in _all.Where(i => i.IsEnabled).Concat(_all.Where(i => !i.IsEnabled)).Take(cap))
                Results.Add(i);
            SelectedIndex = PaletteSearch.Step(Results.Count, -1, +1, IsSelectable);
            return;
        }

        var candidates = _all
            .Select((item, index) => (item, index, match: empty ? (Tier: 0, Score: 0) : Match(item, q)))
            .Where(x => x.match is not null)
            .Select(x => (x.item, x.index, match: x.match!.Value));

        // An empty query is not a search, so the caller's arrangement stands; only disabled rows sink and
        // recent ones rise.
        var ordered = empty
            ? candidates.OrderBy(x => x.item.IsEnabled ? 0 : 1)
            : candidates.OrderBy(x => x.item.Group)
                        .ThenBy(x => x.item.IsEnabled ? 0 : 1)
                        .ThenBy(x => x.match.Tier)
                        .ThenByDescending(x => x.match.Score);
        var matched = ordered
            .ThenBy(x => _recency.TryGetValue(x.item.RecentKey, out var r) ? r : int.MaxValue)
            .ThenBy(x => x.index)
            .Select(x => x.item);

        foreach (var i in matched.Take(cap)) Results.Add(i);
        SelectedIndex = PaletteSearch.Step(Results.Count, -1, +1, IsSelectable);
    }

    /// <summary>Null for no match; otherwise a tier (lower first) and a score (higher first) within it.</summary>
    private (int Tier, int Score)? Match(PaletteItem item, string q)
    {
        if (_options.Matching == PaletteMatching.Scored)
        {
            if (PaletteSearch.Score(q, item.Label) is { } label) return (0, label);
            if (PaletteSearch.Score(q, item.Hint) is { } hint) return (1, hint);
            return null;
        }
        if (!Matches(item.Label, q) && !Matches(item.Hint, q)) return null;
        return (0, item.Label.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
    }

    // Case-insensitive SUBSEQUENCE match ("ots" matches "oauth.ts"), so short typed fragments find long
    // names without the user knowing where the fragment sits.
    private static bool Matches(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle)) return true;
        if (string.IsNullOrEmpty(haystack)) return false;
        int hi = 0;
        foreach (var c in needle)
        {
            var found = haystack.IndexOf(c.ToString(), hi, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return false;
            hi = found + 1;
        }
        return true;
    }

    private bool IsSelectable(int index) => Results[index].IsEnabled;

    /// <summary>Move the selection <paramref name="delta"/> enabled rows, wrapping at both ends so ↑ from the
    /// top lands on the last row. Disabled rows are stepped over.</summary>
    public void Move(int delta)
    {
        var enabled = Results.Count(r => r.IsEnabled);
        if (enabled == 0 || delta == 0) return;
        var index = SelectedIndex;
        // Every `enabled` steps from an enabled row come back to it, so only the remainder moves. From no
        // selection (or a disabled one) the first step is what lands on a row, so it is counted apart.
        var distance = Math.Abs((long)delta);
        var onRow = index >= 0 && index < Results.Count && Results[index].IsEnabled;
        var steps = onRow ? distance % enabled : (distance - 1) % enabled + 1;
        for (; steps > 0; steps--)
            index = PaletteSearch.Step(Results.Count, index, delta, IsSelectable);
        SelectedIndex = index;
    }

    /// <summary>Run the selected row (Enter / click) and dismiss.
    /// <para>With rows listed but none of them able to run, Enter does nothing and the palette stays open, as a
    /// click on a disabled row does. With no rows at all it closes: Esc is not the only way out of a palette
    /// showing nothing.</para></summary>
    public void Activate()
    {
        if (SelectedIndex >= 0 && SelectedIndex < Results.Count) RunItem(Results[SelectedIndex]);
        else if (Results.Count == 0 || Results.Any(r => r.IsEnabled)) RunItem(null);
    }

    /// <summary>Dismiss, THEN run. That order is deliberate: a command that opens its own overlay must not
    /// have the palette's close tear it back down. A disabled row does neither — the palette stays open.</summary>
    public void RunItem(PaletteItem? item)
    {
        if (item is { IsEnabled: false }) return;
        _close();
        if (item is null) return;
        _options.Used?.Invoke(item);
        item.Run();
    }
}
