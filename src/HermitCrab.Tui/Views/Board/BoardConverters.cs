using System.Globalization;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Board;

/// <summary>Which screen the Status view shows, and so which of the layouts' views is visible.</summary>
public enum StatusScreen
{
    Other,
    Wide,
    Narrow,
    Board,
}

/// <summary>The conversions the narrow, compact and board views use. Colours still come from theme tokens
/// (<see cref="Theme.Brush"/>).</summary>
public sealed class LayoutConverters : OneWayConverter
{
    /// <summary>The wide layout's long host name, or the narrow tab's first word of it (<c>test-mac</c> →
    /// <c>test</c>), as the design's <c>mini</c>.</summary>
    public static LayoutConverters ShortHost { get; } = new(v => v is string host ? Short(host) : v);

    /// <summary>A layout is wide (<see cref="LayoutMode.Wide"/>).</summary>
    public static LayoutConverters IsWide { get; } = new(v => v is LayoutMode.Wide);

    public static LayoutConverters IsNotWide { get; } = new(v => v is LayoutMode and not LayoutMode.Wide);

    /// <summary>The detail facts' <c>last local result</c>, or null when there's none.</summary>
    public static LayoutConverters LastLocalResult { get; } = new(v =>
        v is IReadOnlyList<(string Key, string Value)> facts && facts.FirstOrDefault(f => f.Key == "last local result") is { Value: { } value } ? value : null);

    /// <summary>A package's <c>as of</c> fact: how fresh its newest version is.</summary>
    public static LayoutConverters AsOf { get; } = new(v =>
        v is IReadOnlyList<(string Key, string Value)> facts && facts.FirstOrDefault(f => f.Key == "as of") is { Value: { } value } ? value : null);

    public static LayoutConverters HasLastLocalResult { get; } = new(v => LastLocalResult.Convert(v, typeof(string), null, CultureInfo.InvariantCulture) is not null);

    /// <summary>A unified diff for the narrow split: as the diff pane's lines, without git's <c>diff</c> and
    /// <c>index</c> headers, which say nothing the split's title line doesn't.</summary>
    public static LayoutConverters SplitDiffLines { get; } = new(v => v is string { Length: > 0 } diff
        ? diff.TrimEnd('\n').Split('\n')
            .Where(l => !l.StartsWith("diff ", StringComparison.Ordinal) && !l.StartsWith("index ", StringComparison.Ordinal))
            .Select(DiffLine.Parse).ToList()
        : null);

    /// <summary>The board drawer's title: the selected item's id, or the selected (empty) column's name.</summary>
    public static LayoutConverters DrawerTitle { get; } = new(v => v switch
    {
        ItemViewModel item => item.Id,
        GroupViewModel group => group.Title,
        NotInSetupItemViewModel package => package.Id,
        NotInSetupGroupViewModel group => group.Title,
        _ => "",
    });

    /// <summary>The drawer's left-hand facts: check, apply, os, source, a package's installed, newest and as of, and the
    /// last local result, each key padded to 10 so the longest short one, <c>installed</c>, still has a space after it
    /// (<see cref="DrawerFact"/>). The value is trimmed by its text block.</summary>
    public static LayoutConverters DrawerFacts { get; } = new(v => v is IReadOnlyList<(string Key, string Value)> facts
        ? facts.Where(f => f.Key is "check" or "apply" or "os" or "source" or "installed" or "newest" or "as of" or "last local result")
            .Select(f => new DrawerFact(f.Key.PadRight(9) + " ", f.Value)).ToList()
        : null);

    internal static string Short(string host) =>
        host.Split('.', '-')[0] is { Length: > 0 } first && first.Length < host.Length ? first : host;

    private readonly Func<object?, object?> _convert;

    private LayoutConverters(Func<object?, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => _convert(value);
}

/// <summary>The multi-value conversions of the narrow, compact and board views.</summary>
public sealed class LayoutMultiConverters : OneWayMultiConverter
{
    /// <summary>(view, board, layout) → whether the screen named by the parameter (a <see cref="StatusScreen"/>)
    /// is the one showing. The board needs the Status view and at least the narrow layout.</summary>
    public static LayoutMultiConverters ScreenIs { get; } = new((v, p) =>
        p is string name && Enum.TryParse<StatusScreen>(name, out var screen) && Screen(v) == screen);

    /// <summary>(view, board, layout) → the tab bar shows: everywhere but the board, which has its own header.</summary>
    public static LayoutMultiConverters ShowsTabs { get; } = new((v, _) => Screen(v) != StatusScreen.Board);

    /// <summary>(kind, backend) → <c>  dotfile · chezmoi</c>, the narrow split's title line's end.</summary>
    public static LayoutMultiConverters KindAndBackend { get; } = new((v, _) =>
        v[1] is string { Length: > 0 } backend ? $"  {v[0]} · {backend}" : $"  {v[0]}");

