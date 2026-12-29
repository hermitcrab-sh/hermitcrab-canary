using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

/// <summary>Where a name of the list stands in the review.</summary>
public enum PackageRowState
{
    /// <summary>Its search hasn't answered yet.</summary>
    Searching,

    /// <summary>Its search was stopped before it answered: ↵ searches again.</summary>
    NotSearched,

    /// <summary>It has a match that can be added.</summary>
    Ready,

    /// <summary>The search found something, but nothing it clearly means: the person picks.</summary>
    NeedsChoice,

    /// <summary>Its match is in the repo already.</summary>
    AlreadyListed,

    /// <summary>Its match can't be added (<see cref="RepoActions.PackageRefusal"/>), and <see cref="PackageListRow.Problem"/> says why.</summary>
    Refused,

    /// <summary>No source found anything by that name.</summary>
    NotFound,

    /// <summary>An earlier name of the list has the same match, which is added once.</summary>
    Duplicate,

    /// <summary>The person dropped it: x brings it back.</summary>
    Skipped,

    /// <summary>Another OS's package whose look couldn't finish (offline, or a source that failed), so finding nothing
    /// isn't proof there's nothing: never marked with the ones not found.</summary>
    CouldNotLook,

    /// <summary>Another OS's package to mark as having no version for this OS when the list is added: n takes it back.</summary>
    Marked,
}

/// <summary>One name of the list in the review: what it matched, and whether that's added.</summary>
public sealed partial class PackageListRow(string name) : ObservableObject
{
    /// <summary>The name searched for, as the list had it or as it was edited.</summary>
    public string Name { get; internal set; } = name;

    /// <summary>What the search found for <see cref="Name"/>; null while it's searching or when it was stopped.</summary>
    public PackageMatch? Match { get; internal set; }

    /// <summary>The package this name adds: the clear match, or the one the person chose; null while it needs a choice.</summary>
    public PackageHit? Main
    {
        get;
        internal set
        {
            if (!ReferenceEquals(field, value))
            {
                field = value;
                Pair = null;
                PairOn = false;
            }
        }
    }

    /// <summary>The same app's package for the other OS (WinGet's <c>Mozilla.Firefox</c> beside the cask
    /// <c>firefox</c>), once its lookup answers; null when there's none. A new <see cref="Main"/> drops it.</summary>
    public PairOffer? Pair { get; internal set; }

    /// <summary>The pair is added too. Off until the person turns it on.</summary>
    public bool PairOn { get; internal set; }

    /// <summary>The earlier name that adds this row's pair already (two names for one app on this OS, one app on the
    /// other), which writes it once; null when this row writes its own.</summary>
    public string? PairWith { get; internal set; }

    /// <summary>
    /// What this name adds: <see cref="Main"/>, and its pair when that's on, can go in and no earlier name adds it;
    /// none while it needs a choice. Every package here is added, each to its own package manager's file.
    /// </summary>
    public IReadOnlyList<PackageHit> Packages => Main is not { } main ? [] : AddsPair && PairWith is null ? [main, Pair!.Hit] : [main];

    /// <summary>The pair is on and can go in beside the package.</summary>
    public bool AddsPair => PairOn && Pair is { CanAdd: true };

    /// <summary>A pair that p turns on or off.</summary>
    public bool OffersPair => Pair is { CanAdd: true };

    public bool Skipped { get; internal set; }

    public PackageRowState State { get; internal set; } = PackageRowState.Searching;

    /// <summary>Why it's refused or already listed, or which name it's the same as.</summary>
    public string? Problem { get; internal set; }

    /// <summary>The earlier name with the same match, for <see cref="PackageRowState.Duplicate"/>.</summary>
    internal string? SameAs { get; set; }

    public string MatchText => Packages.Count > 0 ? string.Join(" + ", Packages.Select(p => p.Id))
        : State switch
        {
            PackageRowState.Searching => "…",
            PackageRowState.NeedsChoice => $"{Match!.Candidates.Count} to choose from",
            _ => "—",
        };

    public string SourceText => string.Join(" + ", Packages.Select(p => p.Ref.SourceLabel));

    public string StateText => State switch
    {
        PackageRowState.Searching => "searching…",
        PackageRowState.NotSearched => "not searched",
        PackageRowState.Ready => AddsPair ? PairWith is { } with ? $"ready, pair with {with}" : "ready + pair" : OffersPair ? "ready, pair off" : "ready",
        PackageRowState.NeedsChoice => "needs a choice",
        PackageRowState.AlreadyListed => Links ? "already listed, links" : "already listed",
        PackageRowState.Refused => "refused",
        PackageRowState.NotFound => "not found",
        PackageRowState.Duplicate => $"same as {SameAs}",
        PackageRowState.CouldNotLook => "couldn't look",
        PackageRowState.Marked => "to mark",
        _ => "skipped",
    };

