using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Palette;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>The design's layouts, chosen by terminal width (design/README.md › Responsive).</summary>
public enum LayoutMode
{
    /// <summary>120 columns or more: States and Repo on the left, Items, then the detail and diff on the right.</summary>
    Wide,

    /// <summary>60 to 119 columns: the list full width, the detail as a bottom split.</summary>
    Narrow,

    /// <summary>Under 60 columns: the list alone; Enter opens the detail full screen.</summary>
    Compact,
}

/// <summary>The panes, numbered as their titles are: <c>[3] Items</c>.</summary>
public enum Pane
{
    States = 1,
    Repo = 2,
    Items = 3,
    Detail = 4,
    Diff = 5,
}

/// <summary>The views along the tab bar's right side, in its order, which <c>]</c> and <c>[</c> step through.</summary>
public enum ShellView
{
    Status,
    Spec,
    Log,
    Settings,
    Cleanup,
}

/// <summary>Who handles a key on a screen built from real controls (<see cref="ShellViewModel.OwnerOf"/>).</summary>
public enum KeyOwner
{
    /// <summary>The shell: a command, a pane switch, Esc, Enter. <see cref="ShellViewModel.HandleKeyAsync"/> does it.</summary>
    Shell,

    /// <summary>The focused control: moving through a list or tree, scrolling, typing into a text box.</summary>
    Control,
}

/// <summary>What's drawn over the screen, and so gets the keys first.</summary>
public enum Overlay
{
    None,
    CommandLine,
    Palette,
    Confirm,
    Help,

    /// <summary>The compact layout's full-screen detail.</summary>
    Detail,

    /// <summary>The <c>/</c> filter line.</summary>
    Filter,

    /// <summary>The Enter menu on a package or toolchain.</summary>
    Menu,

    /// <summary>A yes or no before removing or uninstalling an item.</summary>
    Question,
}

