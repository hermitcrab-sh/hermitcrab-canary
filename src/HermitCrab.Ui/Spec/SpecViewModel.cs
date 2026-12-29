using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Spec;

/// <summary>The Spec view's two panes, numbered as their titles are: <c>[1] Files</c>, <c>[2] Brewfile</c>.</summary>
public enum SpecPane
{
    Files = 1,
    Content = 2,
}

/// <summary>Which profile's part of the spec the Spec view shows (<c>p</c> steps through them): all of it, what every
/// machine has, or one profile's.</summary>
/// <param name="Profile">The profile; null for all or for every machine.</param>
/// <param name="Shared">What every machine has: the files and lines with no profile.</param>
public sealed record ProfileFilter(string? Profile, bool Shared)
{
    public static readonly ProfileFilter All = new(null, false);

    public static readonly ProfileFilter EveryMachine = new(null, true);

    public static ProfileFilter For(string profile) => new(profile, false);

    public bool IsAll => Profile is null && !Shared;

    /// <summary>Whether something for <paramref name="profiles"/> (empty: every machine) shows under this filter.</summary>
    public bool Matches(IReadOnlyList<string> profiles) =>
        IsAll || (Shared ? profiles.Count == 0 : profiles.Contains(Profile!, StringComparer.Ordinal));
}

/// <summary>A group of the <c>[1] Files</c> tree (Spec, Packages, mise, chezmoi scripts, Machines), or one file in it.</summary>
public sealed partial class SpecNode : ObservableObject
{
    private SpecNode(SpecFileGroup group, SpecFile? file, string label)
    {
        Group = group;
        File = file;
        Label = label;
    }

    public static SpecNode ForGroup(SpecFileGroup group) => new(group, null, GroupLabel(group));

    public static SpecNode ForFile(SpecFile file) => new(file.Group, file, file.Name);

    public SpecFileGroup Group { get; }

    /// <summary>The file; null for a group.</summary>
    public SpecFile? File { get; }

    public bool IsGroup => File is null;

    /// <summary>The file's name (its folders are the group's), or the group's.</summary>
    public string Label { get; }

    public ObservableCollection<SpecNode> Children { get; } = [];

    [ObservableProperty]
    private bool _isExpanded = true;

    /// <summary>Not for this machine's OS or profile: drawn muted.</summary>
    public bool IsMuted => File is { Applies: false };

    /// <summary>The mark at the right: <c>+</c> new and <c>~</c> changed since the last commit, else ✓ for a file that
    /// applies here; nothing for one that doesn't, or for a group.</summary>
    [ObservableProperty]
    private string _mark = "";

    /// <summary>The profiles the file is for, beside its mark: <c>work</c>, or <c>shared</c> for every machine. Blank
    /// in a repo without profiles, and for a group.</summary>
    [ObservableProperty]
    private string _tag = "";

    /// <summary>The file is for this machine's profile: its tag is drawn in the accent.</summary>
    [ObservableProperty]
    private bool _isMine;

    /// <summary>The group's words above the files, or a file's: what it is and who it's for.</summary>
    public static string GroupLabel(SpecFileGroup group) => group switch
    {
        SpecFileGroup.Spec => "Spec",
        SpecFileGroup.Packages => "Packages",
        SpecFileGroup.Mise => "mise",
        SpecFileGroup.Machines => "Machines",
        _ => "chezmoi scripts",
    };

    public static string GroupAbout(SpecFileGroup group) => group switch
    {
        SpecFileGroup.Spec => "hermitcrab.yaml: every item HermitCrab checks, with its notes, settings, wishes and manual steps.",
        SpecFileGroup.Packages => "What Homebrew and WinGet install and which Windows apps each profile selects for cleanup.",
        SpecFileGroup.Mise => "mise's tools, as the spec repo has them; chezmoi writes them to ~/.config/mise/config.toml.",
        SpecFileGroup.Machines => "Each machine's fleet file: what its last check found and the manual steps ticked there. HermitCrab writes them, and the save step leaves them out.",
        _ => "The chezmoi scripts HermitCrab wrote: chezmoi runs them on apply, to install packages, mise's tools, toolchains and settings.",
    };
}

