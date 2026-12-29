using Avalonia.Controls;

namespace HermitCrab.Tui.Views.Overlays;

public sealed partial class HelpDialog : OverlayPopup
{
    public HelpDialog() => InitializeComponent();

    public override Control FocusTarget => Body;
}
