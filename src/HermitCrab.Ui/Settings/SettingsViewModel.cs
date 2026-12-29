using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Settings;

/// <summary>What a Settings row is.</summary>
public enum SettingKind
{
    /// <summary>A backend in the table, shown with its version and path: <c>␣</c> turns it on or off.</summary>
    Backend,

    /// <summary>A checkbox: <c>␣</c> toggles it.</summary>
    Toggle,

    /// <summary>A text field: <c>↵</c> edits it.</summary>
    Text,

    /// <summary>Radio buttons: <c>␣</c> moves to the next.</summary>
    Choice,

    /// <summary>A tool HermitCrab can set up but doesn't check items with (1Password), in the backends' columns:
    /// <c>↵</c> starts its guided setup.</summary>
    Tool,
}

/// <summary>One radio button of a <see cref="SettingKind.Choice"/> row. A radio button binds <see cref="IsSelected"/>
/// both ways; it writes false to the one it replaces, which only the row's own choosing should change.</summary>
public sealed partial class SettingChoice(SettingRow row, string label, string value) : ObservableObject
{
    public SettingRow Row { get; } = row;

    public string Label { get; } = label;

    internal string Value { get; } = value;

    public bool IsSelected
    {
        get => Row.GetChoice?.Invoke() == Value;
        set
        {
            if (value)
            {
                Row.Choose(Value);
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>
/// One row of the Settings form. Observable, so a control can show it and change it: a check box binds
/// <see cref="IsOn"/> both ways, and a text box binds <see cref="Field"/>, which takes typing only while the row is
/// being edited (<see cref="Draft"/>).
/// </summary>
/// <param name="section">The Sections pane entry it belongs to.</param>
/// <param name="help">What the help pane says about it.</param>
public sealed partial class SettingRow(SettingKind kind, string section, string label, string help) : ObservableObject
{
    public SettingKind Kind { get; } = kind;

    public string Section { get; } = section;

    public string Label { get; } = label;

    /// <summary>What the help pane says about it; some rows say how things stand now.</summary>
    [ObservableProperty]
    private string _help = help;

    /// <summary>What an empty text field asks for.</summary>
    public string? Placeholder { get; init; }

    /// <summary>What to say once a text field's edit is kept; null says nothing.</summary>
    internal string? SavedMessage { get; init; }

    internal Func<bool>? Get { get; init; }

    internal Action<bool>? Set { get; init; }

    internal Func<string?>? GetText { get; init; }

    internal Action<string?>? SetText { get; init; }

    internal Func<string>? GetChoice { get; init; }

    internal Action<string>? SetChoice { get; init; }

    /// <summary>A <see cref="SettingKind.Choice"/> row's radio buttons.</summary>
    public IReadOnlyList<SettingChoice> Choices { get; internal set; } = [];

    /// <summary>Called after <see cref="IsOn"/> changes the preferences: the owner applies what it can.</summary>
    internal Action? Changed { get; set; }

    public BackendStatus? Backend { get; init; }

    public bool IsBackend => Kind == SettingKind.Backend;

    public bool IsToggle => Kind == SettingKind.Toggle;

    public bool IsText => Kind == SettingKind.Text;

    public bool IsChoice => Kind == SettingKind.Choice;

    /// <summary>Whether <see cref="IsOn"/> can change: a backend this OS doesn't use can't be turned off.</summary>
    public bool CanToggle => Set is not null;

    internal void Choose(string value)
    {
        if (GetChoice?.Invoke() == value)
        {
            return;
        }

        SetChoice?.Invoke(value);
        Changed?.Invoke();
        foreach (var choice in Choices)
        {
            choice.Refresh();
        }
    }

    internal void ChooseNext()
    {
        var at = Choices.ToList().FindIndex(c => c.IsSelected);
        Choose(Choices[(at + 1) % Choices.Count].Value);
    }

    /// <summary>A checkbox's value. Setting it saves the preference.</summary>
    public bool IsOn
    {
        get => Get?.Invoke() == true;
        set
        {
            if (Set is null || value == IsOn)
            {
                return;
            }

            Set(value);
            Changed?.Invoke();
            OnPropertyChanged();
        }
    }

    /// <summary>A text field's saved value; null when it's empty.</summary>
    public string? Text => GetText?.Invoke();

    /// <summary>The text being typed into the field, or null when it isn't being edited.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(Field))]
    private string? _draft;

    public bool IsEditing => Draft is not null;

    /// <summary>What the field shows: the draft while editing, else the saved value. Writes are typing, and are
    /// kept only while editing.</summary>
    public string? Field
    {
        get => Draft ?? Text;
        set
        {
            if (Draft is not null)
            {
                Draft = value ?? "";
            }
        }
    }

    internal void Refresh()
    {
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Field));
    }
}

/// <summary>
/// The Settings screen (design S1): the backends HermitCrab found, and the settings that change how the status
/// screen behaves. Changes are saved by the preferences service as they're made (it debounces the write), and
/// the ones the status screen can apply now are applied now.
///
/// <para><see cref="Rows"/> is one collection for the screen's life, so a list control keeps its containers and
/// selection: the backends are inserted above the general settings once they're found. The selection is
/// settable both by index (keys) and by row (<see cref="Selected"/>, which a list binds both ways).</para>
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly HermitCrabPreferences _prefs;
    private readonly StatusViewModel _status;
    private readonly Func<CancellationToken, Task<IReadOnlyList<BackendStatus>>> _probe;
    private readonly ObservableCollection<SettingRow> _rows;
    private bool _probed;

    /// <param name="prefs">The preferences being edited (the service's <c>Current</c>).</param>
    /// <param name="path">Where they're saved, for the screen's hint.</param>
    /// <param name="status">The status screen, which some settings apply to at once.</param>
    /// <param name="probe">Finds the backends; run when Settings first opens.</param>
    public SettingsViewModel(HermitCrabPreferences prefs, string path, StatusViewModel status,
        Func<CancellationToken, Task<IReadOnlyList<BackendStatus>>> probe)
    {
        _prefs = prefs;
        _status = status;
        _probe = probe;
        Path = path;
        _rows = new ObservableCollection<SettingRow>(GeneralRows());
        foreach (var row in _rows)
        {
            row.Changed = Apply;
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingRow.Draft) && ReferenceEquals(row, Selected))
                {
                    Editing = row.Draft;   // typed into the field's text box
                }
            };
        }

        Rows = new ReadOnlyObservableCollection<SettingRow>(_rows);
        Apply();
    }

    /// <summary>Where the settings are saved: <c>~/Library/Application Support/HermitCrab/preferences.json</c>.</summary>
    public string Path { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selected), nameof(SelectedSection), nameof(MiseMissing), nameof(OnOnePassword), nameof(OnePasswordMissing))]
    private int _selectedIndex;

    /// <summary>The text being typed into a field, or null when not editing.</summary>
    [ObservableProperty]
    private string? _editing;

    /// <summary>The highlighted row. A list sets it when the user picks a row; a null write (a list clearing its
    /// selection while its items change) is ignored. Picking another row while a field is being edited keeps the
    /// edit first, as ↵ does (settings are saved as you go), so the list, the view model and keyboard focus all
    /// move to the row picked.</summary>
    public SettingRow Selected
    {
        get => Rows[Math.Clamp(SelectedIndex, 0, Rows.Count - 1)];
        set
        {
            if (value is null || _rows.IndexOf(value) is not (>= 0 and var index) || index == SelectedIndex)
            {
                return;
            }

            if (Editing is not null)
            {
                Commit();
            }

            SelectedIndex = index;
        }
    }

    /// <summary>The Sections entry the highlighted row is in. Choosing one highlights its first row.</summary>
    public string? SelectedSection
    {
        get => Selected.Section;
        set
        {
            if (value is not null && value != Selected.Section && _rows.FirstOrDefault(r => r.Section == value) is { } first)
            {
                Selected = first;
            }
        }
    }

    public bool IsProbing => !_probed;

    /// <summary>Every row, top to bottom: the backends (once found), then the general settings.</summary>
    public ReadOnlyObservableCollection<SettingRow> Rows { get; }

    /// <summary>The recheck the last backend change started, for whoever needs to wait for it.</summary>
    public Task BackendsApplied { get; private set; } = Task.CompletedTask;

    /// <summary>Find the backends (once): runs the tools' <c>--version</c>. Then 1Password's row, which looks for the
    /// app and runs <c>op --version</c>, nothing that asks 1Password for access.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_probed)
        {
            return;
        }

        var found = await _probe(ct);
        var onePassword = await OnePasswordRowAsync(ct);
        if (_probed)
        {
            return;
        }

        var selected = Selected;
        _probed = true;
        for (var i = 0; i < found.Count; i++)
        {
            var backend = found[i];
            _rows.Insert(i, BackendRow(backend));
        }

        if (onePassword is not null)
        {
            _rows.Insert(found.Count, onePassword);
        }

        SelectedIndex = _rows.IndexOf(selected);
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(IsProbing));
    }

    /// <summary>The highlighted row is mise, used on this OS and not found: <c>i</c> offers to install it.</summary>
    public bool MiseMissing => Selected.Backend is { Name: "mise", Applies: true, Found: false };

    public void Move(int delta) => SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, Rows.Count - 1);

    /// <summary><c>␣</c> or <c>↵</c> on a row: flip a checkbox, or start editing a field.</summary>
    public void Activate()
    {
        switch (Selected)
        {
            case { Kind: SettingKind.Toggle or SettingKind.Backend, CanToggle: true } toggle:
                toggle.IsOn = !toggle.IsOn;
                break;
            case { Kind: SettingKind.Choice } choice:
                choice.ChooseNext();
                break;
            case { Kind: SettingKind.Text, SetText: not null } text:
                Editing = text.Text ?? "";
                break;
        }
    }

    public void Type(char c) => Editing += c;

    public void Backspace()
    {
        if (Editing is { Length: > 0 } text)
        {
            Editing = text[..^1];
        }
    }

    /// <summary><c>↵</c> while editing: keep the text.</summary>
    public void Commit()
    {
        var row = Selected;
        if (Editing is { } text && row.SetText is { } set)
        {
            set(text);
            if (row.SavedMessage is { } saved)
            {
                _status.Message = saved;
            }
        }

        Editing = null;
        row.Refresh();
    }

    public void CancelEdit() => Editing = null;

    // The field being edited shows the draft; ending the edit puts the saved value back.
    partial void OnEditingChanged(string? value)
    {
        if (Selected is { Kind: SettingKind.Text } row)
        {
            row.Draft = value;
        }
    }

    private SettingRow BackendRow(BackendStatus backend)
    {
        var status = _prefs.Status;
        return new SettingRow(SettingKind.Backend, "Backends", backend.Name, BackendHelp(backend))
        {
            Backend = backend,
            Get = () => !status.DisabledBackends.Contains(backend.Name),
            Set = backend.Applies
                ? on => status.DisabledBackends = on
                    ? [.. status.DisabledBackends.Where(n => n != backend.Name)]
                    : [.. status.DisabledBackends, backend.Name]
                : null,
            Changed = () => BackendsApplied = ApplyBackendsAsync(),
        };
    }

    private async Task ApplyBackendsAsync()
    {
        try
        {
            await _status.SetDisabledBackendsAsync(_prefs.Status.DisabledBackends);
        }
        catch (Exception ex)
        {
            _status.Message = $"Saved, but the items couldn't be checked again: {ex.Message}";
        }
    }

    private SettingRow GroupByRow()
    {
        var status = _prefs.Status;
        var row = new SettingRow(SettingKind.Choice, "General", "Group status by",
            "How the Items pane groups the list. By stage, the stages come in the order setup runs them, then the items with no stage. By kind, backend or stage, the items that need attention come first in each group. The States pane and the board are always by state.")
        {
            GetChoice = () => status.GroupBy.ToString(),
            SetChoice = v => status.GroupBy = Enum.Parse<GroupBy>(v),
        };
        row.Choices = [.. Enum.GetValues<GroupBy>().Select(g => new SettingChoice(row, g.ToString().ToLowerInvariant(), g.ToString()))];
        return row;
    }

    private IEnumerable<SettingRow> GeneralRows()
    {
        var status = _prefs.Status;
        yield return GroupByRow();
        yield return new SettingRow(SettingKind.Toggle, "General", "Run all checks on launch",
            "Check every item when HermitCrab opens. Off, the screen shows the last results from the fleet file until you press R.")
        { Get = () => status.CheckOnLaunch, Set = v => status.CheckOnLaunch = v };
        yield return new SettingRow(SettingKind.Toggle, "General", "Confirm before Fix all",
            "⇧A shows what chezmoi apply will do, and the dry-run diff, and waits for a yes. Off, it fixes at once.")
        { Get = () => status.ConfirmFixAll, Set = v => status.ConfirmFixAll = v };
        yield return new SettingRow(SettingKind.Toggle, "General", "Commit manual ticks to fleet/<host>.yaml",
            "␣ on a manual step also commits this machine's fleet file to the spec repo. Only that file, and it never pushes. Off, the tick is saved and committing it is up to you.")
        { Get = () => status.CommitTicks, Set = v => status.CommitTicks = v };
        yield return new SettingRow(SettingKind.Toggle, "General", "Show ok items expanded",
            "Open the Ok group when the screen starts. It's usually the longest group and the least interesting. Only when grouped by state.")
        { Get = () => status.ShowOkExpanded, Set = v => status.ShowOkExpanded = v };
        yield return new SettingRow(SettingKind.Toggle, "General", LibraryUpdatesLabel,
            "Once a day, in the background, download the newest library of settings and recipes from HermitCrab's GitHub releases, and at once when your spec names a recipe the library hasn't got. It's used only if it's signed with the HermitCrab maintainer's key and newer than the one here, and it changes nothing your repo has already pinned. It sends nothing about you, this machine or your repo. Off, nothing is downloaded and HermitCrab uses the library it was built with. Takes effect next launch.")
        { Get = () => status.LibraryUpdates, Set = v => status.LibraryUpdates = v };
        yield return new SettingRow(SettingKind.Text, "General", "Spec repo",
            "The chezmoi source with hermitcrab.yaml. Empty means wherever `chezmoi source-path` says. --source on the command line wins. Takes effect next launch.")
        {
            GetText = () => status.SpecRepo,
            SetText = v => status.SpecRepo = string.IsNullOrWhiteSpace(v) ? null : v.Trim(),
            Placeholder = "where `chezmoi source-path` says",
            SavedMessage = "Saved. The spec repo takes effect the next time HermitCrab starts.",
        };
        if (_status.HasProfiles)
        {
            var profile = _status.Profile is { } p ? Profiles.Printable(p) : "none yet";
            // chezmoi keeps it; only a repo whose template asks the question can have it answered again, and ↵ does
            // that (ShellViewModel's profile picker). Otherwise the value is chezmoi's config, to change there.
            var change = _status.RepoProfiles.Count > 0
                ? $" ↵ picks another of the repo's profiles ({string.Join(", ", _status.RepoProfiles)}) and saves it with chezmoi init, after asking. It installs nothing: what the new profile has that this machine doesn't shows as missing."
                : " The repo's chezmoi config template doesn't ask for one, so it was set by hand in chezmoi's config (chezmoi edit-config changes it). \"Enable profiles\" below adds the question, so the repo's profiles can be picked here.";
            yield return new SettingRow(SettingKind.Text, "General", ProfileLabel,
                $"Which kind of machine this is, from chezmoi's config: it decides which Brewfile.<profile> and which items with profiles: apply here.{change}")
            {
                GetText = () => profile,
            };
        }

        // Only a list the template has can take another name.
        if (_status.RepoProfiles.Count > 0)
        {
            yield return new SettingRow(SettingKind.Text, "General", "Add a profile",
                "Another kind of machine for this repo: ↵, type a short name, ↵. It's added to the list in the repo's chezmoi config template, and left for you to save; nothing else changes. Its Brewfile.<profile> is made when you first add a package for it.")
            {
                GetText = () => null,
                SetText = AddProfileNamed,
                Placeholder = "a short name, such as work",
            };

            // Packages in the shared files go to every profile: a draft from before drafts used the profile's files put
            // them all there.
            if (_status.Items.Any(i => i.Kind == ItemKind.Package
                && new[] { i.Item, i.Item.Linked }.Any(s => s is { Native.File: null, Item.Backend: PackageBackend.Brew or PackageBackend.Winget })))
            {
                yield return new SettingRow(SettingKind.Text, "General", MoveSharedLabel,
                    "The packages in the shared Brewfile and WinGet configuration go to every profile. ↵, name one profile (↵ alone for " + DefaultProfile + "), ↵: HermitCrab shows what moves where and asks first, then moves every one into that profile's files, so the other profiles stop getting them. Nothing is installed or uninstalled, and the files are left for you to save.")
                {
                    GetText = () => null,
                    SetText = MoveSharedNamed,
                    Placeholder = $"{DefaultProfile}, or type another profile",
                };
            }
        }
        else
        {
            // No question to answer or add to: turning profiles on writes one, after asking (ShellViewModel).
            yield return new SettingRow(SettingKind.Text, "General", EnableProfilesLabel,
                "Let this repo serve different kinds of machine: ↵, name this machine's profile (↵ alone for " + DefaultProfile + "), ↵. HermitCrab shows exactly what it will write and asks first. It adds the profile question to the repo's chezmoi config template, or makes one from your chezmoi config, backed up first, so every setting in it is kept; then answers it for this machine. Nothing is installed, and the template is left for you to save.")
            {
                GetText = () => null,
                SetText = EnableProfilesNamed,
                Placeholder = $"{DefaultProfile}, or type another name",
            };
        }
    }

    public const string EnableProfilesLabel = "Enable profiles";

    public const string LibraryUpdatesLabel = "Download library updates";

    /// <summary>The name "Enable profiles" offers: this machine's profile if chezmoi's config has one already, else
    /// <see cref="Profiles.DefaultProfile"/>.</summary>
    public string DefaultProfile => _status.Profile is { } p && Profiles.IsValidName(p) ? p : Profiles.DefaultProfile;

    /// <summary>Asks before turning profiles on with this machine as the profile named. Null when the host can't.</summary>
    public Func<string, Task>? EnableProfiles { get; set; }

    /// <summary>What the last name typed into "Enable profiles" started, for whoever needs to wait for it.</summary>
    public Task ProfilesEnabling { get; private set; } = Task.CompletedTask;

    // The name is checked here, so a typo is answered at once; the engine checks it again.
    private void EnableProfilesNamed(string? typed)
    {
        var name = (typed ?? "").Trim() is { Length: > 0 } given ? given : DefaultProfile;
        if (Profiles.NameProblem(name, []) is { } problem)
        {
            _status.Message = $"{problem} Nothing changed.";
        }
        else if (EnableProfiles is { } enable)
        {
            ProfilesEnabling = RunAsync(() => enable(name), "Couldn't turn profiles on");
        }
    }

    private async Task RunAsync(Func<Task> work, string failed)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _status.Message = $"{failed}: {ex.Message}";
        }
    }

    /// <summary>The profile row's label: ↵ on it opens the profile picker rather than editing it.</summary>
    public const string ProfileLabel = "This machine's profile";

    /// <summary>The highlighted row is this machine's profile.</summary>
    public bool OnProfile => Selected.Label == ProfileLabel;

    /// <summary>Adds a profile to the repo's config template and loads the repo again. Null when the host can't.</summary>
    public Func<string, Task>? AddProfile { get; set; }

    /// <summary>The add the last name typed into "Add a profile" started, for whoever needs to wait for it.</summary>
    public Task ProfileAdded { get; private set; } = Task.CompletedTask;

    // The name is checked here too, so a typo is answered at once; the engine checks it again against the template itself.
    private void AddProfileNamed(string? typed)
    {
        var name = (typed ?? "").Trim();
        if (name.Length == 0)
        {
            return;
        }

        if (Profiles.NameProblem(name, _status.RepoProfiles) is { } problem)
        {
            _status.Message = $"{problem} Nothing changed.";
        }
        else if (AddProfile is { } add)
        {
            ProfileAdded = RunAsync(() => add(name), $"Couldn't add the {name} profile");
        }
    }

    public const string MoveSharedLabel = "Move shared packages to a profile";

    /// <summary>Asks before moving the shared packages into the profile named. Null when the host can't.</summary>
    public Func<string, Task>? MoveShared { get; set; }

    /// <summary>What the last name typed into "Move shared packages to a profile" started, for whoever needs to wait for it.</summary>
    public Task SharedMoving { get; private set; } = Task.CompletedTask;

    private void MoveSharedNamed(string? typed)
    {
        var name = (typed ?? "").Trim() is { Length: > 0 } given ? given : DefaultProfile;
        if (!_status.RepoProfiles.Contains(name, StringComparer.Ordinal))
        {
            _status.Message = $"{Profiles.Printable(name)} isn't one of the repo's profiles ({string.Join(", ", _status.RepoProfiles)}). Nothing changed.";
        }
        else if (MoveShared is { } move)
        {
            SharedMoving = RunAsync(() => move(name), "Couldn't move the shared packages");
        }
    }

    // What the status screen can use straight away.
    private void Apply()
    {
        var prefs = _prefs.Status;
        _status.Options = new StatusOptions(prefs.ConfirmFixAll, prefs.ShowOkExpanded, prefs.GroupBy, prefs.CommitTicks);
        var ok = _status.Groups.First(g => g.Group == DisplayGroup.Ok);
        if (ok.IsExpanded != prefs.ShowOkExpanded)
        {
            ok.IsExpanded = prefs.ShowOkExpanded;
            _status.RefreshRows();
        }
    }

    private static string BackendHelp(BackendStatus backend) => backend switch
    {
        { Applies: false } => $"{backend.Name} isn't used on this OS; its items show as can't check here.",
        { Found: false, Name: "mise" } => "mise wasn't found, so its tools can't be checked. i installs it: HermitCrab adds it to your spec if needed and installs it through chezmoi apply, after showing you what it will do.",
        { Found: false, Name: "brew" } => "brew wasn't found, so its packages can't be checked. Homebrew is one of HermitCrab's prerequisites: quit and start HermitCrab again, and it offers to install it before it opens.",
        { Found: false, Name: "winget" } => "winget wasn't found, so its packages can't be checked. It comes with App Installer: install or update App Installer from the Microsoft Store, then start HermitCrab again.",
        { Found: false, Name: "chezmoi" } => "chezmoi wasn't found, so dotfiles can't be checked and nothing can be fixed. It's one of HermitCrab's prerequisites: quit and start HermitCrab again, and it offers to install it before it opens.",
        { Found: false } => $"{backend.Name} wasn't found, so its items can't be checked.",
        { Name: "chezmoi" } => "Every fix runs through chezmoi apply. Packages install through run_onchange_ scripts when the Brewfile, WinGet YAML or mise's config changes. ␣ turns it off: dotfiles show as can't check, and nothing can be fixed.",
        { Name: "brew" } => "Checks packages with brew bundle check against the Brewfile. Never installs anything itself. ␣ turns it off: its packages show as can't check.",
        { Name: "mise" } => "Checks the tools in mise's config (~/.config/mise/config.toml, from the repo) with mise ls. Never installs anything itself. ␣ turns it off: its tools show as can't check.",
        _ => "Checks packages with winget configure test against configuration.dsc.yaml. Never installs anything itself. ␣ turns it off: its packages show as can't check.",
    };
}