/// <summary>One line of the file on show: its number and text, whether it's the Status selection's, and whether it
/// differs from the last commit.</summary>
/// <param name="RemovedBefore">How many lines were taken out just before this one since the last commit.</param>
public sealed record SpecLine(int Number, string Text, bool IsItem, bool IsChanged, int RemovedBefore)
{
    /// <summary>Not a line of the file: where lines were taken out after its last one.</summary>
    public bool IsEnd { get; init; }

    /// <summary>The number column: blank for the end.</summary>
    public string NumberText => IsEnd ? "" : Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The change column: <c>+</c> added or changed, <c>-</c> lines taken out before it, else blank.</summary>
    public string Change => IsChanged ? "+" : RemovedBefore > 0 ? "-" : " ";

    /// <summary>The change column shows lines taken out, not a line added.</summary>
    public bool ShowsRemoval => !IsChanged && RemovedBefore > 0;

    /// <summary>The profiles the line is for: its item's, its template block's, else the file's. Empty: every machine.</summary>
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>The profiles at the right of the first line of an item or block that's for other profiles than the
    /// file; blank on the rest.</summary>
    public string Tag { get; init; } = "";

    /// <summary>The tag names this machine's profile: drawn in the accent.</summary>
    public bool IsMine { get; init; }

    /// <summary>Not for the profile filter's choice: drawn muted.</summary>
    public bool IsMuted { get; init; }
}

/// <summary>
/// The Spec view: the spec repo's files as HermitCrab reads them (<see cref="SpecFiles"/>), grouped, each marked for
/// this machine, and the chosen file's lines, numbered, with the Status selection's lines and the changes since the last
/// commit marked. Read-only: <c>e</c> hands the file to the person's editor (<c>ShellViewModel.EditFile</c>).
///
/// <para>Read again each time the view opens, so it shows the repo as it is, and on <c>r</c>. Opening it shows the file
/// that holds the Status selection, at its lines.</para>
/// </summary>
public sealed partial class SpecViewModel(StatusViewModel status) : ObservableObject
{
    /// <summary>A file's tag, and the filter's name, for what every machine has: one short word, so a tag leaves the
    /// wide tree's 40 columns to the file names.</summary>
    public const string Shared = "shared";

    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyDictionary<int, IReadOnlyList<string>>> _profileLines = new(StringComparer.Ordinal);
    private IReadOnlyList<SpecFile> _files = [];
    private IReadOnlyDictionary<string, FileChange>? _changes;
    private Task _showing = Task.CompletedTask;
    private int _version;

    /// <summary>The groups, each with its files. One collection for the view's life; a load updates it.</summary>
    public ObservableCollection<SpecNode> Nodes { get; } = [];

    /// <summary>The chosen group or file. A tree binds it both ways; choosing a file shows it.</summary>
    public SpecNode? Selected
    {
        get => _selected;
        set
        {
            if (!ReferenceEquals(_selected, value) && value is not null)
            {
                _selected = value;
                OnPropertyChanged();
                _showing = ShowAsync(value);
            }
        }
    }

    private SpecNode? _selected;

    [ObservableProperty]
    private SpecPane _focus = SpecPane.Files;

    /// <summary>The file's lines; empty for a group, or while there's nothing to show.</summary>
    [ObservableProperty]
    private IReadOnlyList<SpecLine> _lines = [];

    /// <summary>What shows instead of lines: a group's description, or why the file isn't there.</summary>
    [ObservableProperty]
    private string? _about;

    /// <summary>The content pane's title: <c>[2] Brewfile</c>.</summary>
    [ObservableProperty]
    private string _contentTitle = "[2] File";

