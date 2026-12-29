using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A file on this machine that a whole <c>chezmoi apply</c> would replace with the repo's version.</summary>
/// <param name="Path">Its path under the home directory, as <c>chezmoi status</c> prints it.</param>
/// <param name="WrittenByChezmoi">chezmoi wrote it before and it has changed since (<c>MM</c>): chezmoi asks about it in a
/// terminal and stops without one. False: it was here before chezmoi managed it, and chezmoi replaces it without asking.</param>
public sealed record LocalChange(string Path, bool WrittenByChezmoi);

/// <summary>What setting up the machine will do: where every item stands now, the fix plan for what's drifted or
/// missing, made with the terminal at hand, and the files here the apply would replace.</summary>
/// <param name="Before">Every item, as it stands now.</param>
/// <param name="Fix">The fix plan for what's drifted or missing.</param>
/// <param name="LocalChanges">Null when chezmoi couldn't say.</param>
public sealed record MachineSetupPlan(IReadOnlyList<ItemResult> Before, FixPlan Fix, IReadOnlyList<LocalChange>? LocalChanges = null)
{
    /// <summary>Why <see cref="LocalChanges"/> is null.</summary>
    public string? LocalChangesProblem { get; init; }

    internal bool HasPendingScripts { get; init; }

    /// <summary>This machine's spec items whose own script chezmoi would run now (<see cref="MachineSetup.Waiting"/>): a
    /// setting moved to a newer version, here or on a machine this one pulled from. Their checks may all pass.</summary>
    public IReadOnlyList<Catalog.CatalogItem> WaitingScripts { get; init; } = [];

    /// <summary>What chezmoi said when <c>chezmoi status</c> gave no answer, so <see cref="WaitingScripts"/> is unknown;
    /// null when it answered, or when none of this machine's items has a script that could be waiting.</summary>
    public string? WaitingProblem { get; init; }
}

/// <summary>How setting up went.</summary>
/// <param name="Apply">chezmoi's own outcome.</param>
/// <param name="After">Every item, checked again.</param>
public sealed record MachineSetupOutcome(FixOutcome Apply, IReadOnlyList<ItemResult> After)
{
    /// <summary>What's still not ok, apart from manual steps, which only a person does, what doesn't apply here, and what
    /// waits on a person this session can't stand in for (<see cref="WaitingOnAPerson"/>). John's rule, 2026-12-01: those
    /// don't fail setup, and the summary names each.</summary>
    public IReadOnlyList<ItemResult> Left => [.. After.Where(r => r.State is not (ItemState.Ok or ItemState.Manual or ItemState.CantCheckHere) && !WaitsOnAPerson(r))];

    /// <summary>What's not ok only because it waits on a person (<see cref="ItemResult.NeedsPerson"/>: an administrator's
    /// one-time install of Python's install manager).</summary>
    public IReadOnlyList<ItemResult> WaitingOnAPerson => [.. After.Where(r => r.State is not (ItemState.Ok or ItemState.Manual or ItemState.CantCheckHere) && WaitsOnAPerson(r))];

    // Only when that person's commands finish it: another install of the runtime (Homebrew's Python) is a different job
    // for a person, removing it, which setup counts as left wherever it's found, so it still fails setup.
    private static bool WaitsOnAPerson(ItemResult result) => result.NeedsPerson is not null && (result.Toolchain?.Others.Count ?? 0) == 0;

    public IReadOnlyList<ItemResult> Manual => [.. After.Where(r => r.State == ItemState.Manual)];

    public ItemResult? PausedFor { get; init; }

    /// <summary>chezmoi finished, and nothing but optional manual steps is left.</summary>
    public bool Ok => Apply.Ok && PausedFor is null && Left.Count == 0;

    /// <summary>The result in a line: counts by state, as the status screen shows them.</summary>
    public string Summary => PausedFor is { } package
        ? $"Setup paused for {package.Id}. {package.Summary} Run setup again to continue."
        : $"{(Apply.Ok ? "Set up" : Apply.Summary.TrimEnd('.'))}. " + string.Join(", ", ItemStates.DisplayOrder
        .Select(state => (state, count: After.Count(r => r.State == state)))
        .Where(c => c.count > 0)
        .Select(c => $"{c.count} {c.state.Label()}")) + ".";
}

