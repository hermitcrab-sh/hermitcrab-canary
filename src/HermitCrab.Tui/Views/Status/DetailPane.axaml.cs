using Avalonia.Controls;
using HermitCrab.Tui.Controls;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Status;

public sealed partial class DetailPane : UserControl
{
    private readonly ScrollCaption _caption;

    public DetailPane()
    {
        InitializeComponent();
        _caption = new ScrollCaption(Frame, Scroller);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _caption.ResetOnSelection((DataContext as ShellViewModel)?.Status);
    }
}
