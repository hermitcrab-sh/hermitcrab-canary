using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

/// <summary>An edit saved, or one that found nothing to save: what to say, and the item's id afterwards (a toolchain's
/// follows its version). <paramref name="Wrote"/> is false when nothing was written, so nothing needs reading again.</summary>
public sealed record ItemEdited(string Message, string Id, bool Wrote);

/// <summary>
/// The Add item form editing an item already in the repo (<see cref="ForEdit"/>): the same form and fields, filled in with
/// what the item has, titled for it, and ↵ saves (<see cref="ItemEditor.SaveAsync"/>) instead of adding. Its kind, and a
/// toolchain's runtime or a folder item's folder, are what it is and don't change; a package's own name doesn't either.
/// What the edit changes in which file shows as the form changes (<see cref="EditChanges"/>), worked out and read back
/// by <see cref="ItemEditor.PlanAsync"/> without writing anything.
/// </summary>
public sealed partial class AddItemViewModel
{
    private ItemEditor? _editor;
    private Action<ItemEdited?>? _edited;
    private CancellationTokenSource? _planning;

    /// <summary>Open the form to edit <paramref name="editor"/>'s item, which <see cref="RepoActions.BeginEditAsync"/>
    /// opened and didn't refuse. <paramref name="edited"/> gets what was saved, or null when it was cancelled.</summary>
    public static AddItemViewModel ForEdit(RepoActions actions, ItemEditor editor, Action<ItemEdited?> edited)
    {
        if (editor.Refusal is not null)
        {
            throw new InvalidOperationException(editor.Refusal);
        }

        var form = new AddItemViewModel(actions, _ => edited(null), search: () => throw new InvalidOperationException("An edit doesn't search."), pairs: _ => null);
        form.Fill(editor, edited);
        return form;
    }

    /// <summary>The form is editing an item rather than adding one.</summary>
    public bool IsEditing => _editor is not null;

    /// <summary>How long the form waits after a change before working out what saving would write. Tests set it to zero.</summary>
    public TimeSpan PlanDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>The last <see cref="EditChanges"/> worked out, for the tests to wait on.</summary>
    internal Task Planning { get; private set; } = Task.CompletedTask;

    /// <summary>What saving would change, and in which file: <c>Brewfile.work: adds brew "jq"; hermitcrab.yaml: note</c>.</summary>
    [ObservableProperty]
    private string? _editChanges;

    /// <summary>Why saving the form as it is would be refused, as it would say on ↵.</summary>
    [ObservableProperty]
    private string? _editBlocked;

    /// <summary>A package's OS choices: every OS its package manager installs it on, or one of them. The value is the
    /// <see cref="ItemEdit.Os"/> it stands for (empty for all of them).</summary>
    public ObservableCollection<AddItemOption> OsOptions { get; } = [];

    [ObservableProperty]
    private AddItemOption? _osChoice;

    /// <summary>The other OS's package it's linked to, as its own file names it; empty for none.</summary>
    [ObservableProperty]
    private string _link = "";

    /// <summary>Another OS's package marked as having no version for this OS.</summary>
    [ObservableProperty]
    private bool _noneHere;

    /// <summary><c>Package · brew "awscli" · in hermitcrab.yaml, Brewfile and configuration.dsc.yaml</c>: what's being
    /// edited, and the files saving may write.</summary>
    public string? EditWhat => _editor is { } editor ? $"{editor.Item.Kind} · {Entry(editor)} · in {Names(editor.Files)}" : null;

    public bool ShowsOsChoice => IsEditing && _editor!.ChoosesOs && OsOptions.Count > 1;

    /// <summary>Why a package's OSes, its file or a setting's check stay as they are, for the form to say.</summary>
    public string? EditNote => _editor is not { } editor ? null
        : string.Join(" ", new[] { SettingScopeNote, editor.OsNote, editor.ForNote, editor.Item.Kind == ItemKind.Setting ? editor.CheckNote : null, VersionNote, FontNote }.OfType<string>()) is { Length: > 0 } note ? note : null;

    private string? SettingScopeNote => OnWindows && IsSetting && _editor?.Item.Item is { } item && _actions.SharedSetting(item)
        ? item.Profiles.Count == 0 ? "Saving edits this setting for all profiles." : $"Saving edits this setting for {string.Join(", ", item.Profiles)}."
        : null;

