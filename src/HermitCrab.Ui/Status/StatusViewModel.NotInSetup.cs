using System.Collections.ObjectModel;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Status;

/// <summary>
/// "Not in setup": what's installed here that the spec doesn't have (<see cref="NotInSetup"/>), as a group at the end of
/// the Items list and a line in the States pane, with what a person left out on this machine after it. Its rows aren't
/// items: no count of a state, no tab badge, no fix, no exit code and no recorded result sees them. The package managers
/// are asked in the background once the checks are done (never before, so neither the first screen nor a check waits),
/// and again after <c>R</c>, a fix, or a check of a package or toolchain; a reload after an add, a removal or an
/// uninstall starts from the last answer (<see cref="EnableNotInSetup"/>) and asks again after its checks. Off until the
/// host turns it on.
/// </summary>
public sealed partial class StatusViewModel
{
    private Func<CancellationToken, Task<InstalledScanResult>>? _scanInstalled;
    private InstalledScanResult? _installed;
    private readonly Lock _scanGate = new();
    private Task _scanning = Task.CompletedTask;
    private bool _scanAgain;
    private readonly Dictionary<string, NotInSetupItemViewModel> _unlisted = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<IStatusRow> _stateLines = [];
    private ReadOnlyObservableCollection<IStatusRow>? _stateLinesView;

    /// <summary>The group of what's installed here but not in the setup; null while it's off.</summary>
    public NotInSetupGroupViewModel? NotInSetupGroup { get; private set; }

    /// <summary>The group of what a person left out on this machine; null while it's off. Listed only when it has something.</summary>
    public NotInSetupGroupViewModel? LeftOutGroup { get; private set; }

    /// <summary>The last comparison, for the views and the tests; null before the first answer.</summary>
    public NotInSetupResult? NotInSetupResult { get; private set; }

    /// <summary>What the package managers last said, for the host to start the next load from.</summary>
    public InstalledScanResult? InstalledScan => _installed;

    /// <summary>The scan that's running, or a finished one: what a test waits on.</summary>
    public Task NotInSetupLoading
    {
        get
        {
            lock (_scanGate)
            {
                return _scanning;
            }
        }
    }

    /// <summary>The States pane's lines: the five states, then "not in setup" and "left out" while that's on. One
    /// collection for the screen's life, as <see cref="Rows"/> is.</summary>
    public ReadOnlyObservableCollection<IStatusRow> StateLines
    {
        get
        {
            if (_stateLinesView is null)
            {
                foreach (var group in Groups)
                {
                    _stateLines.Add(group);
                }

                _stateLinesView = new ReadOnlyObservableCollection<IStatusRow>(_stateLines);
            }

            return _stateLinesView;
        }
    }

