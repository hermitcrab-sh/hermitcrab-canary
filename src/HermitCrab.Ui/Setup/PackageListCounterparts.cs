using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Setup;

/// <summary>A row for another OS's package (<see cref="Original"/>): its name is the plain name searched for.</summary>
public sealed partial class PackageListRow
{
    /// <summary>The other OS's package this row finds this OS's for; null for a name of a typed list.</summary>
    public ForeignPackage? Original { get; internal init; }

    /// <summary>What the Name column shows: the other OS's package's id, or the name typed.</summary>
    public string Label => Original?.Item.Id ?? Name;

    /// <summary>Why pairing's match is it; null for one the person picked.</summary>
    public string? Why { get; internal set; }

    /// <summary>Pairing could look (false offline, or with a manifest it couldn't read): finding nothing then isn't
    /// proof there's nothing.</summary>
    public bool Looked { get; internal set; } = true;

    /// <summary>Why pairing couldn't look (<see cref="PairLookup.Problem"/>); null when it could, or didn't say.</summary>
    public string? LookProblem { get; internal set; }

    /// <summary>To be marked as having no version for this OS when the list is added (n).</summary>
    public bool Marked { get; internal set; }

    /// <summary>Already listed, and a links it to the original (<see cref="PackageAddition.Counterpart"/>): the repo has
    /// this OS's package, so the two show as one item without either being added again.</summary>
    internal bool Links => State == PackageRowState.AlreadyListed && Original is { } original && Main is { } main
        && RepoActions.CanLink(main.Ref, original.Package);

    /// <summary>Already listed, and a remembers it as the original's: the two can't be linked (an App Store app, a mise
    /// tool), so nothing in the repo changes.</summary>
    internal bool Remembers => State == PackageRowState.AlreadyListed && Original is { } original && Main is { } main
        && !RepoActions.CanLink(main.Ref, original.Package);

    /// <summary>Nothing picked, and both pairing and the name search looked everywhere and found nothing: what N marks.</summary>
    internal bool FoundNothing => Main is null && Looked && Match is { Candidates.Count: 0, Complete: true };
}

/// <summary>
/// The review for every one of the repo's packages for another OS (<see cref="RepoActions.ForeignPackages"/>): pairing
/// looks up this OS's package for each, and only what it's confident of is picked; the rest are searched for by their
/// plain names, with nothing picked, for the person to choose. A row can be left out (x), marked as having no version
/// for this OS (n), or every one nothing was found for marked at once (N); one that couldn't be looked up never is.
/// Nothing is written until a, which adds the ready ones and writes the marks together.
/// </summary>
public sealed partial class PackageListViewModel
{
    private string? _os;
    private int _skippedMarked;
    private int _alreadyThere;
    private int _looked;

    /// <summary>Where a look that couldn't look up some packages says why in full: the Log view's. Null writes it nowhere.</summary>
    public Action<string>? Log { get; init; }

    /// <summary>The review is of another OS's packages (<see cref="FindCounterpartsAsync"/>), not of a typed list.</summary>
    public bool IsCounterparts => _os is not null;

    private string OsName => _os ?? Counterparts.OsName(_actions.TargetOs);

    // "Find macOS packages for 12 WinGet packages".
    private string CounterpartTitle { get; set; } = "";

    private string CounterpartHint =>
        $"↑↓ move · ↵ choose · e edit · x skip · n no {OsName} version\n"
        + string.Join(" · ", new[] { "N mark all not found", CouldntLook.Count > 0 && !IsSearching ? "r look again" : null, AddKey, IsSearching ? "esc stop" : "esc close" }.OfType<string>());

    // The rows that couldn't be looked up, and aren't left out or marked: what r looks for again.
    private List<PackageListRow> CouldntLook => [.. Rows.Where(r => r.State == PackageRowState.CouldNotLook)];

    private string MarkCount => Rows.Count(r => r.State == PackageRowState.Marked) is var n and > 0 ? $", mark {n}" : "";

    private string LinkCount => LinkRows.Count is var n and > 0 ? $", link {n}" : "";

    // Remembering is named only when it's all a does, so the line fits with everything else on it.
    private string AddKey => ReadyCount == 0 && MarkCount.Length == 0 && LinkCount.Length == 0 && Rows.Count(r => r.Remembers) is var n and > 0
        ? $"a remember {n}"
        : $"a add {ReadyCount}{MarkCount}{LinkCount}";

    // The rows a links to their originals without adding anything: this OS's package is in the repo already.
    private List<PackageListRow> LinkRows => [.. Rows.Where(r => r.Links)];

    // Not rows: the packages left out before anything was looked up.
    private IEnumerable<string> LeftOutCounts => !IsCounterparts ? []
        : new[] { _skippedMarked > 0 ? $"{_skippedMarked} skipped as marked" : null, _alreadyThere > 0 ? $"{_alreadyThere} already there" : null }.OfType<string>();