    private string? VersionNote => _editor is { Version: EditVersion.None, VersionNote: { } note } ? note : null;

    private string? FontNote => IsFont ? "Its files stay as they are: to replace them, remove it and add it again." : null;

    public bool ShowsLink => _editor is { CanLink: true };

    public string LinkLabel => $"Linked to: the other OS's package, its {_editor?.LinkWhat ?? "WinGet id"}; empty for none";

    public bool ShowsNoneHere => _editor is { CanMarkNone: true };

    public string NoneHereLabel => $"No {ThisOs} version: stop looking for one here";

    /// <summary>The Installed by row: a toolchain's installer is chosen on the OS it's for.</summary>
    public bool ShowsInstallers => !IsEditing || _editor!.ChoosesInstaller;

    /// <summary>The Kind row and the runtime and folder rows, which an edit doesn't change.</summary>
    public bool ShowsKinds => !IsEditing;

    /// <summary>The Check box, which an edit of a library setting doesn't offer.</summary>
    public bool ShowsCheck => ShowsEditableSetting && (!IsEditing || _editor!.CanEditCheck);

    /// <summary>"Write your own", beside the library's path.</summary>
    public bool ShowsWriteYourOwn => ShowsEditableSetting && !IsEditing;

    private string EditTitle => $"Edit {_editor!.Item.Id}";

    private string EditHint => Focus switch
    {
        AddItemField.Stage => "/ pick a stage · tab move · ↵ save · esc cancel",
        AddItemField.Destination or AddItemField.Os or AddItemField.Installer => "←→ choose · tab move · ↵ save · esc cancel",
        AddItemField.NoneHere or AddItemField.FnmDefault => "space or ←→ tick · tab move · ↵ save · esc cancel",
        AddItemField.Recipe => RecipeHint("save"),
        _ => "tab move · ↵ save · esc cancel",
    };

    private string EditVersionLabel => _editor!.Version switch
    {
        EditVersion.Winget when _editor.VersionIsLinked => $"Windows version ({_editor.Item.Linked!.Native!.Id}): one to pin, or empty for the latest",
        EditVersion.Winget => "Version: one for WinGet to pin, or empty for the latest",
        _ => VersionLabelFor(IsPackage),
    };

    private bool EditShowsVersion => _editor!.Version != EditVersion.None;

    // The fields ↑↓ and tab move through: only what this item can change.
    private AddItemField[] EditFields()
    {
        var editor = _editor!;
        var fields = new List<AddItemField>();
        switch (editor.Item.Kind)
        {
            case ItemKind.Package:
                fields.AddRange(new[]
                {
                    ShowsDestinations ? AddItemField.Destination : (AddItemField?)null,
                    ShowsOsChoice ? AddItemField.Os : null,
                    ShowsLink ? AddItemField.Link : null,
                    ShowsNoneHere ? AddItemField.NoneHere : null,
                    ShowsRecipe ? AddItemField.Recipe : null,
                    EditShowsVersion ? AddItemField.Version : null,
                }.OfType<AddItemField>());
                fields.Add(AddItemField.Note);
                if (editor.HasStage)
                {
                    fields.Add(AddItemField.Stage);
                }

                break;
            case ItemKind.Toolchain:
                if (editor.ChoosesInstaller)
                {
                    fields.Add(AddItemField.Installer);
                }

                if (IsFnm)
                {
                    fields.Add(AddItemField.FnmDefault);
                }

                fields.AddRange([AddItemField.Version, AddItemField.Id, AddItemField.Note]);
                break;
            case ItemKind.Setting:
                fields.Add(AddItemField.Note);
                if (editor.CanEditCheck)
                {
                    fields.Add(AddItemField.Check);
                }

                break;
            case ItemKind.Folder:
                fields.AddRange([AddItemField.FolderPath, AddItemField.Note]);
                break;
            default:
                fields.Add(AddItemField.Note);
                break;
        }

        return [.. fields];
    }

