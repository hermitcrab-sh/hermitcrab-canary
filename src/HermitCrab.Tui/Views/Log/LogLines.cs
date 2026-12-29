using System.Globalization;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Log;

/// <summary>A log line in the design's colours: diff lines as the diff pane draws them (<see cref="DiffLine"/>),
/// rules dim, errors and warnings in the drifted colour, the rest neutral-300. And the pane's title.</summary>
public sealed class LogLines(Func<DiffLine, object?> convert) : OneWayConverter
{
    public static LogLines Text { get; } = new(l => l.Text);

    public static LogLines Foreground { get; } = new(l => l.Foreground);

    public static LogLines Background { get; } = new(l => l.Background);

    public static LogLines Trimming { get; } = new(l => l.Trimming);

    /// <summary><c>Log · 1 line</c>, <c>Log · 80 lines</c>.</summary>
    public static OneWayConverter Title { get; } = new CountTitle();

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string line ? convert(Line(line)) : null;

    private static DiffLine Line(string line) =>
        line.StartsWith('+') || line.StartsWith('-') || line.StartsWith("@@", StringComparison.Ordinal)
            ? DiffLine.Parse(line)
            : new DiffLine(line, Theme.Brush(
                line.StartsWith("──", StringComparison.Ordinal) ? Tokens.Neutral600
                : line.StartsWith("error", StringComparison.OrdinalIgnoreCase) || line.StartsWith("warning", StringComparison.OrdinalIgnoreCase) ? Tokens.DriftedFg
                : Tokens.Neutral300), null);

    private sealed class CountTitle : OneWayConverter
    {
        public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is 1 ? "Log · 1 line" : $"Log · {value} lines";
    }
}