    /// <summary>
    /// Open on every one of the repo's packages for another OS. A package marked as having no version for this OS (by
    /// a mark, or an <c>os</c> list written by hand) is left out and counted, with no lookup; so is one whose counterpart
    /// this machine found before (<see cref="CounterpartCache"/>) and the repo lists already. Then pairing looks up the
    /// rest, all at once, each row taking its answer as it comes; then the ones it didn't match are searched for by name.
    /// </summary>
    public async Task FindCounterpartsAsync()
    {
        _os = Counterparts.OsName(_actions.TargetOs);
        await LoadDestinationsAsync();
        var foreign = _actions.ForeignPackages;
        var open = foreign.Where(f => !Counterparts.IsMarked(f.Item, _actions.TargetOs)).ToList();
        _skippedMarked = foreign.Count - open.Count;
        _alreadyThere = 0;
        var known = open.Count == 0 ? new Dictionary<string, PackageRef>() : await _actions.CounterpartCache.LoadAsync();
        var rows = new List<PackageListRow>();
        foreach (var original in open)
        {
            if (known.GetValueOrDefault(original.Key) is { } counterpart && _actions.CounterpartListed(original, new PackageHit(counterpart, counterpart.Id)) is not null)
            {
                _alreadyThere++;
                continue;
            }

            rows.Add(new PackageListRow(original.PlainName) { Original = original });
        }

        var source = foreign.FirstOrDefault()?.Package.Backend == PackageBackend.Winget ? "WinGet" : "Homebrew";
        CounterpartTitle = $"Find {_os} packages for {foreign.Count} {source} {(foreign.Count == 1 ? "package" : "packages")}";
        OnPropertyChanged(nameof(Title));
        StopSearching();
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        SelectedRow = Rows.FirstOrDefault();
        Problem = null;
        IsReviewing = true;
        Refresh();
        if (Rows.Count == 0)
        {
            Progress = $"Nothing to look for: {string.Join(" · ", LeftOutCounts.DefaultIfEmpty("the repo has no other OS's packages"))}.";
            return;
        }

        await LookAsync(rows);
    }

    /// <summary>r: look again for every row that couldn't be looked up (↵ does one), as the first look did.</summary>
    public Task LookAgainAsync() => IsCounterparts && !IsSearching ? LookAsync(CouldntLook) : Task.CompletedTask;

    // Pairing, then the name search for what it didn't match; then the ones that couldn't be looked up go together at
    // the end, apart from the ones nothing was found for.
    private async Task LookAsync(IReadOnlyList<PackageListRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            (row.Match, row.Main, row.Why, row.Looked, row.LookProblem) = (null, null, null, true, null);
        }

        if (await LookUpAsync(rows) is false)
        {
            return;   // stopped
        }