/// <summary>
/// "Set up this machine": apply required package targets first when they need interactive setup, then the whole
/// source in chezmoi's order (<see cref="ScriptOrder"/>), and check every item afterwards.
///
/// <para>The apply has the terminal (<see cref="Fixer.ApplyAllAsync"/>), because Homebrew's casks and the macOS
/// <c>.pkg</c> toolchain installers ask for a password through <c>sudo</c>. So it runs from <c>hermitcrab setup</c>, or
/// after the TUI has handed the terminal back; never under the TUI.</para>
/// </summary>
public static class MachineSetup
{
    /// <summary>Check every item, plan the fix for what isn't right, and find the files here the apply would replace.
    /// Nothing changes.</summary>
    public static async Task<MachineSetupPlan> PlanAsync(Workspace workspace, CancellationToken ct = default)
    {
        var before = await CheckAllAsync(workspace, ct).ConfigureAwait(false);
        // Numbered packages use an isolated subset. Planning them against the shared installer would
        // promise a full batch and could clear its state even when no unstaged item needs it.
        var fix = await new Fixer { WithTerminal = true }.PlanAsync(
            before.Where(r => r.Item.Item.Stage is null), workspace.Context, ct).ConfigureAwait(false);
        var (changes, problem, scripts) = await InspectAsync(workspace.Context, ct).ConfigureAwait(false);
        var items = before.Select(r => r.Item).ToList();
        return new MachineSetupPlan(before, fix, changes)
        {
            LocalChangesProblem = problem, HasPendingScripts = scripts is { Count: > 0 },
            WaitingScripts = scripts is null ? [] : Waiting(items, scripts, workspace.Context),
            // Only when one of this machine's items has a script that could be waiting: a repo without one doesn't need it.
            WaitingProblem = scripts is null && Waitable(items, workspace.Context).Any() ? problem : null,
        };
    }

    /// <summary>Of <paramref name="items"/>, the ones whose own script (<c>apply</c>) chezmoi has waiting to run here: those
    /// <c>chezmoi status</c> reports as <c>R</c>. Asks chezmoi; null when it can't say, with what it said.</summary>
    public static async Task<(IReadOnlyList<Catalog.CatalogItem>? Waiting, Processes.CliResult Status)> WaitingAsync(
        CheckContext context, IEnumerable<Catalog.CatalogItem> items, CancellationToken ct = default)
    {
        var status = await ChezmoiAsync(context, ["status"], ct).ConfigureAwait(false);
        return (status.Ok ? Waiting(items, ScriptsIn(status.Stdout), context) : null, status);
    }

    /// <summary>
    /// Of <paramref name="items"/>, this machine's spec items whose own script is among <paramref name="waiting"/>, the
    /// scripts <c>chezmoi status</c> reports as <c>R</c>, which chezmoi runs on its next apply. A <c>run_onchange_</c>
    /// script is waiting when its content changed since it last ran here (a setting moved to a newer version), a
    /// <c>run_once_</c> one when it never ran here. A plain <c>run_</c> script runs on every apply, so chezmoi always
    /// reports it, and it never counts: otherwise setup would never again have nothing to apply.
    /// </summary>
    internal static IReadOnlyList<Catalog.CatalogItem> Waiting(IEnumerable<Catalog.CatalogItem> items, IReadOnlyCollection<string> waiting, CheckContext context) =>
        waiting.Count == 0 ? [] : [.. Waitable(items, context)
            .Where(w => waiting.Contains(w.Script.TargetName, StringComparer.OrdinalIgnoreCase)).Select(w => w.Item)];

    /// <summary>Of <paramref name="items"/>, the ones whose own script chezmoi could have waiting here (<see cref="Waitable"/>).</summary>
    internal static IReadOnlyList<Catalog.CatalogItem> CouldWait(IEnumerable<Catalog.CatalogItem> items, CheckContext context) =>
        [.. Waitable(items, context).Select(w => w.Item)];

    // This machine's spec items with a script of their own that chezmoi could have waiting: run_once_ or run_onchange_.
    // A retired setting is left out, as f leaves it: its script can't succeed. (A built-in administrator setting has no
    // script: MachineSetting.Matches only matches one without an apply.)
    private static IEnumerable<(Catalog.CatalogItem Item, ChezmoiScript Script)> Waitable(IEnumerable<Catalog.CatalogItem> items, CheckContext context) =>
        items.Where(i => i.InSpec && i.Item.Apply is { Length: > 0 }
                && MachineSetting.Retired(i.Item, context.Target.Os) is null
                && Applicability.WhyNot(i.Item with { Session = SessionRequirement.Any }, context.Target, context.Profile) is null)
            .Select(i => (Item: i, Script: ChezmoiScript.FromSourcePath(Unprefixed(i.Item.Apply!))))
            .Where(w => w.Script is { Run: not ScriptRun.Always })
            .Select(w => (w.Item, w.Script!));

