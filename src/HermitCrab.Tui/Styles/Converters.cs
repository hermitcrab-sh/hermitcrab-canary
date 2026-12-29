using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Styles;

/// <summary>
/// A theme token's brush, looked up in the application's resources where <c>Theming.ResourceCascade</c> put the
/// preset. For colours a view can't name in XAML because they depend on data (a state's colour); everything
/// else is a <c>DynamicResource</c>. A token missing from the theme throws rather than drawing a colour nobody chose.
/// </summary>
public static class Theme
{
    public static IBrush Brush(string token) =>
        Application.Current!.Resources.TryGetResource(token, null, out var value) && value is IBrush brush
            ? brush
            : throw new InvalidOperationException($"The theme has no color for token {token}.");

    /// <summary>A state glyph in the form that takes one cell. Consolonia draws ☑ as a two-cell emoji unless it's
    /// asked for the text form (docs/consolonia-findings.md, finding 1).</summary>
    public static string TextPresentation(string text) => text.Contains('☑') ? text.Replace("☑", "☑︎") : text;
}

/// <summary>Base for the one-way converters here: nothing in a view writes back.</summary>
public abstract class OneWayConverter : IValueConverter
{
    public abstract object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Base for the one-way multi-value converters here.</summary>
public abstract class OneWayMultiConverter : IMultiValueConverter
{
    public abstract object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture);
}

/// <summary>A display group's colour, glyph, label or title.</summary>
public sealed class GroupConverter : OneWayConverter
{
    public static GroupConverter Brush { get; } = new(g => Theme.Brush(Tokens.Fg(g)));
    public static GroupConverter Glyph { get; } = new(g => g?.Glyph() ?? "·");
    public static GroupConverter Label { get; } = new(g => g?.Label() ?? "");

    private readonly Func<DisplayGroup?, object?> _convert;

    private GroupConverter(Func<DisplayGroup?, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        _convert(value as DisplayGroup?);
}

/// <summary>Small one-way conversions views share.</summary>
public sealed class ValueConverters : OneWayConverter
{
    /// <summary>The value's text equals the parameter's: <c>Focus</c> is <c>Items</c>, <c>Mode</c> is <c>SSH</c>.</summary>
    public static ValueConverters IsEqual { get; } = new((v, p) => string.Equals(v?.ToString(), p?.ToString(), StringComparison.Ordinal));

    /// <summary>The value's text isn't the parameter's: <c>View</c> isn't <c>Settings</c>; the command row shows
    /// the message unless <c>Overlay</c> is a line.</summary>
    public static ValueConverters IsNotEqual { get; } = new((v, p) => !string.Equals(v?.ToString(), p?.ToString(), StringComparison.Ordinal));

    public static ValueConverters IsNonZero { get; } = new((v, _) => v is int n && n != 0);

    public static ValueConverters IsZero { get; } = new((v, _) => v is 0);

    /// <summary>A glyph in its one-cell form (☑ + U+FE0E).</summary>
    public static ValueConverters GlyphText { get; } = new((v, _) => v is string s ? Theme.TextPresentation(s) : v);

    /// <summary>The <c>[4]</c> pane's title: the selected item's id, or the selected group's name.</summary>
    public static ValueConverters DetailTitle { get; } = new((v, _) => v switch
    {
        ItemViewModel item => $"[4] {item.Id}",
        GroupViewModel group => $"[4] {group.Title}",
        NotInSetupItemViewModel package => $"[4] {package.Id}",
        NotInSetupGroupViewModel group => $"[4] {group.Title}",
        NotInSetupNoteViewModel => "[4] Not in setup",
        CleanupViewModel or CleanupAppRow => "[4] Windows cleanup",
        _ => "[4] Detail",
    });

    /// <summary>A group header's fold mark: ▾ open, ▸ closed.</summary>
    public static ValueConverters FoldMark { get; } = new((v, _) => v is true ? "▾" : "▸");

    /// <summary>Why the diff pane is empty, for the selected item.</summary>
    public static ValueConverters NoDiffReason { get; } = new((v, _) => v switch
    {
        ItemViewModel { Kind: ItemKind.Dotfile, IsFixable: true } => "chezmoi shows no difference.",
        ItemViewModel { Kind: ItemKind.Dotfile } => "In step with the source; no diff.",
        ItemViewModel => "Only dotfiles have a chezmoi diff.",
        _ => "",
    });