    /// <summary>The States pane's selection: the selected state's line, or "not in setup" (or "left out") for one of its
    /// rows. Choosing that line selects its group's header at the end of the list; one that isn't listed is refused.</summary>
    public IStatusRow? SelectedStateLine
    {
        get => Selected switch
        {
            NotInSetupGroupViewModel group => group,
            NotInSetupItemViewModel or NotInSetupNoteViewModel => NotInSetupGroupOf(Selected),
            _ => SelectedGroup,
        };
        set
        {
            switch (value)
            {
                case GroupViewModel group:
                    SelectedGroup = group;
                    break;
                case NotInSetupGroupViewModel group when Rows.Contains(group):
                    Selected = group;
                    break;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>The selected "not in setup" package, or null.</summary>
    public NotInSetupItemViewModel? SelectedNotInSetup => Selected as NotInSetupItemViewModel;

    /// <summary>Turn "not in setup" on: <paramref name="scan"/> asks this machine's package managers. With
    /// <paramref name="earlier"/> (the last load's answer) the list shows at once, as "looking again", until the next.</summary>
    public void EnableNotInSetup(Func<CancellationToken, Task<InstalledScanResult>> scan, InstalledScanResult? earlier = null)
    {
        _scanInstalled = scan;
        NotInSetupGroup = new NotInSetupGroupViewModel(leftOut: false) { IsLooking = true, Hint = WaitingHint, Filter = Filter };
        LeftOutGroup = new NotInSetupGroupViewModel(leftOut: true) { Filter = Filter };
        _ = StateLines;
        _stateLines.Add(NotInSetupGroup);
        _stateLines.Add(LeftOutGroup);
        OnPropertyChanged(nameof(NotInSetupGroup));
        OnPropertyChanged(nameof(LeftOutGroup));
        if (earlier is not null)
        {
            _installed = earlier;
            Show(earlier);
            NotInSetupGroup.IsLooking = true;
        }
        else
        {
            SyncRows();
        }
    }

    private const string WaitingHint = "What's installed here that the setup doesn't have. HermitCrab asks the package managers once the checks are done.";

    /// <summary>Ask the package managers again and show what isn't in the setup. A scan asked for while one runs makes that
    /// one go once more when it's done, rather than two at once. Never throws for a tool that fails: that's a line in the
    /// group.</summary>
    public Task RefreshNotInSetupAsync(CancellationToken ct = default)
    {
        if (_scanInstalled is null)
        {
            return Task.CompletedTask;
        }

        lock (_scanGate)
        {
            if (!_scanning.IsCompleted)
            {
                _scanAgain = true;
                return _scanning;
            }

            return _scanning = ScanAsync(_scanInstalled, ct);
        }
    }

    private async Task ScanAsync(Func<CancellationToken, Task<InstalledScanResult>> scan, CancellationToken ct)
    {
        await Task.Yield();   // never on the caller's time: a check's end, the first screen
        var finished = false;
        try
        {
            while (true)
            {
                lock (_scanGate)
                {
                    _scanAgain = false;
                }

                _ui.Post(() => NotInSetupGroup!.IsLooking = true);
                InstalledScanResult answer;
                try
                {
                    answer = await scan(ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    answer = new InstalledScanResult([new InstalledToolScan("HermitCrab", [], $"Couldn't ask what's installed: {ToolText.Clean(e.Message)}")]);
                }

                _installed = answer;
                _ui.Post(() => Show(answer));
                // Finished in the same lock a refresh looks in, so one asked for from here on starts a scan of its own
                // rather than leaving a flag nobody reads.
                lock (_scanGate)
                {
                    if (!_scanAgain)
                    {
                        finished = true;
                        _scanning = Task.CompletedTask;
                        _ui.Post(() => NotInSetupGroup!.IsLooking = false);
                        return;
                    }
                }
            }
        }
        finally
        {
            if (!finished)
            {
                lock (_scanGate)
                {
                    _scanning = Task.CompletedTask;
                }

                _ui.Post(() => NotInSetupGroup!.IsLooking = false);
            }
        }
    }

    /// <summary>After a check: a whole one (<c>R</c>, launch), or one of a package or toolchain (a fix's, <c>r</c>), can
    /// have found something installed or gone, so the list is asked for again, in the background.</summary>
    private void AfterCheckNotInSetup(IReadOnlyList<ItemViewModel>? which)
    {
        if (which is null || which.Any(i => i.Kind is ItemKind.Package or ItemKind.Toolchain))
        {
            _ = RefreshNotInSetupAsync();
        }
    }

    /// <summary>Leave <paramref name="item"/> out of "not in setup" on this machine (or bring it back), in the fleet file,
    /// which isn't committed here: it's saved with the repo.</summary>
    public async Task SetLeftOutAsync(NotInSetupItemViewModel item, bool leave)
    {
        await _workspace.SetLeftOutAsync(item.Package.Key, leave).ConfigureAwait(false);
        _ui.Post(() =>
        {
            if (_installed is { } installed)
            {
                Show(installed);
            }

            if (_unlisted.TryGetValue(item.Package.Key, out var moved) && Rows.Contains(moved))
            {
                Choose(moved);
            }

            var file = FleetFile.RepoPath(FleetFile.NormalizeHost(Host));
            Message = leave
                ? $"Left {item.Id} out on this machine, in {file}. Left out here lists it; ↵ there brings it back."
                : $"{item.Id} is back in Not in setup.";
        });
    }

    // Bring both groups up to date with the scan, keeping each package's row (and so the selection) where it can.
    private void Show(InstalledScanResult scan)
    {
        if (NotInSetupGroup is not { } unlisted || LeftOutGroup is not { } leftOut)
        {
            return;
        }

        var selected = _selected;
        var result = NotInSetup.Compare(scan, _workspace.AllItems, Os, Profile, _workspace.Context.Fleet.LeftOut);
        NotInSetupResult = result;
        var rows = new Dictionary<string, NotInSetupItemViewModel>(StringComparer.OrdinalIgnoreCase);
        NotInSetupItemViewModel Row(UnlistedPackage package, bool left) =>
            rows[package.Key] = _unlisted.TryGetValue(package.Key, out var row) && row.IsLeftOut == left && row.Version == package.Package.Version
                ? row
                : new NotInSetupItemViewModel(package, left);

        List<IStatusRow> notIn = [.. result.Unlisted.Select(p => Row(p, false))];
        notIn.AddRange(result.Problems.Select(p => new NotInSetupNoteViewModel(p, isProblem: true)));
        var uncounted = result.NotReinstallable ?? 0;
        if (uncounted > 0)
        {
            notIn.Add(new NotInSetupNoteViewModel($"{uncounted} program{(uncounted == 1 ? "" : "s")} on this PC that WinGet can't install again, so not listed."));
        }

        if (result.Unlisted.Count == 0 && result.Problems.Count == 0)
        {
            notIn.Add(new NotInSetupNoteViewModel(uncounted > 0 ? "Everything else installed here is in the setup." : "Everything installed here is in the setup."));
        }

        Replace(unlisted.Rows, notIn);
        Replace(leftOut.Rows, [.. result.LeftOut.Select(p => Row(p, true))]);
        _unlisted.Clear();
        foreach (var (key, row) in rows)
        {
            _unlisted[key] = row;
        }

        unlisted.HasLooked = true;
        leftOut.HasLooked = true;
        unlisted.Hint = Hint(result);
        leftOut.Hint = "Installed here and not in the setup, but left out on this machine, in its fleet file. ↵ on one brings it back.";
        OnPropertyChanged(nameof(NotInSetupResult));
        SyncRows();

        // A row the new answer dropped (uninstalled, or added to the spec) gives way to its group's header, or the one
        // that took its place in the other group, so the selection never sits on a row nobody can see.
        if (selected is NotInSetupItemViewModel or NotInSetupNoteViewModel && !Rows.Contains(selected))
        {
            var key = (selected as NotInSetupItemViewModel)?.Package.Key;
            Choose(key is not null && _unlisted.TryGetValue(key, out var same) && Rows.Contains(same) ? same
                : Rows.Contains(unlisted) ? unlisted
                : FirstRow());
        }

        OnPropertyChanged(nameof(SelectedStateLine));
    }

    private string Hint(NotInSetupResult result)
    {
        var tools = Os == TargetOs.Windows ? "WinGet and mise" : "Homebrew and mise";
        var lines = new List<string>
        {
            $"Installed here, as {tools} list it, but not in the setup, so a new machine wouldn't get them. Not a state of the spec: nothing here counts as drifted or missing.",
            "↵ on one adds it to the setup, leaves it out on this machine, opens its homepage or uninstalls it.",
        };
        if (result.OtherProfiles.Count > 0)
        {
            var shown = result.OtherProfiles.Take(5).Select(o => $"{o.Package.Id} ({o.Profiles})");
            lines.Add($"{result.OtherProfiles.Count} more installed here {(result.OtherProfiles.Count == 1 ? "is" : "are")} in the setup only for other profiles, so not listed: {string.Join(", ", shown)}{(result.OtherProfiles.Count > 5 ? ", …" : "")}.");
        }

        if (result.LeftOut.Count > 0)
        {
            lines.Add($"{result.LeftOut.Count} left out on this machine: under Left out here.");
        }

        return string.Join("\n", lines);
    }

    private static void Replace(ObservableCollection<IStatusRow> rows, List<IStatusRow> wanted)
    {
        if (rows.SequenceEqual(wanted, ReferenceEqualityComparer.Instance))
        {
            return;
        }

        rows.Clear();
        foreach (var row in wanted)
        {
            rows.Add(row);
        }
    }

    /// <summary>What the Items list shows after the state groups: each group, then its rows when it's open. "Left out
    /// here" only when something is; with a filter, only the packages it matches, and a group none match isn't shown.</summary>
    private IEnumerable<IStatusRow> NotInSetupRows()
    {
        foreach (var group in new[] { NotInSetupGroup, LeftOutGroup }.OfType<NotInSetupGroupViewModel>())
        {
            if (group.IsLeftOut && group.Count == 0)
            {
                continue;
            }

            IReadOnlyList<IStatusRow> rows = Filter.IsEmpty
                ? group.Rows
                : [.. group.Rows.OfType<NotInSetupItemViewModel>().Where(i => NotInSetupWords.Matches(Filter, i))];
            if (!Filter.IsEmpty && rows.Count == 0)
            {
                continue;
            }

            yield return group;
            if (group.IsExpanded)
            {
                foreach (var row in rows)
                {
                    yield return row;
                }
            }
        }
    }

    /// <summary><c>h</c> and <c>l</c> on the "not in setup" rows: fold its group, or open it. False when the selection
    /// isn't one of them.</summary>
    private bool FoldNotInSetup(bool open)
    {
        switch (Selected)
        {
            case NotInSetupGroupViewModel group:
                group.IsExpanded = open;
                SyncRows();
                return true;
            case NotInSetupItemViewModel or NotInSetupNoteViewModel when NotInSetupGroupOf(Selected) is { } group:
                if (!open)
                {
                    group.IsExpanded = false;
                    Choose(group);
                    SyncRows();
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>The group a "not in setup" row is in.</summary>
    public NotInSetupGroupViewModel? NotInSetupGroupOf(IStatusRow? row) =>
        new[] { NotInSetupGroup, LeftOutGroup }.OfType<NotInSetupGroupViewModel>().FirstOrDefault(g => ReferenceEquals(g, row) || row is not null && g.Rows.Contains(row));
}
