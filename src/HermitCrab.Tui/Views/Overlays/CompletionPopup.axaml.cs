using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class CompletionPopup : OverlayPopup
{
    public CompletionPopup()
    {
        InitializeComponent();
        // The click has already selected the candidate; put it on the line, as ⇥ would.
        List.Tapped += (_, _) => (DataContext as ShellViewModel)?.CommandLine.Accept();
    }

    /// <summary>The <c>:</c> line's text box, which the popup sits on and which keeps the keyboard focus.</summary>
    public Control? Line { get; set; }

    public override Control FocusTarget => Line ?? this;

    /// <summary>On the line's text box, the box's border <see cref="Cells.X"/> cells from the box's left.</summary>
    protected override void Place(Popup popup, Cells at)
    {
        popup.PlacementTarget = Line;
        popup.HorizontalOffset = at.X;
    }
}
