using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

public sealed partial class CleanupView : UserControl
{
    public CleanupView()
    {
        InitializeComponent();
        Apps.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is CheckBox { DataContext: CleanupAppRow app } && DataContext is ShellViewModel shell)
            {
                shell.Status.Cleanup!.Current = app;
            }
        });
        Apps.SelectionChanged += (_, _) => Follow();
        Apps.SizeChanged += (_, _) => Follow();
    }

    private void Follow() => Dispatcher.UIThread.Post(() =>
    {
        if (IsEffectivelyVisible && Apps.SelectedItem is { } item)
        {
            Apps.ScrollIntoView(item);
        }
    }, DispatcherPriority.Loaded);
}
