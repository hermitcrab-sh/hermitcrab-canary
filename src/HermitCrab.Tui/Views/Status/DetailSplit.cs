using Avalonia;
using Avalonia.Controls;

namespace HermitCrab.Tui.Views.Status;

/// <summary>
/// The wide layout's right column: the detail pane on top, as tall as its lines (at least 8 rows, at most half the
/// column), and the diff pane below in the rest. The design's rule, as a panel, since the detail's height
/// depends on how its text wraps.
/// </summary>
public sealed class DetailSplit : Panel
{
    public const int MinTop = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        var (top, bottom) = Split(availableSize);
        if (Children.Count > 1)
        {
            Children[1].Measure(new Size(availableSize.Width, bottom));
        }

        return new Size(availableSize.Width, top + bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (top, bottom) = Split(finalSize);
        if (Children.Count > 0)
        {
            Children[0].Arrange(new Rect(0, 0, finalSize.Width, top));
        }

        if (Children.Count > 1)
        {
            Children[1].Arrange(new Rect(0, top, finalSize.Width, bottom));
        }

        return finalSize;
    }

    private (double Top, double Bottom) Split(Size size)
    {
        if (Children.Count == 0 || double.IsInfinity(size.Height))
        {
            return (0, 0);
        }

        var height = Math.Floor(size.Height);
        var detail = Children[0];
        detail.Measure(new Size(size.Width, double.PositiveInfinity));
        var top = Math.Min(height, Math.Clamp(Math.Ceiling(detail.DesiredSize.Height), MinTop, Math.Max(MinTop, Math.Floor(height / 2))));
        detail.Measure(new Size(size.Width, top));
        return (top, height - top);
    }
}