        await SearchAsync([.. rows.Where(r => r.Match is null && !r.Skipped && !r.Marked && Rows.Contains(r)).Select(r => (r, r.Name))]);
        GroupCouldntLook();
    }

    private void GroupCouldntLook()
    {
        var selected = SelectedRow;
        foreach (var row in CouldntLook)
        {
            Rows.Move(Rows.IndexOf(row), Rows.Count - 1);
        }

        SelectedRow = selected;
    }

    // Pairing for every row at once (IPackagePairs.LookUpAllAsync), each row taking its answer as it comes. A match is
    // picked only when it installs here; anything else is left for the name search. False when esc stopped it.
    private async Task<bool> LookUpAsync(IReadOnlyList<PackageListRow> rows)
    {
        if (_pairs is not { } pairs)
        {
            return true;
        }

        var mine = _searching = new CancellationTokenSource();
        IsSearching = true;
        _looked = 0;
        Refresh();
        ShowLookUpProgress(rows.Count);
        // Offline every row fails for the same reason: the Log has each reason once per look, not once per row.
        var logged = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await foreach (var (index, lookup) in pairs.LookUpAllAsync([.. rows.Select(r => r.Original!.Package)], mine.Token))
            {
                var row = rows[index];
                _looked++;
                (row.Looked, row.LookProblem) = (lookup.Looked, lookup.Looked ? null : lookup.Problem);
                if (!lookup.Looked && (lookup.Detail ?? lookup.Problem) is { } detail && logged.Add(detail))
                {
                    Log?.Invoke($"Couldn't look up {OsName} packages: {detail}");
                }
                if (lookup.Pair is { } pair && _actions.OtherOs(pair.Package) is null && Rows.Contains(row) && row.Match is null)
                {
                    var hit = pair.ToHit();
                    row.Match = new PackageMatch(row.Name, [hit], hit);
                    row.Why = pair.Why;
                    row.Main = hit;
                    Refresh();
                }

                ShowLookUpProgress(rows.Count);
            }

            return true;
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_searching, mine))
            {
                IsSearching = false;
                _searching = null;
                Refresh();
            }
        }
    }

    private void ShowLookUpProgress(int total) =>
        Progress = $"Looking up {total} {(total == 1 ? "package's" : "packages'")} {OsName} {(total == 1 ? "version" : "versions")}: {_looked} done.";

    /// <summary>n: mark the highlighted row as having no version for this OS when the list is added, or take that back.</summary>
    public void ToggleMark()
    {
        if (IsCounterparts && SelectedRow is { State: not PackageRowState.AlreadyListed } row)
        {
            row.Marked = !row.Marked;
            row.Skipped = false;
            Refresh();
        }
    }

    /// <summary>N: mark every row nothing was found for, or take those marks back when they're all marked. A row that
    /// couldn't be looked up isn't one of them: offline, nothing found proves nothing.</summary>
    public void MarkAllNotFound()
    {
        if (!IsCounterparts)
        {
            return;
        }

        var notFound = Rows.Where(r => r is { Skipped: false, FoundNothing: true }).ToList();
        var mark = notFound.Any(r => !r.Marked);
        foreach (var row in notFound)
        {
            row.Marked = mark;
        }

        Refresh();
    }

    // a: the ready rows added and the marked ones marked, in one write (RepoActions.AddPackagesAsync), then what was
    // found kept for What's next and the next look.
    private async Task AddCounterpartsAsync()
    {
        var ready = Rows.Where(r => r.IsReady).ToList();
        var marks = Rows.Where(r => r.State == PackageRowState.Marked).Select(r => r.Original!).ToList();
        var links = LinkRows;
        var remembered = Rows.Count(r => r.Remembers);
        if (ready.Count == 0 && marks.Count == 0 && links.Count == 0 && remembered == 0)
        {
            Problem = Rows.Any(r => r.State == PackageRowState.NeedsChoice)
                ? "Nothing is ready to add: ↵ on a package that needs a choice shows what was found."
                : $"Nothing is ready to add or mark: n marks a package as having no {OsName} version.";
            return;
        }

        // Each found package is linked to its original, and one the repo lists already is only linked.
        var additions = ready.SelectMany(r => r.Packages.Select(p => new PackageAddition(p, DestinationFor(r, p)) { Counterpart = LinkTo(r, p) }))
            .Concat(links.Select(r => new PackageAddition(r.Main!, DestinationFor(r, r.Main!)) { Counterpart = r.Original!.Package }))
            .ToList();
        Problem = null;
        IsBusy = true;
        try
        {
            var report = CounterpartReport();
            var remembersOnly = additions.Count == 0 && marks.Count == 0;
            var result = remembersOnly
                ? new SetupResult(null, $"Remembered {remembered} the repo lists already.")
                : await _actions.AddPackagesAsync(additions, marks: marks);
            if (!result.Ok)
            {
                Problem = result.Problem;
                return;
            }

            var cache = _actions.CounterpartCache;
            var saved = await cache.SaveAsync(Rows
                .Where(r => r is { State: PackageRowState.Ready or PackageRowState.AlreadyListed, Main: not null, Original: not null })
                .Select(r => (r.Original!.Package, r.Main!.Ref)));
            var unsaved = saved || remembered == 0 ? null : $"Couldn't remember {remembered} the repo lists already: {cache.CachePath} can't be written.";
            if (remembersOnly && unsaved is not null)
            {
                Problem = unsaved;
                return;
            }

            StopSearching();
            _added(string.Join(" ", new[] { report, result.Summary, unsaved }.OfType<string>()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>How the look went, for the summary: "Of 12: 8 found, 2 to choose from, 1 not found, 1 couldn't look;
    /// 3 skipped as marked."</summary>
    internal string CounterpartReport()
    {
        int Count(params PackageRowState[] states) => Rows.Count(r => states.Contains(r.State));
        var found = Rows.Count(r => r.Main is not null && r.State is not PackageRowState.Marked);
        var notFound = Rows.Count(r => r.FoundNothing);
        var couldNot = Rows.Count(r => r is { Main: null, Match.Candidates.Count: 0, FoundNothing: false });
        var parts = new[]
        {
            $"{found} found",
            Count(PackageRowState.NeedsChoice) is var choose and > 0 ? $"{choose} to choose from" : null,
            $"{notFound} not found",
            couldNot > 0 ? $"{couldNot} couldn't look" : null,
            Count(PackageRowState.NotSearched, PackageRowState.Searching) is var unsearched and > 0 ? $"{unsearched} not searched" : null,
        }.OfType<string>();
        var left = LeftOutCounts.ToList();
        return $"Of {Rows.Count}: {string.Join(", ", parts)}{(left.Count == 0 ? "" : $"; {string.Join(", ", left)}")}.";
    }

    private static PackageRef? LinkTo(PackageListRow row, PackageHit package) =>
        row.Original is { } original && RepoActions.CanLink(package.Ref, original.Package) ? original.Package : null;

    // Where a counterpart goes: the original's machines' file for its package manager, or why it can't go there yet.
    private (PackageDestination? Destination, string? Problem) Placement(ForeignPackage original, PackageHit package) =>
        RepoActions.CounterpartDestination(package.Ref, original, _destinations.GetValueOrDefault(package.Ref.Backend) ?? []);
}
