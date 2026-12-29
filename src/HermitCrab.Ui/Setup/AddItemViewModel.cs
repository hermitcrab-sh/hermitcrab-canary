using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

/// <summary>Which part of the Add item form has the keys.</summary>
public enum AddItemField
{
    Kind,
    Id,
    Note,
    Check,
    Set,
    Runtime,
    Installer,
    Version,
    FnmDefault,

    /// <summary>A package's row: the one picked, or where ↵ starts the search.</summary>
    Package,

    /// <summary>A package's For row: the shared file, or a profile's (this machine's or another's).</summary>
    Destination,

    /// <summary>The other OS's package, offered beside the one picked: on or off.</summary>
    Pair,

    /// <summary>The library's recipe for the package: used or not.</summary>
    Recipe,

    /// <summary>A setting's first path: where ↵ opens the settings library.</summary>
    Library,

    /// <summary>A folder item's row of folders: Documents, Downloads, Dropbox...</summary>
    Folder,

    /// <summary>Where a folder item puts it, on Windows.</summary>
    FolderPath,

    /// <summary>The font file or folder to copy into the repo.</summary>
    FontPath,

    /// <summary>The setup stage of a package or a setting.</summary>
    Stage,

    /// <summary>What setup offers to run while it waits for a setting with a stage.</summary>
    Launch,

    /// <summary>An edit's OS row: every OS a package's package manager installs it on, or one of them.</summary>
    Os,

    /// <summary>An edit's link to the other OS's package.</summary>
    Link,

    /// <summary>An edit of another OS's package: no version for this OS.</summary>
    NoneHere,
}

/// <summary>One radio button of the form's kinds. A radio button writes false to the one it replaces, which only
/// choosing another kind should change.</summary>
public sealed partial class AddItemKind(AddItemViewModel owner, ItemKind kind, string help) : ObservableObject
{
    public ItemKind Kind { get; } = kind;

    public string Label => Kind.ToString();

    public string Help { get; } = help;

