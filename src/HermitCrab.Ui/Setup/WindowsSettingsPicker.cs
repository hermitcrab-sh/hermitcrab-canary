using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

public enum PickerFocus { Search, Settings, Categories }

public sealed record WindowsPreset(IReadOnlyList<string> Ids, IReadOnlyList<string> Notes, string Revision)
{
    internal static WindowsPreset From(WindowsSettingsData settings) =>
        new(settings.Recommended, WindowsRecommendations.ReviewNotes(settings), settings.Revision);
}

/// <summary>One registry or policy slot. A highlighted value is only a candidate until the row is checked.</summary>
public sealed partial class WindowsSettingRow : ObservableObject
{
    private readonly WindowsSettingsPicker _owner;
    private readonly string _keywords;
    private bool _checked;

    internal WindowsSettingRow(WindowsSettingsPicker owner, RepoActions actions, IReadOnlyList<Tweak> choices, IReadOnlyList<SpecItem> existing, Tweak? recommendation)
    {
        _owner = owner;
        Choices = choices;
        Recommendation = recommendation;
        var first = choices[0];
        Name = first.Title.Split(" · ", StringSplitOptions.None)[0];
        Category = WindowsSetting.Section(first, owner.Settings);
        _keywords = $"{Category} {WindowsSetting.Aliases(first, Category)} {WindowsSetting.Advice(first, owner.Settings)} {string.Join(" ", choices.Select(t => $"{t.Title} {t.Id} {t.Description} {t.Category}"))}";
        Entry = existing.FirstOrDefault();
        if (Entry is not null)
        {
            Saved = TweakCatalog.ForSetting(Entry, TargetOs.Windows, owner.Library) is { } pin ? WindowsSetting.Describe(pin, owner.Settings) : null;
            Shared = actions.SharedSetting(Entry);
            Locked = existing.Count != 1 || Saved is null || !actions.CanChangeSetting(Entry, Saved);
        }

        _candidate = choices.FirstOrDefault(t => t.Id == Saved?.Id) ?? first;
    }

    public string Name { get; }
    public string Category { get; }
    public IReadOnlyList<Tweak> Choices { get; }
    public Tweak? Recommendation { get; }
    public SpecItem? Entry { get; }
    public Tweak? Saved { get; }
    public bool Locked { get; }
    public bool Shared { get; }
    public bool IsConflict => Recommendation is not null && Entry is not null && Saved?.Id != Recommendation.Id;
    public bool NeedsAttention => Entry is not null && (Locked || !InPlace || IsConflict && _owner.IsPreset);
    public bool InPlace { get; private set; }
    public bool CanToggle => _owner.CanSave && !_owner.IsReview && !Locked && Candidate.Id != Saved?.Id;
    public string Scope => Entry is null ? _owner.Destination : Entry.Profiles.Count == 0 ? "All profiles" : string.Join(", ", Entry.Profiles);
    public string Desired => Saved is null ? Entry is null ? "—" : "Custom" : Value(Saved);
    public string Proposed => IsChecked ? Value(Candidate) : Desired;
    public string Status => Locked ? "Protected" : IsChecked ? Entry is null ? "Add" : "Change"
        : _owner.IsPreset && IsConflict ? "Keep" : Entry is null ? "" : InPlace ? "In sync" : "Check";
    public string Comparison => $"Profile ({Scope})  {Desired}{(Saved is null ? "" : $" @{Saved.Version}")}"
        + (IsChecked ? $"  →  {Value(Candidate)} @{Candidate.Version}" : "")
        + (_owner.IsPreset && Recommendation is { } pick ? $"   Recommended  {Value(pick)}" : "");
    public string Options => string.Join("  /  ", Choices.Select(t => t == Candidate ? $"[{Value(t)}]" : Value(t)));
    public string Advice => Shared ? $"Shared with other profiles ({Scope}). This review keeps the existing choice."
        : Locked ? $"Keep {Entry!.Id}. Review its custom commands, profile or duplicate entries in the spec."
        : WindowsSetting.Advice(Candidate, _owner.Settings);
    public string Requirement => (Candidate.ByHand is not null ? "Current user · you choose it in Settings"
        : Candidate.MachineSlot is null ? "Current user"
        : MachineSetting.IsUserPolicy(Candidate) ? "Administrator approval · your account" : "Administrator approval · all users")
        + (Candidate.Undo?.Restart is { } app ? $" · Restart {app}" : "");
    public string Facts => $"Current {Current}  ·  Windows 11 default {Candidate.DefaultChoice ?? "Varies"}";
    public string Current { get; private set; } = "Checking…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle), nameof(Proposed), nameof(Comparison), nameof(Options), nameof(Advice), nameof(Requirement), nameof(Facts))]
    private Tweak _candidate;

    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_owner.IsReview || _owner.IsBusy || value && !CanToggle || value == _checked)
            {
                return;
            }

            _owner.Selected = this;
            SetIncluded(value);
            _owner.Changed();
        }
    }

    internal void SetIncluded(bool value)
    {
        _checked = value;
        OnPropertyChanged(string.Empty);
    }

    internal void Read(IReadOnlySet<string>? ids)
    {
        var match = Choices.FirstOrDefault(t => ids?.Contains(t.Id) == true);
        InPlace = Saved is not null && match?.Ref == Saved.Ref;
        Current = ids is null ? "Unavailable" : match is not null ? Value(match)
            : Candidate.MachineSlot is { } slot && ids.Contains(slot) ? "Not configured" : "Unknown";
        OnPropertyChanged(string.Empty);
    }

    internal bool Matches(string[] words) => words.All(w => _keywords.Contains(w, StringComparison.OrdinalIgnoreCase));
    private static string Value(Tweak tweak) => tweak.Choice ?? tweak.Title;
}

