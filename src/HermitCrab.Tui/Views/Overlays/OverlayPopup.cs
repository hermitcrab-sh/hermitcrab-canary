using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>
/// An overlay that is a <see cref="Popup"/>: the view's content is the popup, and the view itself is only the
/// anchor <see cref="OverlayLayer"/> places on its canvas. Consolonia's window has no native popups
/// (<c>CreatePopup</c> returns null), so Avalonia hosts each one in the window's own overlay layer: it is drawn
/// over the screen, takes clicks and keyboard focus, and every key still tunnels through the window's handler
/// and its leaked-escape filter first.
/// </summary>
public abstract class OverlayPopup : UserControl
{
    // A subclass would otherwise find no control theme (themes match the exact type) and show no content.
    protected override Type StyleKeyOverride => typeof(UserControl);

    private Popup Host => (Popup)Content!;

    /// <summary>The control that takes keyboard focus while the overlay is open.</summary>
    public abstract Control FocusTarget { get; }

    /// <summary>Open the popup at <paramref name="at"/>'s top-left cell (the anchor), its box
    /// <paramref name="at"/>'s size, over <paramref name="content"/>; close it when either is null.</summary>
    public void Show(Cells? at, object? content)
    {
        if (at is not { } cells || content is null)
        {
            Host.IsOpen = false;
            IsVisible = false;
            DataContext = null;
            return;
        }

        Canvas.SetLeft(this, cells.X);
        Canvas.SetTop(this, cells.Y);
        DataContext = content;
        if (Host.Child is Control box)
        {
            box.Width = Math.Max(0, cells.Width);
            box.Height = Math.Max(0, cells.Height);
        }

        Place(Host, cells);
        IsVisible = true;
        Host.IsOpen = true;
    }

    /// <summary>Where the popup goes relative to its anchor; by default its top-left on the anchor.</summary>
    protected virtual void Place(Popup popup, Cells at)
    {
    }
}