    public bool IsSelected
    {
        get => owner.Kind == this;
        set
        {
            if (value)
            {
                owner.Kind = this;
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>One radio button of a toolchain's runtime or installer row, or a package's For row.</summary>
public sealed partial class AddItemOption(Func<AddItemOption, bool> isSelected, Action<AddItemOption> select, string label, object value, string? help = null)
    : ObservableObject
{
    public string Label { get; } = label;

    /// <summary>The installer HermitCrab recommends for the runtime on this OS.</summary>
    public bool IsRecommended { get; init; }

    /// <summary>The runtime's id, the <see cref="RuntimeInstall"/> chosen, or the <see cref="PackageDestination"/>.</summary>
    public object Value { get; } = value;

    public string? Help { get; } = help;

    public bool IsSelected
    {
        get => isSelected(this);
        set
        {
            if (value)
            {
                select(this);
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>One line of the installer comparison: a fact's name and what the highlighted installer says to it.</summary>
public sealed record InstallerFact(string Label, string Value);

/// <summary>One row of the stage picker.</summary>
public sealed record StageRow(SetupStage Stage)
{
    public string Number => Stage.Number?.ToString(CultureInfo.InvariantCulture) ?? "Final";

    public string Purpose => Stage.Purpose ?? "";

    public string InUse => string.Join(", ", Stage.InUse);
}

/// <summary>The Add item screen: a package, toolchain, setting, Windows folder, font, manual step or wish, without editing <c>hermitcrab.yaml</c>
/// or a package file by hand.</summary>
public sealed partial class AddItemViewModel : ObservableObject
{
    /// <summary>What opens it, wherever it's offered: named for what a new user comes to add.</summary>
    public const string EntryName = "Add packages, toolchains or settings";

    private readonly RepoActions _actions;
    private readonly Action<string?> _finished;
    private LibraryFile _library;
    private IReadOnlyList<Tweak> _tweaks;
    internal Func<LibraryFile> ReadLibrary { get; init; } = () => LibraryLoader.Current;
    private CancellationTokenSource? _readingSettings;
    private IReadOnlySet<string>? _currentChoices;

    // The library tweak the form was last filled from; the add records it only while the check is still that tweak's.
    private string? _tweak;
    private readonly Func<PackageSearch> _newSearch;
    private readonly Func<PackageSearch, IPackagePairs?> _newPairs;
    private readonly IReadOnlySet<string> _taken;

    /// <summary>The id last suggested for a toolchain or a folder: while the Id box still holds it, a new runtime,
    /// version or folder suggests again.</summary>
    private string? _suggestedId;

    /// <summary>The folder the spec already puts one of Windows' folders in (<c>C:\Data</c>), where the next is suggested.</summary>
    private readonly string? _folderParent;

    /// <summary>Where the spec puts its folders already: never suggested for another.</summary>
    private readonly IReadOnlyList<string> _folderPaths;

    /// <summary>The path last suggested for a folder, replaced like <see cref="_suggestedId"/>.</summary>
    private string? _suggestedPath;

    /// <param name="actions">What writes the item.</param>
    /// <param name="finished">The form is over; takes what to tell the user, or null when it was cancelled.</param>
    /// <param name="search">The package search, made the first time it opens; this machine's package managers when null.</param>
    /// <param name="pairs">What finds a picked package's other OS's package, made with the search. This machine's
    /// (<see cref="RepoActions.NewPackagePairing"/>) when both are null; a search given without it gets none, so a test's
    /// fake search never starts a download.</param>
    public AddItemViewModel(RepoActions actions, Action<string?> finished, Func<PackageSearch>? search = null, Func<PackageSearch, IPackagePairs?>? pairs = null)
    {
        _actions = actions;
        _finished = finished;
        _newSearch = search ?? actions.NewPackageSearch;
        _newPairs = pairs ?? (search is null ? actions.NewPackagePairing : _ => null);
        _library = ReadLibrary();
        _tweaks = Choices(_library);
        _taken = actions.SpecIds;
        Stages = [.. actions.Stages.Select(s => new StageRow(s))];

        // What a new user most often comes here for first: John's order.
        Kinds =
        [
            new(this, ItemKind.Package, "Found by searching, then written to the repo's package list; f installs it."),
            new(this, ItemKind.Toolchain, "A runtime and who installs it. The rest of the repo is written to match; f installs it."),
            new(this, ItemKind.Setting, OnWindows && actions.SettingsProfileProblem is { } problem ? problem
                : OnWindows && actions.SettingsProfile is not null ? "Single form saves to all profiles. Use the checklist for this profile only."
                : OnWindows ? "Windows only. f sets it; an administrator choice asks Windows for approval first."
                : $"{OsName} only. Set becomes a chezmoi script: f runs it, and so does chezmoi apply."),
            new(this, ItemKind.Folder, "Windows only: Documents, Downloads and the rest somewhere else; f moves them."),
            new(this, ItemKind.Font, "Copied into the repo's fonts/, and installed on every Mac and Windows PC; f installs it."),
            new(this, ItemKind.Manual, "A step only you can do, ticked off per machine."),
            new(this, ItemKind.Wish, "Something you'd like set up some day."),
        ];
        _kind = Kinds[0];
        Runtimes = [.. RuntimeCatalog.All
            .Where(r => r.Offered(actions.TargetOs).Count > 0)
            .Select(r => new AddItemOption(o => ReferenceEquals(o, Runtime), o => Runtime = o, r.Name, r.Id))];
        _runtime = Runtimes[0];
        Folders = [.. WindowsFolders.Names.Select(n => new AddItemOption(o => ReferenceEquals(o, Folder), o => Folder = o, WindowsFolders.Display(n), n))];
        // Documents, or the first folder the spec doesn't put anywhere yet, beside the ones it does.
        var inSpec = actions.SpecFolders;
        _folder = Folders.FirstOrDefault(f => (string)f.Value == "documents" && !inSpec.Any(i => i.Folder == "documents"))
            ?? Folders.FirstOrDefault(f => !inSpec.Any(i => i.Folder == (string)f.Value))
            ?? Folders.First(f => (string)f.Value == "documents");
        _folderPaths = [.. inSpec.Select(i => i.Path).OfType<string>()];
        _folderParent = _folderPaths.Select(WindowsFolders.Parent).FirstOrDefault(p => p is not null);
        Offer();
    }

    public IReadOnlyList<AddItemKind> Kinds { get; }

    /// <summary>The stage picker's rows, the final apply last.</summary>
    public IReadOnlyList<StageRow> Stages { get; }

    /// <summary>The runtimes this OS can have a toolchain for.</summary>
    public IReadOnlyList<AddItemOption> Runtimes { get; }

    /// <summary>The folders a folder item can move: Windows' own, then Dropbox's.</summary>
    public IReadOnlyList<AddItemOption> Folders { get; }

    /// <summary>Who can install <see cref="Runtime"/> on this OS.</summary>
    public ObservableCollection<AddItemOption> Installers { get; } = [];

    /// <summary>The picker's list: the catalog's tweaks that match <see cref="Query"/>.</summary>
    public ObservableCollection<Tweak> Matches { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetting), nameof(ShowsMachineSetting), nameof(ShowsEditableSetting), nameof(ShowsCheck), nameof(ShowsWriteYourOwn), nameof(ShowsLibrary), nameof(IsToolchain), nameof(IsPackage), nameof(IsFolder), nameof(ShowsFontPath), nameof(ShowsId), nameof(ShowsVersion),
        nameof(ShowsStage), nameof(ShowsSet), nameof(ShowsLaunch), nameof(CheckLabel), nameof(SetLabel),
        nameof(ShowsDestinations), nameof(VersionLabel), nameof(Title), nameof(IdPlaceholder), nameof(Hint))]
    private AddItemKind _kind;

    [ObservableProperty]
    private AddItemOption _runtime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderHelp), nameof(FolderPathLabel), nameof(FolderPathPlaceholder), nameof(IdPlaceholder))]
    private AddItemOption _folder;

    [ObservableProperty]
    private string _folderPath = "";

    [ObservableProperty]
    private string _fontPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallerHelp), nameof(InstallerFacts), nameof(VersionLabel), nameof(IsFnm))]
    private AddItemOption? _installer;

    /// <summary>Through fnm: this toolchain is the one fnm defaults to, where a machine has several.</summary>
    [ObservableProperty]
    private bool _fnmDefault;

