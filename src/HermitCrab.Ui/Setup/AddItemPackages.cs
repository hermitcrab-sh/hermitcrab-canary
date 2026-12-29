using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Setup;

/// <summary>The Add item screen's Package kind: a search across this machine's package managers, in place of the form
/// as the tweak picker is, then the form with what the picked package writes and where.</summary>
public sealed partial class AddItemViewModel
{
    private PackageSearch? _search;
    private IPackagePairs? _pairs;
    private CancellationTokenSource? _searching;
    private CancellationTokenSource? _pairing;
    private readonly Dictionary<string, SourceResult> _answers = [];

    /// <summary>How long typing has to pause before a search starts, so each key doesn't start one. Tests set it to zero.</summary>
    public TimeSpan SearchDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The search panel is showing in place of the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsForm))]
    private bool _isSearchingPackages;

    /// <summary>The list of packages to add in one go, showing in place of the form; null when it isn't open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsForm), nameof(IsListing))]
    private PackageListViewModel? _list;

    public bool IsListing => List is not null;

    // The box's title is the list's while it shows.
    partial void OnListChanged(PackageListViewModel? oldValue, PackageListViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnListPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnListPropertyChanged;
        }
    }

    private void OnListPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PackageListViewModel.Title))
        {
            OnPropertyChanged(nameof(Title));
        }
    }

    [ObservableProperty]
    private string _packageQuery = "";

    /// <summary>What the search found, each source's results together, in the order the sources are searched.</summary>
    public ObservableCollection<PackageHit> PackageResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedResult), nameof(SelectedDetails), nameof(SelectedTitle), nameof(SelectedDescription), nameof(SelectedNote),
        nameof(SelectedPage), nameof(SelectedLink), nameof(HasSelectedPage), nameof(SearchHint))]
    private PackageHit? _selectedResult;

    /// <summary>The keys are on the results rather than the query box: <c>⇥</c> moves between them. Letters then don't
    /// type, so <c>o</c> opens the highlighted result's page; any other letter goes back to the query and types.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchHint), nameof(PageKey), nameof(SelectedDetails))]
    private bool _resultsFocused;

    /// <summary>How opening a page went, shown on the hint line until the highlight or the query moves.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchHint))]
    private string? _pageMessage;

    /// <summary>One line on where each source stands: searching, how many it found, or why it found nothing.</summary>
    [ObservableProperty]
    private string _searchStatus = "";

    /// <summary>What a source had to say beside its results: a stale index, a missing tool, a failure.</summary>
    [ObservableProperty]
    private string? _searchNote;

    /// <summary>The package picked from the search, which ↵ on the form adds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackage), nameof(PackageSummary), nameof(PackageDescription), nameof(PackageWrites), nameof(ShowsVersion), nameof(ShowsStage),
        nameof(VersionLabel), nameof(ShowsPair), nameof(ShowsRecipe), nameof(Hint))]
    private PackageHit? _package;

    partial void OnPackageChanged(PackageHit? value) => _searchLead = null;

    /// <summary>The other OS's package for <see cref="Package"/> (<see cref="PairOffer"/>); null until the lookup
    /// answers, and when there's none. The form never waits for it: it shows when it arrives.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPair), nameof(PairHeading), nameof(PairDetail), nameof(PairReason), nameof(PairBlocked), nameof(PackageWrites), nameof(Hint), nameof(RecipeReason))]
    private PairOffer? _pair;

    /// <summary>The pair is added with the package. Off until the person turns it on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackageWrites), nameof(Hint), nameof(RecipeReason))]
    private bool _pairOn;

    /// <summary>Where <see cref="Package"/> can go: the shared file, then this machine's profile's and the repo's other
    /// profiles', or just the one.</summary>
    public ObservableCollection<AddItemOption> Destinations { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackageWrites), nameof(Hint), nameof(ShowsRecipe))]
    private AddItemOption? _destination;

    public bool IsPackage => Kind.Kind == ItemKind.Package;

    public bool HasPackage => Package is not null;

    public bool HasSelectedResult => SelectedResult is not null;

    /// <summary>The For row shows only when there's a choice.</summary>
    public bool ShowsDestinations => IsPackage && Destinations.Count > 1;

    /// <summary>The version box: a toolchain's, or a mise package's.</summary>
    public bool ShowsVersion => IsEditing ? EditShowsVersion : IsToolchain || IsPackage && Package?.Ref.Kind == PackageSourceKind.Mise;

    public string SearchSources => _search is null ? "" : string.Join(", ", _search.Sources.Select(s => s.Name));

    public string PackageSummary => Package is { } hit
        ? string.Join(" · ", new[] { PackageDetails.Named(hit), hit.Ref.SourceLabel, hit.Version, Popularity(hit.Installs), hit.State }.OfType<string>())
        : IsLookingForCounterpart && Original is { } original ? $"looking for {original.PlainName}'s {ThisOs} version…"
        : $"none yet: ↵ or / searches {SearchSourcesOrDefault}";

    public string? PackageDescription => Package?.Description;

    /// <summary>What ↵ will write, and where. With the pair on, both, each with the note and stage: the pair is the
    /// same app, and stage numbers order every OS's setup alike.</summary>
    public string? PackageWrites => LinkOnlyWrites ?? RememberOnlyWrites ?? (Package is { } hit && Destination?.Value is PackageDestination where
        ? (AddsPair && Pair is { } pair
            ? $"Writes {RepoActions.PackageEntry(hit.Ref, Version)} to {where.File} and {pair.Writes}{PairItemWrites(hit)}."
            : $"Writes {RepoActions.PackageEntry(hit.Ref, Version)} to {where.File}{(HasItemParts ? $", and its {ItemParts} to {SpecLoader.FileName}" : "")}.")
            + (where.ThisMachine ? "" : $" Nothing is installed here: it's for {where.Profile} machines.")
            + LinkWrites
        : null);

    private bool HasNote => Note.Trim().Length > 0;

    private bool HasItemParts => HasNote || HasStage || AddsRecipe;

    private string ItemParts => RepoActions.ItemParts(HasNote, HasStage, AddsRecipe);

    // With the pair on, its item gets the note and stage too, and the recipe when it's for the pair as well.
    private string PairItemWrites(PackageHit hit)
    {
        var shared = AddsRecipe && RecipeForPair;
        var each = HasNote || HasStage || shared ? $", each with the {RepoActions.ItemParts(HasNote, HasStage, shared)}" : "";
        var own = AddsRecipe && !shared ? $"{(each.Length > 0 ? "," : "")} with {hit.Id}'s recipe" : "";
        return each.Length + own.Length == 0 ? "" : $"{each}{own} in {SpecLoader.FileName}";
    }

    /// <summary>The pair's three lines show: a package is picked and its pair arrived.</summary>
    public bool ShowsPair => IsPackage && Package is not null && Pair is not null;

    /// <summary>The pair is turned on and can go in beside the package.</summary>
    private bool AddsPair => PairOn && Pair is { CanAdd: true };

    /// <summary><c>Also for Windows: Mozilla Firefox (Mozilla.Firefox) · WinGet · 128.0.3</c>.</summary>
    public string? PairHeading => Pair?.Heading;

    /// <summary>Its publisher and homepage.</summary>
    public string? PairDetail => Pair?.Detail;

    /// <summary>Why it's offered, or why it can't be turned on.</summary>
    public string? PairReason => Pair?.Reason;

    /// <summary>It can't go in beside the package (<see cref="PairOffer.Problem"/>), so it can't be turned on.</summary>
    public bool PairBlocked => Pair is { CanAdd: false };

    /// <summary>space or ←→ on the pair: turn it on or off. Nothing when it can't go in.</summary>
    public void TogglePair()
    {
        if (Pair is { CanAdd: true })
        {
            PairOn = !PairOn;
        }
    }

    /// <summary>The highlighted result in full, for the footer: the same view a list's choices have.</summary>
    public PackageDetails? SelectedDetails => SelectedResult is { } hit ? new PackageDetails(hit, _actions.TargetOs, PageKey) : null;

    /// <summary>The highlighted result's first footer line: its name, source, version and installs.</summary>
    public string? SelectedTitle => SelectedDetails?.Title;

    /// <summary>Its description, which the footer wraps to two lines.</summary>
    public string? SelectedDescription => SelectedDetails?.Description;

    /// <summary>What's worth knowing before picking it: deprecated, already listed, or why it can't be added.</summary>
    public string? SelectedNote => SelectedDetails?.Note;

    /// <summary>Its page (<see cref="RepoActions.PageFor"/>), which <c>o</c> opens; null when it has none.</summary>
    public string? SelectedPage => SelectedDetails?.Page;

    /// <summary>The page as the footer shows it, without its scheme: <c>formulae.brew.sh/formula/ripgrep</c>.</summary>
    public string? SelectedLink => SelectedDetails?.Link;

    public bool HasSelectedPage => SelectedPage is not null;

    /// <summary>The key that opens the page from where the keys are now.</summary>
    public string PageKey => ResultsFocused ? "o" : "^o";

    /// <summary>The search's hint line, or how opening a page went.</summary>
    public string SearchHint => PageMessage ?? string.Join(" · ", new[]
    {
        "↑↓ move",
        HasSelectedPage ? $"{PageKey} page" : null,
        ResultsFocused ? "⇥ query" : PackageResults.Count > 0 ? "⇥ results" : null,
        "↵ use this",
        CanMarkNone ? $"^n no {ThisOs} version" : null,
        "esc back",
    }.OfType<string>());

    /// <summary>Whether <paramref name="key"/> opens the highlighted result's page: <c>^o</c> anywhere, and <c>o</c> only
    /// while the results have the keys, since in the query box it's a letter to type.</summary>
    public bool TakesPageKey(KeyPress key) =>
        key is { Ctrl: true, Char: 'o' } || key is { Ctrl: false, Char: 'o' } && ResultsFocused;

    /// <summary>A key in the search that isn't a move or ↵/esc: ⇥ moves the keys between the query and the results, the
    /// page key opens the page, and anything that edits the query (a letter, ⌫, ⌦, ←→, Home, End) takes the keys back to
    /// the query box. Returns what it started, or null when the key is for the query box to take.</summary>
    public Task? SearchKey(KeyPress key)
    {
        if (key.Key == KeyName.Tab)
        {
            ToggleResultsFocus();
            return Task.CompletedTask;
        }

        if (TakesPageKey(key))
        {
            return OpenSelectedPageAsync();
        }

        if (key is { Ctrl: true, Char: 'n' })
        {
            return MarkNoneAsync();
        }

        if (key is { Char: not null, Ctrl: false } || key.Key is KeyName.Backspace or KeyName.Delete or KeyName.Left or KeyName.Right or KeyName.Home or KeyName.End)
        {
            ResultsFocused = false;
        }

        return null;
    }

    /// <summary>⇥ in the search: the keys move between the query box and the results (only when there are some).</summary>
    public void ToggleResultsFocus() => ResultsFocused = !ResultsFocused && PackageResults.Count > 0;

    /// <summary>Open the highlighted result's page, or say where it is over SSH. Nothing without a page.</summary>
    public async Task OpenSelectedPageAsync()
    {
        if (SelectedPage is { } url)
        {
            PageMessage = await _actions.OpenPageAsync(url);
        }
    }

    /// <summary><paramref name="text"/> in <paramref name="width"/> columns, its middle cut out for an ellipsis, so a
    /// link keeps its site and its last part.</summary>
    public static string TrimMiddle(string text, int width)
    {
        if (text.Length <= width)
        {
            return text;
        }

        if (width <= 1)
        {
            return width == 1 ? "…" : "";
        }

        var tail = (width - 1) / 2;
        return string.Concat(text.AsSpan(0, width - 1 - tail), "…", text.AsSpan(text.Length - tail));
    }

    partial void OnSelectedResultChanged(PackageHit? value) => PageMessage = null;

    private string SearchSourcesOrDefault => SearchSources is { Length: > 0 } names ? names : "this machine's package managers";

    /// <summary>Homebrew's installs in the last 30 days, compactly: "777 installs/30d", "1.5k", "65k", "1.2M"; null
    /// when the source has no count or nobody installed it.</summary>
    internal static string? Popularity(long? installs) => installs switch
    {
        null or <= 0 => null,
        1 => "1 install/30d",
        < 1_000 => $"{installs} installs/30d",
        < 10_000 => $"{Shorten(installs.Value / 1_000d)}k installs/30d",
        < 999_500 => $"{Math.Round(installs.Value / 1_000d, MidpointRounding.AwayFromZero):0}k installs/30d",
        < 9_950_000 => $"{Shorten(installs.Value / 1_000_000d)}M installs/30d",
        _ => $"{Math.Round(installs.Value / 1_000_000d, MidpointRounding.AwayFromZero):0}M installs/30d",
    };

    // One decimal, dropped when it's 0: 1.5, 2.
    private static string Shorten(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture);

    // A comma typed into the query starts a list of names rather than one search.
    partial void OnPackageQueryChanged(string value)
    {
        if (PackageList.IsList(value))
        {
            OpenList(value);
            return;
        }

        _ = SearchAsync(value);
    }

    /// <summary>Open the list of packages, starting from <paramref name="text"/>: what was pasted or typed into the
    /// search, or nothing. Its names are searched in the same sources as the search's.</summary>
    public void OpenList(string text = "")
    {
        StartSearch();
        Kind = Kinds.Single(k => k.Kind == ItemKind.Package);
        _searching?.Cancel();
        ResultsFocused = false;
        IsSearchingPackages = false;
        Problem = null;
        List?.Close();
        List = new PackageListViewModel(_actions, _search!, text.TrimStart(), summary => _finished(summary), () => List = null, _pairs)
        {
            FormUnused = [.. new[] { HasStage ? $"stage {Stage.Trim()}" : null, Note.Trim().Length > 0 ? "note" : null }.OfType<string>()],
        };
        if (PackageQuery.Length > 0)
        {
            PackageQuery = "";
        }
    }

    /// <summary>A paste with more than one name in it (<see cref="PackageList.IsList"/>) while the search has the keys:
    /// the list, from what was typed and the paste. False when it's a single name, for the query box to take.</summary>
    public bool PasteIntoSearch(string text)
    {
        if (!IsSearchingPackages || !PackageList.IsList(text))
        {
            return false;
        }

        OpenList(PackageQuery + text);
        return true;
    }

    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(PackageWrites));

    partial void OnPairChanged(PairOffer? value)
    {
        if (value is not { CanAdd: true })
        {
            PairOn = false;
            if (Focus == AddItemField.Pair)
            {
                Focus = AddItemField.Note;
            }
        }
    }

    /// <summary>Look for the picked package's pair, in the background: it shows when it answers, unless another package
    /// was picked by then. What can't be found or read is no pair, never a problem on the form.</summary>
    private void FindPair()
    {
        _pairing?.Cancel();
        _pairing = null;
        Pair = null;
        if (_pairs is not { } pairs || Package is not { } hit || Destination?.Value is not PackageDestination where)
        {
            return;
        }

        var mine = _pairing = new CancellationTokenSource();
        Pairing = ShowPairAsync(pairs, hit, where, mine.Token);
    }

    /// <summary>The last lookup <see cref="FindPair"/> started, or placing the pair again for a new For, for the tests to
    /// wait on.</summary>
    internal Task Pairing { get; private set; } = Task.CompletedTask;

    private async Task ShowPairAsync(IPackagePairs pairs, PackageHit hit, PackageDestination where, CancellationToken ct)
    {
        try
        {
            var offer = await PairOffer.FindAsync(_actions, pairs, hit, where, ct);
            // For may have changed while it looked.
            if (offer is not null && Destination?.Value is PackageDestination now && now != where)
            {
                offer = await offer.PlaceAsync(_actions, now, ct);
            }

            if (!ct.IsCancellationRequested && ReferenceEquals(Package, hit))
            {
                Pair = offer;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Another package was picked.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Reading where it would go failed: no pair, as when pairing finds none.
        }
    }

    // For changed: the pair goes in the same machines' file on its OS, and stays on only if it still can.
    private async Task PlacePairAsync()
    {
        if (Pair is not { } pair || Destination?.Value is not PackageDestination where)
        {
            return;
        }

        try
        {
            var placed = await pair.PlaceAsync(_actions, where);
            if (ReferenceEquals(Pair, pair))
            {
                Pair = placed;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Pair = null;
        }
    }

    partial void OnVersionChanged(string value) => OnPropertyChanged(nameof(PackageWrites));

    /// <summary>Open the search, starting it with <paramref name="typed"/> when a key opened it. The search's sources
    /// start getting ready (an index to load, what's installed) the first time.</summary>
    public void SearchPackages(string? typed = null)
    {
        StartSearch();
        Kind = Kinds.Single(k => k.Kind == ItemKind.Package);
        Problem = null;
        IsSearchingPackages = true;
        if (typed is not null)
        {
            PackageQuery += typed;
        }
        else if (PackageQuery.Length == 0 && Original is { } original)
        {
            PackageQuery = original.PlainName;
        }
        else if (PackageQuery.Length == 0)
        {
            SearchStatus = $"Type a name or what it does, or a list with commas: {SearchSourcesOrDefault} are searched.";
        }
    }

    // The search's sources start getting ready (an index to load, what's installed) the first time.
    private void StartSearch()
    {
        if (_search is null)
        {
            _search = _newSearch();
            _search.Warm();
            _pairs = _newPairs(_search);
            _ = _pairs?.WarmAsync();
            OnPropertyChanged(nameof(SearchSources));
            OnPropertyChanged(nameof(PackageSummary));
        }
    }

    /// <summary>esc in the search: back to the form. Opened for another OS's package with nothing picked yet, the person
    /// never saw the form, so esc closes the Add screen instead.</summary>
    public void CloseSearch()
    {
        _searching?.Cancel();
        ResultsFocused = false;
        IsSearchingPackages = false;
        if (Original is not null && Package is null)
        {
            Cancel();
        }
    }

    /// <summary>↑↓ and PgUp/PgDn on the results.</summary>
    public void MoveResult(int delta)
    {
        if (PackageResults.Count > 0)
        {
            var at = SelectedResult is null ? -1 : PackageResults.IndexOf(SelectedResult);
            SelectedResult = PackageResults[Math.Clamp(at + delta, 0, PackageResults.Count - 1)];
        }
    }

    /// <summary>↵ on the results: the highlighted one goes on the form with where it can be written. Nothing is
    /// written until the form's own ↵, so the file and the note can be chosen first.</summary>
    public Task UseResultAsync() => SelectedResult is { } hit ? UseAsync(hit) : Task.CompletedTask;

    // The package goes on the form. For an original (FindCounterpartAsync) it goes in this OS's file for the original's
    // machines, and there's no other OS's pair to offer: the original is that.
    private async Task UseAsync(PackageHit hit)
    {
        var destinations = await _actions.PackageDestinationsAsync(hit.Ref);
        Destinations.Clear();
        foreach (var where in destinations)
        {
            Destinations.Add(new AddItemOption(o => ReferenceEquals(o, Destination), o => Destination = o, DestinationLabel(where, destinations.Count), where));
        }

        // This machine's profile's file is where it goes unless the user says otherwise, as before other profiles were offered.
        Destination = Destinations.FirstOrDefault(d => d.Value is PackageDestination { Profile: not null, ThisMachine: true }) ?? Destinations[0];
        string? placing = null;
        if (Original is { } original)
        {
            (var forOriginal, placing) = RepoActions.CounterpartDestination(hit.Ref, original, destinations);
            Destination = Destinations.FirstOrDefault(d => Equals(d.Value, forOriginal)) ?? Destination;
        }

        Version = hit.Ref.Kind == PackageSourceKind.Mise ? "latest" : "";
        Package = hit;
        OfferRecipe(hit);
        Problem = placing ?? PackageProblem();
        IsSearchingPackages = false;
        OnPropertyChanged(nameof(ShowsDestinations));
        OnPropertyChanged(nameof(ShowsCounterpart));
        OnPropertyChanged(nameof(CounterpartFor));
        OnPropertyChanged(nameof(CounterpartDetail));
        OnPropertyChanged(nameof(CounterpartWhy));
        Focus = AddItemField.Note;
        if (Original is null)
        {
            FindPair();
        }
    }

    // "every machine (Brewfile)", "standard machines, like this one (Brewfile.standard)", "minimal-dev machines
    // (Brewfile.minimal-dev)"; just the file when it's the only choice.
    internal static string DestinationLabel(PackageDestination where, int count) => where.Profile is { } profile
        ? $"{profile} machines{(where.ThisMachine ? ", like this one" : "")} ({where.File})"
        : count > 1 ? $"every machine ({where.File})" : where.File;

    // What stops the package going where the For row says: listed there already (another profile's listing doesn't),
    // or a WinGet package the configuration can't take.
    // A listed package e found for another OS's isn't refused: ↵ links the two (LinksOnly), or remembers them when they
    // can't be linked (RemembersOnly).
    private string? PackageProblem() => Package is { } hit && Destination?.Value is PackageDestination where && !LinksOnly && !RemembersOnly
        ? _actions.AlreadyListed(hit, where) ?? RepoActions.WingetRefusal(hit.Ref)
        : null;

    partial void OnDestinationChanged(AddItemOption? value)
    {
        foreach (var destination in Destinations)
        {
            destination.Refresh();
        }

        if (Package is not null)
        {
            Problem = PackageProblem();
            Pairing = PlacePairAsync();
        }
    }

    private async Task<SetupResult?> AddPackageAsync(int? stage)
    {
        if (Package is not { } hit || Destination?.Value is not PackageDestination where)
        {
            SearchPackages();
            return null;
        }

        if (RemembersOnly && Original is { } known)
        {
            // Remembering is all this does, so not being able to is a failure, not a detail.
            var cache = _actions.CounterpartCache;
            return !await cache.SaveAsync([(known.Package, hit.Ref)])
                ? new SetupResult($"Couldn't remember it: {cache.CachePath} can't be written.")
                : new SetupResult(null, $"{_actions.AlreadyListed(hit, where)!.TrimEnd('.')}, and is remembered as {known.Entry}'s {ThisOs} version.");
        }

        var package = Addition(hit, where, stage) with { Recipe = RecipeForAdd };
        var result = AddsPair && Pair is { Destination: { } pairWhere } pair
            ? await _actions.AddPackagesAsync([package, new PackageAddition(pair.Hit, pairWhere) { Note = Note, Stage = stage, Recipe = RecipeForPairAdd }])
            : await _actions.AddPackagesAsync([package]);
        if (result.Ok && Original is { } original)
        {
            // What's next counts what's left without looking anything up.
            await _actions.CounterpartCache.SaveAsync([(original.Package, hit.Ref)]);
        }

        return result;
    }

    /// <summary>Search for <paramref name="query"/> once typing pauses, replacing what an earlier query found. Each
    /// source's results go up as they arrive; one that's missing or slow says so and holds up nothing.</summary>
    internal async Task SearchAsync(string query)
    {
        _searching?.Cancel();
        var mine = _searching = new CancellationTokenSource();
        _answers.Clear();
        PackageResults.Clear();
        SelectedResult = null;
        SearchNote = _searchLead;
        ResultsFocused = false;
        if (_search is not { } search)
        {
            return;
        }

        if (query.Trim().Length < PackageSearch.MinimumQuery)
        {
            SearchStatus = query.Trim().Length == 0 ? "" : $"Type at least {PackageSearch.MinimumQuery} letters.";
            return;
        }

        try
        {
            ShowStatus(search);
            if (SearchDelay > TimeSpan.Zero)
            {
                await Task.Delay(SearchDelay, mine.Token);
            }

            await foreach (var answer in search.SearchAsync(query, mine.Token))
            {
                _answers[answer.Source] = answer;
                Show(search);
            }
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            // A newer query took over.
        }
    }

    // Every source's results in the sources' order, so one arriving late doesn't reorder the others, with the highlight
    // kept on the same package.
    private void Show(PackageSearch search)
    {
        var selected = SelectedResult;
        PackageResults.Clear();
        foreach (var hit in search.Sources.SelectMany(s => _answers.GetValueOrDefault(s.Name)?.Hits ?? []))
        {
            PackageResults.Add(hit);
        }

        SelectedResult = PackageResults.FirstOrDefault(h => selected is not null && h.Ref == selected.Ref) ?? PackageResults.FirstOrDefault();
        OnPropertyChanged(nameof(SearchHint));
        ShowStatus(search);
        // Beside a lookup's note, a source that isn't here says nothing more: the status line says "mise: not here".
        var notes = search.Sources.Select(s => _answers.GetValueOrDefault(s.Name))
            .Where(a => _searchLead is null || a?.Outcome != SearchOutcome.Unavailable)
            .Select(a => a?.Message).Prepend(_searchLead).OfType<string>().ToList();
        SearchNote = notes.Count > 0 ? string.Join(" ", notes) : null;
    }

    private void ShowStatus(PackageSearch search) =>
        SearchStatus = string.Join(" · ", search.Sources.Select(s => _answers.GetValueOrDefault(s.Name) is { } answer
            ? answer.Outcome switch
            {
                SearchOutcome.Answered => $"{s.Name} {answer.Hits.Count}",
                SearchOutcome.Unavailable => $"{s.Name}: not here",
                SearchOutcome.TimedOut => $"{s.Name}: timed out",
                _ => $"{s.Name}: failed",
            }
            : $"{s.Name}…"));
}