    /// <summary>Pane [5]'s title: <c>[5] Plan</c> while it shows a package's or toolchain's plan, else <c>[5] chezmoi diff</c>.</summary>
    public static ValueConverters DiffTitle { get; } = new((v, _) => v is true ? "[5] Plan" : "[5] chezmoi diff");

    /// <summary>A unified diff as coloured lines (<see cref="DiffLine"/>).</summary>
    public static ValueConverters DiffLines { get; } = new((v, _) => v is string { Length: > 0 } diff
        ? diff.TrimEnd('\n').Split('\n').Select(DiffLine.Parse).ToList()
        : null);

    private readonly Func<object?, object?, object?> _convert;

    private ValueConverters(Func<object?, object?, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        _convert(value, parameter);
}

/// <summary>One line of the <c>[5] chezmoi diff</c> pane in the design's colours: headers neutral-600, hunks
/// sky, context neutral-500, removed rose on rose-900 and added green on green-900. A line too long for the pane
/// is cut; an added or removed one ends in … (as the design draws them).</summary>
public sealed record DiffLine(string Text, IBrush Foreground, IBrush? Background)
{
    public TextTrimming Trimming => Background is null ? TextTrimming.None : TextTrimming.CharacterEllipsis;

    public static DiffLine Parse(string line)
    {
        line = line.TrimEnd('\r').Replace("\t", "    ");
        return line switch
        {
            _ when line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal)
                || line.StartsWith("diff ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal) => new(line, Theme.Brush(Tokens.Neutral600), null),
            _ when line.StartsWith("@@", StringComparison.Ordinal) => new(line, Theme.Brush(Tokens.DiffHunk), null),
            _ when line.StartsWith('+') => new(line, Theme.Brush(Tokens.DiffAddFg), Theme.Brush(Tokens.DiffAddBg)),
            _ when line.StartsWith('-') => new(line, Theme.Brush(Tokens.DiffDelFg), Theme.Brush(Tokens.DiffDelBg)),
            _ => new(line, Theme.Brush(Tokens.Neutral500), null),
        };
    }
}

/// <summary>One key/value line of the <c>[4]</c> pane. The <c>state</c> value carries its glyph, and it and
/// <c>got</c> are in the state's colour; <c>newest</c>, when it's an update, is in the update colour.</summary>
public sealed record FactLine(string Key, string Value, IBrush Foreground);

/// <summary>The multi-value conversions views share. Extra bound values that aren't read are there so the
/// binding re-evaluates when they change.</summary>
public sealed class MultiConverters : OneWayMultiConverter
{
    /// <summary>(facts, group, has update) → <see cref="FactLine"/>s.</summary>
    public static MultiConverters Facts { get; } = new(v => FactLines(v, f => f));

    /// <summary><see cref="Facts"/>' first line, the state, which the item's summary and a fix of it follow.</summary>
    public static MultiConverters StateFact { get; } = new(v => FactLines(v, f => f.Take(1)));

    /// <summary><see cref="Facts"/> after the state: kind, os and on to a setting's long check and apply.</summary>
    public static MultiConverters FactsAfterState { get; } = new(v => FactLines(v, f => f.Skip(1)));

    private static List<FactLine>? FactLines(IList<object?> v, Func<IEnumerable<(string Key, string Value)>, IEnumerable<(string Key, string Value)>> which)
    {
        if (v[0] is not IReadOnlyList<(string Key, string Value)> all)
        {
            return null;
        }

        var group = v[1] as DisplayGroup?;
        var update = v.Count > 2 && v[2] is true;
        return which(all).Select(f => new FactLine(
            f.Key,
            f.Key == "state" && group is { } g ? $"{g.Glyph()} {f.Value}"
                : f.Key == "newest" && update ? $"↑ {f.Value}"
                : f.Value,
            Theme.Brush(f.Key is "state" or "got" ? Tokens.Fg(group)
                : f.Key == "newest" && update ? Tokens.UpdateFg
                : Tokens.Neutral400))).ToList();
    }

    /// <summary>(group, isExpanded, count, filter) → <c>▾ Drifted (3)</c>, or <c>▾ Drifted (1 of 3)</c> while a
    /// filter hides some.</summary>
    public static MultiConverters GroupHeader { get; } = new(v =>
    {
        if (v[0] is not GroupViewModel group)
        {
            return null;
        }

        var filter = v[3] as ItemFilter ?? ItemFilter.None;
        var count = filter.IsEmpty ? group.Header : $"{group.Title} ({group.Items.Count(filter.Matches)} of {group.Count})";
        return $"{(group.IsExpanded ? "▾" : "▸")} {count}";
    });