    [ObservableProperty]
    private string _version = "";

    /// <summary>The picker is showing in place of the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsForm), nameof(ShowsClassicLibrary), nameof(ShowsWindowsLibrary))]
    private bool _isBrowsing;

    public bool ShowsClassicLibrary => IsBrowsing && !OnWindows;
    public bool ShowsWindowsLibrary => IsBrowsing && OnWindows;

    [ObservableProperty]
    private WindowsSettingsPicker? _windowsPicker;

    private readonly WindowsPreset? _preset;
    public WindowsPreset Preset
    {
        get => _preset ?? WindowsPreset.From(WindowsRecommendations.For(_library));
        init => _preset = value;
    }

    private IReadOnlyList<Tweak> Choices(LibraryFile library)
    {
        var choices = TweakCatalog.LibraryFor(_actions.TargetOs, library);
        if (!OnWindows)
        {
            return choices;
        }

        var settings = WindowsRecommendations.For(library);
        return [.. choices.Select(t => WindowsSetting.Describe(t, settings))];
    }

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTweak), nameof(SelectionFacts), nameof(SelectionAdvice), nameof(SelectionSet))]
    private Tweak? _selectedTweak;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTyping), nameof(Hint))]
    private AddItemField _focus;

    [ObservableProperty]
    private string _id = "";

    [ObservableProperty]
    private string _note = "";

    [ObservableProperty]
    private string _check = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSet), nameof(ShowsLaunch))]
    private string _set = "";

    /// <summary>The setup stage as typed; empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSet), nameof(ShowsLaunch), nameof(CheckLabel), nameof(SetLabel), nameof(PackageWrites), nameof(Hint))]
    private string _stage = "";

    [ObservableProperty]
    private string _launch = "";

    /// <summary>The stage picker is showing in place of the form.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ShowsForm))]
    private bool _isPickingStage;

    [ObservableProperty]
    private StageRow? _selectedStage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private bool _isBusy;

    public bool IsSetting => Kind.Kind == ItemKind.Setting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMachineSetting), nameof(ShowsEditableSetting), nameof(ShowsCheck), nameof(ShowsWriteYourOwn), nameof(ShowsSet), nameof(ShowsStage))]
    private string? _machineTitle;

    /// <summary>What adding a library setting with no script does (<see cref="MachineTitle"/>).</summary>
    [ObservableProperty]
    private string? _machineText;

    /// <summary>A library setting HermitCrab has no script for, an administrator action or one only a person can change:
    /// its commands aren't the form's to edit.</summary>
    public bool ShowsMachineSetting => IsSetting && MachineTitle is not null;

    public bool ShowsEditableSetting => IsSetting && MachineTitle is null;

    /// <summary>A setting can be picked from this OS's settings library, the first of its two paths.</summary>
    public bool ShowsLibrary => IsSetting && HasCatalog && !IsEditing;

    /// <summary>The library's line: how many ready-made settings it has for this OS.</summary>
    public string LibraryText => OnWindows
        ? $"Browse {_tweaks.DistinctBy(t => t.Slot).Count()} Windows settings ({_tweaks.Count} choices)…"
        : $"Browse {_tweaks.Count} ready-made {OsName} settings…";

    public string LibraryPlaceholder => OnWindows ? "Search Windows settings, e.g. taskbar or mouse" : "search the settings library: dock, finder, screenshots…";

    /// <summary>What setup can run in numbered stages: a setting it waits for, or a package brew or WinGet installs.</summary>
    public bool ShowsStage => IsEditing ? _editor!.HasStage : ShowsEditableSetting || IsPackage && Package is { Ref.Backend: not PackageBackend.Mise };

    private bool HasStage => ShowsStage && Stage.Trim().Length > 0;

    /// <summary>A setting with a stage, which setup waits for and nothing sets.</summary>
    private bool IsCheckpoint => IsSetting && HasStage;

    /// <summary>A checkpoint can't have a set command, so its box gives way to <see cref="Launch"/>'s, but not while it
    /// still holds one: that would hide what stops the add.</summary>
    public bool ShowsSet => ShowsEditableSetting && !ShowsLaunch && !IsEditing;

    public bool ShowsLaunch => IsCheckpoint && string.IsNullOrWhiteSpace(Set) && !IsEditing;

    public bool IsToolchain => Kind.Kind == ItemKind.Toolchain;

    public bool IsFolder => Kind.Kind == ItemKind.Folder;

    public bool IsFont => Kind.Kind == ItemKind.Font;

    /// <summary>The path a font is copied from, which an edit doesn't change.</summary>
    public bool ShowsFontPath => IsFont && !IsEditing;

    public string FontPathPlaceholder => OnWindows ? @"~\Downloads\JetBrainsMono, or a font file" : "~/Library/Fonts/JetBrainsMono*, or a folder or font file";

    private string ChosenFolder => (string)Folder.Value;

    private bool IsDropbox => ChosenFolder == WindowsFolders.Dropbox;

    /// <summary>What f does about the chosen folder: Windows' own it moves; Dropbox's only Dropbox does.</summary>
    public string FolderHelp => IsDropbox
        ? "Only Dropbox moves its folder: f says how, in the Dropbox app."
        : $"f moves {WindowsFolders.Display(ChosenFolder)} there; what's in the old folder stays where it is.";

    public string FolderPathLabel => IsDropbox
        ? "Path: where Dropbox keeps it, ending in Dropbox"
        : $"Path: where {WindowsFolders.Display(ChosenFolder)} goes on Windows";

    public string FolderPathPlaceholder => $"C:\\Data\\{WindowsFolders.Display(ChosenFolder)}";

    /// <summary>A package's id is its name in its file, and a font's its path in the repo, so there's none to type.</summary>
    public bool ShowsId => IsEditing ? IsToolchain : !IsPackage && !IsFont;

    /// <summary>Why to choose the highlighted installer, or not.</summary>
    public string? InstallerHelp => ChosenInstall?.Why;

    /// <summary>The highlighted installer's facts, the same ones for each, so the choices can be compared.</summary>
    public IReadOnlyList<InstallerFact> InstallerFacts => ChosenInstall?.Facts is { } f
        ?
        [
            new("Where", f.Where),
            new("Versions", f.Versions),
            new("Updates", f.Updates),
            new("Password", f.Admin),
            new("Found by", f.Tools),
            new("Shell", f.Shell),
        ]
        : [];

    public string VersionLabel => IsEditing ? EditVersionLabel : VersionLabelFor(IsPackage);

    private string VersionLabelFor(bool package) => package
        ? "Version: latest, or one mise takes (22, lts, prefix:1.2)"
        : $"Version: {string.Join(", ", Versions)}{(ChosenInstall is { Versions.Count: > 0 } ? "" : ", or another")}";

    public string IdPlaceholder => IsToolchain ? (string)Runtime.Value : IsFolder ? FolderId : "1password-signin";

    private string FolderId => $"{ChosenFolder}-folder";

    private Runtime ChosenRuntime => _editRuntime ?? RuntimeCatalog.Find((string)Runtime.Value)!;

    /// <summary>An edited toolchain's runtime, which an edit doesn't change.</summary>
    private Runtime? _editRuntime;

    private RuntimeInstall? ChosenInstall => Installer?.Value as RuntimeInstall;

    public bool IsFnm => ChosenInstall?.Via == RuntimeCatalog.ViaName(ToolchainInstaller.Fnm);

    private IReadOnlyList<string> Versions => ChosenInstall is { Versions.Count: > 0 } install ? install.Versions : ChosenRuntime.Versions;

    public bool ShowsHint => !IsBusy && Problem is null;

    /// <summary>No picker is showing in its place.</summary>
    public bool ShowsForm => !IsBrowsing && !IsSearchingPackages && !IsPickingStage && !IsShowingRecipe && List is null;

    public bool IsTyping => Focus is not (AddItemField.Kind or AddItemField.Runtime or AddItemField.Installer or AddItemField.FnmDefault
        or AddItemField.Package or AddItemField.Destination or AddItemField.Pair or AddItemField.Recipe or AddItemField.Library or AddItemField.Folder or AddItemField.Os or AddItemField.NoneHere);

    public bool HasCatalog => _tweaks.Count > 0;

    public bool HasSelectedTweak => SelectedTweak is not null;

    public string? SelectionSet => SelectedTweak is { ByHand: { } byHand } ? $"Only you can change it · {byHand.Instructions}"
        : SelectedTweak is { MachineSlot: not null } action
        ? $"{(MachineSetting.IsUserPolicy(action) ? "Your account" : "All users")} · Administrator approval required. Press f on the saved item to set it; its Enter menu has undo."
        : SelectedTweak?.Set;

    public string? SelectionAdvice => SelectedTweak is { } tweak && OnWindows
        ? WindowsSetting.Advice(tweak, WindowsRecommendations.For(_library)) : SelectedTweak?.Description;

    public string? SelectionFacts
    {
        get
        {
            if (SelectedTweak is not { DefaultChoice: { } fallback } tweak)
            {
                return SelectedTweak?.Tested is { } tested ? $"Last tested on {tested}" : null;
            }

            // On macOS a key that isn't set at all is the default, as on a fresh Mac; a value no choice names is Unknown.
            var current = _readingSettings is not null ? "Checking…" : _currentChoices is null ? "Unavailable"
                : _tweaks.FirstOrDefault(t => t.Slot == tweak.Slot && _currentChoices.Contains(t.Id))?.Choice
                    ?? (tweak.MachineSlot is { } slot && _currentChoices.Contains(slot) ? "Not configured"
                        : !OnWindows && _currentChoices.Contains(tweak.Slot) ? $"{fallback} (not set)" : "Unknown");
            return $"Current {current}  ·  {(OnWindows ? "Windows 11" : "macOS")} default {fallback}";
        }
    }

    public string Title => List is { } list ? list.Title
        : IsBrowsing ? "Settings library"
        : IsSearchingPackages ? "Find a package"
        : IsPickingStage ? "Setup stages"
        : IsShowingRecipe ? RecipeTitle ?? "Recipe"
        : IsEditing ? EditTitle
        : Kind.Kind switch
        {
            ItemKind.Toolchain => "Add a toolchain",
            ItemKind.Package when Original is { } original => $"Find {original.PlainName}'s {ThisOs} version",
            ItemKind.Package => "Add a package",
            ItemKind.Setting => "Add a setting",
            ItemKind.Folder => "Add a folder",
            ItemKind.Font => "Add a font",
            ItemKind.Manual => "Add a manual step",
            _ => "Add a wish",
        };

    public string Hint => Focus switch
    {
        _ when IsEditing => EditHint,
        _ when IsPackage && Package is null => "↵ or / search packages · + a list · tab move · ←→ kind · esc cancel",
        AddItemField.Stage when IsPackage => "/ pick a stage · lower ones install first · tab move · ↵ add · esc cancel",
        AddItemField.Stage => "/ pick a stage · setup waits there · tab move · ↵ add · esc cancel",
        AddItemField.Destination => "←→ choose · tab move · ↵ add · esc cancel",
        AddItemField.Pair => $"space or ←→ {(PairOn ? "leave it out" : "add it too")} · tab move · ↵ add · esc cancel",
        AddItemField.Recipe => RecipeHint("add"),
        _ when IsPackage => PackageHint,
        _ when IsFont => "tab move · ←→ kind · ↵ copy into the repo · esc cancel",
        AddItemField.Library => "↵ or / open the settings library · tab move · esc cancel",
        AddItemField.Kind when ShowsLibrary => "/ settings library · tab move · ←→ kind · ↵ add · esc cancel",
        AddItemField.Runtime or AddItemField.Installer or AddItemField.Folder => "←→ choose · tab move · ↵ add to hermitcrab.yaml · esc cancel",
        AddItemField.FnmDefault => "space or ←→ tick · tab move · ↵ add to hermitcrab.yaml · esc cancel",
        _ => "tab move · ←→ kind · ↵ add to hermitcrab.yaml · esc cancel",
    };

    /// <summary>The columns the form's hint line has in an 80-column terminal, the narrowest the box is drawn whole at.</summary>
    internal const int HintColumns = 74;

    // The recipe row's keys, with ↵'s word: add, or save on an edit.
    private string RecipeHint(string enter) => $"space or ←→ {(RecipeOn ? "don't use it" : "use it")} · i what it runs · tab move · ↵ {enter} · esc cancel";

    // "↵ add to <files>" and the other keys, on two lines when one would be cut off: long file names, or a pair's file
    // beside the package's. The hint has two lines' room, and breaks between keys, never inside one.
    private string PackageHint
    {
        get
        {
            var add = LinkOnlyHint ?? $"↵ add to {AddsTo}";
            const string rest = "/ search again · tab move · esc cancel";
            return add.Length + " · ".Length + rest.Length <= HintColumns ? $"{add} · {rest}" : $"{add}\n{rest}";
        }
    }

    // The file ↵ writes the package to, and its pair's when that's on.
    private string? AddsTo => (Destination?.Value as PackageDestination)?.File is { } file && AddsPair && Pair?.Destination is { } pair ? $"{file} and {pair.File}"
        : (Destination?.Value as PackageDestination)?.File;

    private bool OnWindows => _actions.TargetOs == TargetOs.Windows;

    private string OsName => _actions.TargetOs switch
    {
        TargetOs.Windows => "Windows",
        TargetOs.MacOS => "macOS",
        _ => "Linux",
    };

    private string Shell => OnWindows ? "PowerShell" : "sh";

    public string CheckLabel => IsCheckpoint
        ? $"Check: a {Shell} command that exits 0 when it's done, 1 until then"
        : $"Check: a {Shell} command that exits 0 when it's set";

    public string SetLabel => IsCheckpoint
        ? "Set: clear this, as setup only waits for a setting with a stage"
        : $"Set: optional, the {Shell} command that sets it";

    public string LaunchLabel => $"Open: optional, the {Shell} command setup offers to run";

    public string LaunchPlaceholder => _actions.TargetOs switch
    {
        TargetOs.Windows => "Start-Process ms-settings:",
        TargetOs.MacOS => "open -a \"System Settings\"",
        _ => "xdg-open https://example.com",
    };

    public string CheckPlaceholder => OnWindows
        ? "exit [int]((Get-ItemProperty 'HKCU:\\Control Panel\\Desktop').AutoColorization -ne 1)"
        : "defaults read com.apple.dock autohide | grep -q 1";

    public string SetPlaceholder => OnWindows
        ? "Set-ItemProperty 'HKCU:\\Control Panel\\Desktop' AutoColorization 1"
        : "defaults write com.apple.dock autohide -bool true";

    partial void OnKindChanged(AddItemKind value)
    {
        foreach (var kind in Kinds)
        {
            kind.Refresh();
        }

        if (Focus is AddItemField.Check or AddItemField.Set or AddItemField.Launch or AddItemField.Library && !IsSetting
            || Focus == AddItemField.Stage && !ShowsStage
            || Focus is AddItemField.Runtime or AddItemField.Installer or AddItemField.FnmDefault && !IsToolchain
            || Focus == AddItemField.Version && !ShowsVersion
            || Focus is AddItemField.Package or AddItemField.Destination or AddItemField.Pair or AddItemField.Recipe && !IsPackage
            || Focus is AddItemField.Folder or AddItemField.FolderPath && !IsFolder
            || Focus == AddItemField.FontPath && !IsFont
            || Focus == AddItemField.Id && !ShowsId)
        {
            Focus = AddItemField.Note;
        }

        // The version box is the toolchain's and a mise package's; each starts it from its own.
        if (IsToolchain && Version.Length == 0)
        {
            Version = Versions.FirstOrDefault() ?? "";
        }
        else if (IsPackage)
        {
            Version = Package?.Ref.Kind == PackageSourceKind.Mise ? "latest" : "";
        }

        if (IsFolder)
        {
            SuggestPath();
        }

        if (IsToolchain || IsFolder)
        {
            Suggest();
        }
        else if (_suggestedId is not null && Id == _suggestedId)
        {
            // A toolchain's or folder's suggestion isn't another kind's id.
            _suggestedId = null;
            Id = "";
        }
    }

    // A new runtime: its installers here, the recommended one chosen, and its id when the id was the one suggested.
    partial void OnRuntimeChanged(AddItemOption value)
    {
        foreach (var runtime in Runtimes)
        {
            runtime.Refresh();
        }

        Offer();
        Suggest();
        OnPropertyChanged(nameof(IdPlaceholder));
    }

    partial void OnVersionChanged(string? oldValue, string newValue)
    {
        if (IsToolchain)
        {
            Suggest();
        }
    }

    // A new folder: its id and path, where those are still the ones suggested.
    partial void OnFolderChanged(AddItemOption value)
    {
        foreach (var folder in Folders)
        {
            folder.Refresh();
        }

        SuggestPath();
        Suggest();
    }

    /// <summary>The path beside the one the spec already gives a folder (<c>C:\Data\Downloads</c> once Documents is
    /// <c>C:\Data\Documents</c>), put in the Path box while that's empty or still holds the last suggestion. With no
    /// folder in the spec yet there's nothing to go by, and the box shows an example instead; so it does when the path
    /// beside it is one the spec gives another folder already.</summary>
    private void SuggestPath()
    {
        if (_folderParent is not { } parent || FolderPath.Length > 0 && FolderPath != _suggestedPath)
        {
            return;
        }

        var name = WindowsFolders.Display(ChosenFolder);
        var path = parent.EndsWith('\\') ? parent + name : $"{parent}\\{name}";
        _suggestedPath = _folderPaths.Any(p => WindowsFolders.SamePath(p, path)) ? null : path;
        FolderPath = _suggestedPath ?? "";
    }

    /// <summary>The id the runtime and version suggest (<c>dotnet-10</c>), or the folder (<c>documents-folder</c>),
    /// with <c>-2</c>, <c>-3</c>... when the spec has it already, put in the Id box while that's empty or still holds
    /// the last suggestion.</summary>
    private void Suggest()
    {
        if (Id.Length > 0 && Id != _suggestedId)
        {
            return;   // the user's own
        }

        var id = IsFolder ? FolderId : ChosenRuntime.SuggestedId(Version);
        var unique = id;
        for (var n = 2; _taken.Contains(unique) && unique != _editor?.Item.Id; n++)
        {
            unique = $"{id}-{n}";
        }

        _suggestedId = unique;
        Id = unique;
    }

    // A new installer: its first version, unless the one typed is one it takes.
    partial void OnInstallerChanged(AddItemOption? value)
    {
        if (Focus == AddItemField.FnmDefault && !IsFnm)
        {
            Focus = AddItemField.Installer;
        }

        foreach (var installer in Installers)
        {
            installer.Refresh();
        }

        // An edit keeps the version it has while the new installer takes it (.NET 11, which the list doesn't name yet).
        if (ChosenInstall is { } install && (Version.Length == 0 || !install.Takes(Version) || !IsEditing && !Versions.Contains(Version, StringComparer.Ordinal)))
        {
            Version = Versions.FirstOrDefault() ?? "";
        }
    }

    private static ToolchainInstaller Via(RuntimeInstall install) => Enum.Parse<ToolchainInstaller>(install.Via!, ignoreCase: true);

    // The runtime's installers here, the recommended one first and chosen. An OS's default for an installer is named
    // for it; another of its installers carries its own name too.
    private void Offer()
    {
        var os = _actions.TargetOs;
        Installers.Clear();
        foreach (var install in ChosenRuntime.Choices(os))
        {
            var isDefault = ReferenceEquals(install, ChosenRuntime.Installer(Via(install), os));
            Installers.Add(new AddItemOption(o => ReferenceEquals(o, Installer), o => Installer = o,
                isDefault ? install.Via! : $"{install.Via} · {install.Variant}", install, install.Why)
            {
                IsRecommended = install.IsRecommendedOn(os),
            });
        }

        Installer = Installers.FirstOrDefault(i => i.IsRecommended) ?? Installers.FirstOrDefault();
    }

    /// <summary>Open the stage picker on the stage typed, or its first row.</summary>
    public void PickStage()
    {
        SelectedStage = Stages.FirstOrDefault(s => s.Number == Stage.Trim()) ?? Stages[0];
        IsPickingStage = true;
    }

    public void CloseStages() => IsPickingStage = false;

    public void MoveStage(int delta) =>
        SelectedStage = Stages[Math.Clamp(Stages.ToList().IndexOf(SelectedStage!) + delta, 0, Stages.Count - 1)];

    /// <summary>↵ on the picker: the highlighted stage goes in the box, which the final apply empties.</summary>
    public void UseStage()
    {
        Stage = SelectedStage?.Stage.Number?.ToString(CultureInfo.InvariantCulture) ?? "";
        Problem = null;
        IsPickingStage = false;
    }

    // The box with the keys gave way to the other one.
    partial void OnSetChanged(string value)
    {
        if (Focus == AddItemField.Set && ShowsLaunch)
        {
            Focus = AddItemField.Launch;
        }
    }

    partial void OnQueryChanged(string value) => Filter();

    /// <summary>Open the picker over the whole catalog. Does nothing on an OS without one.</summary>
    public void Browse()
    {
        if (HasCatalog && !IsEditing && WindowsPicker is null)
        {
            Query = "";
            if (OnWindows)
            {
                var library = ReadLibrary();
                if (!ReferenceEquals(library, _library))
                {
                    _library = library;
                    _tweaks = Choices(library);
                    OnPropertyChanged(nameof(LibraryText));
                }

                WindowsPicker = new WindowsSettingsPicker(this, _actions, _tweaks, Preset, library);
            }

            Filter();
            IsBrowsing = true;
            _ = ReadSettingsAsync();
        }
    }

    private async Task ReadSettingsAsync()
    {
        _readingSettings?.Cancel();
        using var reading = new CancellationTokenSource();
        _readingSettings = reading;
        _currentChoices = null;
        OnPropertyChanged(nameof(SelectionFacts));
        IReadOnlySet<string>? choices;
        try
        {
            choices = await _actions.CurrentChoicesAsync(reading.Token);
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested)
        {
            return;
        }

        if (!reading.IsCancellationRequested)
        {
            _currentChoices = choices;
            WindowsPicker?.Read(choices);
            _readingSettings = null;
            OnPropertyChanged(nameof(SelectionFacts));
        }
    }

    public void CloseBrowser()
    {
        _readingSettings?.Cancel();
        _readingSettings = null;
        IsBrowsing = false;
        WindowsPicker = null;
    }

    /// <summary>↑↓ and PgUp/PgDn on the picker's list.</summary>
    public void MoveMatch(int delta)
    {
        if (WindowsPicker is { } picker)
        {
            picker.Move(delta);
            return;
        }

        if (Matches.Count > 0)
        {
            var at = SelectedTweak is null ? -1 : Matches.IndexOf(SelectedTweak);
            SelectedTweak = Matches[Math.Clamp(at + delta, 0, Matches.Count - 1)];
        }
    }

    /// <summary>↵ on the picker: fill in the form from the highlighted tweak. Nothing is written until the form's own
    /// ↵, so the commands can be read and changed first.</summary>
    public void UseSelected()
    {
        if (SelectedTweak is not { } tweak)
        {
            return;
        }

        Kind = Kinds.Single(k => k.Kind == ItemKind.Setting);
        _tweak = tweak.Id;
        MachineText = tweak.ByHand is { } byHand
            ? $"Windows lets only you change this. Adding it records a check only: until it's set, the item says what to choose, and its Enter menu opens Settings. {byHand.Instructions}"
            : "This affects all users. Adding it records a check only. Press f on the saved item to set it with administrator approval; its Enter menu has undo.";
        MachineTitle = tweak.HasScript ? null : tweak.Title;
        if (ShowsMachineSetting)
        {
            Stage = "";
            Launch = "";
        }
        Id = tweak.Id;
        // A choice's description is shared by all its choices, so only its title says which was picked.
        Note = OnWindows || tweak.Choice is not null ? tweak.Title : tweak.Description;
        Check = tweak.Check;
        Set = tweak.Set;
        Problem = null;
        CloseBrowser();
        Focus = AddItemField.Id;
    }

    private void Filter()
    {
        Matches.Clear();
        foreach (var tweak in _tweaks)
        {
            if (TweakCatalog.Matches(tweak, Query))
            {
                Matches.Add(tweak);
            }
        }

        SelectedTweak = Matches.FirstOrDefault();
        WindowsPicker?.Filter(Query);
    }

    /// <summary>Tab and ↑↓: to the next part of the form, wrapping round.</summary>
    public void Move(int delta)
    {
        AddItemField[] fields = IsEditing ? EditFields()
            : ShowsMachineSetting ? [AddItemField.Kind, AddItemField.Library, AddItemField.Id, AddItemField.Note]
            : IsSetting ? [AddItemField.Kind, .. ShowsLibrary ? [AddItemField.Library] : Array.Empty<AddItemField>(),
                AddItemField.Id, AddItemField.Note, AddItemField.Stage, AddItemField.Check, ShowsLaunch ? AddItemField.Launch : AddItemField.Set]
            : IsToolchain && IsFnm ? [AddItemField.Kind, AddItemField.Runtime, AddItemField.Installer, AddItemField.FnmDefault, AddItemField.Version, AddItemField.Id, AddItemField.Note]
            : IsToolchain ? [AddItemField.Kind, AddItemField.Runtime, AddItemField.Installer, AddItemField.Version, AddItemField.Id, AddItemField.Note]
            : IsFolder ? [AddItemField.Kind, AddItemField.Folder, AddItemField.FolderPath, AddItemField.Id, AddItemField.Note]
            : IsFont ? [AddItemField.Kind, AddItemField.FontPath, AddItemField.Note]
            : IsPackage ? [AddItemField.Kind, AddItemField.Package, .. ShowsDestinations ? [AddItemField.Destination] : Array.Empty<AddItemField>(),
                .. ShowsPair && !PairBlocked ? [AddItemField.Pair] : Array.Empty<AddItemField>(),
                .. ShowsRecipe ? [AddItemField.Recipe] : Array.Empty<AddItemField>(),
                .. ShowsVersion ? [AddItemField.Version] : Array.Empty<AddItemField>(), AddItemField.Note,
                .. ShowsStage ? [AddItemField.Stage] : Array.Empty<AddItemField>()]
            : [AddItemField.Kind, AddItemField.Id, AddItemField.Note];
        Focus = fields[(Array.IndexOf(fields, Focus) + delta + fields.Length) % fields.Length];
    }

    /// <summary>←→ on whichever row of choices has the keys: the kinds, the runtimes, the installers or the folders.</summary>
    public void MoveChoice(int delta)
    {
        if (MoveEditChoice(delta))
        {
            return;
        }

        switch (Focus)
        {
            case AddItemField.Runtime:
                Runtime = Runtimes[Math.Clamp(Runtimes.ToList().IndexOf(Runtime) + delta, 0, Runtimes.Count - 1)];
                break;
            case AddItemField.Installer when Installers.Count > 0:
                Installer = Installers[Math.Clamp(Installers.IndexOf(Installer!) + delta, 0, Installers.Count - 1)];
                break;
            case AddItemField.Destination when Destinations.Count > 0:
                Destination = Destinations[Math.Clamp(Destinations.IndexOf(Destination!) + delta, 0, Destinations.Count - 1)];
                break;
            case AddItemField.Folder:
                Folder = Folders[Math.Clamp(Folders.ToList().IndexOf(Folder) + delta, 0, Folders.Count - 1)];
                break;
            case AddItemField.FnmDefault:
                FnmDefault = !FnmDefault;
                break;
            case AddItemField.Pair:
                TogglePair();
                break;
            case AddItemField.Recipe:
                ToggleRecipe();
                break;
            default:
                MoveKind(delta);
                break;
        }
    }

    /// <summary>←→ on the kinds.</summary>
    public void MoveKind(int delta)
    {
        if (IsEditing)
        {
            return;   // an edit doesn't change what it is
        }

        var at = Kinds.ToList().IndexOf(Kind);
        Kind = Kinds[Math.Clamp(at + delta, 0, Kinds.Count - 1)];
    }

    internal async Task<string?> SaveReviewedAsync(IReadOnlyList<WindowsChoice> choices)
    {
        IsBusy = true;
        try
        {
            var result = await _actions.SaveWindowsSettingsAsync(choices);
            if (result.Ok)
            {
                CloseBrowser();
                _finished(result.Summary);
            }

            return result.Problem;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task AddAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsBrowsing)
        {
            return;
        }

        if (Focus == AddItemField.Library)
        {
            Browse();   // the library's path: nothing to add until a setting is picked
            return;
        }

        if (IsSetting && OnWindows)
        {
            if (_actions.SettingsProfileProblem is { } problem)
            {
                Problem = problem;
                return;
            }

            if (!IsEditing && _tweaks.FirstOrDefault(t => t.Id == _tweak) is { } selected)
            {
                var choices = _tweaks.Where(t => t.Slot == selected.Slot).ToList();
                if (_actions.WindowsSettings.Any(item => RepoActions.OccupiesSlot(item, choices)))
                {
                    Problem = "This setting already belongs to a profile. Use the checklist to review its value.";
                    return;
                }
            }
        }

        int? stage = null;
        if (HasStage)
        {
            if (!int.TryParse(Stage.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0)
            {
                Problem = "Stage is a whole number from 1 up, such as 10, or empty for none.";
                return;
            }

            stage = number;
        }

        Problem = null;
        IsBusy = true;
        try
        {
            var result = IsEditing ? await SaveEditAsync()
                : IsPackage ? await AddPackageAsync(stage)
                : IsToolchain && ChosenInstall is { } install
                ? await _actions.AddToolchainAsync((string)Runtime.Value, Via(install), Version, Id, Note, install.Variant, IsFnm && FnmDefault)
                : IsFolder ? await _actions.AddFolderAsync(ChosenFolder, FolderPath, Id, Note)
                : IsFont ? await _actions.AddFontAsync(FontPath, Note)
                : await _actions.AddItemAsync(Kind.Kind, Id, Note, Check, Set, _tweak, stage, Launch);
            if (result is null)
            {
                return;   // nothing picked yet: the search opened instead
            }

            if (result.Ok)
            {
                _finished(result.Summary);
            }
            else
            {
                Problem = result.Problem;
            }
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

    public void Cancel()
    {
        if (!IsBusy)
        {
            _searching?.Cancel();
            _pairing?.Cancel();
            _looking?.Cancel();
            CloseBrowser();
            List?.Close();
            _finished(null);
        }
    }
}
