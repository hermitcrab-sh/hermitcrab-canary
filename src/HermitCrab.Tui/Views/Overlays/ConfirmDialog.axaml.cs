using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Tui.Controls;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class ConfirmDialog : OverlayPopup
{
    public ConfirmDialog()
    {
        InitializeComponent();
        _ = new ScrollCaption(Frame, Body);

        // Avalonia's ScrollViewer pages but has no Home and End of its own.
        Body.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Home)
            {
                Body.ScrollToHome();
                e.Handled = true;
            }
            else if (e.Key == Key.End)
            {
                Body.ScrollToEnd();
                e.Handled = true;
            }
        };
    }

    /// <summary>The plan and the dry run: it has the keyboard focus, so ↑↓ scroll it.</summary>
    public override Control FocusTarget => Body;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Body.Offset = default;   // a new confirmation starts at its top
    }
}
