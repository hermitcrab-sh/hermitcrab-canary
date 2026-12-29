using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Board;

/// <summary>
/// The board. Keyboard focus is in the column holding the selection, on its selected card (or the column's list,
/// for an empty column), so ↑↓ j/k move between that column's cards in its own <see cref="ListBox"/>. h/l and ←→
/// are the shell's (<c>ShellViewModel.BoardKey</c>): they select a card in the next column, and focus follows it
/// there.
/// </summary>
public sealed partial class BoardView : UserControl
{
    private ShellViewModel? _shell;

    public BoardView() => InitializeComponent();

    /// <summary>The column showing <paramref name="group"/>.</summary>
    public BoardColumnView ColumnFor(DisplayGroup group) => group switch
    {
        DisplayGroup.Missing => Missing,
        DisplayGroup.CantCheck => CantCheck,
        DisplayGroup.Manual => Manual,
        _ => Drifted,
    };

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
            _shell.Status.PropertyChanged -= OnStatusChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
            _shell.Status.PropertyChanged += OnStatusChanged;
            SizeDrawer();
            Follow();
        }
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Rows))
        {
            SizeDrawer();
        }

        if (e.PropertyName is nameof(ShellViewModel.Board) or nameof(ShellViewModel.View) or nameof(ShellViewModel.Overlay)
            or nameof(ShellViewModel.Layout))
        {
            Follow();
        }
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StatusViewModel.Selected))
        {
            Follow();
        }
    }

    /// <summary>The drawer: a third of the body, 6 to 12 rows.</summary>
    private void SizeDrawer() => Body.RowDefinitions[1].Height = new GridLength(BoardMath.Split(_shell!.Rows).Drawer);

    /// <summary>Put keyboard focus on the selection's card now, and again after layout, when its container exists.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is not { View: ShellView.Status, Board: true, Overlay: Overlay.None } shell || !IsEffectivelyVisible)
        {
            return;
        }

        var list = ColumnFor(ShellViewModel.BoardColumns[shell.BoardColumn]).List;
        Control target = list.SelectedItem is { } card ? list.ContainerFromItem(card) ?? list : list;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (!ReferenceEquals(focused, target))
        {
            target.Focus();
        }
    }
}