    public bool IsReady => State == PackageRowState.Ready;

    /// <summary>Shown as a problem: refused, or nothing found.</summary>
    public bool IsTrouble => State is PackageRowState.Refused or PackageRowState.NotFound or PackageRowState.CouldNotLook;

    /// <summary>Waiting on the person: a match to choose, or a search to run again.</summary>
    public bool IsOpen => State is PackageRowState.NeedsChoice or PackageRowState.NotSearched;

    internal void Changed() => OnPropertyChanged(string.Empty);
}

/// <summary>
/// The Add item screen's list of packages: names typed or pasted (<c>chrome, vscode, ripgrep, node</c>), each searched
/// in this machine's package managers, then one review of every name with its match, source and state, one choice of
/// who they're for, and one add for all the ready ones. Only a clear match (<see cref="PackageMatcher.ClearMatch"/>)
/// is picked without asking; the rest wait for a choice, and anything that isn't ready is left out, never guessed.
/// </summary>
public sealed partial class PackageListViewModel : ObservableObject
{
    private readonly RepoActions _actions;
    private readonly PackageSearch _search;
    private readonly Action<string> _added;
    private readonly Action _back;
    private readonly Dictionary<PackageBackend, IReadOnlyList<PackageDestination>> _destinations = [];
    private CancellationTokenSource? _searching;
    private int _searched;

    /// <param name="actions">What writes the packages.</param>
    /// <param name="search">The Add screen's search, already warming.</param>
    /// <param name="text">What's in the list to start with: what was typed or pasted into the search.</param>
    /// <param name="added">They were added; takes what to tell the user.</param>
    /// <param name="back">esc from the list: back to the form.</param>
    /// <param name="pairs">What finds each package's other OS's package; none are offered without it.</param>
    public PackageListViewModel(RepoActions actions, PackageSearch search, string text, Action<string> added, Action back, IPackagePairs? pairs = null)
    {
        _actions = actions;
        _search = search;
        _added = added;
        _back = back;
        _pairs = pairs;
        _text = text;
    }

    private readonly IPackagePairs? _pairs;
    private readonly CancellationTokenSource _pairing = new();
    private readonly List<Task> _lookups = [];

    /// <summary>Every pair lookup started so far, for the tests to wait on.</summary>
    internal Task PairsFound => Task.WhenAll(_lookups);

    /// <summary>What was typed on the form that a list doesn't take, such as <c>stage 10</c> or <c>note</c>: a list
    /// has no stage or note of its own, so they're said to be left out rather than applied to every package or lost
    /// without a word. They stay on the form for esc to go back to.</summary>
    public IReadOnlyList<string> FormUnused { get; init; } = [];

    /// <summary>The line that says so, or null when the form had nothing a list leaves out.</summary>
    public string? Unused => FormUnused.Count == 0 ? null
        : $"The form's {string.Join(" and ", FormUnused)} {(FormUnused.Count == 1 ? "isn't" : "aren't")} used for a list: esc goes back to the form, where {(FormUnused.Count == 1 ? "it's" : "they're")} kept.";

    /// <summary>The names, as typed or pasted: commas or line breaks between them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameCount))]
    private string _text;

    /// <summary>The review is showing, in place of the list's text.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(Title), nameof(Hint))]
    private bool _isReviewing;

    /// <summary>The highlighted row's matches are showing, to choose from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsRows), nameof(Hint), nameof(ChoiceTitle), nameof(ChoiceDetails), nameof(ShowsRowDetails))]
    private bool _isChoosing;

    /// <summary>The highlighted row's name is being edited.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(ShowsRowDetails))]
    private bool _isRenaming;

