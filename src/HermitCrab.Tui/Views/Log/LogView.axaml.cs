using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Log;

/// <summary>
/// The Log's scroll viewer owns its offset; this keeps it at the end while it's following. It follows from the
/// moment the Log opens; scrolling back (keys or the wheel) stops it, and coming back to the end (End, G, or
/// scrolling down to it) starts it again. Home and End (g and G, through the window) go to the top and the end:
/// Avalonia's ScrollViewer takes only PgUp and PgDn, and Consolonia's adds the arrows.
/// </summary>
public sealed partial class LogView : UserControl
{
    private ShellViewModel? _shell;
    private bool _following = true;

    public LogView()
    {
        InitializeComponent();
        Scroller.ScrollChanged += OnScrollChanged;
        Scroller.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Bubble);
    }

    /// <summary>Whether new output scrolls into view: the Log is at its end.</summary>
    public bool IsFollowing => _following;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.View) && _shell!.View == ShellView.Log)
        {
            // Opening the Log shows its end.
            _following = true;
            Dispatcher.UIThread.Post(Scroller.ScrollToEnd, DispatcherPriority.Loaded);
        }
    }

    /// <summary>The extent or viewport changed (new lines, a resize): keep the end in view while following. Only
    /// the offset changed (the user scrolled): follow again exactly when that reached the end.</summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0)
        {
            if (_following)
            {
                Scroller.ScrollToEnd();
            }
        }
        else if (e.OffsetDelta.Y != 0)
        {
            _following = Scroller.Offset.Y >= Scroller.Extent.Height - Scroller.Viewport.Height - 0.5;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Home:
                Scroller.ScrollToHome();
                e.Handled = true;
                break;
            case Key.End:
                _following = true;
                Scroller.ScrollToEnd();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Put keyboard focus in the scroll viewer while the Log shows, so its keys scroll it.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is { View: ShellView.Log, Overlay: Overlay.None } && IsEffectivelyVisible && !Scroller.IsFocused)
        {
            Scroller.Focus();
        }
    }
}
