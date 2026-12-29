using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Status;

namespace HermitCrab.Ui.Status;

/// <summary>A row of the Items pane: a group header or an item. Selection moves over both, so a collapsed
/// group (Ok, by default) can still be reached and opened.</summary>
public interface IStatusRow
{
    /// <summary>This row is <see cref="StatusViewModel.Selected"/>. Set by the status screen only, so a view can
    /// style the selected row without a list control that writes its own selection back.</summary>
    bool IsSelected { get; set; }
}

/// <summary>One item on the status screen.</summary>
public sealed partial class ItemViewModel(CatalogItem item) : ObservableObject, IStatusRow
{
    public CatalogItem Item { get; } = item;

    public string Id => Item.Id;

    public ItemKind Kind => Item.Kind;

    /// <summary>The design's "kind" column: <c>dotfile</c>, <c>package</c>, <c>setting</c>, <c>manual</c>, <c>wish</c>,
    /// <c>toolchain</c>, <c>folder</c>, <c>font</c>.</summary>
    public string KindLabel => Item.Kind.ToString().ToLowerInvariant();

    /// <summary>The design's "backend" column: the package manager, <c>chezmoi</c> for dotfiles, the check's own
    /// tool for settings (<c>hidutil</c>, <c>defaults</c>), who installs a toolchain (<c>fnm</c>, <c>official</c>), who
    /// keeps a folder's place (<c>windows</c>, <c>dropbox</c>), and <c>you</c> for manual steps and wishes. A package linked
    /// to another OS's (<see cref="CatalogItem.Linked"/>) has both, this OS's first: <c>winget + brew</c> on Windows,
    /// <c>brew + winget</c> on a Mac.</summary>
    public string BackendLabel => Item.Linked?.Item.Backend is { } other && Item.Kind == ItemKind.Package
        ? $"{BackendName} + {other.ToString().ToLowerInvariant()}"
        : BackendName;

    /// <summary>This item's own backend, without a linked package's: what grouping by backend groups it under.</summary>
    public string BackendName => Item.Kind switch
    {
        ItemKind.Package => Item.Item.Backend?.ToString().ToLowerInvariant() ?? "",
        ItemKind.Toolchain => Item.Item.Via is { } via ? RuntimeCatalog.ViaName(via) : "",
        ItemKind.Dotfile => "chezmoi",
        ItemKind.Folder => Item.Item.Folder == WindowsFolders.Dropbox ? "dropbox" : "windows",
        ItemKind.Font => "fonts/",
        // A check that opens with a shell keyword hasn't named a tool.
        ItemKind.Setting => Item.Item.Check?.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() switch
        {
            null => "",
            "exit" or "if" or "[" or "test" => "shell",
            var tool => tool,
        },
        _ => "you",
    };

    /// <summary>Its note in <c>hermitcrab.yaml</c>, else the linked package's.</summary>
    public string? Note => Item.Item.Note ?? Item.Linked?.Item.Note;

    /// <summary>Its setup stage in <c>hermitcrab.yaml</c>, else the linked package's: what the stage column shows and
    /// grouping by stage groups it under.</summary>
    public int? Stage => Item.Item.Stage ?? Item.Linked?.Item.Stage;

    /// <summary>The stage column: <c>stage 10</c>, or null without a stage.</summary>
    public string? StageLabel => Stage is { } stage ? $"stage {stage}" : null;

    /// <summary>The stage column where the list is too narrow for <see cref="StageLabel"/>: <c>s10</c>.</summary>
    public string? ShortStageLabel => Stage is { } stage ? $"s{stage}" : null;

    public bool IsTickable => Item.Kind is ItemKind.Manual or ItemKind.Wish;

    /// <summary>The latest result, or null before the first check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Group), nameof(Glyph), nameof(Summary), nameof(IsFixable), nameof(HasUpdate), nameof(VersionText))]
    private ItemResult? _result;

    /// <summary>A check or fix of this item is running, or a fix of it is waiting its turn: the view shows a spinner in
    /// place of the glyph. Setting it says whether a check is running; a fix keeps it set while <see cref="Fix"/> lasts.</summary>
    public bool IsBusy
    {
        get => _isChecking || Fix?.IsActive == true;
        set => SetProperty(ref _isChecking, value);
    }

    private bool _isChecking;

    /// <summary>Where a fix of this item has got to, or how the last one ended; null when no fix has run since its last
    /// check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private FixProgress? _fix;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Null until the item has a result.</summary>
    public DisplayGroup? Group => Result is null ? null : DisplayGroups.For(Result.State);