/// <summary>
/// The whole TUI's state above the status screen: which view and pane have focus, what overlay is open, the
/// command line and palette, and what every key does. The terminal host passes it keys and the terminal's size
/// and draws what it says; nothing here knows about a terminal, so every key is tested without one.
///
/// <para>Keys arrive on the UI thread, and the work they start resumes there (no <c>ConfigureAwait(false)</c>
/// here), so the messages it sets afterwards are set on the UI thread too.</para>
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    public const int WideColumns = 120;
    public const int NarrowColumns = 60;

    private readonly Action _quit;
    private Overlay _overlay;
    private bool _quitArmed;

    public ShellViewModel(StatusViewModel status, Action quit)
    {
        Status = status;
        _quit = quit;
        CommandLine = new CommandLineViewModel(status);
        Spec = new SpecViewModel(status);
        Commands = BuildCommands();
        Status.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusViewModel.PendingFix))
            {
                OnPropertyChanged(nameof(Overlay));
            }
        };
    }

    public StatusViewModel Status { get; }

    /// <summary>Opens the guide: the host shows it in place of the status screen. Null when the host has none.</summary>
    public Action? OpenGuide { get; set; }

    /// <summary>Takes a package out of the repo and loads it again. Null when the host can't.</summary>
    public Func<CatalogItem, Task>? LeaveOut { get; set; }

    private ItemViewModel? _leaveOutArmed;

    /// <summary>Opens the guide at its save step: commit, then create or push to a remote. Null when the host has none.</summary>
    public Action? OpenSave { get; set; }

    /// <summary>Opens the Add item screen, the same way. Null when the host has none.</summary>
    public Action? OpenAddItem { get; set; }

    /// <summary>Sets the machine up: the host leaves the TUI, applies everything in the plain terminal, where installers
    /// can ask for a password, and comes back to the status screen. Null when the host can't.</summary>
    public Action? SetUpMachine { get; set; }

    public Action? SetUpOnePassword { get; set; }

    /// <summary>The What's next panel's lines; null when there's nothing to suggest.</summary>
    public IReadOnlyList<WhatsNextRow>? NextSteps
    {
        get => _nextSteps;
        set => SetProperty(ref _nextSteps, value);
    }

    private IReadOnlyList<WhatsNextRow>? _nextSteps;

    /// <summary>The Settings screen; null when the host has no preferences to edit (as in most tests).</summary>
    public SettingsViewModel? Settings { get; set; }

    /// <summary>The Spec view: the spec repo's files as HermitCrab reads them.</summary>
    public SpecViewModel Spec { get; }

    /// <summary>Opens a spec repo file (its full path) in the person's editor: the host hands the terminal over, as it
    /// does to set the machine up, and comes back to the Spec view with the spec read again. False when there's no
    /// editor to open; null when the host can't (as in most tests).</summary>
    public Func<string, bool>? EditFile { get; set; }

    /// <summary>Whether installs, uninstalls, undos and setup run in the host's terminal pane (true) or hand the terminal
    /// over (false): what the questions say about where they run.</summary>
    public bool RunsInPane { get; set; }

    /// <summary>The Enter menu's install or fix, with a terminal (the host's terminal pane), so an installer that needs a
    /// password runs rather than being refused. Null when the host has none: the fix then runs here, as <c>f</c> does.</summary>
    public Func<IReadOnlyList<ItemViewModel>, Task>? FixWithTerminal
    {
        get => _fixWithTerminal;
        set
        {
            _fixWithTerminal = value;
            Status.TerminalFixHint = value is null ? null
                : () => RunsInPane ? "↵ f fixes it in a terminal pane here." : "↵ f fixes it in the terminal, then comes back here.";
        }
    }

    private Func<IReadOnlyList<ItemViewModel>, Task>? _fixWithTerminal;

    public CommandLineViewModel CommandLine { get; }

    /// <summary>The open <c>^p</c> palette, or null.</summary>
    public CommandPaletteViewModel? Palette { get; private set; }

    public IReadOnlyList<ShellCommand> Commands { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCleanupTab))]
    private ShellView _view = ShellView.Status;

    [ObservableProperty]
    private Pane _focus = Pane.Items;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Layout))]
    [NotifyPropertyChangedFor(nameof(ShowCleanupTab))]
    private int _columns = 156;

    [ObservableProperty]
    private int _rows = 42;

    public LayoutMode Layout => Columns >= WideColumns ? LayoutMode.Wide : Columns >= NarrowColumns ? LayoutMode.Narrow : LayoutMode.Compact;

    /// <summary>A pending fix confirmation outranks everything else that's open.</summary>
    public Overlay Overlay => Status.PendingFix is not null ? Overlay.Confirm : _overlay;

    /// <summary>The panes the current layout shows, in Tab order.</summary>
    public IReadOnlyList<Pane> VisiblePanes => Layout switch
    {
        LayoutMode.Wide => [Pane.States, Pane.Repo, Pane.Items, Pane.Detail, Pane.Diff],
        LayoutMode.Narrow => [Pane.Items, Pane.Detail],
        _ => [Pane.Items],
    };

    public void Resize(int columns, int rows)
    {
        Columns = columns;
        Rows = rows;
        if (!VisiblePanes.Contains(Focus))
        {
            Focus = Pane.Items;
        }

        if (Layout == LayoutMode.Compact)
        {
            Board = false;   // four columns don't fit under 60
        }
    }

    // ── Keys ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Do what <paramref name="key"/> means right now. The returned task finishes when any work the key
    /// started (a check, a fix) has finished; the host doesn't wait for it, tests do.</summary>
    public Task HandleKeyAsync(KeyPress key)
    {
        // Only ^c and ^p mean anything; ^f isn't f, and ^y must not answer a confirmation.
        if (key is { Ctrl: true, Char: not ('c' or 'p') })
        {
            return Task.CompletedTask;
        }

        if (!(key.Char == 'q' && !key.Ctrl))
        {
            _quitArmed = false;
        }

        return Overlay switch
        {
            Overlay.Confirm => ConfirmKey(key),
            Overlay.Palette => PaletteKey(key),
            Overlay.CommandLine => CommandLineKey(key),
            Overlay.Help => Close(),
            Overlay.Detail => DetailOverlayKey(key),
            Overlay.Filter => FilterKey(key),
            Overlay.Menu => MenuKey(key),
            Overlay.Question => QuestionKey(key),
            _ => View switch
            {
                ShellView.Log => LogKey(key),
                ShellView.Cleanup => CleanupKey(key),
                ShellView.Spec => SpecKey(key),
                ShellView.Settings => SettingsKey(key),
                _ => StatusKey(key),
            },
        };
    }

    /// <summary>
    /// On a screen whose controls take navigation and typing, whether <paramref name="key"/> is the shell's or the
    /// focused control's. The Status list in every layout (no overlay) leaves moving and scrolling to its lists,
    /// tree and scroll viewers, and the wide Repo tree takes ←→ and h/l to fold its folders. PgUp/PgDn stay the
    /// shell's (ten rows) except in the detail and diff: Avalonia's lists don't page (VirtualizingStackPanel has no
    /// PageUp/PageDown navigation). On the board a column's list moves between its cards (↑↓ j/k Home/End), and h/l
    /// between columns stay the shell's. The compact layout's full-screen detail scrolls itself. The <c>:</c> and
    /// <c>/</c> lines and the palette's query leave typing and caret movement to their text box (in the palette ↑↓
    /// stay the shell's, which moves the list's selection from the text box, as Avalloy's palette does), and the fix
    /// confirmation's scroll viewer scrolls itself. Settings leaves moving to its form's list (PgUp/PgDn stay the
    /// shell's, as on the Status lists) and, while a field is being edited, typing to its text box; the Log leaves
    /// scrolling to its scroll viewer. Everything else, and every key on a screen not built from controls yet, is the
    /// shell's, through <see cref="HandleKeyAsync"/>.
    /// </summary>
    public KeyOwner OwnerOf(KeyPress key)
    {
        bool Types(string text) =>
            key is { Ctrl: false, Char: not null }
            || key.Key is KeyName.Left or KeyName.Right or KeyName.Home or KeyName.End
            || (key.Key == KeyName.Backspace && text.Length > 0);

        bool Moves() => !key.Ctrl && (Step(key) is 1 or -1 || key.Key is KeyName.Home or KeyName.End);

        return Overlay switch
        {
            Overlay.CommandLine => Types(CommandLine.Text) ? KeyOwner.Control : KeyOwner.Shell,
            Overlay.Filter => Types(FilterText) ? KeyOwner.Control : KeyOwner.Shell,
            Overlay.Palette => Types(Palette?.Query ?? "") ? KeyOwner.Control : KeyOwner.Shell,
            Overlay.Confirm => Moves() || key.Key is KeyName.PageUp or KeyName.PageDown ? KeyOwner.Control : KeyOwner.Shell,
            // A long question (an uninstall's commands and the installs it leaves) scrolls in its own scroll viewer.
            Overlay.Question => Moves() || key.Key is KeyName.PageUp or KeyName.PageDown ? KeyOwner.Control : KeyOwner.Shell,
            Overlay.Detail => Moves() || key.Key is KeyName.PageUp or KeyName.PageDown ? KeyOwner.Control : KeyOwner.Shell,
            Overlay.None when View == ShellView.Status && Board => Moves() ? KeyOwner.Control : KeyOwner.Shell,
            Overlay.None when View == ShellView.Status =>
                key.Ctrl ? KeyOwner.Shell
                : key.Key is KeyName.PageUp or KeyName.PageDown ? (Focus is Pane.Detail or Pane.Diff ? KeyOwner.Control : KeyOwner.Shell)
                : Moves() ? KeyOwner.Control
                : Focus == Pane.Repo && key is { Char: 'h' or 'l' } or { Key: KeyName.Left or KeyName.Right } ? KeyOwner.Control
                : KeyOwner.Shell,
            // Settings: the form's list moves between rows; while a field is being edited its text box types.
            Overlay.None when View == ShellView.Settings && Settings is { } settings =>
                settings.Editing is { } editing ? (Types(editing) ? KeyOwner.Control : KeyOwner.Shell)
                : key.Ctrl || key.Key is KeyName.PageUp or KeyName.PageDown ? KeyOwner.Shell
                : Step(key) != 0 || key.Key is KeyName.Home or KeyName.End ? KeyOwner.Control
                : KeyOwner.Shell,
            // The Spec view: the Files tree moves and folds; the file's scroll viewer scrolls, pages, and goes to the
            // top and the end (g and G, Home and End), as the Log's does.
            Overlay.None when View == ShellView.Spec =>
                key.Ctrl ? KeyOwner.Shell
                : Spec.Focus == SpecPane.Content
                    ? Step(key) != 0 || key.Key is KeyName.Home or KeyName.End || key.Char is 'g' or 'G' ? KeyOwner.Control : KeyOwner.Shell
                : Moves() || key is { Char: 'h' or 'l' } or { Key: KeyName.Left or KeyName.Right } ? KeyOwner.Control
                : KeyOwner.Shell,
            // The Log: its scroll viewer scrolls, pages, and goes to the top (g, Home) and the end (G, End).
            Overlay.None when View == ShellView.Log =>
                key.Ctrl ? KeyOwner.Shell
                : Step(key) != 0 || key.Key is KeyName.Home or KeyName.End || key.Char is 'g' or 'G' ? KeyOwner.Control
                : KeyOwner.Shell,
            _ => KeyOwner.Shell,
        };
    }

    private Task StatusKey(KeyPress key)
    {
        if (Global(key) is { } global)
        {
            return global;
        }

        if (CleanupRowKey(key) is { } cleanup)
        {
            return cleanup;
        }

        if (Board && BoardKey(key))
        {
            return Task.CompletedTask;
        }

        if (key.Key == KeyName.Tab)
        {
            CycleFocus(key.Shift ? -1 : 1);
            return Task.CompletedTask;
        }

        if (key.Char is >= '1' and <= '5' && VisiblePanes.Contains((Pane)(key.Char - '0')))
        {
            Focus = (Pane)(key.Char - '0');
            return Task.CompletedTask;
        }

        // Movement keys act on the focused pane: the list moves its selection. The detail panes are scroll viewers
        // that scroll themselves (OwnerOf gives them their keys).
        var step = Step(key);
        if (step != 0)
        {
            switch (Focus)
            {
                case Pane.Detail or Pane.Diff:
                    break;
                case Pane.States:
                    MoveToGroup(step);
                    break;
                default:
                    Status.MoveSelection(step);
                    break;
            }

            return Task.CompletedTask;
        }

        switch (key)
        {
            case { Char: 'h' } or { Key: KeyName.Left }:
                Status.Collapse();
                return Task.CompletedTask;
            case { Char: 'l' } or { Key: KeyName.Right }:
                Status.Expand();
                return Task.CompletedTask;
            case { Key: KeyName.Enter }:
                Enter();
                return Task.CompletedTask;
            case { Key: KeyName.Escape }:
                Focus = Pane.Items;
                Status.Message = null;
                if (!Status.Filter.IsEmpty)
                {
                    SetFilter("");
                }

                return Task.CompletedTask;
        }

        return Run(Commands.FirstOrDefault(c => c.Key.Length > 0 && Matches(c.Key, key)));
    }

    /// <summary>Keys that work the same in every view.</summary>
    private Task? Global(KeyPress key)
    {
        switch (key)
        {
            case { Ctrl: true, Char: 'c' }:
                RequestQuit();
                return Task.CompletedTask;
            case { Ctrl: false, Char: 'q' }:
                // A fix still running would be cut off: say so, and quit on a second q.
                if (Status.Items.Any(i => i.IsBusy) && !_quitArmed)
                {
                    _quitArmed = true;
                    Status.Message = "A check or fix is still running. Press q again to quit anyway.";
                    return Task.CompletedTask;
                }

                RequestQuit();
                return Task.CompletedTask;
            case { Ctrl: true, Char: 'p' }:
                OpenPalette();
                return Task.CompletedTask;
            case { Ctrl: false, Char: ':' }:
                CommandLine.Clear();
                Open(Overlay.CommandLine);
                return Task.CompletedTask;
            case { Ctrl: false, Char: '?' }:
                Open(Overlay.Help);
                return Task.CompletedTask;
            case { Ctrl: false, Char: ']' }:
                return CycleView(1);
            case { Ctrl: false, Char: '[' }:
                return CycleView(-1);
            default:
                return null;
        }
    }

    private Task LogKey(KeyPress key)
    {
        if (Global(key) is { } global)
        {
            return global;
        }

        // The Log's scroll viewer takes ↑↓ j/k PgUp/PgDn Home/End g/G (OwnerOf); esc and L go back.
        if (key is { Key: KeyName.Escape } or { Char: 'L' })
        {
            View = ShellView.Status;
        }

        return Task.CompletedTask;
    }

    // The full-screen detail is a scroll viewer that scrolls itself (OwnerOf); esc, ↵ and q close it.
    private Task DetailOverlayKey(KeyPress key) =>
        key is { Key: KeyName.Escape or KeyName.Enter } or { Char: 'q' } ? Close() : Task.CompletedTask;

    private Task ConfirmKey(KeyPress key) => key switch
    {
        { Char: 'y' or 'Y' } or { Key: KeyName.Enter } => ConfirmFixAsync(),
        { Char: 'n' or 'N' } or { Key: KeyName.Escape } => CancelFixAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>The fix confirmation's yes (y, ↵, or its button): apply the pending fix.</summary>
    [RelayCommand]
    private Task ConfirmFixAsync() => Guard(Status.ConfirmFixAsync);

    /// <summary>The fix confirmation's no (n, esc, or its button): nothing changes.</summary>
    [RelayCommand]
    private Task CancelFixAsync()
    {
        if (Status.PendingFix is { Title: var title })
        {
            Status.CancelFix();
            Status.Message = $"{title} cancelled; nothing changed.";
        }

        return Task.CompletedTask;
    }

    /// <summary>A click on a palette row: run it, as ↵ does on the selected row.</summary>
    [RelayCommand]
    private Task RunPaletteRowAsync() => Palette is null ? Task.CompletedTask : RunPaletteSelection(dryRun: false);

    private Task PaletteKey(KeyPress key)
    {
        var palette = Palette!;
        switch (key)
        {
            case { Key: KeyName.Escape }:
                return Close();
            case { Key: KeyName.Up }:
                palette.Move(-1);
                break;
            case { Key: KeyName.Down }:
                palette.Move(1);
                break;
            case { Key: KeyName.Backspace }:
                if (palette.Query.Length > 0)
                {
                    palette.Query = palette.Query[..^1];
                }

                break;
            case { Key: KeyName.Enter }:
                return RunPaletteSelection(dryRun: false);
            case { Key: KeyName.Tab }:
                // The design's "⇥ dry-run": preview what the selected fix would do, instead of doing it.
                return RunPaletteSelection(dryRun: true);
            case { Char: { } c, Ctrl: false }:
                palette.Query += c;
                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>What's typed on the <c>/</c> line; the list follows it as it's typed. A text box binds it both
    /// ways.</summary>
    public string FilterText
    {
        get => _filterText;
        set
        {
            if (_filterText != value)
            {
                SetFilter(value);
            }
        }
    }

    private string _filterText = "";

    private Task FilterKey(KeyPress key)
    {
        switch (key)
        {
            case { Key: KeyName.Escape }:
                SetFilter("");
                return Close();
            case { Key: KeyName.Enter }:
                return Close();
            case { Key: KeyName.Backspace }:
                if (FilterText.Length == 0)
                {
                    return Close();
                }

                SetFilter(FilterText[..^1]);
                break;
            case { Char: { } c, Ctrl: false }:
                SetFilter(FilterText + c);
                break;
        }

        return Task.CompletedTask;
    }

    private void SetFilter(string text)
    {
        _filterText = text;
        OnPropertyChanged(nameof(FilterText));
        Status.Filter = ItemFilter.Parse(text);
    }

    private Task CommandLineKey(KeyPress key)
    {
        switch (key)
        {
            case { Key: KeyName.Escape }:
                return Close();
            case { Key: KeyName.Tab }:
                CommandLine.Accept();
                break;
            case { Key: KeyName.Up }:
                CommandLine.Move(-1);
                break;
            case { Key: KeyName.Down }:
                CommandLine.Move(1);
                break;
            case { Key: KeyName.Backspace }:
                if (CommandLine.Text.Length == 0)
                {
                    return Close();
                }

                CommandLine.Backspace();
                break;
            case { Key: KeyName.Enter }:
                var line = CommandLine.Text;
                _ = Close();
                return Guard(() => ExecuteAsync(line));
            case { Char: { } c, Ctrl: false }:
                CommandLine.Type(c);
                break;
        }

        return Task.CompletedTask;
    }

    // ── Commands ─────────────────────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<ShellCommand> BuildCommands()
    {
        var s = Status;
        int Fixable(IEnumerable<ItemViewModel> items) => items.Count(i => i.IsFixable);

        // What F acts on: the board's column is a state; the list's group is whatever it's grouped by.
        GroupViewModel? Bulk() => Board ? s.SelectedGroup : s.SelectedListGroup;
        return
        [
            new("fix.selected", () => $"Fix selected · {s.SelectedItem?.Id}", "f",
                () => s.SelectedItem is { IsFixable: true }, FixSelectedAsync) { Hint = "fix" },
            new("fix.group", () => $"Fix all {Bulk()?.Label} · {Items(Fixable(Bulk()?.Items ?? []))}", "F",
                () => Fixable(Bulk()?.Items ?? []) > 0, () => s.FixGroupAsync(Bulk())) { Hint = "fix all" },
            new("fix.all", () => $"Fix all · {Items(Fixable(s.Items))}, confirms first", "⇧A",
                () => Fixable(s.Items) > 0, s.FixAllAsync),
            new("fix.dry-run", () => "Fix dry-run · chezmoi apply --dry-run", "d",
                () => s.SelectedItem is { IsFixable: true } || Fixable(Bulk()?.Items ?? []) > 0, s.DryRunAsync),
            new("tick", () => $"Tick or untick · {s.SelectedItem?.Id}", "␣",
                () => s.SelectedItem is { IsTickable: true }, s.ToggleTickAsync) { Hint = "tick" },
            new("open.page", () => $"Open its homepage · {s.Detail.Pages.Site}", "o",
                () => s.SelectedItem is not null && s.Detail.Item == s.SelectedItem && s.Detail.Pages.Site is not null,
                () => s.OpenPageAsync(s.Detail.Pages.Site)) { Hint = "home" },
            new("open.package-page", () => $"Open its package page · {s.Detail.Pages.PackagePage}", "i",
                () => s.SelectedItem is not null && s.Detail.Item == s.SelectedItem && s.Detail.Pages.PackagePage is not null,
                () => s.OpenPageAsync(s.Detail.Pages.PackagePage)) { Hint = "package page" },
            new("check.selected", () => $"Check again · {s.SelectedItem?.Id}", "r",
                () => s.SelectedItem is not null && !s.IsChecking, s.RecheckSelectedAsync),
            new("check.all", () => "Check everything again", "R",
                () => !s.IsChecking, () => s.CheckAsync()),
            new("view.log", () => View == ShellView.Log ? "Back to Status" : "Show the Log", "L",
                () => true, () => Toggle(ShellView.Log)) { Hint = "log" },
            new("view.cleanup", () => "Windows app cleanup · debloat", "", () => HasCleanup, () => ShowViewAsync(ShellView.Cleanup)),
            new("view.next", () => $"Next view · {NextView(1)}", "]", () => true, () => CycleView(1)) { Hint = "views" },
            new("view.prev", () => $"Previous view · {NextView(-1)}", "[", () => true, () => CycleView(-1)),
            new("view.board", () => Board ? "List view" : "Board view", "v",
                () => Layout != LayoutMode.Compact, () => Do(ToggleBoard)) { Hint = "board" },
            new("guide", () => "Get started · dotfiles", "g",
                () => OpenGuide is not null, () => Do(OpenGuide!)),
            new("save", () => "Save this repo · commit, then create or push to a remote", "s",
                () => OpenSave is not null, () => Do(OpenSave!)) { Hint = "save" },
            new("leave-out", () => $"Leave out of the repo · {s.SelectedItem?.Id}", "x",
                () => LeaveOut is not null && s.SelectedItem is { Kind: ItemKind.Package, Item: { InSpec: false, Native: not null } }, LeaveOutSelected),
            new("remove", () => $"Remove from the spec · {s.SelectedItem?.Id}, asks first", "del",
                () => RemoveItem is not null && s.SelectedItem is not null, () => Do(() => AskRemove(s.SelectedItem!))) { Hint = "remove" },
            new("edit", () => $"Edit · {s.SelectedItem?.Id}: its note, file, version and more", EditKey,
                () => EditItem is not null && Editable(s.SelectedItem), () => EditItem!(s.SelectedItem!.Item)) { Hint = "edit" },
            new("add-item", () => AddItemViewModel.EntryName, "a",
                () => OpenAddItem is not null, () => Do(OpenAddItem!)),
            new("setup.1password", () => "Set up 1Password · check access or sign in", "",
                () => SetUpOnePassword is not null && !s.Items.Any(i => i.IsBusy), () => Do(SetUpOnePassword!)),
            new("find-counterparts", () => $"Find {Counterparts.OsName(s.Os)} packages · for {CounterpartsToFind} of another OS's packages", "E",
                () => FindAllCounterparts is not null && CounterpartsToFind > 0, () => Do(FindAllCounterparts!)),
            new("setup.machine", () => $"Set up this machine · chezmoi apply for everything, {(RunsInPane ? "in a terminal pane here" : "in the terminal, then back here")}", "S",
                () => SetUpMachine is not null && !s.Items.Any(i => i.IsBusy), () => Do(SetUpMachine!)),
            new("view.settings", () => View == ShellView.Settings ? "Back to Status" : "Settings", ",",
                () => Settings is not null, OpenSettings) { Hint = "settings" },
            new("filter", () => Status.Filter.IsEmpty ? "Filter the list" : "Change the filter", "/",
                () => true, () => Do(() => Open(Overlay.Filter))) { Hint = "filter" },
            new("command-line", () => "Command line", ":", () => true, () => Do(() => Open(Overlay.CommandLine))) { Hint = "cmd" },
            new("palette", () => "Command palette", "^p", () => true, () => Do(OpenPalette)) { Hint = "palette" },
            new("help", () => "Keys and commands", "?", () => true, () => Do(() => Open(Overlay.Help))) { Hint = "keys" },
            new("quit", () => "Quit", "q", () => true, () => Do(RequestQuit)),
        ];

        static string Items(int n) => n == 1 ? "1 item" : $"{n} items";
    }

    /// <summary>Run a <c>:</c> command line.</summary>
    public async Task ExecuteAsync(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return;
        }

        var verb = words[0].ToLowerInvariant();
        var args = words[1..];
        var ids = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var items = new List<ItemViewModel>();
        foreach (var id in ids)
        {
            if (Status.Find(id) is { } item)
            {
                items.Add(item);
            }
            else
            {
                Status.Message = $"No item called `{id}`.";
                return;
            }
        }

        switch (verb)
        {
            case "fix":
                if (args.Contains("--all"))
                {
                    await Status.FixAllAsync();
                }
                else if (args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal)) is { } flag)
                {
                    var group = Status.Groups.FirstOrDefault(g => string.Equals(g.Label, flag["--group=".Length..], StringComparison.OrdinalIgnoreCase));
                    if (group is null)
                    {
                        Status.Message = $"No group called `{flag["--group=".Length..]}`. Try drifted or missing.";
                        return;
                    }

                    await Status.FixItemsAsync([.. group.Items], named: false);
                }
                else if (items.Count > 0)
                {
                    Status.Select(items[0]);
                    await Status.FixItemsAsync(items);
                }
                else
                {
                    Status.Message = "fix what? Name items, or use --all or --group=drifted.";
                }

                break;
            case "check" or "recheck":
                await Status.CheckAsync(items.Count > 0 ? items : null);
                break;
            case "dry-run":
                await Status.DryRunItemsAsync(items.Count > 0 ? items : [.. Status.Items.Where(i => i.IsFixable)]);
                break;
            case "tick":
                if (items is [{ IsTickable: true } tickable])
                {
                    Status.Select(tickable);
                    await Status.ToggleTickAsync();
                }
                else
                {
                    Status.Message = "tick takes one manual step or wish.";
                }

                break;
            case "log":
                View = ShellView.Log;
                break;
            case "help":
                Open(Overlay.Help);
                break;
            case "q" or "quit":
                RequestQuit();
                break;
            case "debloat" when HasCleanup:
                await ShowViewAsync(ShellView.Cleanup);
                break;
            case "1password":
                await Run(Commands.First(c => c.Id == "setup.1password"));
                break;
            case "setup":
                await Run(Commands.First(c => c.Id == "setup.machine"));
                break;
            default:
                Status.Message = $"Unknown command `{verb}`. Try fix, check, dry-run, tick, setup, log, help or quit.";
                break;
        }
    }

    /// <summary>The status bar's key hints, in the design's order, for the commands that have one.</summary>
    public IEnumerable<(string Key, string Label)> Hints(LayoutMode layout)
    {
        if (View == ShellView.Status && OnCleanupRow)
        {
            yield return ("↵", Status.Selected is CleanupViewModel group ? (group.IsExpanded ? "collapse" : "expand") : "cleanup");
            yield return ("␣", "toggle");
            yield return ("s", "save");
            yield return ("p", "preview");
            yield return ("r", "check");
            yield break;
        }

        if (View == ShellView.Cleanup)
        {
            yield return ("␣", "toggle");
            yield return ("p", "preview");
            yield return ("s", "save");
            yield return ("r", "refresh");
            yield return ("[ ]", "views");
            yield return ("esc", "back");
            yield break;
        }

        if (View == ShellView.Settings)
        {
            yield return ("j/k", "move");
            if (Settings is { OnProfile: true } && SwitchProfile is not null && Status.RepoProfiles.Count > 0)
            {
                yield return ("↵", "switch");
            }
            else if (Settings is { Selected.IsTool: true })
            {
                foreach (var hint in OnePasswordSettingsHints())
                {
                    yield return hint;
                }
            }
            else
            {
                yield return ("␣", "toggle");
                yield return ("↵", "edit");
            }

            if (CanInstallMise)
            {
                yield return ("i", "install mise");
            }

            yield return ("[ ]", "views");
            yield return ("esc", "back");
            yield break;
        }

        if (View == ShellView.Spec)
        {
            yield return ("j/k", "move");
            yield return ("⇥", "pane");
            if (Spec.HasProfiles)
            {
                yield return ("p", "profile");
            }

            if (!Spec.SelectedIsHermitCrabs)
            {
                yield return ("e", "edit");
            }

            yield return ("r", "reread");
            if (layout == LayoutMode.Wide)
            {
                yield return ("[ ]", "views");
            }

            yield return ("esc", "back");
            yield break;
        }

        if (Board)
        {
            // Design 1c's status bar: the board's own movement keys first.
            yield return ("h/l", "column");
            yield return ("j/k", "card");
            yield return ("f", "fix");
            yield return ("^p", "palette");
            yield return ("?", "help");
            yield break;
        }

        string[] ids = layout == LayoutMode.Wide
            // [ ] last: the bar drops hints from the end when they don't fit, and the design's come first.
            ? ["fix.selected", "fix.group", "tick", "edit", "open.page", "view.board", "view.log", "save", "command-line", "palette", "view.next"]
            // Edit last: at 50 columns it's the one cut, and ? keys, which lists it, stays.
            : ["fix.selected", "command-line", "help", "edit"];
        foreach (var id in ids)
        {
            var command = Commands.First(c => c.Id == id);
            yield return (id == "view.next" ? "[ ]" : command.Key, command.Hint ?? command.Id);
        }
    }

    // ── Settings (design S1) ────────────────────────────────────────────────────────────────────────────

    /// <summary><c>x</c> asks, a second <c>x</c> on the same package does it: it edits the repo, so one stray key
    /// shouldn't.</summary>
    private Task LeaveOutSelected()
    {
        var item = Status.SelectedItem!;
        if (!ReferenceEquals(_leaveOutArmed, item))
        {
            _leaveOutArmed = item;
            var file = item.Item.Item.Backend switch
            {
                PackageBackend.Winget => "WinGet configuration",
                PackageBackend.Mise => "repo's mise config",
                _ => "Brewfile",
            };
            Status.Message = $"Press x again to take {item.Id} out of the {file}, so other machines don't get it. It stays installed here.";
            return Task.CompletedTask;
        }

        _leaveOutArmed = null;
        return LeaveOut!(item.Item);
    }

    private Task OpenSettings()
    {
        if (View == ShellView.Settings || Settings is null)
        {
            View = ShellView.Status;
            return Task.CompletedTask;
        }

        View = ShellView.Settings;
        return Settings.LoadAsync();
    }

    private Task SettingsKey(KeyPress key)
    {
        var settings = Settings!;
        if (settings.Editing is not null)
        {
            switch (key)
            {
                case { Key: KeyName.Enter }:
                    settings.Commit();
                    break;
                case { Key: KeyName.Escape }:
                    settings.CancelEdit();
                    break;
                case { Key: KeyName.Backspace }:
                    settings.Backspace();
                    break;
                case { Char: { } c, Ctrl: false }:
                    settings.Type(c);
                    break;
            }

            return Task.CompletedTask;
        }

        if (Global(key) is { } global)
        {
            return global;
        }

        var step = Step(key);
        if (step != 0)
        {
            settings.Move(Math.Sign(step));
            return Task.CompletedTask;
        }

        switch (key)
        {
            case { Key: KeyName.Enter } when settings.Selected.IsTool:
                return CanSetUpOnePasswordHere ? SetUpOnePasswordNow() : Task.CompletedTask;
            case { Char: 'i' } when CanSetUpOnePasswordHere && settings.OnePasswordMissing:
                return SetUpOnePasswordNow();
            case { Char: ' ' } or { Key: KeyName.Enter } when settings.OnProfile:
                OpenProfilePicker();
                break;
            case { Char: ' ' } or { Key: KeyName.Enter }:
                settings.Activate();
                break;
            case { Key: KeyName.Escape } or { Char: ',' }:
                View = ShellView.Status;
                break;
            case { Char: 'i' } when CanInstallMise:
                return AskInstallMise();
        }

        return Task.CompletedTask;
    }

    // ── Board (design 1c) ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The board's columns, left to right. Ok items are only counted, in the header.</summary>
    public static IReadOnlyList<DisplayGroup> BoardColumns { get; } =
        [DisplayGroup.Drifted, DisplayGroup.Missing, DisplayGroup.CantCheck, DisplayGroup.Manual];

    /// <summary><c>v</c>: the status as a board of state columns instead of a list. The selection is kept.</summary>
    [ObservableProperty]
    private bool _board;

    /// <summary>The column holding the selection: the selected item's or group's state, else the first.</summary>
    public int BoardColumn => Status.SelectedGroup is { Group: { } g } && BoardColumns.Contains(g) ? IndexOf(g) : 0;

    /// <summary>A column's cards: its group's items that pass the filter.</summary>
    public IReadOnlyList<ItemViewModel> Cards(DisplayGroup column) =>
        Status.Visible(Status.Groups.First(g => g.Group == column));

    private static int IndexOf(DisplayGroup column)
    {
        for (var i = 0; i < BoardColumns.Count; i++)
        {
            if (BoardColumns[i] == column)
            {
                return i;
            }
        }

        return -1;
    }

    private void ToggleBoard()
    {
        Board = !Board;
        if (Board && !(Status.SelectedGroup is { Group: { } g } && BoardColumns.Contains(g)))
        {
            // Ok isn't on the board: start on the first card there is.
            SelectCard(BoardColumns.FirstOrDefault(c => Cards(c).Count > 0, BoardColumns[0]), 0);
        }
    }

    /// <summary>The board's movement keys: h/l (and ←→) between columns, j/k (and ↑↓) between cards, esc back
    /// to the list.</summary>
    private bool BoardKey(KeyPress key)
    {
        var column = BoardColumn;
        var cards = Cards(BoardColumns[column]);
        var card = -1;
        for (var i = 0; i < cards.Count; i++)
        {
            if (ReferenceEquals(cards[i], Status.SelectedItem))
            {
                card = i;
            }
        }

        switch (key)
        {
            case { Char: 'h' } or { Key: KeyName.Left }:
                SelectCard(BoardColumns[Math.Max(0, column - 1)], Math.Max(0, card));
                return true;
            case { Char: 'l' } or { Key: KeyName.Right }:
                SelectCard(BoardColumns[Math.Min(BoardColumns.Count - 1, column + 1)], Math.Max(0, card));
                return true;
            case { Char: 'j' } or { Key: KeyName.Down }:
                SelectCard(BoardColumns[column], card + 1);
                return true;
            case { Char: 'k' } or { Key: KeyName.Up }:
                SelectCard(BoardColumns[column], Math.Max(0, card - 1));
                return true;
            case { Key: KeyName.Escape }:
                Board = false;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Select the card at <paramref name="index"/> (clamped) in a column; an empty column selects its
    /// group, so <c>F</c> still knows which column it's in.</summary>
    private void SelectCard(DisplayGroup column, int index)
    {
        var cards = Cards(column);
        if (cards.Count == 0)
        {
            Status.Selected = Status.Groups.First(g => g.Group == column);
            return;
        }

        Status.Select(cards[Math.Clamp(index, 0, cards.Count - 1)]);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────

    private void OpenPalette()
    {
        var rows = Commands
            .Where(c => c.Id != "palette" && c.CanRun())
            .Select(c => new PaletteItem
            {
                Label = c.Label(),
                Hint = c.Key,
                Run = () => _paletteRun = Run(c),
            })
            .ToList();
        Palette = new CommandPaletteViewModel(rows, () => _ = Close(), "Search commands…");
        OnPropertyChanged(nameof(Palette));
        Open(Overlay.Palette);
    }

    private Task? _paletteRun;

    private async Task RunPaletteSelection(bool dryRun)
    {
        var palette = Palette!;
        if (palette.SelectedIndex < 0 || palette.SelectedIndex >= palette.Results.Count)
        {
            return;
        }

        if (dryRun)
        {
            _ = Close();
            await Guard(Status.DryRunAsync);
            return;
        }

        _paletteRun = null;
        palette.Activate();
        if (_paletteRun is { } run)
        {
            await run;
        }
    }

    private void Enter()
    {
        if (EnterNotInSetup())
        {
            return;
        }

        switch (Status.Selected)
        {
            case GroupViewModel group:
                if (group.IsExpanded)
                {
                    Status.Collapse();
                }
                else
                {
                    Status.Expand();
                }

                break;
            // A package, toolchain or setting has no diff to go to: what can be done with it instead, in every layout, so
            // uninstall, undo and remove are there under 60 columns too.
            case ItemViewModel { Kind: ItemKind.Package or ItemKind.Toolchain or ItemKind.Setting } item:
                OpenMenu(item);
                break;
            // A dotfile a template's 1Password stopped has no diff yet: its menu, with Set up 1Password.
            case ItemViewModel item when OnePasswordAction(item) is not null:
                OpenMenu(item);
                break;
            case ItemViewModel when Layout == LayoutMode.Compact:
                Open(Overlay.Detail);
                break;
            case ItemViewModel:
                Focus = Layout == LayoutMode.Wide ? Pane.Diff : Pane.Detail;
                break;
        }
    }

    /// <summary>The States pane's j/k: jump the list to the next or previous non-empty group's header.</summary>
    private void MoveToGroup(int step)
    {
        var groups = Status.Groups.Where(g => Status.Visible(g).Count > 0).ToList();
        if (groups.Count == 0)
        {
            return;
        }

        var at = Status.SelectedGroup is { } current ? groups.IndexOf(current) : -1;
        Status.Selected = groups[Math.Clamp(at + Math.Sign(step), 0, groups.Count - 1)];
    }

    private void CycleFocus(int delta)
    {
        var panes = VisiblePanes;
        var at = Math.Max(0, panes.ToList().IndexOf(Focus));
        Focus = panes[(at + delta + panes.Count) % panes.Count];
    }

    private void Open(Overlay overlay)
    {
        _overlay = overlay;
        OnPropertyChanged(nameof(Overlay));
    }

    private Task Close()
    {
        _overlay = Overlay.None;
        if (Palette is not null)
        {
            Palette = null;
            OnPropertyChanged(nameof(Palette));
        }

        if (Menu is not null)
        {
            Menu = null;
            OnPropertyChanged(nameof(Menu));
        }

        if (Question is not null)
        {
            Question = null;
            OnPropertyChanged(nameof(Question));
        }

        OnPropertyChanged(nameof(Overlay));
        return Task.CompletedTask;
    }

    /// <summary>Show <paramref name="view"/>: a view tab clicked. Settings loads its probes first, as <c>,</c> does.</summary>
    public Task ShowViewAsync(ShellView view)
    {
        if (view == View)
        {
            return Task.CompletedTask;
        }

        // Through Guard, as the `,` command is: the tab bar can't await it, and a probe that throws must still say so.
        return view switch
        {
            ShellView.Cleanup => Guard(OpenCleanup),
            ShellView.Settings => Guard(OpenSettings),
            ShellView.Spec => Guard(OpenSpec),
            _ => Toggle(view),
        };
    }

    private Task Toggle(ShellView view)
    {
        View = View == view ? ShellView.Status : view;
        return Task.CompletedTask;
    }

    private Task Say(string message)
    {
        Status.Message = message;
        return Task.CompletedTask;
    }

    private static Task Do(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private Task Run(ShellCommand? command)
    {
        if (command is null)
        {
            return Task.CompletedTask;
        }

        // f on an item a fix can't help says why on the item itself, not only here.
        if (command.Id == "fix.selected" && Status.SelectedItem is not null)
        {
            return Guard(command.Run);
        }

        if (!command.CanRun())
        {
            Status.Message = command.Id switch
            {
                "fix.selected" or "fix.group" or "fix.dry-run" => "Nothing to fix there: only drifted and missing items can be fixed.",
                "tick" => "Only manual steps and wishes can be ticked.",
                "open.page" when Status.Detail.Pages.PackagePage is not null => "HermitCrab doesn't know its homepage yet; i opens its package page.",
                "open.page" => "HermitCrab doesn't know a page for that.",
                "open.package-page" when Status.Detail.Pages.Site is not null => "It has no package page; o opens its homepage.",
                "open.package-page" => "HermitCrab doesn't know a page for that.",
                "remove" when RemoveItem is not null => "Select an item to remove first.",
                "edit" when EditItem is not null => "Select an item in the repo to edit first.",
                "check.selected" or "check.all" when Status.IsChecking => "A check is already running.",
                "view.board" => "The board needs at least 60 columns; widen the terminal.",
                "setup.1password" when SetUpOnePassword is not null => "Wait for the check or fix that's running, then set up 1Password.",
                "setup.machine" when SetUpMachine is not null => "Wait for the check or fix that's running, then set up.",
                _ => $"{command.Label()} isn't available right now.",
            };
            return Task.CompletedTask;
        }

        if (command.Id is "setup.machine" or "setup.1password" or "add-item" or "guide" or "save" or "leave-out" or "remove" or "find-counterparts"
            && CleanupBlocksReload())
        {
            return Task.CompletedTask;
        }

        return Guard(command.Run);
    }

    /// <summary>Run work a key started, turning a failure into a message rather than a crash: the TUI must
    /// outlive a backend that throws.</summary>
    private async Task Guard(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Status.Message = $"Failed: {ex.Message}";
            Status.Log.Append($"error: {ex}");
        }
    }

    private static int Step(KeyPress key) => key switch
    {
        { Char: 'j' } or { Key: KeyName.Down } => 1,
        { Char: 'k' } or { Key: KeyName.Up } => -1,
        { Key: KeyName.PageDown } => 10,
        { Key: KeyName.PageUp } => -10,
        _ => 0,
    };

    private static bool Matches(string keyText, KeyPress key) => keyText switch
    {
        "␣" => key.Char == ' ',
        "⇧A" => key.Char == 'A',
        "^p" => key is { Ctrl: true, Char: 'p' },
        "del" => key.Key is KeyName.Delete or KeyName.Backspace,
        _ => keyText.Length == 1 && key.Char == keyText[0] && !key.Ctrl,
    };
}
