using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using ShellPane = HermitCrab.Ui.Shell.Pane;

namespace HermitCrab.Tui.Views.Board;

/// <summary>
/// The narrow and compact Status screens. The list (the wide screen's <c>ItemsList</c>, without the kind column)
/// and the detail (a focusable scroll viewer) take keyboard focus, and <see cref="ShellViewModel.Focus"/> follows
/// it both ways, as on the wide screen: a control that gets focus sets the view model's pane, and a pane the view
/// model chooses (Tab, 3, 4, ↵, esc) gets focus. Under 60 columns the detail isn't shown until Enter opens it
/// (<see cref="Overlay.Detail"/>), and then it takes the whole body and the keys until esc.
/// </summary>
public sealed partial class NarrowStatusView : UserControl
{
    private ShellViewModel? _shell;

    public NarrowStatusView()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble);
        Items.List.SelectionChanged += (_, _) => Follow();
    }

    /// <summary>The control that holds <paramref name="pane"/>'s keyboard focus.</summary>
    public Control ControlFor(ShellPane pane) => pane == ShellPane.Detail ? Detail.Body : Items.List;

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
            Arrange();
            Follow();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Rows) or nameof(ShellViewModel.Columns) or nameof(ShellViewModel.Overlay))
        {
            Arrange();
        }

        if (e.PropertyName is nameof(ShellViewModel.Focus) or nameof(ShellViewModel.Overlay) or nameof(ShellViewModel.View)
            or nameof(ShellViewModel.Layout) or nameof(ShellViewModel.Board))
        {
            Follow();
        }
    }

    /// <summary>The compact layout's detail is open over the whole body.</summary>
    private bool CompactDetail => _shell is { Layout: LayoutMode.Compact, Overlay: Overlay.Detail };

    /// <summary>Narrow: the split is <see cref="ScreenLayout.NarrowDetailHeight"/> rows, or half the body on a short
    /// terminal (the body is everything but the tab bar, command row and status bar). Compact: no split, or the
    /// detail alone while it's open.</summary>
    private void Arrange()
    {
        var shell = _shell!;
        var compact = shell.Layout == LayoutMode.Compact;
        var split = compact ? 0 : Math.Min(ScreenLayout.NarrowDetailHeight, (shell.Rows - 3) / 2);
        Rows.RowDefinitions[2].Height = new GridLength(split);
        Items.IsVisible = !CompactDetail;
        Detail.IsVisible = !compact || CompactDetail;
        Grid.SetRow(Detail, CompactDetail ? 0 : 2);
        Grid.SetRowSpan(Detail, CompactDetail ? 3 : 1);
    }

    /// <summary>A control got focus: on the narrow screen, its pane is the focused one. (Compact has only the list,
    /// and its open detail is an overlay, not a pane.)</summary>
    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (_shell is not { Layout: LayoutMode.Narrow } shell || e.Source is not Control source)
        {
            return;
        }

        foreach (var pane in (ShellPane[])[ShellPane.Items, ShellPane.Detail])
        {
            var control = ControlFor(pane);
            if (ReferenceEquals(source, control) || control.IsVisualAncestorOf(source))
            {
                shell.Focus = pane;
                return;
            }
        }
    }

    /// <summary>Put keyboard focus in the view model's pane now, and again after layout, when the list's container for
    /// its new selection exists.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is not { View: ShellView.Status, Board: false } shell || shell.Layout == LayoutMode.Wide
            || shell.Overlay is not (Overlay.None or Overlay.Detail) || !IsEffectivelyVisible)
        {
            return;
        }

        var control = CompactDetail ? Detail.Body : ControlFor(shell.Focus);
        var target = control is ListBox { SelectedItem: { } item } list ? list.ContainerFromItem(item) ?? control : control;
        if (!target.IsEffectivelyVisible)
        {
            return;
        }

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (!ReferenceEquals(focused, target))
        {
            target.Focus();
        }
    }
}