    /// <summary>A ticked manual step or wish reads ☑ (it moves to Ok); everything else uses its group's glyph.</summary>
    public string Glyph => IsTickable && Result?.State == ItemState.Ok ? "☑" : Group?.Glyph() ?? "·";

    public string Summary => Result?.Summary ?? "Not checked yet.";

    public bool IsFixable => Result?.State.IsFixable() == true;

    /// <summary>The package manager has a newer version of this package: a mark beside the item's state, never a
    /// state of its own, since the Brewfile and the WinGet configuration don't pin versions.</summary>
    public bool HasUpdate => Result?.Version?.UpdateAvailable == true;

    /// <summary><c>2.1.308 → 2.1.311</c> with an update, <c>2.1.0 · newest unknown</c> when the package manager has
    /// no newest, else the installed version; null for anything that isn't an installed package.</summary>
    public string? VersionText => Result?.Version is { } version
        ? version switch
        {
            { Newest: null } => $"{version.Installed} · newest unknown",
            { UpdateAvailable: true } => $"{version.Installed} → {version.Newest}",
            _ => version.Installed,
        }
        : null;
}

/// <summary>A group of the Items pane: a state's, its items sorted by id, or a kind's or backend's
/// (<see cref="GroupBy"/>), its items sorted worst state first.</summary>
public sealed partial class GroupViewModel : ObservableObject, IStatusRow
{
    public GroupViewModel(DisplayGroup group, bool isExpanded)
        : this(group.Title(), group.Label(), isExpanded) => Group = group;

    public GroupViewModel(string title, string label, bool isExpanded)
    {
        Title = title;
        Label = label;
        _isExpanded = isExpanded;
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Count));
            OnPropertyChanged(nameof(Header));
        };
    }

    /// <summary>The state this group is, or null for a kind's or a backend's.</summary>
    public DisplayGroup? Group { get; }

    /// <summary>The header's words: <c>Drifted</c>, <c>Dotfiles</c>, <c>chezmoi</c>.</summary>
    public string Title { get; }

    /// <summary>How a sentence names it: <c>Fix all drifted</c>, <c>Fix all dotfiles</c>.</summary>
    public string Label { get; }

    public ObservableCollection<ItemViewModel> Items { get; } = [];

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    public int Count => Items.Count;

    /// <summary><c>Drifted (3)</c>; the view adds <c>▾</c>/<c>▸</c> by <see cref="IsExpanded"/>.</summary>
    public string Header => $"{Title} ({Count})";

    internal void Insert(ItemViewModel item)
    {
        var at = 0;
        while (at < Items.Count && Compare(Items[at], item) < 0)
        {
            at++;
        }

        Items.Insert(at, item);
    }

    // A state's items all share it; a kind's or backend's mix them, so what needs attention comes first.
    private int Compare(ItemViewModel a, ItemViewModel b)
    {
        var state = Group is null ? Nullable.Compare(a.Group, b.Group) : 0;
        return state != 0 ? state : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>The <c>3 Log</c> view: everything fixes print, newest last, capped so a long session can't grow
/// without bound.</summary>
public sealed class LogViewModel
{
    public const int MaxLines = 5000;

    public ObservableCollection<string> Lines { get; } = [];

    /// <summary>Add <paramref name="line"/>; one with line breaks in it (an exception and its stack trace) becomes a line
    /// per row, so the Log's count, its title and its scrolling all count the rows it draws. Most of what comes here is
    /// a tool's own output, so it's <see cref="ToolText.Clean"/>ed first.</summary>
    public void Append(string line) => Add(ToolText.Clean(line.Replace("\r\n", "\n")));

    /// <summary>Add a preview of the user's own files (a dry run's diff): made <see cref="ToolText.Printable"/> but not
    /// redacted, so it reads as the files do and matches what the fix confirmation shows.</summary>
    public void AppendPreview(string line) => Add(ToolText.Printable(line.Replace("\r\n", "\n")));

    private void Add(string text)
    {
        foreach (var row in text.Split('\n'))
        {
            Lines.Add(row);
        }

        while (Lines.Count > MaxLines)
        {
            Lines.RemoveAt(0);
        }
    }
}

/// <summary>Updates that bound views see must happen on the UI thread. The TUI's host posts to Avalonia's
/// dispatcher; tests and the CLI run updates in place.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Runs every update immediately, on whatever thread asked.</summary>
public sealed class ImmediateDispatcher : IUiDispatcher
{
    public static ImmediateDispatcher Instance { get; } = new();

    public void Post(Action action) => action();
}