    private static string Unprefixed(string apply)
    {
        var path = apply.Trim().Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path;
    }

    // The scripts `chezmoi status` reports as waiting to run (R), by target path.
    private static List<string> ScriptsIn(string status) =>
        [.. status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'))
            .Where(l => l.Length >= 4 && l[1] == 'R').Select(l => l[3..].Replace('\\', '/'))];

    /// <summary>
    /// The files a whole apply would replace with the repo's version, so the edits made here would be lost. Recorded with
    /// chezmoi v2.73.3:
    /// <list type="bullet">
    /// <item><c>MM</c> in <c>chezmoi status</c>: chezmoi wrote it, and it has changed since. A plain apply asks about it in a
    /// terminal, and without one fails at the question (EOF) and leaves it.</item>
    /// <item><c> M</c> with no <c>entryState</c> record: it was here before chezmoi managed it. A plain apply replaces it
    /// without asking. (<c> M</c> with a record is the repo's version having changed, which is what an apply is for.)</item>
    /// </list>
    /// Scripts (<c>R</c>) and new files (<c>A</c>) lose nothing. Null, with why, when chezmoi can't say.
    /// </summary>
    public static async Task<(IReadOnlyList<LocalChange>? Changes, string? Problem)> LocalChangesAsync(CheckContext context, CancellationToken ct = default)
    {
        var (changes, problem, _) = await InspectAsync(context, ct).ConfigureAwait(false);
        return (changes, problem);
    }

