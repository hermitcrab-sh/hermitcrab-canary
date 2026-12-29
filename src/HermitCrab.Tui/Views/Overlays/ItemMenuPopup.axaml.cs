using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class ItemMenuPopup : OverlayPopup
{
    public ItemMenuPopup()
    {
        InitializeComponent();
        // A click on a row has already selected it (the list's own pointer handling); run it, as ↵ would.
        List.Tapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                RowTapped?.Invoke();
            }
        };
    }

    /// <summary>A row was clicked: the layer runs the menu's selection.</summary>
    public event Action? RowTapped;

    /// <summary>The keys are the shell's while the menu is open; the list never takes focus.</summary>
    public override Control FocusTarget => List;
}
