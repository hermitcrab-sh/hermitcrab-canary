using Avalonia.Controls;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Board;

public sealed partial class BoardHeader : UserControl
{
    public BoardHeader()
    {
        InitializeComponent();
        // A view tab clicked switches to that view, as on the tab bar.
        Views.SelectionChanged += (_, _) =>
        {
            if (DataContext is ShellViewModel shell && ViewTabs.ViewAt(Views.SelectedIndex) is { } view && view != shell.View)
            {
                _ = shell.ShowViewAsync(view);
            }
        };
    }
}