    /// <summary>(group, mode, count) → over SSH, a can't-check group whose every item needs a local session (design
    /// 1b). Only then, since a winget package on a Mac can't be checked for another reason. The count isn't read; it
    /// re-runs this as the group's items change.</summary>
    public static MultiConverters NeedsLocalSession { get; } = new(v =>
        v[0] is GroupViewModel { Group: DisplayGroup.CantCheck } group && v[1] is "SSH"
        && group.Items.All(i => i.Item.Item.Session == SessionRequirement.Local || i.Item.Native?.Session == SessionRequirement.Local));

    /// <summary>(group, count) → the <c>[4]</c> pane's line for a selected group: what F would do.</summary>
    public static MultiConverters GroupHint { get; } = new(v =>
    {
        if (v[0] is not GroupViewModel group)
        {
            return null;
        }

        var fixable = group.Items.Count(i => i.IsFixable);
        return group.Group switch
        {
            DisplayGroup.Drifted or DisplayGroup.Missing or null when fixable > 0 => $"F fixes all {fixable} with chezmoi apply.",
            DisplayGroup.Manual => "Steps only a person can do. ␣ ticks one off on this machine.",
            DisplayGroup.CantCheck => "These can't be checked from here; each says why.",
            DisplayGroup.Ok => "These match the spec.",
            _ => "Nothing to fix here.",
        };
    });

    /// <summary>(focus, selected group, row's group) → the States row is shaded: the pane has focus and the
    /// selection is in that group.</summary>
    public static MultiConverters StatesRowSelected { get; } = new(v =>
        v[0] is Pane.States && v[1] is GroupViewModel selected && ReferenceEquals(selected, v[2]));

    /// <summary>(drifted, missing, can't check, manual, ok counts) → the tab's green ✓: nothing to fix, and
    /// something has been checked.</summary>
    public static MultiConverters AllClean { get; } = new(v =>
        v.Count == 5 && v.All(x => x is int) && (int)v[0]! == 0 && (int)v[1]! == 0 && v.Sum(x => (int)x!) > 0);

    /// <summary>(status, row count) → the list has no row of the spec's: none at all, or only "not in setup"'s, which
    /// follow the spec's groups. The count isn't read; it re-runs this as rows come and go.</summary>
    public static MultiConverters NoSpecRows { get; } = new(v =>
        v[0] is StatusViewModel status && status.Rows.All(r => r is NotInSetupGroupViewModel or NotInSetupItemViewModel or NotInSetupNoteViewModel));

    /// <summary>(status, rows count, filter, checking, spinner) → why the Items pane is empty.</summary>
    public static MultiConverters EmptyList { get; } = new(v =>
    {
        if (v[0] is not StatusViewModel status)
        {
            return null;
        }

        return !status.Filter.IsEmpty ? (status.Rows.Count > 0 ? "Nothing in the spec matches the filter. Esc clears it." : "Nothing matches the filter. Esc clears it.")
            : status.IsChecking ? $"{v[4]} Checking {status.Items.Count} items…"
            : status.Items.Count == 0 ? "The spec lists nothing yet."
            : "Nothing checked yet. Press R to check.";
    });

    private readonly Func<IList<object?>, object?> _convert;

    private MultiConverters(Func<IList<object?>, object?> convert) => _convert = convert;

    public override object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        _convert(values);
}

/// <summary>How a fix's stage reads (<see cref="FixProgress"/>): its colour, and the glyph it ends with. While it lasts the
/// shared spinner stands in for the glyph.</summary>
public sealed class FixConverters : OneWayConverter
{
    public static FixConverters Brush { get; } = new(s => Theme.Brush(s switch
    {
        FixStage.Fixed => Tokens.OkFg,
        FixStage.StillWrong => Tokens.DriftedFg,
        FixStage.Failed => Tokens.MissingFg,
        FixStage.CantFix => Tokens.CantCheckFg,
        _ => Tokens.Neutral300,
    }));

    public static FixConverters Glyph { get; } = new(s => s switch
    {
        FixStage.Fixed => DisplayGroup.Ok.Glyph(),
        FixStage.StillWrong => DisplayGroup.Drifted.Glyph(),
        FixStage.Failed => DisplayGroup.Missing.Glyph(),
        FixStage.CantFix => DisplayGroup.CantCheck.Glyph(),
        _ => "",
    });

    private readonly Func<FixStage, object?> _convert;

    private FixConverters(Func<FixStage, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FixStage stage ? _convert(stage) : null;
}
