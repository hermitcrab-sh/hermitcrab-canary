using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Controls;

/// <summary>
/// Shows where a pane's <see cref="ScrollViewer"/> is, <c>3–10/24</c>, in the pane's caption while there's more than
/// fits, and goes back to the top when the selection changes. The scroll viewer owns its offset (keys and the
/// wheel scroll it); this only reads it.
/// </summary>
public sealed class ScrollCaption
{
    private readonly Pane _pane;
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _caption = new() { Foreground = Theme.Brush(Tokens.Neutral600) };
    private StatusViewModel? _status;
    private IStatusRow? _shown;

    public ScrollCaption(Pane pane, ScrollViewer scroller)
    {
        _pane = pane;
        _scroller = scroller;
        scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.OffsetProperty || e.Property == ScrollViewer.ViewportProperty
                || e.Property == ScrollViewer.ExtentProperty)
            {
                Show();
            }
        };
    }

    /// <summary>Scroll back to the top whenever <paramref name="status"/>'s selection changes (null to stop).</summary>
    public void ResetOnSelection(StatusViewModel? status)
    {
        if (_status is not null)
        {
            _status.PropertyChanged -= OnStatusChanged;
        }

        _status = status;
        _shown = status?.Selected;
        if (_status is not null)
        {
            _status.PropertyChanged += OnStatusChanged;
        }
    }

    // Selected is raised again for the same row when a check moves it to another group; that isn't a new selection.
    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatusViewModel.Selected) && !ReferenceEquals(_status!.Selected, _shown))
        {
            _shown = _status.Selected;
            _scroller.Offset = default;
        }
    }

    private void Show()
    {
        var height = (int)_scroller.Viewport.Height;
        var lines = (int)Math.Ceiling(_scroller.Extent.Height);
        if (height <= 0 || lines <= height)
        {
            _pane.Caption = null;
            return;
        }

        var top = (int)_scroller.Offset.Y;
        _caption.Text = $"{top + 1}–{Math.Min(lines, top + height)}/{lines}";
        _pane.Caption = _caption;
    }
}
