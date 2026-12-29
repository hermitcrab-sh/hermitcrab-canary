using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;
using ShellPane = HermitCrab.Ui.Shell.Pane;

namespace HermitCrab.Tui.Views.Status;

/// <summary>
/// The wide Status screen. Its five panes are controls that take keyboard focus (the States and Items lists, the
/// Repo tree, the detail and diff scroll viewers), and <see cref="ShellViewModel.Focus"/> follows keyboard focus
/// both ways: a control that gets focus (a click, or a list moving it between its rows) sets the view model's
/// pane, and a pane the view model chooses (Tab, 1–5, ↵, esc) gets focus. The pane's accent border is bound to the
/// view model, so it stays on the pane while the <c>:</c> line has the keys.
/// </summary>
public sealed partial class WideStatusView : UserControl
{
    private ShellViewModel? _shell;

    public WideStatusView()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble);
        Items.Items.List.SelectionChanged += (_, _) => Follow();
        Repo.Tree.SelectionChanged += (_, _) => Follow();
    }

    /// <summary>The control that holds <paramref name="pane"/>'s keyboard focus.</summary>
    public Control ControlFor(ShellPane pane) => pane switch
    {
        ShellPane.States => States.List,
        ShellPane.Repo => Repo.Tree,
        ShellPane.Detail => Detail.Scroller,
        ShellPane.Diff => Diff.Scroller,
        _ => Items.Items.List,
    };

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
            SizeRightColumn();
            SizeStates();
            Follow();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Columns))
        {
            SizeRightColumn();
        }

        if (e.PropertyName is nameof(ShellViewModel.Focus) or nameof(ShellViewModel.Overlay) or nameof(ShellViewModel.View)
            or nameof(ShellViewModel.Layout) or nameof(ShellViewModel.Board))
        {
            Follow();
        }
    }

    /// <summary>A control in a pane got focus: that pane is the focused one.</summary>
    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (_shell is null || e.Source is not Control source)
        {
            return;
        }

        foreach (var pane in (ShellPane[])[ShellPane.States, ShellPane.Repo, ShellPane.Items, ShellPane.Detail, ShellPane.Diff])
        {
            var control = ControlFor(pane);
            if (ReferenceEquals(source, control) || control.IsVisualAncestorOf(source))
            {
                _shell.Focus = pane;
                return;
            }
        }
    }

    /// <summary>Put keyboard focus in the view model's pane now, so the next key goes there, and again after layout,
    /// when a list's container for its new selection exists.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is not { View: ShellView.Status, Layout: LayoutMode.Wide, Board: false, Overlay: Overlay.None } shell
            || !IsEffectivelyVisible)
        {
            return;
        }

        var control = ControlFor(shell.Focus);
        var target = control switch
        {
            // A list's rows hold its focus: the selected row's, so ↑↓ move from the selection.
            ListBox { SelectedItem: { } item } list => list.ContainerFromItem(item) ?? control,
            TreeView { SelectedItem: { } item } tree => tree.TreeContainerFromItem(item) ?? control,
            TreeView tree => tree.ContainerFromIndex(0) ?? control,
            _ => control,
        };

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (!ReferenceEquals(focused, target))
        {
            target.Focus();
        }
    }

    /// <summary>The States pane: its five lines and border, and the two "not in setup" lines when that's on.</summary>
    private void SizeStates() =>
        Left.RowDefinitions[0].Height = new GridLength(_shell!.Status.NotInSetupGroup is null ? 7 : 9);

    /// <summary>The detail column: the design's 48 when there's room, narrowing to 36 so the list keeps its
    /// columns at the 120-column breakpoint (<see cref="ScreenLayout.RightWidthFor"/>).</summary>
    private void SizeRightColumn() =>
        Columns.ColumnDefinitions[4].Width = new GridLength(ScreenLayout.RightWidthFor(_shell!.Columns));
}
