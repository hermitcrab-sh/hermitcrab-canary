using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Status;

/// <summary>Settings the status screen honours (Settings screen, S1).</summary>
/// <param name="ConfirmFixAll">"Confirm before Fix all": <see cref="StatusViewModel.FixAllAsync"/> asks first.</param>
/// <param name="ShowOkExpanded">"Show ok items expanded": the Ok group starts open.</param>
/// <param name="GroupBy">"Group status by": what the Items pane groups by.</param>
/// <param name="CommitTicks">"Commit manual ticks": <see cref="StatusViewModel.ToggleTickAsync"/> commits the fleet file.</param>
public sealed record StatusOptions(bool ConfirmFixAll = true, bool ShowOkExpanded = false, GroupBy GroupBy = GroupBy.State, bool CommitTicks = false);

/// <summary>A fix waiting for the user's yes: what will happen, and the dry-run diff.</summary>
public sealed record FixConfirmation(FixPlan Plan, string Preview, IReadOnlyList<ItemViewModel> Items)
{
    /// <summary>What's being confirmed, as the dialog and its cancel message name it: <c>Fix all</c>, <c>Fix drifted</c>.</summary>
    public string Title { get; init; } = "Fix all";
}

/// <summary>
/// The main status screen (design direction 2a) for one machine: every item grouped by state, selection and
/// keys, the detail panes, fixes and manual ticks. Views bind to it and turn keys into its methods; it never
/// touches a terminal, so all of it is tested without one.
///
/// <para>Updates reach bound collections through <see cref="IUiDispatcher"/>, because results stream in from
/// background checks. Time comes from <see cref="TimeProvider"/>, so "checked 12s ago" and tick dates are
/// testable.</para>
/// </summary>
public sealed partial class StatusViewModel : ObservableObject
{
    private readonly Workspace _workspace;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _clock;
    private readonly Dictionary<CatalogItem, ItemViewModel> _byItem = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CatalogItem, ItemResult> _latest = new(ReferenceEqualityComparer.Instance);
    private readonly Lock _latestGate = new();

    public StatusViewModel(Workspace workspace, IUiDispatcher ui, TimeProvider clock, StatusOptions? options = null)
    {
        _workspace = workspace;
        _ui = ui;
        _clock = clock;
        _options = options ?? new StatusOptions();

        Groups = [.. DisplayGroups.Order.Select(g => new GroupViewModel(g, g != DisplayGroup.Ok || _options.ShowOkExpanded))];
        Rows = new ReadOnlyObservableCollection<IStatusRow>(_rows);
        Items = [.. workspace.Items.Select(i => new ItemViewModel(i))];
        BackendColumnWidth = Items.Any(i => i.Item.Linked is not null) ? 13 : 9;
        StageColumnWidth = Items.Max(i => i.StageLabel?.Length) ?? 0;
        ShortStageColumnWidth = Items.Max(i => i.ShortStageLabel?.Length) ?? 0;
        foreach (var item in Items)
        {
            _byItem[item.Item] = item;
        }

        Detail = new DetailViewModel(workspace, ui, clock) { WaitForFixes = WhenFixesIdleAsync };
        Repo = new RepoTreeViewModel(this);
        if (WindowsAppCleanup.Supported(workspace))
        {
            Cleanup = new CleanupViewModel(this);
        }

        // Until the first check finishes, show what the fleet file last recorded, so the screen isn't empty.
        foreach (var item in Items)
        {
            if (workspace.LastResult(item.Id) is { } last)
            {
                Apply(new ItemResult(item.Item, last.State, $"Last checked {Ago(last.At)}."));
            }
        }

        SyncRows();
        SelectFirst();
    }

    /// <summary>The settings it honours; Settings replaces them as they change. A new grouping applies at once.</summary>
    public StatusOptions Options
    {
        get => _options;
        set
        {
            var regroup = value.GroupBy != _options.GroupBy;
            _options = value;
            if (regroup)
            {
                Regroup();
            }
        }
    }

    private StatusOptions _options;

    /// <summary>Bring <see cref="Rows"/> up to date after a group was opened or closed from outside (Settings'
    /// "show ok items expanded"). A selected item the closed group took off the list gives way to the group's
    /// header, as <c>h</c> does, so the detail and the commands never act on a row nobody can see.</summary>
    public void RefreshRows()
    {
        SyncRows();
        KeepSelectionOnTheList();
    }

    private void KeepSelectionOnTheList()
    {
        if (_selected is { } selected && !Rows.Contains(selected))
        {
            Choose(selected is CleanupAppRow && Cleanup is not null && Rows.Contains(Cleanup) ? Cleanup
                : ListGroupOf(selected) is { } group && Rows.Contains(group) ? group : FirstRow());
        }
    }

    /// <summary>One group per state, always: the States pane, the board and the counts read these.</summary>
    public IReadOnlyList<GroupViewModel> Groups { get; }

    public IReadOnlyList<ItemViewModel> Items { get; }

    /// <summary>The list's source column, in characters: 9, or 13 when an item is linked to another OS's package, for
    /// its "winget + brew".</summary>
    public double BackendColumnWidth { get; }

    /// <summary>The list's stage column, in characters: its longest <c>stage 10</c>, or 0 when no item has a stage, so
    /// the column takes no room.</summary>
    public double StageColumnWidth { get; }

    /// <summary>The stage column where the list is narrow: its longest <c>s10</c>, or 0.</summary>
    public double ShortStageColumnWidth { get; }

    public CleanupViewModel? Cleanup { get; }

    public DetailViewModel Detail { get; }

    public LogViewModel Log { get; } = new();

    /// <summary>The <c>[2] Repo</c> tree, following the selection.</summary>
    public RepoTreeViewModel Repo { get; }

    /// <summary>The selected row: an item or a group header. A list control binds to it both ways, so what the
    /// control sets is the user's choice (it ends the "stay on the first row" auto-selection).</summary>
    public IStatusRow? Selected
    {
        get => _selected;
        set
        {
            // A list control clears or shifts its selection while the rows under it move (SyncRows). That isn't the
            // user's choice: refuse it, and SyncRows puts the selection back once the rows have settled. Nor is
            // nothing ever a choice: a list writes null when the selection isn't one of its rows (the board selects
            // an empty column's group, which the list doesn't show).
            if (_syncing || value is null)
            {
                _selectionBounced |= _syncing;
                return;
            }

            Choose(value);
        }
    }