    [ObservableProperty]
    private string _renameText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTitle), nameof(SelectedDetail), nameof(SelectedPair), nameof(SelectedPairDetail), nameof(SelectedPairReason), nameof(SelectedPairBlocked))]
    private PackageListRow? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoiceDetails), nameof(Hint))]
    private PackageHit? _selectedChoice;

    /// <summary>How opening a choice's page went, shown on the hint line until the highlight moves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private string? _pageMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint))]
    private bool _isSearching;

    [ObservableProperty]
    private string _progress = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Writes))]
    private AddItemOption? _destination;

    public ObservableCollection<PackageListRow> Rows { get; } = [];

    /// <summary>The highlighted row's matches, when <see cref="IsChoosing"/>.</summary>
    public ObservableCollection<PackageHit> Choices { get; } = [];

    /// <summary>Who the packages are for: the choices the single package's For row has, for this OS's package manager.
    /// mise's config has no profile files, so its packages are every machine's whichever is chosen.</summary>
    public ObservableCollection<AddItemOption> Destinations { get; } = [];

    public bool IsEditing => !IsReviewing;

    public bool ShowsRows => !IsChoosing;

    /// <summary>Under the rows, the highlighted row's match and why it stands where it does; while choosing, the
    /// highlighted choice in full (<see cref="ChoiceDetails"/>) instead, and while renaming, the name's box.</summary>
    public bool ShowsRowDetails => !IsChoosing && !IsRenaming;

    /// <summary>The highlighted choice in full, as the package search's footer shows its highlighted result.</summary>
    public PackageDetails? ChoiceDetails => IsChoosing && SelectedChoice is { } hit ? new PackageDetails(hit, _actions.TargetOs, "^o") : null;

    public bool ShowsHint => !IsBusy && Problem is null;

    /// <summary>The For row: not for another OS's packages, whose counterparts go in the same machines' file each.</summary>
    public bool ShowsDestinations => !IsCounterparts && Destinations.Count > 1;

    public string Title => IsCounterparts ? CounterpartTitle : IsReviewing ? "Add packages from a list" : "List the packages to add";

    public string ChoiceTitle => SelectedRow is { } row ? $"What \"{row.Name}\" means: ↵ picks one" : "";

    /// <summary>How many names the text has now, as the list's status line says it.</summary>
    public string NameCount => PackageList.Parse(Text).Count switch
    {
        0 => "Type or paste names: chrome, vscode, ripgrep, node",
        1 => "1 name",
        > PackageList.MaxNames => $"{PackageList.MaxNames}+ names: only the first {PackageList.MaxNames} are searched",
        var n => $"{n} names",
    };

    public string Hint => IsRenaming ? "↵ search again · esc keep the name"
        : IsChoosing ? PageMessage ?? (ChoiceDetails?.HasPage == true ? "↑↓ move · ^o page · ↵ use this · esc back" : "↑↓ move · ↵ use this · esc back")
        : IsReviewing ? ReviewHint
        : "⇥ find these · ↵ new line · esc back";

    private int ReadyCount => Rows.Count(r => r.IsReady);

    // With pairs to turn on the keys take two lines, broken between the rows' keys and the rest, never inside one.
    private string ReviewHint
    {
        get
        {
            if (IsCounterparts)
            {
                return CounterpartHint;
            }

            var pairs = Rows.Any(r => r.OffersPair);
            var rows = string.Join(" · ", new[] { "↑↓ move", "↵ choose", "e edit", "x skip", pairs ? "p pair · P all pairs" : null }.OfType<string>());
            var rest = string.Join(" · ", new[] { ShowsDestinations ? "←→ for" : null, $"a add {ReadyCount}", IsSearching ? "esc stop" : "esc back" }.OfType<string>());
            return pairs ? $"{rows}\n{rest}" : $"{rows} · {rest}";
        }
    }

    /// <summary>What a, add, will write and leave out.</summary>
    public string Writes
    {
        get
        {
            var ready = Rows.Where(r => r.IsReady).SelectMany(r => r.Packages.Select(p => (Package: p, Row: r))).ToList();
            var files = ready.Select(x => DestinationFor(x.Row, x.Package).File).Distinct().ToList();
            var left = Rows.Count(r => !r.IsReady && r.State is not (PackageRowState.Skipped or PackageRowState.Duplicate or PackageRowState.AlreadyListed or PackageRowState.Marked));
            var marks = Rows.Count(r => r.State == PackageRowState.Marked);
            var links = Rows.Count(r => r.Links);
            var remembers = Rows.Count(r => r.Remembers);
            var adds = ready.Count == 0 ? null : $"Adds {(ready.Count == 1 ? "1 package" : $"{ready.Count} packages")} to {string.Join(" and ", files)}.";
            var parts = new[] { adds, marks == 0 ? null : $"Marks {marks} in {SpecLoader.FileName}.", links == 0 ? null : $"Links {links} the repo lists already.",
                remembers == 0 ? null : $"Remembers {remembers} the repo lists already." }.OfType<string>().ToList();
            var text = parts.Count == 0 ? "Nothing is ready to add yet." : string.Join(" ", parts);
            if (Profile is not null && ready.Any(x => x.Package.Ref.Backend == PackageBackend.Mise))
            {
                text += " mise's config is every machine's.";
            }

            return left == 0 ? text : $"{text} {left} more {(left == 1 ? "isn't" : "aren't")} ready.";
        }
    }

    /// <summary>The highlighted row's first footer line: its match in full, or why it isn't added.</summary>
    public string? SelectedTitle => SelectedRow switch
    {
        null => null,
        { Problem: { } problem } => problem,
        { Packages: [var hit, ..] } => string.Join(" · ", new[] { hit.Name.Equals(hit.Id, StringComparison.OrdinalIgnoreCase) ? hit.Id : $"{hit.Name} ({hit.Id})",
            hit.Ref.SourceLabel, hit.Version, AddItemViewModel.Popularity(hit.Installs), hit.State }.OfType<string>()),
        { State: PackageRowState.NeedsChoice } row => $"No clear match for \"{row.Name}\": ↵ shows what was found.",
        { State: PackageRowState.NotFound, Original: not null } row => $"Nothing called \"{row.Name}\" for {OsName}: e edits the name, n marks it.",
        { State: PackageRowState.NotFound } row => $"Nothing called \"{row.Name}\": e edits the name, x skips it.",
        { State: PackageRowState.CouldNotLook } row when row.Name.Trim().Length < PackageSearch.MinimumQuery
            => $"\"{row.Name}\" is too short to search for: n marks it by hand.",
        { State: PackageRowState.CouldNotLook } row => $"Couldn't look for {row.Label}'s {OsName} package: ↵ looks again, r all of them.",
        { State: PackageRowState.Marked } => $"Marked as having no {OsName} version when you add: n takes it back.",
        { State: PackageRowState.NotSearched } => "Not searched: ↵ searches for it.",
        { State: PackageRowState.Skipped } => "Skipped: x brings it back.",
        _ => null,
    };

    /// <summary>Its second line: the match's description, or what a source said.</summary>
    public string? SelectedDetail => SelectedRow is { } row
        ? string.Join("  ", new[] { LookReason(row), row.Main?.Description, row.Match?.Note }.OfType<string>()) is { Length: > 0 } detail ? detail : null
        : null;

    // Why a row couldn't be looked up, as the Add screen's note says it; not for a row with a message of its own (a name
    // too short to search for, a package manager that isn't here).
    private static string? LookReason(PackageListRow row) =>
        row is { State: PackageRowState.CouldNotLook, Problem: null, LookProblem: { } why } && row.Name.Trim().Length >= PackageSearch.MinimumQuery
            ? AddItemViewModel.Reason(why)
            : null;

    /// <summary>Its third line, when it has a pair: on or off, and the pair's name, id, source and version.</summary>
    public string? SelectedPair => SelectedRow is { Original: { } original } ? $"Beside {original.Entry} in {original.Where.File}, and linked to it"
        : SelectedRow?.Pair is { } pair ? $"{(SelectedRow.AddsPair ? "[x]" : "[ ]")} {pair.Heading}" : null;

    /// <summary>Its fourth: who publishes the pair, and its homepage; for another OS's package, why its match is it.</summary>
    public string? SelectedPairDetail => SelectedRow is { Original: not null } row ? row.Main is null ? null : row.Why ?? "picked by you"
        : SelectedRow?.Pair?.Detail;

    /// <summary>Its fifth: why the pair is offered, why it can't go in, or which earlier name writes it.</summary>
    public string? SelectedPairReason => SelectedRow is { Pair: { } pair } row
        ? row is { IsReady: true, AddsPair: true, PairWith: { } with } ? $"\"{with}\" adds {pair.Hit.Id} already; it's written once." : pair.Reason
        : null;

    /// <summary>The pair's reason is why it can't go in: shown as a warning.</summary>
    public bool SelectedPairBlocked => SelectedRow?.Pair is { CanAdd: false };

    private string? Profile => (Destination?.Value as PackageDestination)?.Profile;

    /// <summary>⇥ in the list: search for each of its names, at most <see cref="PackageMatcher.Parallel"/> at once, and
    /// show the review as they answer. A name the review had already keeps what it found and what was chosen.</summary>
    public async Task FindAsync()
    {
        var names = PackageList.Parse(Text).Take(PackageList.MaxNames).ToList();
        if (names.Count == 0)
        {
            return;
        }

        await LoadDestinationsAsync();
        var kept = Rows.Where(r => r.Match is not null).GroupBy(r => PackageList.Normalize(r.Name)).ToDictionary(g => g.Key, g => g.First());
        StopSearching();
        Rows.Clear();
        var searching = new List<(PackageListRow Row, string Name)>();
        foreach (var name in names)
        {
            if (kept.TryGetValue(PackageList.Normalize(name), out var row))
            {
                row.Name = name;
            }
            else
            {
                row = new PackageListRow(name);
                searching.Add((row, name));
            }

            Rows.Add(row);
        }

        SelectedRow = Rows[0];
        Problem = null;
        IsReviewing = true;
        Refresh();
        await SearchAsync(searching);
    }

    // The For choices, and every package manager's files, once: what a row's package goes in follows from them.
    private async Task LoadDestinationsAsync()
    {
        if (_destinations.Count > 0)
        {
            return;
        }

        foreach (var kind in new[] { PackageSourceKind.BrewFormula, PackageSourceKind.Winget, PackageSourceKind.Mise })
        {
            var probe = new PackageRef(kind, "probe");
            _destinations[probe.Backend] = await _actions.PackageDestinationsAsync(probe);
        }

        var native = _destinations[_actions.TargetOs == TargetOs.Windows ? PackageBackend.Winget : PackageBackend.Brew];
        foreach (var where in native)
        {
            Destinations.Add(new AddItemOption(o => ReferenceEquals(o, Destination), o => Destination = o, AddItemViewModel.DestinationLabel(where, native.Count), where));
        }

        // This machine's profile's file is where they go unless the person says otherwise, as for one package.
        Destination = Destinations.FirstOrDefault(d => d.Value is PackageDestination { Profile: not null, ThisMachine: true }) ?? Destinations.FirstOrDefault();
        OnPropertyChanged(nameof(ShowsDestinations));
    }

    private async Task SearchAsync(IReadOnlyList<(PackageListRow Row, string Name)> searching)
    {
        if (searching.Count == 0)
        {
            ShowProgress();
            return;
        }

        var mine = _searching = new CancellationTokenSource();
        IsSearching = true;
        _searched = 0;
        foreach (var (row, _) in searching)
        {
            row.Match = null;
            row.Main = null;
        }

        Refresh();
        ShowProgress(searching.Count);
        try
        {
            await foreach (var (index, match) in PackageMatcher.MatchAllAsync(_search, [.. searching.Select(s => s.Name)], mine.Token))
            {
                var row = searching[index].Row;
                _searched++;
                if (row.Name == match.Name && Rows.Contains(row))
                {
                    Found(row, match);
                }

                ShowProgress(searching.Count);
            }
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            // Stopped (esc), or a new list took over.
        }
        finally
        {
            if (ReferenceEquals(_searching, mine))
            {
                IsSearching = false;
                _searching = null;
                Refresh();
                ShowProgress();
            }
        }
    }

    // Another OS's package's name search picks nothing: only pairing's match is picked without asking.
    private void Found(PackageListRow row, PackageMatch match)
    {
        row.Match = match;
        Use(row, row.Original is null ? match.Clear : null);
    }

    // The row adds hit (or nothing yet), and its pair is looked for: a name that needs a choice gets one once it's made.
    private void Use(PackageListRow row, PackageHit? hit)
    {
        row.Main = hit;
        Refresh();
        if (hit is not null && row.Original is null && row.Pair is null && _pairs is { } pairs)
        {
            _lookups.Add(FindPairAsync(pairs, row, hit));
        }
    }

    private async Task FindPairAsync(IPackagePairs pairs, PackageListRow row, PackageHit hit)
    {
        try
        {
            var offer = await PairOffer.SuggestAsync(_actions, pairs, hit, _pairing.Token);
            if (offer is not null && ReferenceEquals(row.Main, hit) && Rows.Contains(row))
            {
                row.Pair = Place(row, offer);
                Refresh();
            }
        }
        catch (OperationCanceledException) when (_pairing.IsCancellationRequested)
        {
            // The Add screen closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Reading where it would go failed: no pair, as when pairing finds none.
        }
    }

    // The pair in its own package manager's file for the machines the For chosen gives its package.
    private PairOffer Place(PackageListRow row, PairOffer pair) =>
        pair.Place(_actions, DestinationFor(row.Main!), _destinations.GetValueOrDefault(pair.Hit.Ref.Backend) ?? []);

    /// <summary>p: add the highlighted row's pair too, or leave it out again.</summary>
    public void TogglePair()
    {
        if (SelectedRow is { OffersPair: true } row)
        {
            row.PairOn = !row.PairOn;
            Refresh();
        }
    }

    /// <summary>P: every pair shown on, or every one off when they all are already.</summary>
    public void ToggleAllPairs()
    {
        var offered = Rows.Where(r => r.OffersPair && r.State is not (PackageRowState.Skipped or PackageRowState.Duplicate)).ToList();
        var on = offered.Any(r => !r.PairOn);
        foreach (var row in offered)
        {
            row.PairOn = on;
        }

        Refresh();
    }

    /// <summary>esc while searching: stop the searches still going. The names they were for stay, not searched.</summary>
    public void StopSearching()
    {
        _searching?.Cancel();
        _searching = null;
        IsSearching = false;
    }

    // "Searching: 4 of 12 done · esc stops", then where the names stand.
    private void ShowProgress(int? total = null)
    {
        if (IsSearching && total is { } of)
        {
            Progress = $"Searching {(_search.Sources.Count == 0 ? "" : string.Join(", ", _search.Sources.Select(s => s.Name)) + " ")}for {of} {(of == 1 ? "name" : "names")}: {_searched} done.";
            return;
        }

        var counts = new (PackageRowState State, string Label)[]
        {
            (PackageRowState.Ready, "ready"), (PackageRowState.NeedsChoice, "need a choice"), (PackageRowState.AlreadyListed, "already listed"),
            (PackageRowState.Duplicate, "repeated"), (PackageRowState.Refused, "refused"), (PackageRowState.NotFound, "not found"),
            (PackageRowState.CouldNotLook, "couldn't look"), (PackageRowState.Marked, "to mark"),
            (PackageRowState.NotSearched, "not searched"), (PackageRowState.Skipped, "skipped"),
        }.Select(c => (c.State, c.Label, Count: Rows.Count(r => r.State == c.State))).Where(c => c.Count > 0)
            .Select(c => $"{c.Count} {(c is { State: PackageRowState.NeedsChoice, Count: 1 } ? "needs a choice" : c.Label)}");
        var noun = IsCounterparts ? Rows.Count == 1 ? "package" : "packages" : Rows.Count == 1 ? "name" : "names";
        Progress = $"{Rows.Count} {noun}: {string.Join(" · ", counts.Concat(LeftOutCounts))}";
    }

    /// <summary>Every row's state, from its match, who the packages are for, and the rows above it: a package two names
    /// match is added once, for the first. Only a repeated main package makes a row a repeat; a repeated pair is written
    /// with the first row that adds it, and the later row's own package still goes in.</summary>
    private void Refresh()
    {
        var first = new Dictionary<(PackageSourceKind, string), PackageListRow>();
        static (PackageSourceKind, string) Key(PackageHit package) => (package.Ref.Kind, package.Id.ToLowerInvariant());
        foreach (var row in Rows)
        {
            row.Problem = null;
            row.SameAs = null;
            row.PairWith = null;
            row.State = row.Skipped ? PackageRowState.Skipped
                : row.Marked ? PackageRowState.Marked
                : row.Match is null ? IsSearching ? PackageRowState.Searching : PackageRowState.NotSearched
                : row.Main is null ? row.Match.Candidates.Count > 0 ? PackageRowState.NeedsChoice
                    : row is { Original: not null, FoundNothing: false } ? PackageRowState.CouldNotLook : PackageRowState.NotFound
                : PackageRowState.Ready;
            if (row.State == PackageRowState.Ready)
            {
                if (first.GetValueOrDefault(Key(row.Main!)) is { } earlier)
                {
                    row.State = PackageRowState.Duplicate;
                    row.SameAs = earlier.Name;
                    row.Problem = $"\"{earlier.Name}\" matched {row.Main!.Id} already; it's added once.";
                }
                else
                {
                    first.TryAdd(Key(row.Main!), row);
                    if (row.AddsPair && first.GetValueOrDefault(Key(row.Pair!.Hit)) is { } adds)
                    {
                        row.PairWith = adds.Name;
                    }

                    var where = row.Packages.Select(p => (Package: p, Destination: DestinationFor(row, p))).ToList();
                    if (row.Original is { } original && Placement(original, row.Main!).Problem is { } unplaced)
                    {
                        row.State = PackageRowState.Refused;
                        row.Problem = unplaced;
                    }
                    else if (where.Select(w => _actions.AlreadyListed(w.Package, w.Destination)).OfType<string>().FirstOrDefault() is { } listed)
                    {
                        row.State = PackageRowState.AlreadyListed;
                        row.Problem = row.Links ? $"{listed.TrimEnd('.')}: a links it to {row.Original!.Entry}."
                            : row.Remembers ? $"{listed.TrimEnd('.')}: a remembers it as {row.Original!.Entry}'s {OsName} version."
                            : listed;
                    }
                    else if (where.Select(w => _actions.PackageRefusal(w.Package, w.Destination)).OfType<string>().FirstOrDefault() is { } refused)
                    {
                        row.State = PackageRowState.Refused;
                        row.Problem = refused;
                    }
                    else if (row.Packages is [_, var pair])
                    {
                        // Only a row that adds its pair writes it: one left out leaves it to the next row with it.
                        first.TryAdd(Key(pair), row);
                    }
                }
            }

            row.Changed();
        }

        OnPropertyChanged(nameof(Writes));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(SelectedDetail));
        OnPropertyChanged(nameof(SelectedPair));
        OnPropertyChanged(nameof(SelectedPairDetail));
        OnPropertyChanged(nameof(SelectedPairReason));
        OnPropertyChanged(nameof(SelectedPairBlocked));
        if (!IsSearching)
        {
            ShowProgress();
        }
    }

    /// <summary>The file <paramref name="package"/> goes in for the For chosen: that profile's, or the shared file when
    /// its package manager has no file for the profile (mise's config never has).</summary>
    internal PackageDestination DestinationFor(PackageHit package)
    {
        var options = _destinations.GetValueOrDefault(package.Ref.Backend) is { Count: > 0 } known ? known : [new PackageDestination(package.Ref.Backend.ToString(), null)];
        return options.FirstOrDefault(d => d.Profile == Profile) ?? options[0];
    }

    /// <summary>The file one of <paramref name="row"/>'s packages goes in: its pair's own (the same machines', never
    /// the shared file in place of a profile's), or <see cref="DestinationFor(PackageHit)"/>.</summary>
    private PackageDestination DestinationFor(PackageListRow row, PackageHit package) =>
        row.Original is { } original ? Placement(original, package).Destination ?? DestinationFor(package)
        : row.Pair is { Destination: { } pairs } pair && ReferenceEquals(package, pair.Hit) ? pairs : DestinationFor(package);

    partial void OnDestinationChanged(AddItemOption? value)
    {
        foreach (var destination in Destinations)
        {
            destination.Refresh();
        }

        // Each pair follows its package to the machines now chosen, and stays on only where it still can go in.
        foreach (var row in Rows.Where(r => r is { Pair: not null, Main: not null }))
        {
            row.Pair = Place(row, row.Pair!);
            row.PairOn &= row.OffersPair;
        }

        Refresh();
    }

    partial void OnSelectedRowChanged(PackageListRow? value) => Problem = null;

    /// <summary>↑↓ and PgUp/PgDn on the rows, or on the matches while choosing.</summary>
    public void Move(int delta)
    {
        if (IsChoosing)
        {
            if (Choices.Count > 0)
            {
                var at = SelectedChoice is null ? -1 : Choices.IndexOf(SelectedChoice);
                SelectedChoice = Choices[Math.Clamp(at + delta, 0, Choices.Count - 1)];
            }
        }
        else if (Rows.Count > 0)
        {
            var at = SelectedRow is null ? -1 : Rows.IndexOf(SelectedRow);
            SelectedRow = Rows[Math.Clamp(at + delta, 0, Rows.Count - 1)];
        }
    }

    /// <summary>←→ on the For choices.</summary>
    public void MoveDestination(int delta)
    {
        if (Destinations.Count > 1)
        {
            Destination = Destinations[Math.Clamp(Destinations.IndexOf(Destination!) + delta, 0, Destinations.Count - 1)];
        }
    }

    /// <summary>↵ on a row: what it found, to choose from; a name nothing was found for is edited instead, and one that
    /// wasn't searched is searched.</summary>
    public async Task ChooseAsync()
    {
        if (SelectedRow is not { } row)
        {
            return;
        }

        if (row.Match is null)
        {
            if (!IsSearching)
            {
                await SearchAsync([(row, row.Name)]);
            }

            return;
        }

        if (row.State == PackageRowState.CouldNotLook)
        {
            if (!IsSearching)
            {
                await LookAsync([row]);
            }

            return;
        }

        if (row.Match.Candidates.Count == 0)
        {
            Rename();
            return;
        }

        Choices.Clear();
        foreach (var hit in row.Match.Candidates)
        {
            Choices.Add(hit);
        }

        SelectedChoice = Choices.FirstOrDefault(c => row.Packages.Contains(c)) ?? Choices[0];
        IsChoosing = true;
    }

    /// <summary>↵ on a match: the row adds that one, even if it was skipped.</summary>
    public void UseChoice()
    {
        if (SelectedRow is { } row && SelectedChoice is { } hit)
        {
            row.Skipped = false;
            row.Marked = false;
            IsChoosing = false;
            Use(row, hit);
        }
    }

    public void CloseChoices() => IsChoosing = false;

    /// <summary>^o while choosing: open the highlighted choice's page, or say where it is over SSH.</summary>
    public async Task OpenChoicePageAsync()
    {
        if (ChoiceDetails?.Page is { } url)
        {
            PageMessage = await _actions.OpenPageAsync(url);
        }
    }

    partial void OnSelectedChoiceChanged(PackageHit? value) => PageMessage = null;

    // Opening the choices again starts from the hint, even on the choice that was highlighted when a page was opened.
    partial void OnIsChoosingChanged(bool value) => PageMessage = null;

    /// <summary>x: leave the highlighted name out, or bring it back.</summary>
    public void ToggleSkip()
    {
        if (SelectedRow is { } row)
        {
            row.Skipped = !row.Skipped;
            row.Marked = false;
            Refresh();
        }
    }

    /// <summary>e: edit the highlighted name.</summary>
    public void Rename()
    {
        if (SelectedRow is { } row)
        {
            RenameText = row.Name;
            IsRenaming = true;
        }
    }

    public void CancelRename() => IsRenaming = false;

    /// <summary>↵ on an edited name: search for it again, replacing what the old name found. It's searched as the list
    /// is, so esc stops it and the progress counts it; while other names are still searching, every name not yet
    /// answered starts again with it.</summary>
    public async Task RenameDoneAsync()
    {
        IsRenaming = false;
        if (SelectedRow is not { } row || PackageList.Clean(RenameText) is not { } name)
        {
            return;
        }

        row.Name = name;
        row.Skipped = false;
        row.Match = null;
        row.Main = null;
        var waiting = Rows.Where(r => r.Match is null && !r.Skipped).Select(r => (r, r.Name)).ToList();
        StopSearching();
        await SearchAsync(waiting);
    }

    /// <summary>esc on the review: stop the searches first, then back to the list's text, which is kept.</summary>
    public void Back()
    {
        if (IsSearching)
        {
            StopSearching();
            Refresh();
            return;
        }

        // Another OS's packages have no list to go back to: esc closes.
        if (IsReviewing && !IsCounterparts)
        {
            IsReviewing = false;
            return;
        }

        StopSearching();
        _back();
    }

    /// <summary>a: add every ready row's packages in one go (<see cref="RepoActions.AddPackagesAsync"/>), each to its
    /// package manager's file for the For chosen. Everything else is left out, and the summary says what was.</summary>
    public async Task AddAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsCounterparts)
        {
            await AddCounterpartsAsync();
            return;
        }

        var ready = Rows.Where(r => r.IsReady).ToList();
        if (ready.Count == 0)
        {
            Problem = Rows.Any(r => r.State == PackageRowState.NeedsChoice)
                ? "Nothing is ready to add: ↵ on a name that needs a choice shows what was found."
                : "Nothing is ready to add.";
            return;
        }

        // A row's pair is the same app as its package: the two are linked as they're added.
        var additions = ready.SelectMany(r => r.Packages.Select((p, i) => new PackageAddition(p, DestinationFor(r, p))
        {
            Counterpart = i > 0 && RepoActions.CanLink(p.Ref, r.Packages[0].Ref) ? r.Packages[0].Ref : null,
        })).ToList();
        Problem = null;
        IsBusy = true;
        try
        {
            var result = await _actions.AddPackagesAsync(additions);
            if (!result.Ok)
            {
                Problem = result.Problem;
                return;
            }

            // Named before the searches stop: one still going is left out as not searched, which it then is.
            var left = Rows.Where(r => r.State is PackageRowState.NeedsChoice or PackageRowState.NotFound or PackageRowState.NotSearched or PackageRowState.Refused
                    or PackageRowState.Searching)
                .Select(r => $"{r.Name} ({(r.State == PackageRowState.Searching ? "not searched" : r.StateText)})").ToList();
            StopSearching();
            var summary = left.Count == 0 ? result.Summary! : $"{result.Summary} Left out: {string.Join(", ", left)}.";
            _added(FormUnused.Count == 0 ? summary : $"{summary} The form's {string.Join(" and ", FormUnused)} {(FormUnused.Count == 1 ? "wasn't" : "weren't")} used.");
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

    /// <summary>The Add screen is closing: stop what's still searching.</summary>
    internal void Close()
    {
        StopSearching();
        _pairing.Cancel();
    }
}
