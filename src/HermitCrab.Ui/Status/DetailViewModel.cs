using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Status;

/// <summary>
/// The detail panes for the selected item (design 2a's <c>[4] &lt;id&gt;</c> and <c>[5] chezmoi diff</c>): its
/// facts, its note, what its check said, and for a drifted or missing dotfile the diff, loaded on demand.
/// Moving the selection cancels a diff still loading, so the pane never shows the previous item's diff.
/// </summary>
public sealed partial class DetailViewModel(Workspace workspace, IUiDispatcher ui, TimeProvider clock) : ObservableObject
{
    private CancellationTokenSource? _loading;

    [ObservableProperty]
    private ItemViewModel? _item;

    /// <summary>The unified diff (<c>-</c> on disk, <c>+</c> after apply), or null.</summary>
    [ObservableProperty]
    private string? _diff;

    [ObservableProperty]
    private bool _isLoadingDiff;

    /// <summary>What fixing the item would do (<c>fix: chezmoi apply → …</c> in the narrow layout), or why it
    /// can't be fixed; null for an item that isn't drifted or missing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Plan))]
    private string? _fixPath;

    /// <summary>What fixing the item runs, once worked out; null while it loads, and for an item that isn't drifted or
    /// missing or can't be fixed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Plan))]
    private IReadOnlyList<FixAction>? _fixActions;

    /// <summary>A package's or toolchain's page (its package manager's, or the runtime's download page) and its own
    /// homepage, as far as they're known; <see cref="ItemPages.None"/> for anything else. <c>o</c> opens its site
    /// (<see cref="ItemPages.Site"/>), <c>i</c> its package page (<see cref="ItemPages.PackagePage"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Facts), nameof(Plan))]
    private ItemPages _pages = ItemPages.None;

    /// <summary>Pane [5] shows the item's plan (<see cref="Plan"/>) rather than a chezmoi diff: packages and toolchains,
    /// which chezmoi installs through a script, so it has no diff of them to show.</summary>
    public bool ShowsPlan => Item?.Kind is ItemKind.Package or ItemKind.Toolchain;

    /// <summary>Pane [5]'s plan for a package or toolchain, as key/value lines: where it comes from, installed, wanted
    /// and newest, then what a fix does and the exact commands it runs. Empty for anything else.</summary>
    public IReadOnlyList<(string Key, string Value)> Plan => Item is { } item && ShowsPlan ? BuildPlan(item) : [];

    /// <summary>The check's own output for a setting ("got"), else null.</summary>
    public string? CheckOutput => Item is { Kind: ItemKind.Setting } item ? Got(item.Result?.Detail, item.Item.Item.Check) : null;

    /// <summary>The newer version the library has of what an item pins (<see cref="RepoActions.NewerFor"/>): the host
    /// sets it. Null shows none. It adds a line to the facts and nothing else: the item's state and the counts stay.</summary>
    public Func<CatalogItem, Engine.Library.LibraryRef?>? NewerFor { get; set; }

    /// <summary>Key/value facts, in the design's order: state, kind, os, source, then installed, newest and as of for an
    /// installed package, check, apply, expected, got for a setting, and the last local result for an item that
    /// can't be checked here.</summary>
    public IReadOnlyList<(string Key, string Value)> Facts => Item is null ? [] : BuildFacts(Item);

