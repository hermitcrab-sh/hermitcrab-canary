using System.Globalization;
using HermitCrab.Engine.Backends;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Tui.Views.Settings;

/// <summary>A backend's path colour in the Settings table: missing's when it wasn't found, dim when this OS doesn't
/// use it.</summary>
public sealed class BackendConverter(Func<BackendStatus?, object?> convert) : OneWayConverter
{
    public static BackendConverter PathBrush { get; } = new(b => Theme.Brush(b switch
    {
        null or { Applies: false } => Tokens.Neutral600,
        { Found: true } => Tokens.Neutral400,
        _ => Tokens.MissingFg,
    }));

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        convert(value as BackendStatus);
}

/// <summary>A tool row's state: missing in the missing colour, as a backend's path is; can't set up here dimmed.</summary>
public sealed class ToolConverter(Func<SettingRow?, object?> convert) : OneWayConverter
{
    public static ToolConverter StateBrush { get; } = new(r => Theme.Brush(r switch
    {
        null or { CanSetUp: false } => Tokens.Neutral600,
        { IsMissing: true } => Tokens.MissingFg,
        _ => Tokens.Neutral400,
    }));

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        convert(value as SettingRow);
}

/// <summary>The text field's frame: the row's width less its padding, 70 columns at most.
/// A star column's <c>MaxWidth</c> came out a column wider, so the width is set outright.</summary>
public sealed class FieldWidth : OneWayConverter
{
    public static FieldWidth Instance { get; } = new();

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double row && row > 2 ? Math.Min(row - 2, 70) : double.NaN;
}