    // Scripts is null when chezmoi status gave no answer; a state dump that fails after it keeps the scripts it reported.
    private static async Task<(IReadOnlyList<LocalChange>? Changes, string? Problem, IReadOnlyList<string>? Scripts)> InspectAsync(
        CheckContext context, CancellationToken ct)
    {
        var status = await ChezmoiAsync(context, ["status"], ct).ConfigureAwait(false);
        var dump = status.Ok ? await ChezmoiAsync(context, ["state", "dump", "--format=json"], ct).ConfigureAwait(false) : default;
        var state = dump.Ok ? ChezmoiState.Parse(dump.Stdout) : null;
        var scripts = status.Ok ? ScriptsIn(status.Stdout) : null;
        if (!status.Ok || state is null)
        {
            var why = !status.Ok ? status : dump;
            return (null, BackendResults.FirstLine(why.Message("chezmoi gave no answer")), scripts);
        }

        var written = state.EntryKeys.Select(k => k.Replace('\\', '/')).ToList();
        var changes = new List<LocalChange>();
        foreach (var line in status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')))
        {
            if (line.Length < 4 || line[1] is ' ' or 'A' or 'R')
            {
                continue;
            }

            var path = line[3..];
            if (line[0] != ' ')
            {
                changes.Add(new LocalChange(path, WrittenByChezmoi: true));
            }
            else if (!written.Any(k => k.EndsWith("/" + path.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)))
            {
                changes.Add(new LocalChange(path, WrittenByChezmoi: false));
            }
        }

        return (changes, null, scripts);
    }

    /// <summary>Apply everything, check every item again, and record where the machine stands in its fleet file. With
    /// <paramref name="terminal"/>, chezmoi asks about each file changed since it wrote it; <paramref name="overwrite"/>
    /// (<c>--force</c>) replaces every file without asking, only when the user said so. An installer the apply ran may have
    /// added a folder to the PATH a new shell gets (Python's install manager MSI adds <c>C:\Program Files\PyManager\</c>),
    /// so the PATH is read again (<see cref="Prerequisites.PathAsync"/>) and put into effect with <paramref name="usePath"/>
    /// before the check: <paramref name="currentPath"/> is this process's.</summary>
    public static async Task<MachineSetupOutcome> ApplyAsync(
        Workspace workspace, MachineSetupPlan plan, bool terminal, bool overwrite = false, Action<string>? onStep = null, CancellationToken ct = default,
        string? currentPath = null, Action<string>? usePath = null, ISetupHost? packageHost = null)
    {
        var remaining = plan.Fix;
        var context = workspace.Context;
        var current = plan.Before;
        var stages = current.Where(r => r.Item.Item.Stage.HasValue && RequiredHere(r, context))
            .Select(r => r.Item.Item.Stage!.Value).Distinct().Order().ToList();
        foreach (var number in stages)
        {
            ct.ThrowIfCancellationRequested();
            var members = current.Where(r => r.Item.Item.Stage == number && RequiredHere(r, context)).ToList();
            if (!members.Any(NeedsPreparation))
            {
                continue;
            }

            onStep?.Invoke($"Stage {number}: {string.Join(", ", members.Select(r => r.Id))}");
            if (members.Any(r => r.State is ItemState.CantCheckHere or ItemState.CheckFailed))
            {
                return await FinishAsync(workspace, new FixOutcome(true, "Stage not started.", ""), current,
                    null, ct, requiredOnly: true, stage: number).ConfigureAwait(false);
            }

            var packages = members.Where(r => r.Item.Kind == ItemKind.Package && r.State.IsFixable()).ToList();
            var install = new FixOutcome(true, "Already installed.", "");
            if (packages.Count > 0)
            {
                // Keep satisfied WinGet dependencies in the same file for DSC to resolve on resume.
                var inputs = members.Where(r => r.Item.Kind == ItemKind.Package
                    && packages.Any(p => p.Item.Native?.File == r.Item.Native?.File));
                install = await PackageStage.InstallAsync(context, inputs, terminal, ct).ConfigureAwait(false);
                if (!install.Ok)
                {
                    return await FinishAsync(workspace, install, await CheckAllAsync(workspace, ct).ConfigureAwait(false),
                        null, ct).ConfigureAwait(false);
                }

                var updated = new Dictionary<Catalog.CatalogItem, ItemResult>(ReferenceEqualityComparer.Instance);
                await foreach (var result in workspace.CheckAsync(members.Select(r => r.Item), ct).ConfigureAwait(false))
                {
                    updated[result.Item] = result;
                }

                current = [.. current.Select(r => updated.GetValueOrDefault(r.Item, r))];
            }

            var stage = await FinishAsync(workspace, install, current, packageHost, ct, requiredOnly: true, stage: number, progress: onStep).ConfigureAwait(false);
            if (stage.PausedFor is not null)
            {
                return stage;
            }

            current = stage.After;
        }

        if (current.Any(r => r.Item.Item.Stage is null && RequiredHere(r, context) && NeedsPreparation(r)))
        {
            var first = remaining.Actions.Where(a => a.Items.Any(i => i.Item is { SetupWait: true, Stage: null })).ToList();
            if (first.Count > 0)
            {
                onStep?.Invoke("Installing required packages before the rest of setup…");
            }

            var install = await Fixer.ApplyPrerequisitesAsync(new FixPlan(first, []), workspace.Context, terminal, overwrite, ct).ConfigureAwait(false);
            var results = first.Count == 0 ? current : await CheckAllAsync(workspace, ct).ConfigureAwait(false);
            var stage = await FinishAsync(workspace, install, results, packageHost, ct, requiredOnly: true, progress: onStep).ConfigureAwait(false);
            if (!install.Ok || stage.PausedFor is not null)
            {
                return stage;
            }

            // Keep chezmoi's new run_onchange_ state so the full apply doesn't reinstall these packages.
            remaining = remaining with { Actions = [.. remaining.Actions.Except(first)] };
        }

        ct.ThrowIfCancellationRequested();
        onStep?.Invoke("Running chezmoi apply. Installers may ask for your password.");
        var apply = await new Fixer { WithTerminal = true }.ApplyAllAsync(remaining, workspace.Context, terminal, overwrite, ct).ConfigureAwait(false);

        // Checked as a new shell would see the machine, not with the PATH this process had before the apply.
        if (usePath is not null
            && await Prerequisites.PathAsync(workspace.Context.Transport, workspace.Context.Target, currentPath, ct).ConfigureAwait(false) is { } path)
        {
            usePath(path);
        }

        // Checked whether or not chezmoi finished: a failed apply has usually done most of its work.
        onStep?.Invoke("Checking every item again…");
        var after = await CheckAllAsync(workspace, ct).ConfigureAwait(false);
        return await FinishAsync(workspace, apply, after, packageHost, ct, afterFullApply: true).ConfigureAwait(false);
    }

    internal static bool PendingSetup(ItemResult result) =>
        result is { State: ItemState.Manual, Item.SetupCheck: not null };

    // Even a configured app can have online-only files. Request them once per setup, never on status.
    internal static bool NeedsPreparation(ItemResult result) =>
        NeedsSetup(result) || result.Item.Item.SyncFirst.Count > 0;

    internal static bool NeedsSetup(ItemResult result) =>
        result.State != ItemState.Ok && (result.State != ItemState.Manual || result.Item.Item.SetupWait);

    // An OS or profile mismatch is irrelevant, but an unavailable desktop or disabled backend cannot prove readiness.
    internal static bool RequiredHere(ItemResult result, CheckContext context) =>
        (result.Item.Item.SetupWait || result.Item.Item.Stage.HasValue)
        && Applicability.WhyNot(result.Item.Item with { Session = SessionRequirement.Any }, context.Target, context.Profile) is null;

    // Also reached when the app was installed earlier and only first-run setup remains.
    internal static async Task<MachineSetupOutcome> FinishAsync(Workspace workspace, FixOutcome apply,
        IReadOnlyList<ItemResult> results, ISetupHost? host, CancellationToken ct, bool requiredOnly = false, int? stage = null,
        bool afterFullApply = false, Action<string>? progress = null)
    {
        var context = workspace.Context;
        var after = results.ToArray();
        ItemResult? paused = null;
        if (apply.Ok)
        {
            var interactive = host is { HasTerminal: true } && context.Target.HasDesktopSession;
            foreach (var i in Enumerable.Range(0, after.Length).OrderByDescending(i => after[i].Item.Item.SetupWait)
                .ThenBy(i => after[i].Item.Item.Stage ?? int.MaxValue))
            {
                var required = RequiredHere(after[i], context);
                if (requiredOnly && (!required || after[i].Item.Item.Stage != stage))
                {
                    continue;
                }

                if (interactive && PendingSetup(after[i]) && (!requiredOnly || after[i].Item.Item.SetupWait))
                {
                    after[i] = await PromptAsync(after[i], context, host!, ct).ConfigureAwait(false);
                }

                if (!afterFullApply && required && after[i].State == ItemState.Ok && after[i].Item.Item.SyncFirst.Count > 0)
                {
                    after[i] = await SyncFirst.ReadAsync(after[i], context, interactive ? host : null, progress, ct).ConfigureAwait(false);
                }

                if (required && !afterFullApply && NeedsSetup(after[i]))
                {
                    paused = after[i];
                    break;
                }
            }
        }

        if (!requiredOnly || paused is not null || !apply.Ok)
        {
            await workspace.RecordAsync(after, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
        }

        return new MachineSetupOutcome(apply, after) { PausedFor = paused };
    }

    private static async Task<ItemResult> PromptAsync(ItemResult package, CheckContext context, ISetupHost host, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        host.Say($"== {package.Id}. {package.Summary}");
        if (package.Item.SetupLaunch is { } launch)
        {
            host.SayWhole(Processes.ToolText.Clean(launch.Trim()));
            if (host.Confirm($"Open {package.Id} with this command?"))
            {
                var result = await ShellCommand.RunAsync(context, launch, SettingBackend.CheckTimeout, ct).ConfigureAwait(false);
                if (!result.Ok)
                {
                    host.Say($"Couldn't open {package.Id}: {BackendResults.Why(result, "The launcher")} Open it by hand.");
                }
            }
        }

        var current = package;
        var later = package.Item.Item.SetupWait ? "pause setup" : "leave it for later";
        while (PendingSetup(current) && host.Confirm($"Check {package.Id} again? Finish in the app first, or answer no to {later}."))
        {
            ct.ThrowIfCancellationRequested();
            // The package is installed. Repeating winget configure test would check the entire file again.
            current = await Checker.CheckSetupAsync(package, context, ct).ConfigureAwait(false);
            host.Say($"  {package.Id}: {current.State.Label()}. {current.Summary}");
        }

        return current;
    }

    private static Task<Processes.CliResult> ChezmoiAsync(CheckContext context, IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target),
            exe => new CommandRequest(exe, ["--source", context.SourceDirectory, "--no-tty", .. arguments]) { Timeout = TimeSpan.FromSeconds(60) }, ct);

    private static async Task<IReadOnlyList<ItemResult>> CheckAllAsync(Workspace workspace, CancellationToken ct)
    {
        var results = new List<ItemResult>();
        await foreach (var result in workspace.CheckAsync(ct: ct).ConfigureAwait(false))
        {
            results.Add(result);
        }

        return [.. results
            .OrderBy(r => ItemStates.DisplayOrder.ToList().IndexOf(r.State))
            .ThenBy(r => r.Id, StringComparer.OrdinalIgnoreCase)];
    }
}