    /// <summary>Show <paramref name="item"/>; returns once its diff (if any) has loaded or been superseded.</summary>
    public async Task ShowAsync(ItemViewModel? item)
    {
        if (_loading is not null)
        {
            await _loading.CancelAsync().ConfigureAwait(false);
        }

        var loading = new CancellationTokenSource();
        _loading = loading;
        ui.Post(() =>
        {
            Item = item;
            Diff = null;
            FixPath = null;
            FixActions = null;
            Pages = item?.Kind is ItemKind.Package or ItemKind.Toolchain
                ? PackagePages.PagesFor(item.Item, workspace.Context.Target.Os)
                : ItemPages.None;
            IsLoadingDiff = false;
            OnPropertyChanged(nameof(Facts));
            OnPropertyChanged(nameof(CheckOutput));
            OnPropertyChanged(nameof(ShowsPlan));
            OnPropertyChanged(nameof(Plan));
        });

        if (item?.Kind is ItemKind.Package or ItemKind.Toolchain)
        {
            _ = LoadPagesAsync(item, loading.Token);
        }

        // While its own fix runs, the item's progress says what's happening; what a fix would do waits for the next look.
        if (item is not { IsFixable: true, Result: { } result } || item.Fix is { IsActive: true })
        {
            return;
        }

        // A built-in administrator setting has no script: only f's own question sets it.
        if (MachineSetting.Matches(item.Item.Item, workspace.Context.Target.Os))
        {
            ui.Post(() =>
            {
                if (!loading.IsCancellationRequested)
                {
                    FixPath = AdministratorFixFor(item.Item.Item);
                }
            });
            return;
        }

        // Working out the fix, and the diff, read chezmoi's state, which a running chezmoi apply holds locked.
        if (WaitForFixes is { } wait)
        {
            try
            {
                await wait(loading.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        await LoadFixPathAsync(result, loading.Token).ConfigureAwait(false);
        if (item.Kind != ItemKind.Dotfile || loading.IsCancellationRequested)
        {
            return;
        }

        ui.Post(() => IsLoadingDiff = true);
        string? diff;
        try
        {
            diff = await ChezmoiBackend.DiffAsync(item.Item, workspace.Context, loading.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (loading.IsCancellationRequested)
        {
            return;   // the selection moved on while this loaded
        }

        ui.Post(() =>
        {
            if (loading.IsCancellationRequested)
            {
                return;   // posted, then the selection moved on before it ran
            }

            Diff = diff;
            IsLoadingDiff = false;
        });
    }

    /// <summary>Fetches Homebrew's index in the background, once a session, when a Homebrew package's homepage isn't
    /// known only because nothing has cached it (<see cref="ItemPages.WantsBrewIndex"/>); then the homepage is filled in
    /// for the item if it's still the one shown. Null, as in tests, fetches nothing.</summary>
    public BrewIndexWarmer? BrewIndex { get; set; }

    /// <summary>What fixing a built-in administrator setting does, as its fix line says it: for all users, or for a setting
    /// of the signed-in user's own, their account.</summary>
    public static string AdministratorFixFor(SpecItem item) =>
        $"f asks Windows for administrator approval, then reg.exe sets it for {MachineSetting.Who(item)}.";

    /// <summary>Returns once no fix is planned, waiting or running (<see cref="StatusViewModel.WhenFixesIdleAsync"/>); null
    /// waits for nothing.</summary>
    internal Func<CancellationToken, Task>? WaitForFixes { get; init; }

    // What only asking tells: a WinGet package's homepage (winget show), a formula's own homepage. `warm` lets a miss
    // for want of Homebrew's index start fetching it, and look again once it's here.
    private async Task LoadPagesAsync(ItemViewModel item, CancellationToken ct, bool warm = true)
    {
        ItemPages pages;
        try
        {
            pages = await PackagePages.LookUpAsync(item.Item, workspace.Context, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        ui.Post(() =>
        {
            if (!ct.IsCancellationRequested)
            {
                Pages = pages;   // not a lookup for the item before, posted before the selection moved
            }
        });

        // Started after that post, so the lookup it ends in is posted after this one.
        if (warm && pages.WantsBrewIndex && BrewIndex is { } index)
        {
            _ = FillHomepageAsync(item, index, ct);
        }
    }

    // The pane never waits for the index: it's shown as it is, and looked up again once the index is cached, for the
    // same selection only (ct is cancelled when it moves on).
    private async Task FillHomepageAsync(ItemViewModel item, BrewIndexWarmer index, CancellationToken ct)
    {
        try
        {
            if (await index.LoadAsync(workspace.Context).WaitAsync(ct).ConfigureAwait(false))
            {
                await LoadPagesAsync(item, ct, warm: false).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // What `f` would do, worked out the same way the fix itself is: "Re-run .chezmoiscripts/run_onchange_…".
    private async Task LoadFixPathAsync(ItemResult result, CancellationToken ct)
    {
        string? path;
        FixPlan plan;
        try
        {
            plan = await new Fixer().PlanAsync([result], workspace.Context, ct).ConfigureAwait(false);
            path = plan.Actions.FirstOrDefault()?.Description ?? plan.Refused.FirstOrDefault()?.Summary;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ct.IsCancellationRequested)
        {
            ui.Post(() =>
            {
                if (!ct.IsCancellationRequested)
                {
                    FixPath = path;
                    FixActions = plan.Actions;
                }
            });
        }
    }

    private IReadOnlyList<(string, string)> BuildFacts(ItemViewModel item)
    {
        var spec = item.Item.Item;
        var facts = new List<(string, string)>
        {
            ("state", item.Group?.Label() ?? "not checked"),
            ("kind", item.BackendLabel.Length > 0 ? $"{item.KindLabel} · {item.BackendLabel}" : item.KindLabel),
            ("os", spec.Os.Count == 0 ? "all" : string.Join(", ", spec.Os.Select(Name))),
        };

        if (StageFact(item) is { } stage)
        {
            facts.Add(("stage", stage));
        }

        if (item.Item.Linked is { } linked)
        {
            // The same app on each OS, this one's first: "windows  winget Amazon.AWSCLI · configuration.dsc.yaml".
            facts.Add(Linked(item.Item));
            facts.Add(Linked(linked));
        }
        else if (item.Item.Native is { } native)
        {
            facts.Add(("source", native.Id));
        }

        if (PinFact(item) is { } pin)
        {
            facts.Add(pin);
        }

        if (item.Result?.Version is { } version)
        {
            AddVersions(facts, version);
        }

        if (spec.Kind == ItemKind.Toolchain)
        {
            AddToolchain(facts, spec, item.Result?.Toolchain);
        }

        AddPages(facts);

        if (spec.Kind == ItemKind.Setting)
        {
            AddIf(facts, "check", spec.Check);
            AddIf(facts, "apply", spec.Apply);
            AddIf(facts, "expected", spec.Expected);
            AddIf(facts, "got", Got(item.Result?.Detail, spec.Check));
        }

        if (item.Group == DisplayGroup.CantCheck && workspace.LastResult(item.Id) is { State: not ItemState.CantCheckHere } last)
        {
            facts.Add(("last local result", $"{DisplayGroups.For(last.State).Glyph()} {DisplayGroups.For(last.State).Label()}{When(last.At)}"));
        }

        return facts;
    }

    // The recipe a package names, and a newer version of it or of a setting from the library, with how to review it.
    private (string, string)? PinFact(ItemViewModel item)
    {
        var spec = item.Item.Item;
        var newer = NewerFor?.Invoke(item.Item) is { } next ? $"version {next.Version} is in the library · ↵ v reviews it" : null;
        return spec switch
        {
            { Kind: ItemKind.Package, Recipe: { } recipe } => ("recipe", newer is null ? recipe.ToString() : $"{recipe} · {newer}"),
            { Kind: ItemKind.Setting } when newer is not null => ("library", newer),
            _ => null,
        };
    }

    // Why there's nothing to do, and for another OS's package what the Enter menu can do about it: find this OS's, or
    // look again for one marked as having none. A marked one isn't something wrong, so it says only that.
    private string NothingHere(ItemViewModel item)
    {
        var os = workspace.Context.Target.Os;
        return Counterparts.Of(item.Item, os) is null ? item.Summary
            : Counterparts.IsMarked(item.Item, os) ? $"marked as having no {Counterparts.OsName(os)} version, so it isn't looked for · ↵ n looks again"
            : $"{item.Summary.TrimEnd('.')} · ↵ e finds its {Counterparts.OsName(os)} package";
    }

    // source · installed · wanted · newest, then the fix: what it does, and the commands it runs, as a person would type them.
    private IReadOnlyList<(string, string)> BuildPlan(ItemViewModel item)
    {
        var spec = item.Item.Item;
        var native = item.Item.Native;
        var version = item.Result?.Version;
        var plan = new List<(string, string)> { ("source", Source(item.Item)) };
        if (item.Item.Linked is { } linked)
        {
            plan.Add(("linked", $"{Source(linked)}, for {(linked.Item.Backend == PackageBackend.Winget ? "Windows" : "macOS and Linux")}"));
        }

        AddPages(plan);
        if (spec.Kind == ItemKind.Toolchain && RuntimeCatalog.Find(spec.Runtime)?.Installer(spec, workspace.Context.Target.Os) is { } install)
        {
            plan.Add(("installed by", install.Owner));
        }

        plan.Add(("installed", item.Result switch
        {
            null => "not checked yet",
            { Version: { } v } => v.Installed,
            { State: ItemState.Missing } => "no",
            { State: ItemState.Ok } => "yes",
            _ => item.Group?.Label() ?? "not checked",
        }));
        plan.Add(("wanted", spec.Kind == ItemKind.Toolchain ? spec.Version ?? "any version"
            : native?.Requested is { Count: > 0 } requested ? string.Join(", ", requested)
            : $"any version: {spec.Backend switch
            {
                PackageBackend.Winget => "the WinGet configuration",
                PackageBackend.Mise => "mise's config",
                _ => "the Brewfile",
            }} doesn't pin one"));
        if (version is not null)
        {
            plan.Add(("newest", version switch
            {
                { Newest: null } => "unknown",
                { UpdateAvailable: true } when spec.Backend == PackageBackend.Brew =>
                    $"{version.Newest} · update available; HermitCrab doesn't update packages (the install script it writes runs brew bundle --no-upgrade)",
                { UpdateAvailable: true } => $"{version.Newest} · update available",
                { UpdatesItself: true, Recorded: null } when version.Newest != version.Installed =>
                    $"{version.Newest} · the app updates itself, so {version.Index} can't say if it's up to date",
                { UpdatesItself: true } when version.Newest != version.Installed => version.Newest,
                _ => $"{version.Newest} · up to date",
            }));
        }

        if (!item.IsFixable)
        {
            plan.Add(("fix", item.Group == DisplayGroup.Ok ? "nothing to do: it's in place" : $"nothing to do here: {NothingHere(item)}"));
            return plan;
        }

        if (FixActions is not { Count: > 0 } actions)
        {
            plan.Add(("fix", FixPath ?? "working it out…"));   // still loading, or refused: FixPath says why
            return plan;
        }

        foreach (var action in actions)
        {
            plan.Add(("fix", action.Description));
            foreach (var command in Fixer.Commands(action, workspace.Context))
            {
                plan.Add(("runs", command));
            }
        }

        return plan;
    }

    // The file that lists it, and the line it's written as there.
    private static string Source(CatalogItem item)
    {
        var spec = item.Item;
        if (spec.Kind == ItemKind.Toolchain && RuntimeCatalog.Find(spec.Runtime) is { } runtime && spec.Via is { } via)
        {
            return $"{SpecLoader.FileName} · {runtime.Name} {spec.Version} through {RuntimeCatalog.ViaName(via)}";
        }

        return (spec.Backend, item.Native) switch
        {
            (PackageBackend.Brew, { } entry) => $"{entry.File ?? Workspace.BrewfileName} · {entry.Subtype ?? "brew"} \"{entry.Id}\"",
            (PackageBackend.Winget, { } entry) => $"{entry.File ?? Workspace.WingetConfigurationName} · {entry.Id}",
            (PackageBackend.Mise, { } entry) => $"mise's config · {entry.Id}",
            _ => $"{SpecLoader.FileName} only; no package file lists it",
        };
    }

    // runtime · installed by · shell, then each other install with how it goes: HermitCrab only ever says so.
    private void AddToolchain(List<(string, string)> facts, SpecItem spec, ToolchainFindings? findings)
    {
        if (RuntimeCatalog.Find(spec.Runtime) is not { } runtime || spec.Via is not { } via)
        {
            return;
        }

        facts.Add(("runtime", $"{runtime.Name} {spec.Version}"));
        var install = runtime.Installer(spec, workspace.Context.Target.Os);
        facts.Add(("installed by", install?.Owner ?? $"{RuntimeCatalog.Describe(via)}, not set up for this OS"));
        AddIf(facts, "shell", install?.Shell);
        foreach (var other in findings?.Others ?? [])
        {
            facts.Add(("also", $"{other.Owner}: {other.What}"));
            facts.Add(("remove", other.Remove));
        }
    }

    // installed · newest · as of: what the package manager said, and how fresh its idea of "newest" is.
    private void AddVersions(List<(string, string)> facts, PackageVersion version)
    {
        facts.Add(("installed", version switch
        {
            { Recorded: { } recorded } when recorded != version.Installed =>
                $"{version.Installed} (the app updates itself; {version.Index} installed {recorded})",
            { Recorded: not null } => $"{version.Installed} (the app updates itself)",
            { UpdatesItself: true } => $"{version.Installed} (as {version.Index} installed it; the app updates itself)",
            _ => version.Installed,
        }));
        facts.Add(("newest", version switch
        {
            { Newest: null, Index: "mise" } => "unknown: mise outdated didn't answer",
            { Newest: null } => $"unknown: no {version.Index} source lists it",
            { UpdateAvailable: true, Pinned: true } => $"{version.Newest} · update available, but it's pinned",
            { UpdateAvailable: true } => $"{version.Newest} · update available",
            _ when version.Newest == version.Installed => $"{version.Newest} · up to date",
            _ => version.Newest!,
        }));
        facts.Add(("as of", version.Index switch
        {
            "Homebrew" when version.IndexUpdatedAt is { } at => $"Homebrew's index from {Format(at)}; brew update refreshes it",
            "Homebrew" => "Homebrew's index as of its last brew update",
            "mise" => "mise outdated, within the version the config asks for",
            var index => $"{index}'s sources, last refresh unknown",
        }));
    }

    // A setting's detail is "$ <check>\n<output>"; "got" is the output alone.
    private static string? Got(string? detail, string? check)
    {
        if (detail is null)
        {
            return null;
        }

        // The detail was made printable when it was stored, so the prefix has to be too, or a check with a tab or an
        // escape in it would never match.
        var prefix = ToolText.Printable($"$ {check}");
        var rest = detail.StartsWith(prefix, StringComparison.Ordinal) ? detail[prefix.Length..] : detail;
        return rest.Trim() is { Length: > 0 } text ? text : null;
    }

    private string When(DateTimeOffset? at) => at is { } t ? " · " + Format(t) : "";

    private string Format(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, clock.LocalTimeZone).ToString("MMM d HH:mm", CultureInfo.InvariantCulture);

    // A WinGet package's page is its homepage (WinGet has no site of its own), and says so.
    private void AddPages(List<(string, string)> lines)
    {
        AddIf(lines, Pages.PageIsSite && Item?.Kind == ItemKind.Package ? "homepage" : "page", Pages.Page);
        AddIf(lines, "homepage", Pages.Homepage);
    }

    // One OS's package of a linked pair: the OS it's for, then the entry and its file.
    private (string, string) Linked(CatalogItem package)
    {
        var os = package.Item.Backend == PackageBackend.Winget ? "windows" : workspace.Context.Target.Os == TargetOs.Linux ? "linux" : "mac";
        var entry = package.Native is { } native
            ? package.Item.Backend == PackageBackend.Winget
                ? $"winget {native.Id} · {native.File ?? Workspace.WingetConfigurationName}"
                : $"{native.Subtype ?? "brew"} \"{native.Id}\" · {native.File ?? Workspace.BrewfileName}"
            : package.Id;
        return (os, entry);
    }

    // The stage the row shows, and for a linked pair whose halves differ, the other OS's too: "10 · its windows package
    // has 20", or when only that one has a stage "20, from its windows package; setup here doesn't stage it", since setup
    // stages an item by its own stage.
    private string? StageFact(ItemViewModel item)
    {
        var (own, other) = (item.Item.Item.Stage, item.Item.Linked?.Item.Stage);
        if (own == other || other is null || item.Item.Linked is not { } linked)
        {
            return own?.ToString(CultureInfo.InvariantCulture);
        }

        var os = Linked(linked).Item1;
        return own is null ? $"{other}, from its {os} package; setup here doesn't stage it" : $"{own} · its {os} package has {other}";
    }

    private static void AddIf(List<(string, string)> facts, string key, string? value)
    {
        if (value is { Length: > 0 })
        {
            facts.Add((key, value));
        }
    }

    private static string Name(TargetOs os) => os switch
    {
        TargetOs.MacOS => "macos",
        TargetOs.Windows => "windows",
        _ => "linux",
    };
}