/// <summary>Draft and review are separate. Neither filtering nor navigation changes the set to be saved.</summary>
public sealed partial class WindowsSettingsPicker : ObservableObject
{
    private readonly AddItemViewModel _form;
    private readonly IReadOnlyList<WindowsSettingRow> _rows;
    private readonly Dictionary<WindowsSettingRow, (Tweak Candidate, bool Included)> _beforePreset = [];
    private readonly WindowsPreset _preset;
    private readonly string? _presetProblem;
    private string _query = "";
    private string _beforeReview = "";
    private string _beforeSection = All;
    private const string All = "All settings";
    private const string Configured = "Configured";
    private const string Attention = "Needs attention";

    internal WindowsSettingsPicker(AddItemViewModel form, RepoActions actions, IReadOnlyList<Tweak> library, WindowsPreset preset, LibraryFile file)
    {
        _form = form;
        _preset = preset;
        Library = file;
        Settings = WindowsRecommendations.For(file);
        Sections = [All, Configured, Attention, .. Settings.Categories];
        Profile = actions.SettingsProfile;
        _scopeProblem = actions.SettingsProfileProblem;
        var byId = library.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var picks = new Dictionary<string, Tweak>(StringComparer.Ordinal);
        if (preset.Ids.Count == 0)
        {
            _presetProblem = "No recommendations found. Update HermitCrab.";
        }

        foreach (var id in preset.Ids)
        {
            if (id is null || !byId.TryGetValue(id, out var pick) || !picks.TryAdd(pick.Slot, pick))
            {
                picks.Clear();
                _presetProblem = $"Preset unavailable. Missing or conflicting choice {id}. Update HermitCrab.";
                break;
            }
        }

        var entries = actions.WindowsSettings.Where(i => Profile is null || i.AppliesToProfile(Profile)).ToList();
        _rows = [.. library.GroupBy(t => t.Slot).Select(g =>
        {
            var choices = g.ToList();
            return new WindowsSettingRow(this, actions, choices, [.. entries.Where(i => RepoActions.OccupiesSlot(i, choices))], picks.GetValueOrDefault(g.Key));
        }).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
        Filter("");
    }

    internal LibraryFile Library { get; }
    internal WindowsSettingsData Settings { get; }
    public IReadOnlyList<string> Sections { get; }
    public string Query
    {
        get => _form.Query;
        set => _form.Query = value ?? "";
    }

    public string? Profile { get; }
    private readonly string? _scopeProblem;
    public bool CanSave => _scopeProblem is null;
    public string Destination => !CanSave ? "Choose a profile" : Profile ?? "All profiles";
    public bool IsBusy => _form.IsBusy;
    public bool IsPreset { get; private set; }
    public bool IsReview { get; private set; }
    public bool ShowsNotes { get; private set; }
    public bool ShowsRows => !ShowsNotes;
    public bool CanCustomize => _presetProblem is null;
    public bool CanPreview => Browsing && !IsPreset;
    public bool Browsing => !ShowsNotes && !IsReview;
    public string Attribution => $"Win11Debloat Recommended · Raphire/Win11Debloat · {_preset.Revision[..Math.Min(8, _preset.Revision.Length)]}";
    public string Notes => string.Join("\n\n", _preset.Notes);
    public string Heading => IsReview ? $"Save {Count} to the repo? Windows stays unchanged." : IsPreset || ShowsNotes ? "Win11Debloat Recommended" : "Windows settings";
    public bool HasChanges => Count > 0;
    public string ReviewText => $"r Review ({Count})";
    public int Count => _rows.Count(r => r.IsChecked);
    private string? _error;
    public string? Error
    {
        get => _error ?? _scopeProblem;
        private set => _error = value;
    }
    public string Hint => IsReview ? "↑↓ inspect · Y save to profile · Esc edit"
        : ShowsNotes ? "↑↓ scroll · Enter customize · Esc back"
        : Focus == PickerFocus.Search ? "Tab results · ↑↓ move · Enter single · Esc back"
        : Focus == PickerFocus.Categories ? "↑↓ category · Enter results · / search · Esc back"
        : "Space select · ←→ choice · Tab categories · / search · Esc back";
    public IReadOnlyList<WindowsSettingRow> Rows { get; private set; } = [];
    public bool HasRows => Rows.Count != 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(SearchFocused), nameof(CategoriesFocused))]
    private PickerFocus _focus;

    public bool SearchFocused => Focus == PickerFocus.Search && Browsing;
    public bool CategoriesFocused => Focus == PickerFocus.Categories;

    [ObservableProperty]
    private WindowsSettingRow? _selected;

    partial void OnSelectedChanged(WindowsSettingRow? value) => _form.SelectedTweak = value?.Candidate;

    private string _section = All;
    public string Section
    {
        get => _section;
        set
        {
            if (value is not null && Browsing && SetProperty(ref _section, value))
            {
                Filter(_query);
            }
        }
    }

    public void MoveSection(int delta)
    {
        var at = Sections.ToList().IndexOf(Section);
        Section = Sections[(at + delta + Sections.Count) % Sections.Count];
    }

    public void Move(int delta)
    {
        if (Focus == PickerFocus.Categories)
        {
            MoveSection(delta);
        }
        else if (Rows.Count != 0)
        {
            Selected = Rows[Math.Clamp(Rows.ToList().IndexOf(Selected!) + delta, 0, Rows.Count - 1)];
        }
    }

    public void Choose(int delta)
    {
        if (!Browsing || Selected is not { } row || row.Locked)
        {
            return;
        }

        var choices = row.Choices;
        row.Candidate = choices[(choices.ToList().IndexOf(row.Candidate) + delta + choices.Count) % choices.Count];
        _form.SelectedTweak = row.Candidate;
        if (!row.CanToggle)
        {
            row.IsChecked = false;
        }
    }

    internal void Filter(string query)
    {
        _query = query;
        OnPropertyChanged(nameof(Query));
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var was = Selected;
        Rows = [.. _rows.Where(r => IsReview ? r.IsChecked : (!IsPreset || r.Recommendation is not null) && r.Matches(words) && (Section switch
        {
            All => true,
            Configured => r.Entry is not null,
            Attention => r.NeedsAttention,
            _ => r.Category == Section,
        }))];
        if (words.Length > 0 && !IsReview && !IsPreset)
        {
            foreach (var row in Rows.Where(r => !r.IsChecked))
            {
                var matches = row.Choices.Where(t => TweakCatalog.Matches(t, query)).ToList();
                if (matches.Count == 1)
                {
                    row.Candidate = matches[0];
                }
            }
        }

        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(HasRows));
        Selected = was is not null && Rows.Contains(was) ? was : Rows.FirstOrDefault();
        _form.SelectedTweak = Selected?.Candidate;
    }

    internal void Read(IReadOnlySet<string>? ids)
    {
        foreach (var row in _rows)
        {
            row.Read(ids);
        }

        if (Section == Attention && Browsing)
        {
            Filter(_query);
        }
    }

    public void Preview()
    {
        if (!Browsing || IsPreset || IsBusy)
        {
            return;
        }

        ShowsNotes = true;
        Error = _presetProblem;
        Focus = PickerFocus.Settings;
        OnPropertyChanged(string.Empty);
    }

    public void Customize()
    {
        if (!ShowsNotes || _presetProblem is not null || IsBusy)
        {
            return;
        }

        ShowsNotes = false;
        IsPreset = true;
        foreach (var row in _rows)
        {
            _beforePreset[row] = (row.Candidate, row.IsChecked);
            row.Candidate = row.Recommendation ?? row.Candidate;
            row.SetIncluded(CanSave && row.Recommendation is not null && row.Entry is null);
        }

        ResetFilter();
    }

    public void Review()
    {
        if (!Browsing || IsBusy || !CanSave || Count == 0)
        {
            return;
        }

        _beforeReview = _query;
        _beforeSection = Section;
        IsReview = true;
        foreach (var row in _rows.Where(r => r.IsChecked))
        {
            row.SetIncluded(true);
        }
        Focus = PickerFocus.Settings;
        ResetFilter();
    }

    public void Back()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsReview)
        {
            IsReview = false;
            Section = _beforeSection;
            _form.Query = _beforeReview;
        }
        else if (ShowsNotes)
        {
            ShowsNotes = false;
        }
        else if (IsPreset)
        {
            IsPreset = false;
            foreach (var (row, before) in _beforePreset)
            {
                row.Candidate = before.Candidate;
                row.SetIncluded(before.Included);
            }

            _beforePreset.Clear();
            Section = All;
            _form.Query = "";
        }
        else
        {
            _form.CloseBrowser();
            return;
        }

        Error = null;
        foreach (var row in _rows)
        {
            row.SetIncluded(row.IsChecked);
        }

        Filter(_form.Query);
        OnPropertyChanged(string.Empty);
    }

    public void Single()
    {
        if (!Browsing || Selected is null || IsBusy)
        {
            return;
        }

        if (IsPreset || Count > 0 || Selected.Entry is not null)
        {
            Error = "Use ←→ and Space to stage a choice, then Review. Esc returns without saving.";
            OnPropertyChanged(nameof(Error));
            return;
        }

        _form.SelectedTweak = Selected.Candidate;
        _form.UseSelected();
    }

    public async Task ConfirmAsync()
    {
        if (!IsReview || IsBusy || Rows.Count == 0 || _form.WindowsPicker != this)
        {
            return;
        }

        Error = await _form.SaveReviewedAsync([.. Rows.Select(r => new WindowsChoice(r.Candidate.Ref, r.Candidate.Title, r.Saved?.Title))]);
        OnPropertyChanged(nameof(Error));
    }

    internal void Changed()
    {
        Error = null;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(ReviewText));
    }

    private void ResetFilter()
    {
        Error = null;
        _section = All;
        _form.Query = "";
        Filter("");
        OnPropertyChanged(string.Empty);
    }
}