    private void Choose(IStatusRow? value)
    {
        if (ReferenceEquals(_selected, value))
        {
            return;
        }

        var old = _selected;
        _selected = value;
        if (value is CleanupAppRow app)
        {
            Cleanup!.Current = app;
        }

        old?.IsSelected = false;
        value?.IsSelected = true;
        _autoSelected = _choosing;
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(SelectedItem));
        OnPropertyChanged(nameof(SelectedGroup));
        OnPropertyChanged(nameof(SelectedListGroup));
        OnPropertyChanged(nameof(SelectedStateLine));
        OnPropertyChanged(nameof(SelectedNotInSetup));
        _ = Detail.ShowAsync(value as ItemViewModel);
    }

    private IStatusRow? _selected;

    public ItemViewModel? SelectedItem => Selected as ItemViewModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllClear))]
    private bool _isChecking;

    /// <summary>A one-line message for the user: what a fix did, what it refused and why.</summary>
    [ObservableProperty]
    private string? _message;

    /// <summary>How <see cref="Message"/> reads: plain, unless <see cref="Say"/> said it went well or failed. Setting the
    /// message any other way makes it plain again, so a tone never outlives the message it was for.</summary>
    [ObservableProperty]
    private MessageTone _messageTone;

    partial void OnMessageChanged(string? value) => MessageTone = MessageTone.Plain;

    /// <summary>Say <paramref name="message"/> in <paramref name="tone"/>: the terminal pane's command running, done or
    /// failed.</summary>
    public void Say(string message, MessageTone tone)
    {
        Message = message;
        MessageTone = tone;
    }

    /// <summary>A fix waiting for a yes (<see cref="ConfirmFixAsync"/>) or a no (<see cref="CancelFix"/>).</summary>
    [ObservableProperty]
    private FixConfirmation? _pendingFix;

    /// <summary>The machine and spec repo this screen shows, for the views that read the repo's files themselves (Spec).</summary>
    public Workspace Workspace => _workspace;

    // ── Status bar ───────────────────────────────────────────────────────────────────────────────────────

    public string Host => _workspace.Context.Target.Hostname;

    public string OsName => _workspace.Context.Target.OsName;

    /// <summary>This machine's OS, which decides how a package or toolchain is uninstalled and what the questions call it.</summary>
    public TargetOs Os => _workspace.Context.Target.Os;

    /// <summary>This machine's profile, from chezmoi's data: <c>standard profile</c>, <c>no profile</c> when the repo has
    /// profiles and this machine hasn't chosen one, or null when the repo has none.</summary>
    public string? ProfileLabel => !_workspace.HasProfiles ? null : _workspace.Profile is { } profile ? $"{Profiles.Printable(profile)} profile" : "no profile";

    /// <summary>This machine's profile; null when it has none.</summary>
    public string? Profile => _workspace.Profile;

    /// <summary>The repo has profiles, so the status bar and Settings say which this machine is.</summary>
    public bool HasProfiles => _workspace.HasProfiles;

    /// <summary>The repo's profiles, as its chezmoi config template offers them.</summary>
    public IReadOnlyList<string> RepoProfiles => _workspace.RepoProfiles;

    /// <summary>The status bar's badge: <c>SSH</c> in an SSH session, else <c>LOCAL</c>.</summary>
    public string Mode => _workspace.Context.Target.Session == SessionKind.Ssh ? "SSH" : "LOCAL";

    /// <summary>The spec repo, with the home directory written <c>~</c>: <c>~/.local/share/chezmoi</c>.</summary>
    public string SourceDisplay
    {
        get
        {
            var source = _workspace.Context.SourceDirectory;
            var home = _workspace.Context.Target.HomeDirectory.TrimEnd('/', '\\');
            return home.Length > 0 && source.StartsWith(home, StringComparison.OrdinalIgnoreCase)
                ? "~" + source[home.Length..].Replace('\\', '/')
                : source;
        }
    }

    /// <summary>Warnings from loading the spec repo, shown once in the Log.</summary>
    public IReadOnlyList<string> LoadWarnings => [.. _workspace.Diagnostics.Select(d => d.ToString())];

    /// <summary><c>main@4f2a1c</c>, or null outside git.</summary>
    public string? Revision => _workspace.Revision?.ToString();

    /// <summary><c>checked 12s ago</c>. The view calls <see cref="RefreshClock"/> every second or so.</summary>
    public string CheckedAgo => _workspace.Context.Fleet.CheckedAt is null ? "never checked" : $"checked {Ago(_workspace.Context.Fleet.CheckedAt)}";

    /// <summary>Brings the times up to date: <see cref="CheckedAgo"/>, and how long each running fix has run.</summary>
    public void RefreshClock()
    {
        OnPropertyChanged(nameof(CheckedAgo));
        foreach (var item in Items)
        {
            if (item.Fix is { Stage: FixStage.Fixing, Since: { } since } running)
            {
                item.Fix = running with { Text = Running(since) };
            }
        }
    }

    public int CountOf(DisplayGroup group) => Groups.First(g => g.Group == group).Count;

    // ── Rows and keys ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the Items pane shows, top to bottom: each group with items that pass the filter, its header,
    /// then those items if it's expanded. One collection for the screen's life, updated in place
    /// (<see cref="SyncRows"/>), so a list control bound to it keeps its containers, focus and selection.</summary>
    public ReadOnlyObservableCollection<IStatusRow> Rows { get; }

    private readonly ObservableCollection<IStatusRow> _rows = [];
    private bool _syncing;
    private bool _selectionBounced;

    private List<IStatusRow> WantedRows()
    {
        List<IStatusRow> rows = [.. ListGroups.Select(g => (Group: g, Items: Visible(g)))
            .Where(x => x.Items.Count > 0)
            .SelectMany(x => x.Group.IsExpanded ? [x.Group, .. x.Items] : new IStatusRow[] { x.Group }), .. NotInSetupRows()];

        // Cleanup is navigable, but never a catalog item, a fleet result or a target of Fix all.
        if (Filter.IsEmpty && Cleanup is { } cleanup)
        {
            rows.Add(cleanup);
            if (cleanup.IsExpanded && cleanup.Error is null)
            {
                rows.AddRange(cleanup.Apps);
            }
        }

        return rows;
    }

    /// <summary>Make <see cref="Rows"/> what the groups, their expansion and the filter say, with the fewest
    /// removes, moves and inserts. Then raise <c>Rows</c> changed, for views that rebuild from the whole list (the
    /// board, the repo tree); the collection itself is the same one.</summary>
    private void SyncRows()
    {
        var wanted = WantedRows();
        var keep = new HashSet<IStatusRow>(wanted, ReferenceEqualityComparer.Instance);
        _syncing = true;
        try
        {
            for (var i = _rows.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(_rows[i]))
                {
                    _rows.RemoveAt(i);
                }
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                if (i < _rows.Count && ReferenceEquals(_rows[i], wanted[i]))
                {
                    continue;
                }

                var from = IndexOf(_rows, wanted[i]);
                if (from > i)
                {
                    _rows.Move(from, i);
                }
                else
                {
                    _rows.Insert(i, wanted[i]);
                }
            }
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsAllClear));
        if (_selectionBounced)
        {
            _selectionBounced = false;
            if (_selected is null || _rows.Contains(_selected))
            {
                OnPropertyChanged(nameof(Selected));   // the control re-selects it
            }
        }
    }

    /// <summary>The group's items that pass the filter.</summary>
    public IReadOnlyList<ItemViewModel> Visible(GroupViewModel group) =>
        Filter.IsEmpty ? group.Items : [.. group.Items.Where(Filter.Matches)];

    /// <summary>Nothing needs fixing: no check is running, and nothing is drifted or missing.</summary>
    public bool IsAllClear => !IsChecking && CountOf(DisplayGroup.Drifted) == 0 && CountOf(DisplayGroup.Missing) == 0;

    /// <summary>The <c>/</c> filter; <see cref="ItemFilter.None"/> shows everything.</summary>
    public ItemFilter Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value))
            {
                foreach (var group in new[] { NotInSetupGroup, LeftOutGroup }.OfType<NotInSetupGroupViewModel>())
                {
                    group.Filter = value;
                }

                SyncRows();
                var rows = Rows;
                if (Selected is null || !rows.Contains(Selected))
                {
                    SelectFirst();
                }
            }
        }
    }

    private ItemFilter _filter = ItemFilter.None;

    /// <summary><c>j</c>/<c>k</c> and the arrows: move the selection, staying within the list.</summary>
    public void MoveSelection(int delta)
    {
        var rows = Rows;
        if (rows.Count == 0)
        {
            return;
        }

        var at = Selected is null ? -1 : IndexOf(rows, Selected);
        Selected = rows[Math.Clamp(at + delta, 0, rows.Count - 1)];
    }

    /// <summary><c>h</c>: collapse the selected group (or the selected item's), selecting its header.</summary>
    public void Collapse()
    {
        if (FoldNotInSetup(open: false))
        {
            return;
        }

        if (Selected is CleanupViewModel or CleanupAppRow)
        {
            Cleanup!.IsExpanded = false;
            Selected = Cleanup;
            SyncRows();
        }
        else if (ListGroupOf(Selected) is { } group)
        {
            group.IsExpanded = false;
            Selected = group;
            SyncRows();
        }
    }

    /// <summary><c>l</c>: expand the selected group.</summary>
    public void Expand()
    {
        if (FoldNotInSetup(open: true))
        {
            return;
        }

        if (Selected is CleanupViewModel cleanup)
        {
            cleanup.IsExpanded = true;
            SyncRows();
        }
        else if (Selected is GroupViewModel group)
        {
            group.IsExpanded = true;
            SyncRows();
        }
    }

    /// <summary>Select <paramref name="item"/>, opening its group if it's collapsed (the command line's
    /// <c>:fix ghostty</c> can name an item that isn't on screen).</summary>
    public void Select(ItemViewModel item)
    {
        if (!Filter.Matches(item))
        {
            Filter = ItemFilter.None;   // otherwise the selection would be hidden
        }

        if (ListGroupOf(item) is { IsExpanded: false } group)
        {
            group.IsExpanded = true;
            SyncRows();
        }

        Selected = item;
    }

    /// <summary>The state of the selection: the selected state group, or the selected item's. The States list sets
    /// it: choosing another state selects that group's header (the selection already in that group stays), or its
    /// first item when the list isn't grouped by state, and an empty one is refused.</summary>
    public GroupViewModel? SelectedGroup
    {
        get => StateGroupOf(Selected);
        set
        {
            if (value is null || ReferenceEquals(value, SelectedGroup))
            {
                return;
            }

            if (Visible(value).Count == 0)
            {
                OnPropertyChanged();   // the control goes back to the group that is selected
                return;
            }

            if (Options.GroupBy == GroupBy.State)
            {
                Selected = value;
            }
            else
            {
                Select(Visible(value)[0]);
            }
        }
    }

    /// <summary>The Items list's group the selection is in: what <c>F</c> fixes, whatever the list is grouped by.</summary>
    public GroupViewModel? SelectedListGroup => ListGroupOf(Selected);

    /// <summary>The item with this id (case-insensitive), or null.</summary>
    public ItemViewModel? Find(string id) =>
        Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

    // True while the selection is one the screen picked itself (the first row), not one the user moved to. Until
    // the user moves, the selection stays on the first row as results stream in and reorder the list; otherwise
    // whichever result came back first (an instant "can't check here") would keep the selection.
    private bool _autoSelected;
    private bool _choosing;

    private void SelectFirst()
    {
        _choosing = true;
        try
        {
            Choose(FirstRow());
        }
        finally
        {
            _choosing = false;
        }
    }

    // ── Checks ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>R</c> (all) or <c>r</c> (the selected item): check, streaming each result into its group as it
    /// arrives, then record every item's latest result in the fleet file.</summary>
    public async Task CheckAsync(IReadOnlyList<ItemViewModel>? which = null, CancellationToken ct = default)
    {
        var cleanup = which is null ? Cleanup?.RefreshAsync(ct: ct) : null;
        var targets = which ?? Items;
        long run;
        lock (_latestGate)
        {
            run = ++_checks;
            foreach (var item in targets)
            {
                _lastCheck[item.Item] = run;
            }
        }

        _ui.Post(() =>
        {
            IsChecking = true;
            foreach (var item in targets)
            {
                item.IsBusy = true;
                if (item.Fix is { IsActive: false })
                {
                    item.Fix = null;   // how the last fix ended stands until the item's next check
                }
            }
        });

        try
        {
            await foreach (var result in _workspace.CheckAsync(targets.Select(i => i.Item), ct).ConfigureAwait(false))
            {
                lock (_latestGate)
                {
                    if (_lastCheck[result.Item] != run)
                    {
                        continue;   // a check started since has this item: its answer is the newer one
                    }

                    _latest[result.Item] = result;
                }

                _ui.Post(() =>
                {
                    var item = _byItem[result.Item];
                    if (item.Fix is { IsActive: false })
                    {
                        item.Fix = null;   // a fix that ended while this check ran was judged from an older answer
                    }

                    Apply(result);
                    item.IsBusy = false;
                });
            }

            // A partial recheck still records every item's latest result: the fleet file is a whole snapshot,
            // and recording only the rechecked items would drop the rest.
            List<ItemResult> snapshot;
            lock (_latestGate)
            {
                snapshot = [.. _latest.Values];
            }

            await _workspace.RecordAsync(snapshot, _clock.GetUtcNow(), ct).ConfigureAwait(false);
            if (cleanup is not null)
            {
                await cleanup.ConfigureAwait(false);
            }
        }
        finally
        {
            _ui.Post(() =>
            {
                IsChecking = false;
                foreach (var item in targets.Where(i => Latest(i, run)))
                {
                    item.IsBusy = false;
                }

                OnPropertyChanged(nameof(CheckedAgo));
            });
        }

        AfterCheckNotInSetup(which);
    }

    // Which check last started for each item. A check still running when a newer one covers the item (a whole-machine
    // check, say, while a fix's recheck runs) would otherwise land its older answer last, and the row would show it.
    private readonly Dictionary<CatalogItem, long> _lastCheck = new(ReferenceEqualityComparer.Instance);
    private long _checks;

    private bool Latest(ItemViewModel item, long run)
    {
        lock (_latestGate)
        {
            return _lastCheck[item.Item] == run;
        }
    }

    public Task RecheckSelectedAsync() =>
        Selected is CleanupViewModel or CleanupAppRow ? Cleanup!.RefreshAsync()
        : SelectedItem is { } item ? CheckAsync([item]) : Task.CompletedTask;

    // ── Manual ticks ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>␣</c>: tick or untick the selected manual step or wish, save it, and recheck it, so it moves
    /// to Ok (or back) at once.</summary>
    public async Task ToggleTickAsync()
    {
        if (SelectedItem is not { IsTickable: true } item)
        {
            return;
        }

        var untick = _workspace.Context.Fleet.IsTicked(item.Id);
        if (untick)
        {
            await _workspace.UntickAsync(item.Id).ConfigureAwait(false);
        }
        else
        {
            await _workspace.TickAsync(item.Id, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)).ConfigureAwait(false);
        }

        await CheckAsync([item]).ConfigureAwait(false);

        // After the recheck, which writes the item's new state to the same file: one commit holds both.
        if (Options.CommitTicks)
        {
            var message = $"{(untick ? "Untick" : "Tick")} {item.Id} on {Host}";
            var commit = await _workspace.CommitFleetAsync(message).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (commit.Problem is { } problem)
                {
                    Message = $"Saved, but not committed: {problem}";
                }
                else if (commit.Committed)
                {
                    Log.Append($"committed: {message}");
                }
            });
        }
    }

    // ── Pages ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>o</c> and <c>i</c>: open one of the selected package's or toolchain's pages (<see cref="DetailViewModel.Pages"/>)
    /// in the default browser; over SSH, say it instead.</summary>
    public async Task OpenPageAsync(string? url)
    {
        if (url is null || UrlOpener.For(url, Os) is null)
        {
            return;
        }

        var said = await UrlOpener.OpenAsync(_workspace.Context.Transport, _workspace.Context.Target, url).ConfigureAwait(false);
        _ui.Post(() => Message = said);
    }

    /// <summary>The Enter menu's <c>o</c> on a setting only a person can change: open its page of Windows Settings.</summary>
    public async Task OpenSettingsPageAsync(string page)
    {
        var said = await SettingsPage.OpenAsync(_workspace.Context.Transport, _workspace.Context.Target, page).ConfigureAwait(false);
        _ui.Post(() => Message = said);
    }

    // ── Backends ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Settings › Backends: turn these tools off, and check again the items that changes, so they move to
    /// (or back from) "can't check" at once.</summary>
    public async Task SetDisabledBackendsAsync(IReadOnlyCollection<string> names, CancellationToken ct = default)
    {
        var before = _workspace.Context.DisabledBackends;
        await _workspace.SetDisabledBackendsAsync(names, ct).ConfigureAwait(false);
        var after = _workspace.Context.DisabledBackends;
        var changed = Items.Where(i => BackendSwitches.NameFor(i.Item) is { } name && before.Contains(name) != after.Contains(name)).ToList();
        if (changed.Count > 0)
        {
            await CheckAsync(changed, ct).ConfigureAwait(false);
        }
    }

    // ── Fixes ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>f</c>: fix the selected item now. On an item a fix can't help, it says why, on the item and in the
    /// message line.</summary>
    public Task FixSelectedAsync() =>
        SelectedItem is { } item ? FixAsync([item], named: true) : Task.CompletedTask;

    /// <summary><c>F</c>: fix every item in <paramref name="group"/> (the Items list's selected group when null).</summary>
    /// <remarks>A drifted dotfile has edits on disk that the fix overwrites, so a group holding one asks first,
    /// whatever "Confirm before Fix all" says: that setting is about <c>⇧A</c>. Creating a missing file or re-running a
    /// script loses nothing, and stays instant.</remarks>
    public Task FixGroupAsync(GroupViewModel? group = null)
    {
        group ??= SelectedListGroup;
        if (group is null)
        {
            return Task.CompletedTask;
        }

        List<ItemViewModel> items = [.. group.Items];
        return items.Any(i => i is { Kind: ItemKind.Dotfile, Result.State: ItemState.Drifted })
            ? ConfirmAsync([.. items.Where(i => i.IsFixable)], $"Fix {group.Label}")
            : FixAsync(items);
    }

    /// <summary>Fix these items now (the command line's <c>:fix id…</c>, the Enter menu's fix), without asking.
    /// <paramref name="named"/>: the person named each one, so one a fix can't help says why, as <c>f</c> does.</summary>
    public Task FixItemsAsync(IEnumerable<ItemViewModel> items, bool named = true) => FixAsync([.. items], named);

    /// <summary><c>⇧A</c>: fix everything fixable, after a yes when "Confirm before Fix all" is on.</summary>
    public async Task FixAllAsync()
    {
        var fixable = Items.Where(i => i.IsFixable).ToList();
        if (!Options.ConfirmFixAll)
        {
            await FixAsync(fixable).ConfigureAwait(false);
            return;
        }

        await ConfirmAsync(fixable, "Fix all").ConfigureAwait(false);
    }

    // Work out the plan and the dry run, in the fixes' turn (both read chezmoi's state), and wait for a yes.
    private async Task ConfirmAsync(IReadOnlyList<ItemViewModel> items, string title)
    {
        var wanted = Claim(items, named: false, out var leftOut);
        if (wanted.Count == 0)
        {
            return;
        }

        var plan = new FixPlan([], []);
        var preview = "";
        await QueueAsync(wanted, FixStage.Planning, async () =>
        {
            plan = await PlanAsync(wanted, show: true).ConfigureAwait(false);
            if (!plan.IsEmpty)
            {
                preview = await new Fixer().PreviewAsync(plan, _workspace.Context).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        if (!plan.IsEmpty)
        {
            _ui.Post(() => PendingFix = new FixConfirmation(plan, ToolText.Printable(preview), wanted) { Title = title });
        }

        StillLeftOut(leftOut);
    }

    public async Task ConfirmFixAsync()
    {
        if (PendingFix is not { } pending)
        {
            return;
        }

        _ui.Post(() => PendingFix = null);
        var fixing = Claim([.. pending.Plan.Actions.SelectMany(a => a.Items).Distinct().Select(i => _byItem[i])], named: false);
        if (fixing.Count == 0)
        {
            return;
        }

        try
        {
            await QueueAsync(fixing, null, () => ApplyAsync(pending.Plan)).ConfigureAwait(false);
        }
        finally
        {
            RefreshDetail(fixing);
        }
    }

    public void CancelFix() => PendingFix = null;

    /// <summary><c>d</c>: what fixing the selected item (or group) would do, written to the Log; changes nothing.</summary>
    public Task DryRunAsync() =>
        DryRunItemsAsync(SelectedItem is { } item ? [item] : SelectedListGroup?.Items.ToList() ?? []);

    /// <summary>What fixing <paramref name="items"/> would do, written to the Log; changes nothing.</summary>
    public async Task DryRunItemsAsync(IReadOnlyList<ItemViewModel> items)
    {
        var plan = await PlanAsync(items).ConfigureAwait(false);
        if (plan.IsEmpty)
        {
            return;
        }

        var preview = await new Fixer().PreviewAsync(plan, _workspace.Context).ConfigureAwait(false);
        _ui.Post(() =>
        {
            Log.Append("── dry run: chezmoi apply would ──");
            foreach (var action in plan.Actions)
            {
                Log.Append($"  {action.Description}");
            }

            foreach (var line in preview.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                Log.AppendPreview(line);
            }

            Message = $"Dry run: {plan.Actions.Count} change(s), nothing applied. See the Log.";
        });
    }

    private async Task FixAsync(IReadOnlyList<ItemViewModel> items, bool named = false)
    {
        var wanted = Claim(items, named, out var leftOut);
        if (wanted.Count == 0)
        {
            return;
        }

        try
        {
            await QueueAsync(wanted, FixStage.Planning, async () =>
            {
                var plan = await PlanAsync(wanted, show: true).ConfigureAwait(false);
                if (!plan.IsEmpty)
                {
                    await ApplyAsync(plan).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            RefreshDetail(wanted);
            StillLeftOut(leftOut);
        }
    }

    // The fix's own last word would hide which settings it left for f: say them after it.
    private void StillLeftOut(string? leftOut) => _ui.Post(() =>
    {
        if (leftOut is not null && Message != leftOut)
        {
            Say(Message is { Length: > 0 } said ? $"{said} {leftOut}" : leftOut, MessageTone);
        }
    });

    /// <param name="show">The plan is a fix's: each item says it's being planned, and a refused one says why on itself.</param>
    private async Task<FixPlan> PlanAsync(IReadOnlyList<ItemViewModel> items, bool show = false)
    {
        var fixable = items.Where(i => i.IsFixable).ToList();
        // Only a fix's own plan (f on it): FixAsync passes one only when the person named it.
        List<ItemViewModel> inPlace = show ? [.. items.Where(InPlaceWithAScript)] : [];
        if (fixable.Count == 0 && inPlace.Count == 0)
        {
            _ui.Post(() => Message = "Nothing to fix there.");
            return new FixPlan([], []);
        }

        if (show)
        {
            Show([.. fixable, .. inPlace], FixStage.Planning);
        }

        var plan = fixable.Count == 0 ? new FixPlan([], [])
            : await new Fixer().PlanAsync([.. fixable.Select(i => i.Result!)], _workspace.Context).ConfigureAwait(false);
        if (inPlace.Count > 0)
        {
            var scripts = await new Fixer().PlanWaitingScriptsAsync([.. inPlace.Select(i => i.Result!)], _workspace.Context).ConfigureAwait(false);
            var runs = scripts.Actions.SelectMany(a => a.Items).Concat(scripts.Refused.Select(r => r.Item)).ToHashSet(ReferenceEqualityComparer.Instance);
            var idle = inPlace.Where(i => !runs.Contains(i.Item)).ToList();
            plan = new FixPlan([.. plan.Actions.Concat(scripts.Actions).OrderBy(a => a.Step)], [.. plan.Refused, .. scripts.Refused]);
            if (idle.Count > 0)
            {
                var empty = plan.IsEmpty && plan.Refused.Count == 0;
                _ui.Post(() =>
                {
                    foreach (var item in idle)
                    {
                        item.Fix = new FixProgress(FixStage.CantFix, InPlace);
                    }

                    if (empty)
                    {
                        Message = idle.Count == 1 ? InPlace : $"Nothing to fix: {Names(idle)} are in place.";
                    }
                });
            }
        }
        var hint = show ? TerminalFixHint?.Invoke() : null;
        var withTerminal = hint is not null && plan.Refused.Count > 0
            ? await FixableWithTerminalAsync(plan.Refused).ConfigureAwait(false)
            : [];
        if (plan.Refused.Count > 0)
        {
            _ui.Post(() =>
            {
                string? first = null;
                foreach (var refused in plan.Refused)
                {
                    Log.Append($"{refused.Id}: {refused.Summary}");
                    var terminal = withTerminal.Contains(refused.Item);
                    var why = terminal ? $"{refused.Summary} {hint}" : refused.Summary;
                    first ??= why;
                    if (show)
                    {
                        _byItem[refused.Item].Fix = new FixProgress(FixStage.CantFix, why) { InTerminal = terminal };
                    }
                }

                Message = plan.IsEmpty
                    ? first
                    : $"{plan.Refused.Count} item(s) can't be fixed; each says why, and so does the Log.";
            });
        }

        return plan;
    }

    // Of the refused items, the ones a fix with a terminal would do: an installer that asks for a password.
    private async Task<HashSet<CatalogItem>> FixableWithTerminalAsync(IReadOnlyList<ItemResult> refused)
    {
        var plan = await new Fixer { WithTerminal = true }
            .PlanAsync([.. refused.Select(r => _byItem[r.Item].Result!)], _workspace.Context).ConfigureAwait(false);
        return new HashSet<CatalogItem>(plan.Actions.SelectMany(a => a.Items), ReferenceEqualityComparer.Instance);
    }

    private async Task ApplyAsync(FixPlan plan)
    {
        var fixing = plan.Actions.SelectMany(a => a.Items).Distinct().Select(i => _byItem[i]).ToList();
        // A setting in place whose waiting script runs checks ok whatever the script did: only the apply says how it went.
        var okBefore = new HashSet<ItemViewModel>(fixing.Where(i => i.Group == DisplayGroup.Ok), ReferenceEqualityComparer.Instance);
        var since = _clock.GetUtcNow();
        _ui.Post(() =>
        {
            foreach (var item in fixing)
            {
                item.Fix = new FixProgress(FixStage.Fixing, Running(since)) { Since = since };
            }

            Log.Append($"── chezmoi apply: {string.Join(", ", fixing.Select(i => i.Id))} ──");
            Message = $"Fixing {Names(fixing)}: chezmoi apply is running. The Log (L) has its output.";
        });

        var outcome = await _workspace.ApplyFixAsync(plan, line => _ui.Post(() =>
        {
            Log.Append(line);
            // The Log's own rows, without the blank ones.
            foreach (var row in ToolText.Clean(line.Replace("\r\n", "\n")).Split('\n').Where(r => r.Trim().Length > 0))
            {
                foreach (var item in fixing)
                {
                    if (item.Fix is { Stage: FixStage.Fixing } running)
                    {
                        item.Fix = running.WithLine(row);
                    }
                }
            }
        })).ConfigureAwait(false);
        var took = _clock.GetUtcNow() - since;
        _ui.Post(() =>
        {
            foreach (var item in fixing)
            {
                item.Fix = new FixProgress(FixStage.Checking, $"chezmoi apply {(outcome.Ok ? "finished" : "failed")}. Checking it again…")
                {
                    Output = item.Fix?.Output ?? [],
                };
            }
        });

        // chezmoi succeeding isn't the machine matching: check the fixed items again.
        await CheckAsync(fixing).ConfigureAwait(false);
        _ui.Post(() => Ended(fixing, "chezmoi apply", outcome.Ok ? null : outcome.Summary, took, okBefore));
    }

    // How each item's fix ended, from its check after what ran (chezmoi apply, reg.exe), which failed when there's a
    // failure: what the detail keeps until the item's next check or fix. One in <okBefore> checked ok before it ran too, so
    // its check says nothing of the failure.
    private void Ended(IReadOnlyList<ItemViewModel> fixing, string ran, string? failure, TimeSpan took, IReadOnlySet<ItemViewModel>? okBefore = null)
    {
        foreach (var item in fixing)
        {
            item.Fix = (Ok: item.Group == DisplayGroup.Ok, failure) switch
            {
                (true, not null) when okBefore?.Contains(item) == true => new FixProgress(FixStage.Failed, failure) { Output = item.Fix?.Output ?? [] },
                (true, null) => new FixProgress(FixStage.Fixed, $"Fixed: {ran} finished in {Took(took)}, and it checks ok."),
                (true, _) => new FixProgress(FixStage.Fixed, $"It checks ok now. {failure}"),
                (false, null) => new FixProgress(FixStage.StillWrong, $"{ran} finished, but {StillWrong(item)}"),
                _ => new FixProgress(FixStage.Failed, failure!) { Output = item.Fix?.Output ?? [] },
            };
        }

        var still = fixing.Where(i => i.Fix?.Stage == FixStage.StillWrong).ToList();
        if (failure is not null)
        {
            Say(failure, MessageTone.Failed);
        }
        else if (still.Count == 0)
        {
            Say($"Fixed {Names(fixing)}.", MessageTone.Ok);
        }
        else
        {
            Message = $"{ran} finished, but {Names(still)} {(still.Count == 1 ? "isn't" : "aren't")} right yet.";
        }
    }

    /// <summary>A built-in administrator setting's fix, after its own yes (the Enter menu's question, which <c>f</c> opens
    /// too): Windows' approval and reg.exe, through <paramref name="execute"/>, then a check, shown on the item as any fix
    /// is. Not behind chezmoi's turn: Windows' prompt comes when the person said yes.</summary>
    public Task FixAsAdministratorAsync(ItemViewModel item, Func<Task<SetupResult>> execute) => AdministratorFixAsync(item, execute, null);

    /// <summary><c>f</c> on a built-in administrator setting with nothing to run (<paramref name="plan"/> says why: already
    /// in that state, a saved value it can't read): its row may be out of date, so it's checked again, with the reason.</summary>
    public Task FixAsAdministratorAsync(ItemViewModel item, MachineSettingPlan plan) => AdministratorFixAsync(item, null, plan);

    // Whatever happened (set, refused by the person or by Windows, not kept, changed since the question, nothing to run,
    // an exception), the item is checked again before its outcome is said: only the check says where it stands.
    private async Task AdministratorFixAsync(ItemViewModel item, Func<Task<SetupResult>>? execute, MachineSettingPlan? nothingToRun)
    {
        lock (_fixGate)
        {
            if (_queued.Contains(item))
            {
                _ui.Post(() => Message = $"{item.Id} is already being fixed.");
                return;
            }
        }

        try
        {
            await QueueAsync([item], null, async () =>
            {
                var since = _clock.GetUtcNow();
                SetupResult result;
                if (execute is null)
                {
                    result = nothingToRun!.InPlace ? new(null, nothingToRun.What) : new(nothingToRun.What);
                }
                else
                {
                    _ui.Post(() =>
                    {
                        item.Fix = new FixProgress(FixStage.Fixing, $"Asking Windows for administrator approval; then reg.exe sets it for {MachineSetting.Who(item.Item.Item)}.");
                        Message = $"Fixing {item.Id}: Windows asks for administrator approval.";
                    });
                    try
                    {
                        result = await execute().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        result = new($"reg.exe didn't finish: {ToolText.Clean(ex.Message)}");
                    }
                }

                var took = _clock.GetUtcNow() - since;
                _ui.Post(() => item.Fix = new FixProgress(FixStage.Checking,
                    $"{(execute is null ? "Nothing ran" : result.Ok ? "reg.exe finished" : "It wasn't set")}. Checking it again…"));
                await CheckAsync([item]).ConfigureAwait(false);
                _ui.Post(() =>
                {
                    if (nothingToRun is { InPlace: true })
                    {
                        NothingRan(item, nothingToRun.What);
                    }
                    else
                    {
                        Ended([item], "reg.exe", result.Problem, took);
                    }
                });
            }, inTurn: false).ConfigureAwait(false);
        }
        finally
        {
            RefreshDetail([item]);
        }
    }

    // The registry already held the value: fine if the check agrees (the row was out of date), else say both.
    private void NothingRan(ItemViewModel item, string why)
    {
        if (item.Group == DisplayGroup.Ok)
        {
            item.Fix = new FixProgress(FixStage.Fixed, $"It checks ok: {why[..^1]}, so nothing ran.");
            Say($"{item.Id} checks ok: nothing needed to change.", MessageTone.Ok);
            return;
        }

        item.Fix = new FixProgress(FixStage.StillWrong, $"Nothing ran: {why[..^1]}, but {StillWrong(item)}");
        Message = $"Nothing ran for {item.Id}, but it isn't right yet.";
    }

    private static string StillWrong(ItemViewModel item) => item.Group switch
    {
        DisplayGroup.Drifted => $"it's still drifted: {item.Summary}",
        DisplayGroup.Missing => $"it's still missing: {item.Summary}",
        DisplayGroup.CantCheck => $"its check gave no answer: {item.Summary}",
        DisplayGroup.Manual => $"it still needs a person: {item.Summary}",
        _ => "it wasn't checked again.",
    };

    // ── One fix at a time ────────────────────────────────────────────────────────────────────────────────

    private readonly Lock _fixGate = new();
    private readonly HashSet<ItemViewModel> _queued = new(ReferenceEqualityComparer.Instance);
    private Task _fixTail = Task.CompletedTask;

    /// <summary>Where the Enter menu's fix with a terminal runs, said as a refused item's way out: <c>↵ f fixes it in a
    /// terminal pane here.</c> Null when the host has none.</summary>
    public Func<string>? TerminalFixHint { get; set; }

    // The items a fix asked for takes on: fixable, and not already being planned, waiting or fixed, so asking again
    // does nothing more. An item the person named that a fix can't help says why, on itself and in the message line. A
    // built-in administrator setting is left out, on itself and in words: only its own yes sets it. A setting the person
    // named that's in place is taken on too, since its own script may still be waiting to run here (a newer version taken
    // with v): its plan asks chezmoi, and runs it, or says it's in place.
    private List<ItemViewModel> Claim(IReadOnlyList<ItemViewModel> items, bool named) => Claim(items, named, out _);

    private List<ItemViewModel> Claim(IReadOnlyList<ItemViewModel> items, bool named, out string? leftOut)
    {
        bool Takes(ItemViewModel i) => i.IsFixable || (named && InPlaceWithAScript(i) && !NeedsAdministrator(i));
        List<ItemViewModel> wanted, already;
        lock (_fixGate)
        {
            wanted = [.. items.Where(i => Takes(i) && !_queued.Contains(i))];
            already = [.. items.Where(_queued.Contains)];
        }

        var elevated = wanted.Where(i => i.IsFixable && NeedsAdministrator(i)).ToList();
        wanted.RemoveAll(elevated.Contains);
        leftOut = elevated.Count switch
        {
            0 => null,
            1 => $"{elevated[0].Id} needs administrator approval: press f on it.",
            var n => $"{n} settings need administrator approval: press f on each one.",
        };
        if (leftOut is { } note)
        {
            _ui.Post(() =>
            {
                foreach (var item in elevated)
                {
                    item.Fix = new FixProgress(FixStage.CantFix, $"Can't fix: {MachineSetting.OnlyItsOwnYes}");
                }

                Message = note;
            });
        }

        List<(ItemViewModel Item, string Why)> cant = named ? [.. items.Where(i => !Takes(i) && !already.Contains(i)).Select(i => (i, WhyNot(i)))] : [];
        if (cant.Count > 0)
        {
            _ui.Post(() =>
            {
                foreach (var (item, why) in cant)
                {
                    item.Fix = new FixProgress(FixStage.CantFix, why);
                }

                Message = cant.Count == 1 ? cant[0].Why : $"{cant.Count} items can't be fixed; each says why.";
            });
        }
        else if (wanted.Count == 0 && leftOut is null)
        {
            _ui.Post(() => Message = already.Count > 0
                ? $"{Names(already)} {(already.Count == 1 ? "is" : "are")} already being fixed."
                : "Nothing to fix there.");
        }

        return wanted;
    }

    /// <summary>Say why <paramref name="item"/> can't be fixed now, on it and in the message line.</summary>
    public void CantFix(ItemViewModel item, string why) => _ui.Post(() =>
    {
        item.Fix = new FixProgress(FixStage.CantFix, why);
        Message = why;
    });

    /// <summary>A built-in administrator setting on this machine (<see cref="MachineSetting"/>): only its own yes sets it.</summary>
    public bool NeedsAdministrator(ItemViewModel item) => MachineSetting.Matches(item.Item.Item, Os);

    private const string InPlace = "Nothing to fix: it's in place.";

    // A setting whose check passes and that has its own script, which chezmoi may still have waiting to run here.
    private static bool InPlaceWithAScript(ItemViewModel item) =>
        item is { IsFixable: false, Group: DisplayGroup.Ok, Kind: ItemKind.Setting, Result: not null, Item.Item.Apply.Length: > 0 };

    // Why f can't help an item that isn't drifted or missing.
    private static string WhyNot(ItemViewModel item) => item switch
    {
        { Result: null, IsBusy: true } => "It's still being checked; fix it once the check says what's wrong.",
        { Result: null } => "It hasn't been checked yet; r checks it.",
        { Group: DisplayGroup.Ok } => InPlace,
        { Result.State: ItemState.CantCheckHere } => $"Can't fix it: it can't be checked here. {item.Summary}",
        { Result.State: ItemState.CheckFailed } => $"Can't fix it: its check gave no answer, so nothing says what's wrong. {item.Summary} r checks it again.",
        { Item.ByHand: not null, Result.State: ItemState.Manual } => "Windows lets only you change this: press Enter, then o, to open Settings.",
        { IsTickable: true } => "Nothing to fix: only a person can do this. ␣ ticks it once it's done.",
        _ => $"Nothing to fix here: only a person can do this. {item.Summary}",
    };

    // One fix at a time, in the order asked for, its plan, chezmoi apply and the check after it all in its turn: a
    // running chezmoi apply holds chezmoi's state locked, and a second chezmoi that reads it (planning does) gives up
    // after a second ("timeout obtaining persistent state lock"). The next plan sees what the last fix did, too.
    // Whatever happens, no item it took on is left spinning.
    /// <param name="inTurn">False for work that runs no chezmoi (an administrator setting's reg.exe): it doesn't wait.</param>
    private async Task QueueAsync(IReadOnlyList<ItemViewModel> items, FixStage? first, Func<Task> work, bool inTurn = true)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ahead = Task.CompletedTask;
        lock (_fixGate)
        {
            if (inTurn)
            {
                ahead = _fixTail;
                _fixTail = done.Task;
            }

            _queued.UnionWith(items);
        }

        try
        {
            if (!ahead.IsCompleted)
            {
                Show(items, FixStage.Waiting);
                _ui.Post(() => Message = $"{Names(items)}: waiting for the fix that's running to finish.");
            }
            else if (first is { } stage)
            {
                Show(items, stage);
            }

            await ahead.ConfigureAwait(false);   // never faults: each turn ends in the finally below
            await work().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Stop(items, ex);
            throw;
        }
        finally
        {
            Stop(items, null);
            lock (_fixGate)
            {
                _queued.ExceptWith(items);
            }

            done.SetResult();
        }
    }

    /// <summary>Returns once no fix is planned, waiting or running: what the detail waits for before it works out what a
    /// fix would do, since that reads chezmoi's state too.</summary>
    internal async Task WhenFixesIdleAsync(CancellationToken ct)
    {
        while (true)
        {
            Task tail;
            lock (_fixGate)
            {
                tail = _fixTail;
            }

            if (tail.IsCompleted)
            {
                return;
            }

            await tail.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void Show(IReadOnlyList<ItemViewModel> items, FixStage stage) => _ui.Post(() =>
    {
        var text = stage == FixStage.Waiting ? "Waiting for another fix to finish; chezmoi runs one at a time." : "Working out what to run…";
        foreach (var item in items)
        {
            item.Fix = new FixProgress(stage, text);
        }
    });

    // An item still spinning when its turn ends stops: plainly when the plan left it out, as a failure after an exception.
    private void Stop(IReadOnlyList<ItemViewModel> items, Exception? ex) => _ui.Post(() =>
    {
        foreach (var item in items.Where(i => i.Fix is { IsActive: true }))
        {
            item.Fix = ex is null ? null : new FixProgress(FixStage.Failed, $"The fix stopped: {ToolText.Clean(ex.Message)}");
        }
    });

    // While the fix ran, the detail left out what a fix would do (it reads chezmoi's state); posted, so it comes after
    // the outcome.
    private void RefreshDetail(IReadOnlyList<ItemViewModel> items) => _ui.Post(() =>
    {
        if (SelectedItem is { } selected && items.Contains(selected))
        {
            _ = Detail.ShowAsync(selected);
        }
    });

    private string Running(DateTimeOffset since) => $"Fixing: chezmoi apply is running, {Took(_clock.GetUtcNow() - since)} so far.";

    private static string Took(TimeSpan span) =>
        span.TotalSeconds < 60 ? $"{Math.Max(0, (int)span.TotalSeconds)}s" : $"{(int)span.TotalMinutes}m {span.Seconds}s";

    private static string Names(IReadOnlyList<ItemViewModel> items) => items.Count switch
    {
        1 => items[0].Id,
        2 => $"{items[0].Id} and {items[1].Id}",
        var n => $"{n} items",
    };

    // ── Moving items between groups ──────────────────────────────────────────────────────────────────────

    private void Apply(ItemResult result)
    {
        var item = _byItem[result.Item];
        var from = item.Group;
        item.Result = result;
        var to = item.Group;
        var selected = ReferenceEquals(Selected, item);
        if (selected)
        {
            // A new result can change everything the detail shows: the facts, the fix, and the diff (gone, once
            // a fix has worked).
            _ = Detail.ShowAsync(item);
        }

        if (from == to)
        {
            return;
        }

        var was = selected ? IndexOf(Rows, item) : -1;

        if (from is { } old)
        {
            Groups.First(g => g.Group == old).Items.Remove(item);
        }

        if (to is { } now)
        {
            Groups.First(g => g.Group == now).Insert(item);
        }

        if (Options.GroupBy != GroupBy.State && to is not null)
        {
            var listed = ListGroupFor(item);
            listed.Items.Remove(item);   // its state decides its place
            listed.Insert(item);
        }

        SyncRows();
        if (selected && ListGroupOf(item) is { IsExpanded: true })
        {
            OnPropertyChanged(nameof(Selected));   // same item, new place: the view re-finds it
        }
        else if (selected)
        {
            // Fixed, it went into Ok, which is closed: the selection would vanish from the list. Select whatever
            // took its place instead, which is usually the next thing to fix.
            var rows = Rows;
            Choose(rows.Count == 0 ? null : rows[Math.Clamp(was, 0, rows.Count - 1)]);
        }
        else if (Selected is null || (_autoSelected && !ReferenceEquals(Selected, FirstRow())))
        {
            // A first run has no fleet file, so the list starts empty and nothing is selected; the first result
            // to arrive gives the screen a selected row (and the detail pane something to show), and it stays the
            // first row until the user moves.
            SelectFirst();
        }
    }

    /// <summary>Where the selection starts: the first item, not its group's header.</summary>
    private IStatusRow? FirstRow() => Rows.OfType<ItemViewModel>().FirstOrDefault() ?? Rows.FirstOrDefault();

    private GroupViewModel? StateGroupOf(IStatusRow? row) => row switch
    {
        GroupViewModel { Group: not null } group => group,
        ItemViewModel { Group: { } g } => Groups.First(x => x.Group == g),
        _ => null,
    };

    private GroupViewModel? ListGroupOf(IStatusRow? row) => row switch
    {
        GroupViewModel group => group,
        ItemViewModel { Group: not null } item when Options.GroupBy != GroupBy.State => ListGroupFor(item),
        _ => StateGroupOf(row),
    };

    // ── Grouping the list by kind, backend or stage ──────────────────────────────────────────────────────

    private readonly Dictionary<(GroupBy By, string Key), GroupViewModel> _otherGroups = [];
    private readonly List<(int Order, GroupViewModel Group)> _listed = [];

    /// <summary>The groups the Items pane shows, top to bottom.</summary>
    private IEnumerable<GroupViewModel> ListGroups =>
        Options.GroupBy == GroupBy.State ? Groups : _listed.Select(x => x.Group);

    // The group is kept when the grouping changes, so one the user closed stays closed if they come back to it.
    private GroupViewModel ListGroupFor(ItemViewModel item)
    {
        var (order, title, label) = Options.GroupBy switch
        {
            GroupBy.Kind => KindGroup(item.Kind),
            GroupBy.Stage => StageGroup(item.Stage),
            _ => BackendGroup(item.BackendName),
        };
        var key = (Options.GroupBy, title);
        if (!_otherGroups.TryGetValue(key, out var group))
        {
            _otherGroups[key] = group = new GroupViewModel(title, label, isExpanded: true);
        }

        if (!_listed.Exists(x => ReferenceEquals(x.Group, group)))
        {
            var at = _listed.FindIndex(x => x.Order > order || (x.Order == order && string.CompareOrdinal(x.Group.Title, title) > 0));
            _listed.Insert(at < 0 ? _listed.Count : at, (order, group));
        }

        return group;
    }

    private static (int Order, string Title, string Label) KindGroup(ItemKind kind) => kind switch
    {
        ItemKind.Dotfile => (0, "Dotfiles", "dotfiles"),
        ItemKind.Package => (1, "Packages", "packages"),
        ItemKind.Toolchain => (2, "Toolchains", "toolchains"),
        ItemKind.Setting => (3, "Settings", "settings"),
        ItemKind.Folder => (4, "Folders", "folders"),
        ItemKind.Font => (5, "Fonts", "fonts"),
        ItemKind.Manual => (6, "Manual", "manual"),
        _ => (7, "Wishes", "wishes"),
    };

    // Alphabetical, with the things only a person can do last, as Manual is on the state list.
    private static (int Order, string Title, string Label) BackendGroup(string backend) => backend switch
    {
        "" => (1, "other", "other"),
        "you" => (2, "you", "you"),
        _ => (0, backend, backend),
    };

    // In the order setup runs them, with everything it doesn't stage last.
    private static (int Order, string Title, string Label) StageGroup(int? stage) => stage is { } number
        ? (number, $"Stage {number}", $"stage {number}")
        : (int.MaxValue, "No stage", "items with no stage");

    private void Regroup()
    {
        foreach (var group in _otherGroups.Values)
        {
            group.Items.Clear();
        }

        _listed.Clear();
        if (Options.GroupBy != GroupBy.State)
        {
            foreach (var item in Items.Where(i => i.Group is not null))
            {
                ListGroupFor(item).Insert(item);
            }
        }

        SyncRows();
        if (_autoSelected)
        {
            SelectFirst();
        }
        else
        {
            KeepSelectionOnTheList();
            OnPropertyChanged(nameof(Selected));   // same row, new place: the view re-finds it
            OnPropertyChanged(nameof(SelectedListGroup));
        }
    }

    private static int IndexOf(IReadOnlyList<IStatusRow> rows, IStatusRow row)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    private string Ago(DateTimeOffset? at)
    {
        if (at is not { } then)
        {
            return "never";
        }

        var span = _clock.GetUtcNow() - then;
        return span.TotalSeconds < 60 ? $"{Math.Max(0, (int)span.TotalSeconds)}s ago"
            : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes}m ago"
            : span.TotalHours < 24 ? $"{(int)span.TotalHours}h ago"
            : $"{(int)span.TotalDays}d ago";
    }
}

/// <summary>How the status line's message reads: plain, or the outcome of a command (the terminal pane's) that went well
/// or failed.</summary>
public enum MessageTone
{
    Plain,
    Ok,
    Failed,
}