    /// <summary>The content pane's caption: who the file is for, and whether it's committed.</summary>
    [ObservableProperty]
    private string _caption = "";

    /// <summary>The Status selection's first line in the file on show, to scroll to; null when it has none there.</summary>
    [ObservableProperty]
    private int? _firstItemLine;

    /// <summary>The Status selection's id, when the file on show has its lines.</summary>
    [ObservableProperty]
    private string? _markedItem;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Which profile's part of the spec shows; <c>p</c> steps it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterLabel), nameof(FilesCaption))]
    private ProfileFilter _filter = ProfileFilter.All;

    /// <summary>The repo's profiles, as <c>p</c> steps through them: the config template's, then any other a file, an
    /// item or a template block names. Empty in a repo without profiles, where the view is as it was without them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfiles), nameof(FilesCaption))]
    private IReadOnlyList<string> _profiles = [];

    public bool HasProfiles => Profiles.Count > 0;

    /// <summary>This machine's profile, which its tags and the filter mark.</summary>
    public string? MachineProfile => status.Profile;

    /// <summary>The filter in words: <c>all</c>, <c>shared</c>, <c>work</c>, <c>work (this machine)</c>.</summary>
    public string FilterLabel => Filter switch
    {
        { IsAll: true } => "all",
        { Shared: true } => Shared,
        { Profile: var p } => p == MachineProfile ? $"{Printable(p!)} (this machine)" : Printable(p!),
    };

    /// <summary>The files pane's caption: the filter, in a repo with profiles.</summary>
    public string FilesCaption => HasProfiles ? $"p profile: {FilterLabel}" : "";

    private static string Printable(string profile) => Engine.Spec.Profiles.Printable(profile);

    /// <summary>The file on show is one HermitCrab writes itself (a fleet file), so <c>e</c> doesn't offer it to an editor.</summary>
    public bool SelectedIsHermitCrabs => Selected?.File is { Group: SpecFileGroup.Machines };

    /// <summary>The repo-relative path of the file on show; null for a group.</summary>
    public string? SelectedPath => Selected?.File?.Path;

    /// <summary>Where the file on show is on this machine.</summary>
    public string? SelectedFullPath => SelectedPath is { } path ? SpecFiles.FullPath(status.Workspace.Context, path) : null;

    /// <summary>The file a load chooses first (the editor hands back to it); null for the Status selection's.</summary>
    public string? Prefer { get; set; }

    /// <summary>Finishes when the file last chosen is on show.</summary>
    public Task Showing => _showing;

