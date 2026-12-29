using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Shell;

public sealed partial class TabBar : UserControl
{
    public TabBar()
    {
        AvaloniaXamlLoader.Load(this);
        // A view tab clicked switches to that view, as its key would (], L, ","). The strip's selection is bound from
        // the view model's View, so a switch made by a key shows here too.
        var views = this.FindControl<TabStrip>("Views")!;
        views.SelectionChanged += (_, _) =>
        {
            if (DataContext is ShellViewModel shell && ViewTabs.ViewAt(views.SelectedIndex) is { } view && view != shell.View)
            {
                _ = shell.ShowViewAsync(view);
            }
        };
    }
}

/// <summary>The view tabs, left to right: Status, Spec, Log, Settings, Cleanup.</summary>
public static class ViewTabs
{
    public static IValueConverter Index { get; } = new IndexConverter();

    public static ShellView? ViewAt(int index) => index switch
    {
        0 => ShellView.Status,
        1 => ShellView.Spec,
        2 => ShellView.Log,
        3 => ShellView.Settings,
        4 => ShellView.Cleanup,
        _ => null,
    };

    private sealed class IndexConverter : OneWayConverter
    {
        public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            ShellView.Spec => 1,
            ShellView.Log => 2,
            ShellView.Settings => 3,
            ShellView.Cleanup => 4,
            _ => 0,
        };
    }
}
