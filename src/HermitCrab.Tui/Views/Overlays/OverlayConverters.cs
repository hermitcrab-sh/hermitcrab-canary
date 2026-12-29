using System.Globalization;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>The overlays' small conversions.</summary>
public sealed class OverlayConverters : OneWayConverter
{
    /// <summary>The palette's "of N": every command but the palette itself.</summary>
    public static OverlayConverters LessOne { get; } = new(v => v is int n ? n - 1 : 0);

    /// <summary>A completion's group shows its glyph unless it's ok (or not an item at all: a verb or a flag).</summary>
    public static OverlayConverters ShowsGlyph { get; } = new(v => v is DisplayGroup group && group != DisplayGroup.Ok);

    private readonly Func<object?, object?> _convert;

    private OverlayConverters(Func<object?, object?> convert) => _convert = convert;

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => _convert(value);
}