    /// <summary>Read the files again, and show the one holding the Status selection (else the one on show, else
    /// <c>hermitcrab.yaml</c>).</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        try
        {
            var workspace = status.Workspace;
            var files = await SpecFiles.ListAsync(workspace, ct);
            _changes = await SpecFiles.ChangesAsync(workspace.Context, ct);
            _texts.Clear();
            _profileLines.Clear();
            _files = files;
            await ReadProfilesAsync(workspace, ct);
            Sync(_files.Where(Shows).ToList());

            var choice = Prefer is { } preferred ? FindFile(preferred) : null;
            Prefer = null;
            choice ??= await HoldingSelectionAsync(ct) ?? (SelectedPath is { } path ? FindFile(path) : null) ?? FirstFile();
            if (choice is null)
            {
                ShowNothing(_files.Count > 0
                    ? NothingForFilter
                    : $"No {SpecLoader.FileName}, Brewfile, WinGet configuration or HermitCrab script in {status.SourceDisplay} yet.");
                return;
            }

            // Shown again even when it's the same node: the file may have changed.
            _selected = choice;
            OnPropertyChanged(nameof(Selected));
            _showing = ShowAsync(choice, ct);
            await _showing;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>Choose <paramref name="node"/> and wait until it's on show.</summary>
    public Task SelectAsync(SpecNode node)
    {
        Selected = node;
        return _showing;
    }

    /// <summary>Move the choice through the tree as shown (folded groups' files skipped), clamped at the ends.</summary>
    public Task MoveAsync(int step)
    {
        var shown = Nodes.SelectMany(g => g.IsExpanded ? [g, .. g.Children] : new[] { g }).ToList();
        if (shown.Count == 0)
        {
            return Task.CompletedTask;
        }

        var at = Selected is { } current ? shown.IndexOf(current) : -1;
        return SelectAsync(shown[Math.Clamp(at + step, 0, shown.Count - 1)]);
    }

    /// <summary>Fold or unfold the chosen group, or the group of the chosen file.</summary>
    public void Fold(bool open)
    {
        var group = Selected is { IsGroup: true } g ? g : Nodes.FirstOrDefault(n => Selected is { } s && n.Children.Contains(s));
        if (group is null)
        {
            return;
        }

        group.IsExpanded = open;
        if (!open && !ReferenceEquals(Selected, group))
        {
            Selected = group;
        }
    }

    /// <summary>Step the profile filter <paramref name="step"/> along all, every machine and each profile, round the
    /// end: the tree keeps the files with something for it, and the file on show mutes the lines without.</summary>
    public async Task CycleProfileAsync(int step = 1)
    {
        if (!HasProfiles)
        {
            return;
        }

        List<ProfileFilter> filters = [ProfileFilter.All, ProfileFilter.EveryMachine, .. Profiles.Select(ProfileFilter.For)];
        var at = Math.Max(0, filters.IndexOf(Filter));
        Filter = filters[((at + step) % filters.Count + filters.Count) % filters.Count];
        Sync(_files.Where(Shows).ToList());

        if (Selected is { File: { } file } && FindFile(file.Path) is not null)
        {
            Lines = [.. Lines.Select(l => l with { IsMuted = !Filter.Matches(l.Profiles) })];
            Caption = CaptionOf(file);
            return;
        }

        // The file on show has nothing for this filter: the first that has, else the first group, else nothing.
        if ((Selected is { IsGroup: true } group && Nodes.Contains(group) ? group : FirstFile() ?? Nodes.FirstOrDefault()) is { } next)
        {
            _selected = null;
            await SelectAsync(next);
            return;
        }

        ShowNothing(NothingForFilter);
    }

    private string NothingForFilter => $"Nothing in the spec repo is for {FilterLabel} alone; p shows another profile's part.";

    // No file or group on show: only why.
    private void ShowNothing(string about)
    {
        _selected = null;
        OnPropertyChanged(nameof(Selected));
        Lines = [];
        ContentTitle = "[2] File";
        Caption = "";
        About = about;
    }

    // A file shows under the filter when it's for its profiles, or holds lines that are. A fleet file is a machine's,
    // not a profile's or every machine's, so it shows only under all.
    private bool Shows(SpecFile file) =>
        file.Group == SpecFileGroup.Machines ? Filter.IsAll
        : Filter.Matches(file.Profiles) || _profileLines.GetValueOrDefault(file.Path)?.Values.Any(Filter.Matches) == true;

    // The profiles of the spec's and mise's lines (the others are a file's own), and the profiles p steps through.
    private async Task ReadProfilesAsync(Engine.Workspace workspace, CancellationToken ct)
    {
        if (!workspace.HasProfiles)
        {
            Profiles = [];
            Filter = ProfileFilter.All;
            return;
        }

        foreach (var file in _files.Where(f => f.Group is SpecFileGroup.Spec or SpecFileGroup.Mise))
        {
            if (await TextAsync(file, ct) is { } text)
            {
                _profileLines[file.Path] = SpecFiles.ProfileLines(file, text);
            }
        }

        Profiles = [.. new[] { workspace.Profile }.Concat(workspace.RepoProfiles)
            .Concat(_files.SelectMany(f => f.Profiles))
            .Concat(_profileLines.Values.SelectMany(l => l.Values.SelectMany(p => p)))
            .Concat(workspace.AllItems.SelectMany(i => i.Item.Profiles))
            .OfType<string>().Distinct(StringComparer.Ordinal)
            .OrderBy(p => workspace.RepoProfiles.Contains(p, StringComparer.Ordinal) ? 0 : 1)];
        if (Filter.Profile is { } profile && !Profiles.Contains(profile, StringComparer.Ordinal))
        {
            Filter = ProfileFilter.All;
        }
    }

    private string TagOf(IReadOnlyList<string> profiles) =>
        !HasProfiles ? "" : profiles.Count == 0 ? Shared : string.Join(", ", profiles.Select(Printable));

    private bool IsMineOf(IReadOnlyList<string> profiles) =>
        MachineProfile is { } mine && profiles.Contains(mine, StringComparer.Ordinal);

    // How the file differs from the last commit; null when it doesn't, or git can't say.
    private FileChange? ChangeOf(string path) => _changes is not null && _changes.TryGetValue(path, out var change) ? change : null;

    private string CaptionOf(SpecFile file)
    {
        var change = ChangeOf(file.Path);
        var changed = Lines.Count(l => l.IsChanged) + Lines.Sum(l => l.RemovedBefore);
        return $"{(file.Applies ? "applies here" : "not for this machine")} · {file.For}" + change switch
        {
            FileChange.New => " · new, not committed",
            FileChange.Modified => $" · {(changed == 1 ? "1 line" : $"{changed} lines")} changed, not committed",
            _ => "",
        } + (file.Group == SpecFileGroup.Machines ? " · HermitCrab writes it" : "") + (Filter.IsAll ? "" : $" · showing {FilterLabel}");
    }

    // Groups in order, each with its files; nodes kept where the same file is still there, so a tree keeps its rows.
    private void Sync(IReadOnlyList<SpecFile> files)
    {
        var wanted = files.GroupBy(f => f.Group).Select(g => (Group: g.Key, Files: g.ToList())).ToList();
        for (var i = Nodes.Count - 1; i >= 0; i--)
        {
            if (!wanted.Any(w => w.Group == Nodes[i].Group))
            {
                Nodes.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var (group, groupFiles) = wanted[i];
            var node = Nodes.FirstOrDefault(n => n.Group == group);
            if (node is null)
            {
                node = SpecNode.ForGroup(group);
                Nodes.Insert(i, node);
            }
            else if (Nodes.IndexOf(node) != i)
            {
                Nodes.Move(Nodes.IndexOf(node), i);
            }

            for (var j = node.Children.Count - 1; j >= 0; j--)
            {
                if (!groupFiles.Contains(node.Children[j].File!))
                {
                    node.Children.RemoveAt(j);
                }
            }

            for (var j = 0; j < groupFiles.Count; j++)
            {
                var existing = node.Children.FirstOrDefault(c => c.File == groupFiles[j]);
                if (existing is null)
                {
                    node.Children.Insert(j, existing = SpecNode.ForFile(groupFiles[j]));
                }
                else if (node.Children.IndexOf(existing) != j)
                {
                    node.Children.Move(node.Children.IndexOf(existing), j);
                }

                existing.Mark = Mark(groupFiles[j]);
                existing.Tag = group == SpecFileGroup.Machines ? "" : TagOf(groupFiles[j].Profiles);
                existing.IsMine = IsMineOf(groupFiles[j].Profiles);
            }
        }
    }

    private string Mark(SpecFile file) => _changes?.GetValueOrDefault(file.Path) switch
    {
        _ when _changes is null || !_changes.ContainsKey(file.Path) => file.Applies ? "✓" : "",
        FileChange.New => "+",
        _ => "~",
    };

    private SpecNode? FindFile(string path) => Nodes.SelectMany(n => n.Children).FirstOrDefault(n => n.File!.Path == path);

    private SpecNode? FirstFile() => Nodes.SelectMany(n => n.Children).FirstOrDefault();

    // The file with the Status selection's lines: a package's own file, then its entry in hermitcrab.yaml, then a
    // setting's script.
    private async Task<SpecNode?> HoldingSelectionAsync(CancellationToken ct)
    {
        if (status.SelectedItem is not { } item)
        {
            return null;
        }

        foreach (var node in Nodes.OrderBy(n => n.Group switch { SpecFileGroup.Packages => 0, SpecFileGroup.Mise => 1, SpecFileGroup.Spec => 2, _ => 3 })
                     .SelectMany(n => n.Children))
        {
            if (await TextAsync(node.File!, ct) is { } text && SpecFiles.ItemLines(node.File!, text, item.Item).Count > 0)
            {
                return node;
            }
        }

        return null;
    }

    private async Task<string?> TextAsync(SpecFile file, CancellationToken ct)
    {
        if (!_texts.TryGetValue(file.Path, out var text))
        {
            text = await status.Workspace.Context.Transport.ReadFileAsync(SpecFiles.FullPath(status.Workspace.Context, file.Path), ct);
            if (text is null)
            {
                return null;
            }

            _texts[file.Path] = text;
        }

        return text;
    }

    private async Task ShowAsync(SpecNode node, CancellationToken ct = default)
    {
        var version = ++_version;
        if (node.File is not { } file)
        {
            Lines = [];
            ContentTitle = $"[2] {node.Label}";
            Caption = "";
            FirstItemLine = null;
            MarkedItem = null;
            About = SpecNode.GroupAbout(node.Group);
            return;
        }

        var text = await TextAsync(file, ct);
        var change = ChangeOf(file.Path);
        var rows = text is null ? [] : text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        if (rows is [.., ""])
        {
            rows = rows[..^1];   // the newline that ends the last line
        }

        var changed = change is { } how && text is not null
            ? await SpecFiles.ChangedLinesAsync(status.Workspace.Context, file.Path, how, rows.Length, ct)
            : ChangedLines.None;
        if (version != _version)
        {
            return;   // another file was chosen meanwhile
        }

        var item = status.SelectedItem;
        var mine = item is not null && text is not null ? SpecFiles.ItemLines(file, text, item.Item).ToHashSet() : [];
        ContentTitle = $"[2] {file.Path}";
        About = text is null ? $"{file.Path} isn't there any more; r reads the repo again." : rows.Length == 0 ? "This file is empty." : null;
        MarkedItem = mine.Count > 0 ? item!.Id : null;
        FirstItemLine = mine.Count > 0 ? mine.Min() : null;
        var profileLines = _profileLines.GetValueOrDefault(file.Path);
        IReadOnlyList<string> ProfilesOf(int number) => profileLines?.GetValueOrDefault(number) ?? file.Profiles;
        var lines = rows.Select((row, i) =>
        {
            var profiles = ProfilesOf(i + 1);
            var tagged = profiles.Count > 0 && !profiles.SequenceEqual(file.Profiles) && (i == 0 || !profiles.SequenceEqual(ProfilesOf(i)));
            return new SpecLine(i + 1, row.Replace("\t", "    ", StringComparison.Ordinal), mine.Contains(i + 1),
                changed.Changed.Contains(i + 1), changed.RemovedBefore.GetValueOrDefault(i + 1))
            {
                Profiles = profiles,
                Tag = tagged ? TagOf(profiles) : "",
                IsMine = tagged && IsMineOf(profiles),
                IsMuted = !Filter.Matches(profiles),
            };
        }).ToList();
        if (changed.RemovedBefore.GetValueOrDefault(rows.Length + 1) is var removedAtEnd and > 0)
        {
            lines.Add(new SpecLine(rows.Length + 1, "", false, false, removedAtEnd) { IsEnd = true });
        }

        Lines = lines;
        Caption = CaptionOf(file);
    }
}