    // The form as the item is: its kind, and each field the edit can change, from ItemEditor.Current.
    private void Fill(ItemEditor editor, Action<ItemEdited?> edited)
    {
        var item = editor.Item;
        var current = editor.Current;
        Kind = Kinds.Single(k => k.Kind == item.Kind);
        _editor = editor;
        _edited = edited;
        Note = current.Note;
        Stage = current.Stage?.ToString(CultureInfo.InvariantCulture) ?? "";
        switch (item.Kind)
        {
            case ItemKind.Package:
                FillPackage(editor);
                break;
            case ItemKind.Toolchain:
                FillToolchain(editor);
                break;
            case ItemKind.Setting:
                Check = current.Check;
                break;
            case ItemKind.Folder:
                if (Folders.FirstOrDefault(f => (string)f.Value == item.Item.Folder) is { } folder)
                {
                    Folder = folder;
                }

                FolderPath = current.Path;
                _suggestedPath = null;
                break;
        }

        Id = current.Id;
        Problem = null;
        Focus = EditFields()[0];
        OnPropertyChanged(string.Empty);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Note) or nameof(Stage) or nameof(Destination) or nameof(OsChoice) or nameof(Link) or nameof(NoneHere) or nameof(RecipeOn)
                or nameof(Version) or nameof(Id) or nameof(Installer) or nameof(FnmDefault) or nameof(Check) or nameof(FolderPath))
            {
                Planning = PlanEditAsync();
            }
        };
        Planning = PlanEditAsync();
    }

    private void FillPackage(ItemEditor editor)
    {
        var current = editor.Current;
        Destinations.Clear();
        foreach (var where in editor.Destinations)
        {
            Destinations.Add(new AddItemOption(o => ReferenceEquals(o, Destination), o => Destination = o, DestinationLabel(where, editor.Destinations.Count), where));
        }

        Destination = Destinations.FirstOrDefault(d => ((PackageDestination)d.Value).Profile == current.Profile) ?? Destinations.FirstOrDefault();

        // Every OS it installs on, then each one alone, then what the spec has now when that's something else.
        OsOptions.Clear();
        var own = editor.OwnOs;
        if (editor.ChoosesOs)
        {
            AddOs(own.Count == 3 ? "every OS" : string.Join(" and ", own.Select(Counterparts.OsName)), []);
            foreach (var os in own)
            {
                AddOs($"{Counterparts.OsName(os)} only", [os]);
            }

            if (current.Os.Count > 1 && current.Os.Count < own.Count)
            {
                AddOs(string.Join(" and ", current.Os.Select(Counterparts.OsName)), current.Os);
            }
        }

        OsChoice = OsOptions.FirstOrDefault(o => ((IReadOnlyList<TargetOs>)o.Value).SequenceEqual(current.Os)) ?? OsOptions.FirstOrDefault();
        Link = current.Link;
        NoneHere = current.NoneHere;
        Version = current.Version;
        Recipe = editor.Recipe;
        RecipeOn = current.Recipe is not null;

        void AddOs(string label, IReadOnlyList<TargetOs> value) =>
            OsOptions.Add(new AddItemOption(o => ReferenceEquals(o, OsChoice), o => OsChoice = o, label, value));
    }

    private void FillToolchain(ItemEditor editor)
    {
        var entry = editor.Item.Item;
        var current = editor.Current;
        _editRuntime = RuntimeCatalog.Find(entry.Runtime);
        if (Runtimes.FirstOrDefault(r => (string)r.Value == entry.Runtime) is { } runtime)
        {
            Runtime = runtime;
        }

        // The installer it has, among this OS's, before the version: choosing one starts its versions afresh.
        if (current.Via is { } via && _editRuntime is { } known)
        {
            var os = _actions.TargetOs;
            Installer = Installers.FirstOrDefault(i => i.Value is RuntimeInstall install && Via(install) == via
                && (current.Installer is null ? ReferenceEquals(install, known.Installer(via, os)) : install.Variant == current.Installer)) ?? Installer;
        }

        FnmDefault = current.Default;
        Version = current.Version;

        // The id follows the version while it's the one the version suggests (dotnet-10 to dotnet-11).
        Id = current.Id;
        _suggestedId = _editRuntime?.SuggestedId(current.Version) == current.Id ? current.Id : null;
    }

    partial void OnOsChoiceChanged(AddItemOption? value)
    {
        foreach (var option in OsOptions)
        {
            option.Refresh();
        }
    }

    // What the form holds, as the edit asks it: what it has now for what the form doesn't show.
    private ItemEdit? EditFromForm()
    {
        var current = _editor!.Current;
        int? stage = null;
        if (_editor.HasStage && Stage.Trim().Length > 0)
        {
            if (!int.TryParse(Stage.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return null;
            }

            stage = number;
        }

        return current with
        {
            Note = Note,
            Stage = _editor.HasStage ? stage : current.Stage,
            Profile = Destination?.Value is PackageDestination where ? where.Profile : current.Profile,
            Os = OsChoice?.Value as IReadOnlyList<TargetOs> ?? current.Os,
            NoneHere = NoneHere,
            Version = Version,
            Link = Link,
            Id = Id,
            Via = ChosenInstall is { } install && _editor.ChoosesInstaller ? Via(install) : current.Via,
            Installer = ChosenInstall is { } chosen && _editor.ChoosesInstaller ? chosen.Variant : current.Installer,
            Default = IsFnm && FnmDefault,
            Check = Check,
            Path = FolderPath,
            Recipe = EditRecipe(current.Recipe),
        };
    }

    /// <summary>Work out what saving would change, once the form has been still for <see cref="PlanDelay"/>; a newer
    /// change replaces it. Nothing is written.</summary>
    private async Task PlanEditAsync()
    {
        _planning?.Cancel();
        var mine = _planning = new CancellationTokenSource();
        try
        {
            if (PlanDelay > TimeSpan.Zero)
            {
                await Task.Delay(PlanDelay, mine.Token);
            }

            if (EditFromForm() is not { } edit)
            {
                EditChanges = null;
                EditBlocked = "Stage is a whole number from 1 up, such as 10, or empty for none.";
                return;
            }

            var plan = await _editor!.PlanAsync(edit, mine.Token);
            if (mine.IsCancellationRequested)
            {
                return;
            }

            EditBlocked = plan.Problem;
            EditChanges = plan.Problem is not null ? null
                : plan.IsEmpty ? "Nothing changed yet."
                : $"↵ saves {string.Join("; ", plan.Changes)}.";
        }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            // A newer change took over.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EditChanges = null;
            EditBlocked = ex.Message;
        }
    }

    // ↵: the edit worked out again from the files as they are now, then saved, every file or none.
    private async Task<SetupResult?> SaveEditAsync()
    {
        if (EditFromForm() is not { } edit)
        {
            Problem = "Stage is a whole number from 1 up, such as 10, or empty for none.";
            return null;
        }

        _planning?.Cancel();
        var plan = await _editor!.PlanAsync(edit);
        var result = await _editor.SaveAsync(plan);
        if (!result.Ok)
        {
            Problem = result.Problem;
            return null;
        }

        _edited!(new ItemEdited(result.Summary!, plan.Id.Length > 0 ? plan.Id : _editor.Item.Id, Wrote: !plan.IsEmpty));
        return null;
    }

    // ←→ on an edit's own rows.
    private bool MoveEditChoice(int delta)
    {
        switch (Focus)
        {
            case AddItemField.Os when OsOptions.Count > 0:
                OsChoice = OsOptions[Math.Clamp(OsOptions.IndexOf(OsChoice!) + delta, 0, OsOptions.Count - 1)];
                return true;
            case AddItemField.NoneHere:
                NoneHere = !NoneHere;
                return true;
            default:
                return IsEditing && Focus is AddItemField.Kind or AddItemField.Runtime or AddItemField.Folder;   // what it is doesn't change
        }
    }

    // brew "jq", cask "firefox", Git.Git, node in mise's config, .NET SDK, Documents: what the item is in its file.
    private static string Entry(ItemEditor editor)
    {
        var item = editor.Item;
        return item.Kind switch
        {
            ItemKind.Package when item.Native is { } native => item.Item.Backend switch
            {
                PackageBackend.Brew => $"{native.Subtype ?? "brew"} \"{native.Id}\"" + (item.Linked?.Native is { } pair ? $", linked to {pair.Id}" : ""),
                PackageBackend.Mise => $"{native.Id} in mise's config",
                _ => native.Id + (item.Linked?.Native is { } pair ? $", linked to {(pair.Subtype ?? "brew")} \"{pair.Id}\"" : ""),
            },
            ItemKind.Toolchain => $"{item.Id}, {RuntimeCatalog.Find(item.Item.Runtime)?.Name ?? item.Item.Runtime}",
            ItemKind.Font => item.Item.Path ?? item.Id,
            _ => item.Id,
        };
    }

    private static string Names(IReadOnlyList<string> files) =>
        files.Count <= 1 ? string.Join("", files) : $"{string.Join(", ", files.SkipLast(1))} and {files[^1]}";
}
