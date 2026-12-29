using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Tui.Views.Spec;

/// <summary>
/// The Spec view. Here: the panes placed for the width (wide: the files beside the file; narrow: the files over it,
/// a third of the body at most; compact: the focused pane alone), keyboard focus following
/// <see cref="SpecViewModel.Focus"/> both ways as the Status screen's panes do, and the file scrolled to the Status
/// selection's lines when it has them, else to its top. Home and End (g and G, through the window) go to the top and
/// the end, as in the Log.
/// </summary>
public sealed partial class SpecView : UserControl
{
    /// <summary>The wide layout's files column: room for the longest script names HermitCrab writes, less a few.</summary>
    public const int FilesWidth = 40;

    private ShellViewModel? _shell;

    public SpecView()
    {
        InitializeComponent();
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble);
        Tree.SelectionChanged += (_, _) => Follow();
        Scroller.AddHandler(KeyDownEvent, OnScrollerKey, RoutingStrategies.Bubble);
        SizeChanged += (_, _) => Place();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _shell.Spec.PropertyChanged -= OnSpecChanged;
            _shell.Spec.Nodes.CollectionChanged -= OnNodesChanged;
            Watch(_shell.Spec.Nodes, false);
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
            _shell.Spec.PropertyChanged += OnSpecChanged;
            _shell.Spec.Nodes.CollectionChanged += OnNodesChanged;
            Watch(_shell.Spec.Nodes, true);
            Place();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.Columns) or nameof(ShellViewModel.Rows) or nameof(ShellViewModel.Layout))
        {
            Place();
        }

        if (e.PropertyName is nameof(ShellViewModel.View) or nameof(ShellViewModel.Overlay) or nameof(ShellViewModel.Layout))
        {
            Follow();
        }
    }

    private void OnSpecChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SpecViewModel.Focus):
                Place();
                Follow();
                break;
            case nameof(SpecViewModel.Lines):
                Dispatcher.UIThread.Post(ScrollToItem, DispatcherPriority.Loaded);
                break;
            case nameof(SpecViewModel.ContentTitle) or nameof(SpecViewModel.FilesCaption):
                FitCaption();
                break;
        }
    }

    // The narrow files pane is as tall as the tree: a group added, gone, folded or opened changes it.
    private void OnNodesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        Watch(e.OldItems?.OfType<SpecNode>() ?? [], false);
        Watch(e.NewItems?.OfType<SpecNode>() ?? [], true);
        Place();
    }

    private void Watch(IEnumerable<SpecNode> groups, bool on)
    {
        foreach (var group in groups)
        {
            group.PropertyChanged -= OnGroupChanged;
            group.Children.CollectionChanged -= OnChildrenChanged;
            if (on)
            {
                group.PropertyChanged += OnGroupChanged;
                group.Children.CollectionChanged += OnChildrenChanged;
            }
        }
    }

    private void OnGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SpecNode.IsExpanded))
        {
            Place();
        }
    }

    private void OnChildrenChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Place();

    /// <summary>Wide: the files at <see cref="FilesWidth"/> beside the file. Narrow: the files across the top, as tall as
    /// they are up to a third of the body, over the file. Compact: the focused pane over the whole body.</summary>
    private void Place()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        var layout = shell.Layout;
        var files = shell.Spec.Focus == SpecPane.Files;
        FitCaption();
        Legend.IsVisible = layout == LayoutMode.Wide;
        FilesPane.IsVisible = layout != LayoutMode.Compact || files;
        FilePane.IsVisible = layout != LayoutMode.Compact || !files;

        if (layout == LayoutMode.Wide)
        {
            Columns.ColumnDefinitions[0].Width = new GridLength(Math.Min(FilesWidth, shell.Columns / 3));
            Columns.ColumnDefinitions[1].Width = new GridLength(1);
            Columns.ColumnDefinitions[2].Width = GridLength.Star;
            Columns.RowDefinitions[0].Height = GridLength.Star;
            Columns.RowDefinitions[1].Height = new GridLength(0);
            Columns.RowDefinitions[2].Height = new GridLength(0);
            Grid.SetColumnSpan(FilesPane, 1);
            Grid.SetRow(FilePane, 0);
            Grid.SetColumn(FilePane, 2);
            Grid.SetColumnSpan(FilePane, 1);
            return;
        }

        Columns.ColumnDefinitions[0].Width = GridLength.Star;
        Columns.ColumnDefinitions[1].Width = new GridLength(0);
        Columns.ColumnDefinitions[2].Width = new GridLength(0);
        Grid.SetColumnSpan(FilesPane, 3);
        Grid.SetColumn(FilePane, 0);
        Grid.SetColumnSpan(FilePane, 3);
        if (layout == LayoutMode.Compact)
        {
            Columns.RowDefinitions[0].Height = files ? GridLength.Star : new GridLength(0);
            Columns.RowDefinitions[1].Height = new GridLength(0);
            Columns.RowDefinitions[2].Height = files ? new GridLength(0) : GridLength.Star;
            Grid.SetRow(FilePane, 2);
            return;
        }

        // The tree's rows: the groups and their files, the root above them and the frame.
        var rows = shell.Spec.Nodes.Sum(g => 1 + (g.IsExpanded ? g.Children.Count : 0)) + 3;
        var body = Math.Max(6, shell.Rows - 4);
        Columns.RowDefinitions[0].Height = new GridLength(Math.Clamp(rows, 4, Math.Max(4, body / 3)));
        Columns.RowDefinitions[1].Height = new GridLength(0);
        Columns.RowDefinitions[2].Height = GridLength.Star;
        Grid.SetRow(FilePane, 2);
    }

    /// <summary>The captions give way to the panes' titles: each cut to what's left of the top border beside it.</summary>
    private void FitCaption()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        var files = shell.Layout == LayoutMode.Wide ? Math.Min(FilesWidth, shell.Columns / 3) : shell.Columns;
        var pane = shell.Layout == LayoutMode.Wide ? shell.Columns - files - 1 : shell.Columns;
        Caption.MaxWidth = Math.Max(0, pane - Words.Width(shell.Spec.ContentTitle) - 10);
        FilesCaption.MaxWidth = Math.Max(0, files - Words.Width(FilesPane.Title ?? "") - 10);
    }

    /// <summary>A control in a pane got focus: that pane is the focused one.</summary>
    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (_shell is not { View: ShellView.Spec } shell || e.Source is not Control source)
        {
            return;
        }

        if (ReferenceEquals(source, Tree) || Tree.IsVisualAncestorOf(source))
        {
            shell.Spec.Focus = SpecPane.Files;
        }
        else if (ReferenceEquals(source, Scroller) || Scroller.IsVisualAncestorOf(source))
        {
            shell.Spec.Focus = SpecPane.Content;
        }
    }

    /// <summary>Put keyboard focus in the view model's pane now, and again after layout, when the tree's container for
    /// its selection exists.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is not { View: ShellView.Spec, Overlay: Overlay.None } shell || !IsEffectivelyVisible)
        {
            return;
        }

        Control target = shell.Spec.Focus == SpecPane.Content
            ? Scroller
            : Tree.SelectedItem is { } item ? Tree.TreeContainerFromItem(item) ?? Tree : Tree.ContainerFromIndex(0) ?? Tree;
        if (!ReferenceEquals(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement(), target))
        {
            target.Focus();
        }
    }

    /// <summary>A new file on show: its Status selection's lines a couple of lines down from the top, else its top.</summary>
    private void ScrollToItem()
    {
        var line = _shell?.Spec.FirstItemLine;
        Scroller.Offset = new Vector(0, line is { } at ? Math.Max(0, at - 3) : 0);
    }

    private void OnScrollerKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Home:
                Scroller.ScrollToHome();
                e.Handled = true;
                break;
            case Key.End:
                Scroller.ScrollToEnd();
                e.Handled = true;
                break;
        }
    }
}