    /// <summary>(kind, backend) → <c>dotfile · chezmoi</c>, a board card's second line.</summary>
    public static LayoutMultiConverters CardMeta { get; } = new((v, _) =>
        v[1] is string { Length: > 0 } backend ? $"{v[0]} · {backend}" : v[0]);

    /// <summary>(group) → <c> ~ drifted</c>, the narrow split's state in its title line.</summary>
    public static LayoutMultiConverters StateLabel { get; } = new((v, _) =>
        v[0] is DisplayGroup g ? $" {g.Glyph()} {g.Label()}" : null);

    /// <summary>(is fixable, group) → the board drawer's <c>got</c> colour: rose for something a fix would change,
    /// else the state's.</summary>
    public static LayoutMultiConverters GotBrush { get; } = new((v, _) =>
        Theme.Brush(v[0] is true ? Tokens.MissingFg : Tokens.Fg(v[1] as DisplayGroup?)));

    /// <summary>(status, …counts) → the board header's <c> 6 items · </c>.</summary>
    public static LayoutMultiConverters BoardTotal { get; } = new((v, _) =>
        v[0] is StatusViewModel status ? $" {status.Items.Count} items · " : null);

    /// <summary>(status, …counts) → <c> · 17%  </c>.</summary>
    public static LayoutMultiConverters BoardPercent { get; } = new((v, _) =>
        v[0] is StatusViewModel status ? $" · {BoardMath.Percent(status)}%  " : null);

    /// <summary>(status, columns, …counts) → one part of the board header's bar, named by the parameter: ok,
    /// drifted, missing or track.</summary>
    public static LayoutMultiConverters BoardBar { get; } = new((v, p) =>
    {
        if (v[0] is not StatusViewModel status || v[1] is not int columns)
        {
            return null;
        }

        var (ok, drifted, missing, track) = BoardMath.Bar(status, columns);
        var cells = p switch
        {
            "ok" => ok,
            "drifted" => drifted,
            "missing" => missing,
            _ => track,
        };
        return new string('█', cells);
    });

    private static StatusScreen Screen(IList<object?> v) =>
        v[0] is not ShellView.Status ? StatusScreen.Other
        : v[1] is true && v[2] is not LayoutMode.Compact ? StatusScreen.Board
        : v[2] is LayoutMode.Wide ? StatusScreen.Wide
        : StatusScreen.Narrow;

    private readonly Func<IList<object?>, object?, object?> _convert;

    private LayoutMultiConverters(Func<IList<object?>, object?, object?> convert) => _convert = convert;

    public override object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        _convert(values, parameter);
}

/// <summary>One fact in the board drawer: its key, padded, and its value.</summary>
public sealed record DrawerFact(string Key, string Value);

/// <summary>The board's arithmetic: the header's ok percentage and bar.</summary>
internal static class BoardMath
{
    /// <summary>The views at the header's right.</summary>
    public const string Views = "Status  Spec  Log  Settings ";

    public static int Percent(StatusViewModel status)
    {
        var total = status.Items.Count;
        return total == 0 ? 0 : (int)Math.Round(100.0 * status.CountOf(DisplayGroup.Ok) / total);
    }

    /// <summary>The header bar's cells: green, amber and rose in whole cells, then the track. None when there's
    /// under ten cells of room or nothing to count.</summary>
    public static (int Ok, int Drifted, int Missing, int Track) Bar(StatusViewModel status, int columns)
    {
        var total = status.Items.Count;
        var ok = status.CountOf(DisplayGroup.Ok);
        var left = $" {status.Host} ".Length + $" {total} items · ".Length + $"{ok} ok".Length + $" · {Percent(status)}%  ".Length;
        var width = columns - left - Views.Length - 3;
        if (width < 10 || total == 0)
        {
            return (0, 0, 0, 0);
        }

        // Whole cells only: a sliver of a state still gets one cell, so a single missing item is visible.
        int Cells(int n) => n == 0 ? 0 : Math.Max(1, (int)Math.Round((double)width * n / total));
        var drifted = Cells(status.CountOf(DisplayGroup.Drifted));
        var missing = Cells(status.CountOf(DisplayGroup.Missing));
        // Rounded each on its own, the two can take more than the bar (one of each in 19 cells: 10 + 10). Give the
        // larger one back, keeping a cell for each, so the green is never negative.
        while (drifted + missing > width && (drifted > 1 || missing > 1))
        {
            if (drifted >= missing)
            {
                drifted--;
            }
            else
            {
                missing--;
            }
        }

        var green = Math.Clamp(Cells(ok), 0, Math.Max(0, width - drifted - missing));
        return (green, drifted, missing, Math.Max(0, width - green - drifted - missing));
    }

    /// <summary>The board body's split: the columns' height and the drawer's, from the rows under the header.</summary>
    public static (int Columns, int Drawer) Split(int rows)
    {
        var body = rows - 4;
        var drawer = Math.Clamp(body / 3, 6, 12);
        return (body - drawer, drawer);
    }
}
