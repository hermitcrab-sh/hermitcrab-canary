using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace HermitCrab.Ui.Status;

/// <summary>A file or folder of the <c>[2] Repo</c> tree. One object per file for the screen's life, so a tree
/// control keeps its containers and expansion as states change.</summary>
public sealed partial class RepoNode(string key) : ObservableObject
{
    public string Key { get; } = key;

    public ObservableCollection<RepoNode> Children { get; } = [];

    /// <summary>The items behind it: a package file's packages, a dotfile's one item.</summary>
    public IReadOnlyList<ItemViewModel> Items { get; internal set; } = [];

    [ObservableProperty]
    private string _name = "";

    /// <summary>The worst state among its items (missing, drifted, can't check), shown as a glyph; null for none.</summary>
    [ObservableProperty]
    private DisplayGroup? _worst;

    /// <summary>A count of files left out, not a file.</summary>
    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isExpanded = true;
}

/// <summary>
/// The <c>[2] Repo</c> tree for a tree control (<see cref="RepoTree.Files"/> as nodes). It follows the status
/// screen: <see cref="Selected"/> is the file behind the selected item. A tree control binds
/// <see cref="Selected"/> both ways; choosing a file selects the item behind it (its first fixable one), so moving
/// through the repo moves the Items selection with it.
/// </summary>
public sealed class RepoTreeViewModel : ObservableObject
{
    private readonly StatusViewModel _status;
    private readonly Dictionary<string, RepoNode> _nodes = [];
    private RepoNode? _selected;
    private bool _following;

    internal RepoTreeViewModel(StatusViewModel status)
    {
        _status = status;
        status.PropertyChanged += OnStatusChanged;
    }

    /// <summary>The top-level files; <c>dotfiles/</c> holds its own.</summary>
    public ObservableCollection<RepoNode> Nodes { get; } = [];

    /// <summary>The spec repo, as the tree's root line: <c>~/.local/share/chezmoi</c>.</summary>
    public string Root => _status.SourceDisplay;

    public RepoNode? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
            {
                return;
            }

            // A row with no items behind it (the fleet file, "3 more, in step") selects nothing on the status screen,
            // so it can't be the tree's selection either: put the control back on the file behind the selected item.
            if (_following || value is null || value.Items.Count == 0)
            {
                // A control clearing its selection as nodes come and go isn't a choice, nor is a row with no items;
                // put it back.
                if (!_following)
                {
                    OnPropertyChanged();
                }

                return;
            }

            _selected = value;
            OnPropertyChanged();
            if (value.Items.Count > 0 && !value.Items.Contains(_status.SelectedItem!))
            {
                _status.Select(value.Items.FirstOrDefault(i => i.IsFixable) ?? value.Items[0]);
            }
        }
    }

    /// <summary>Bring the nodes and the selection up to date with the status screen.</summary>
    public void Refresh()
    {
        var files = RepoTree.Files(_status);
        RepoNode? highlighted = null;
        _following = true;
        try
        {
            var top = new List<RepoNode>();
            RepoNode? folder = null;
            var children = new List<RepoNode>();
            foreach (var file in files)
            {
                if (!_nodes.TryGetValue(file.Key, out var node))
                {
                    node = new RepoNode(file.Key);
                    _nodes[file.Key] = node;
                }

                node.Name = file.Name;
                node.Items = file.Items;
                node.Worst = file.Worst;
                node.IsMuted = file.IsMuted;
                if (file.IsHighlighted)
                {
                    highlighted = node;
                }

                if (file.IsChild)
                {
                    children.Add(node);
                }
                else
                {
                    top.Add(node);
                    if (file.Name == "dotfiles/")
                    {
                        folder = node;
                    }
                }
            }

            Sync(Nodes, top);
            if (folder is not null)
            {
                Sync(folder.Children, children);
            }
        }
        finally
        {
            _following = false;
        }

        _selected = highlighted;
        OnPropertyChanged(nameof(Selected));
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.Rows) or nameof(StatusViewModel.Selected))
        {
            Refresh();
        }
    }

    // In place, as StatusViewModel.SyncRows does: a node that stays keeps its container.
    private static void Sync(ObservableCollection<RepoNode> target, List<RepoNode> wanted)
    {
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], wanted[i]))
            {
                continue;
            }

            var from = target.IndexOf(wanted[i]);
            if (from > i)
            {
                target.Move(from, i);
            }
            else
            {
                target.Insert(i, wanted[i]);
            }
        }
    }
}
