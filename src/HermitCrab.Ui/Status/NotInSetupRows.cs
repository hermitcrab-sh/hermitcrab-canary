using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Status;

namespace HermitCrab.Ui.Status;

/// <summary>The end of the Items list: what's installed here but not in the setup, or what a person left out of that on
/// this machine. Not a state of the spec: its rows aren't items, so nothing that counts, fixes or records items sees
/// them.</summary>
public sealed partial class NotInSetupGroupViewModel : ObservableObject, IStatusRow
{
    internal NotInSetupGroupViewModel(bool leftOut)
    {
        IsLeftOut = leftOut;
        Rows.CollectionChanged += (_, _) => Changed();
    }

    /// <summary>The left-out group, rather than "not in setup".</summary>
    public bool IsLeftOut { get; }

    /// <summary>The header's words.</summary>
    public string Title => IsLeftOut ? "Left out here" : "Not in setup";

    /// <summary>The States pane's words.</summary>
    public string Label => IsLeftOut ? "left out" : "not in setup";

    /// <summary>+ for what could be added, − for what was left out.</summary>
    public string Glyph => IsLeftOut ? "−" : "+";

    /// <summary>Its packages, then a line for each tool that couldn't say and anything else worth a line.</summary>
    public ObservableCollection<IStatusRow> Rows { get; } = [];

    /// <summary>How many packages, not counting the lines about them.</summary>
    public int Count => Rows.Count(r => r is NotInSetupItemViewModel);

    /// <summary>The package managers are being asked, or will be once the checks are done: the count isn't known yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header), nameof(CountText))]
    private bool _isLooking;

    /// <summary>A scan has finished at least once, so the count means something.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header), nameof(CountText))]
    private bool _hasLooked;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The States pane's count: <c>…</c> until the first scan is in.</summary>
    public string CountText => HasLooked ? Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "…";

    /// <summary>The list's <c>/</c> filter, which <see cref="StatusViewModel"/> keeps here so the header can count
    /// what it leaves.</summary>
    public ItemFilter Filter
    {
        get => _filter;
        internal set
        {
            if (SetProperty(ref _filter, value))
            {
                OnPropertyChanged(nameof(Header));
            }
        }
    }

    private ItemFilter _filter = ItemFilter.None;

    /// <summary><c>Not in setup (12)</c>, <c>Not in setup (12, looking again…)</c>, <c>Not in setup (looking…)</c>; with
    /// a filter, how many it leaves of them, as the state groups say it: <c>Not in setup (1 of 12)</c>.</summary>
    public string Header => (HasLooked, IsLooking) switch
    {
        (false, _) => $"{Title} (looking…)",
        (true, true) => $"{Title} ({Counted}, looking again…)",
        _ => $"{Title} ({Counted})",
    };

    private string Counted => Filter.IsEmpty ? $"{Count}" : $"{Rows.OfType<NotInSetupItemViewModel>().Count(i => NotInSetupWords.Matches(Filter, i))} of {Count}";

    /// <summary>What the detail says about the group: what it is, and what's beside it.</summary>
    [ObservableProperty]
    private string _hint = "";

    private void Changed()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Header));
    }
}

/// <summary>One package installed here that isn't in the setup.</summary>
public sealed partial class NotInSetupItemViewModel(UnlistedPackage package, bool leftOut) : ObservableObject, IStatusRow
{
    public UnlistedPackage Package { get; } = package;

    /// <summary>Left out on this machine, so in the left-out group.</summary>
    public bool IsLeftOut { get; } = leftOut;

    public string Id => Package.Id;

    /// <summary>The kind column: <c>formula</c>, <c>cask</c>, <c>winget</c> (or <c>msstore</c>), <c>mise</c>.</summary>
    public string KindLabel => Package.Package.Ref.KindLabel;

    /// <summary>The source column, as an item's: <c>brew</c>, <c>winget</c>, <c>mise</c>.</summary>
    public string BackendLabel => Package.Package.Ref.Backend.ToString().ToLowerInvariant();

    public string Glyph => IsLeftOut ? "−" : "+";

    /// <summary>Which tool installed it, as a sentence names it: <c>Homebrew formula</c>, <c>WinGet</c>, <c>mise</c>.</summary>
    public string InstalledBy => Package.Package.Ref.SourceLabel;

    public string? Version => Package.Package.Version;

    /// <summary>Its homepage, when the tool's own output named one; nothing is looked up for it.</summary>
    public string? Homepage => Package.Package.Homepage;

    /// <summary>A cask's own name, when it isn't just its token.</summary>
    public string? Name => Package.Package.Name is { } name && !name.Equals(Id, StringComparison.OrdinalIgnoreCase) ? name : null;

    public string Summary => IsLeftOut
        ? "Not in the setup, and left out on this machine."
        : "Installed here, but not in the setup: nothing would install it on a new machine.";

    /// <summary>The detail's lines, key and value, as an item's facts.</summary>
    public IReadOnlyList<NotInSetupFact> Facts =>
    [
        new("installed by", InstalledBy),
        .. Version is { } v ? [new NotInSetupFact("version", v)] : Array.Empty<NotInSetupFact>(),
        .. Name is { } n ? [new NotInSetupFact("name", n)] : Array.Empty<NotInSetupFact>(),
        .. Homepage is { } h ? [new NotInSetupFact("homepage", h)] : Array.Empty<NotInSetupFact>(),
        new("setup", IsLeftOut ? "not in it; left out on this machine" : "not in it"),
    ];

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>A line of the group that isn't a package: a tool that couldn't say what's installed, the programs WinGet
/// can't install again, or that everything installed is in the setup.</summary>
/// <param name="Text">The line.</param>
/// <param name="IsProblem">A tool failed, rather than something to know.</param>
public sealed partial class NotInSetupNoteViewModel(string text, bool isProblem = false) : ObservableObject, IStatusRow
{
    public string Text { get; } = text;

    public bool IsProblem { get; } = isProblem;

    public string Glyph => IsProblem ? "⊘" : "·";

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>One line of a "not in setup" package's detail.</summary>
public sealed record NotInSetupFact(string Key, string Value);

internal static class NotInSetupWords
{
    /// <summary>The filter's words for a package: its id, <c>kind:cask</c>, <c>backend:brew</c>, <c>state:not</c>.</summary>
    public static bool Matches(ItemFilter filter, NotInSetupItemViewModel item) =>
        filter.Matches(item.Id, item.KindLabel, item.BackendLabel, item.IsLeftOut ? "left out" : "not in setup");
}
