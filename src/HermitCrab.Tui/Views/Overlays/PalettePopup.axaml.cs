using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class PalettePopup : OverlayPopup
{
    public PalettePopup()
    {
        InitializeComponent();
        // A click on a row has already selected it (the list's own pointer handling); run it, as ↵ would. Only a
        // click on a row: one on the list's scroll bar bubbles here too, and the selected command can be a fix.
        List.Tapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                (DataContext as ShellViewModel)?.RunPaletteRowCommand.Execute(null);
            }
        };
    }

    /// <summary>The query box: it has the typing while the palette is open.</summary>
    public override Control FocusTarget => Query;
}
