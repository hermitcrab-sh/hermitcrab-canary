using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Board;

/// <summary>
/// A board column: a <see cref="ListBox"/> of <see cref="ShellViewModel.Cards"/> for its state. The cards are one
/// collection for the column's life, brought up to date in place (removes, moves, inserts) as the rows change, so
/// the list keeps its containers, focus and scroll position, as <c>StatusViewModel.Rows</c> does for the list.
///
/// <para>The list's selection mirrors the view model's: the selected card when it's in this column, else none. A
/// card the list selects itself (↑↓ j/k, a click) is the user's choice and selects it in the view model. One list
/// per column rather than a binding of <c>SelectedItem</c> to <c>Status.Selected</c>: three of the four columns
/// never hold the selection, and each would clear it.</para>
/// </summary>
public sealed partial class BoardColumnView : UserControl
{
    public static readonly StyledProperty<DisplayGroup> GroupProperty =
        AvaloniaProperty.Register<BoardColumnView, DisplayGroup>(nameof(Group));

    private readonly ObservableCollection<ItemViewModel> _cards = [];
    private ShellViewModel? _shell;
    private bool _syncing;

    public BoardColumnView()
    {
        InitializeComponent();
        Frame.Classes.Add(Group.ToString());   // the default (Drifted) raises no change
        Cards.ItemsSource = _cards;
        Cards.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _shell is { } shell && Cards.SelectedItem is ItemViewModel card && !ReferenceEquals(card, shell.Status.Selected))
            {
                shell.Status.Select(card);
            }
        };
    }

    /// <summary>The state whose items this column shows.</summary>
    public DisplayGroup Group
    {
        get => GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    /// <summary>The list of cards, which holds the column's keyboard focus.</summary>
    public ListBox List => Cards;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GroupProperty)
        {
            Frame.Classes.Remove(change.OldValue?.ToString() ?? "");
            Frame.Classes.Add(change.NewValue!.ToString()!);
            Refresh();
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.Status.PropertyChanged -= OnStatusChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.Status.PropertyChanged += OnStatusChanged;
        }

        Refresh();
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.Rows) or nameof(StatusViewModel.Selected) or nameof(StatusViewModel.Filter))
        {
            Refresh();
        }
    }

    /// <summary>The view model doesn't raise changes for a column's cards, so they, the title and the selection
    /// are brought up to date when the rows, the filter or the selection change.</summary>
    private void Refresh()
    {
        if (_shell is not { } shell)
        {
            return;
        }

        var cards = shell.Cards(Group);
        _syncing = true;
        try
        {
            Sync(_cards, cards);
            var selected = shell.Status.SelectedItem is { } item && _cards.Contains(item) ? item : null;
            if (!ReferenceEquals(Cards.SelectedItem, selected))
            {
                Cards.SelectedItem = selected;
            }
        }
        finally
        {
            _syncing = false;
        }

        Frame.Title = $"{Group.Glyph()} {Group.Title()} {cards.Count}";
        Frame.IsActive = ShellViewModel.BoardColumns[shell.BoardColumn] == Group;

        // The column's bulk action, on its last row.
        Footer.Text = Group switch
        {
            DisplayGroup.Drifted or DisplayGroup.Missing when cards.Any(i => i.IsFixable) => "F fix column",
            DisplayGroup.Manual when cards.Count > 0 => shell.Status.Options.CommitTicks ? "␣ tick · commits to fleet/" : "␣ tick",
            _ => "",
        };
    }

    /// <summary>Make <paramref name="shown"/> equal <paramref name="target"/> with removes, moves and inserts, never
    /// a reset.</summary>
    internal static void Sync<T>(ObservableCollection<T> shown, IReadOnlyList<T> target)
        where T : class
    {
        for (var i = shown.Count - 1; i >= 0; i--)
        {
            if (!target.Contains(shown[i]))
            {
                shown.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < shown.Count && ReferenceEquals(shown[i], target[i]))
            {
                continue;
            }

            var at = shown.IndexOf(target[i]);
            if (at >= 0)
            {
                shown.Move(at, i);
            }
            else
            {
                shown.Insert(i, target[i]);
            }
        }
    }
}
