using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Fix;

/// <summary>One thing <c>chezmoi apply</c> will do, and the items it fixes.</summary>
/// <param name="Description">What happens, for a person: "Re-run .chezmoiscripts/run_onchange_install-packages.sh".</param>
/// <param name="Target">The absolute target path to pass to <c>chezmoi apply</c>.</param>
/// <param name="ClearState">chezmoi state entries to delete first, so an unchanged script runs again.</param>
/// <param name="Items">The drifted or missing items this fixes.</param>
public sealed record FixAction(
    string Description,
    string Target,
    IReadOnlyList<(string Bucket, string Key)> ClearState,
    IReadOnlyList<CatalogItem> Items)
{
    /// <summary>Files to write in the source repo before chezmoi runs, by full path: a script HermitCrab writes that the
    /// repo doesn't have yet. The description says so, and the files are left uncommitted.</summary>
    public IReadOnlyList<(string Path, string Text)> Writes { get; init; } = [];

    /// <summary>The folders above a file's <see cref="Target"/> that aren't in the home folder yet, outermost first, by full
    /// path. chezmoi doesn't create a missing parent of a target it's given, so the apply names them too (see
    /// <see cref="Fixer.MissingFoldersAsync"/>).</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>Which of the fix's chezmoi runs applies <see cref="Target"/>: a file, unless it's a script.</summary>
    public FixStep Step { get; init; }
}

/// <summary>When a fix applies an action's target, in this order. chezmoi applies the targets it's named in path order
/// and ignores a script's <c>before_</c> and <c>after_</c> (chezmoi v2.73.3 and v2.75.0), and
/// <c>~/.chezmoiscripts/…</c> sorts before <c>~/.config/…</c>: named together, mise's <c>after_</c> install script ran
/// before mise's config was written, so <c>mise install</c> found nothing to install. So a plan with files and scripts
/// is applied in separate runs, one per step.</summary>
public enum FixStep
{
    /// <summary>A <c>before_</c> script, run before the files are written.</summary>
    ScriptBeforeFiles = -1,

    /// <summary>A dotfile or mise's config.</summary>
    File = 0,

    /// <summary>Any other script, run once the files are written.</summary>
    ScriptAfterFiles = 1,
}

/// <summary>What a fix will do, and what it can't fix and why.</summary>
public sealed record FixPlan(IReadOnlyList<FixAction> Actions, IReadOnlyList<ItemResult> Refused)
{
    public bool IsEmpty => Actions.Count == 0;
}

/// <summary>How an applied fix went. <see cref="Output"/> is chezmoi's own output, including what any script printed.</summary>
public sealed record FixOutcome(bool Ok, string Summary, string Output)
{
    private readonly string _summary = ToolText.Clean(Summary);
    private readonly string _output = ToolText.Clean(Output);

    /// <summary>What happened, in a line: it carries chezmoi's words, so it's <see cref="ToolText.Clean"/>ed.</summary>
    public string Summary
    {
        get => _summary;
        init => _summary = ToolText.Clean(value);
    }

    /// <summary>chezmoi's and the scripts' output, <see cref="ToolText.Clean"/>ed for whoever prints it.</summary>
    public string Output
    {
        get => _output;
        init => _output = ToolText.Clean(value);
    }
}

/// <summary>
/// Turns drifted and missing items into <c>chezmoi apply</c> runs. HermitCrab never writes a dotfile or installs
/// a package itself; every fix goes through chezmoi:
/// <list type="bullet">
/// <item>A dotfile: <c>chezmoi apply ~/path</c> for that file. When folders above it aren't in the home folder yet, they're
/// named first, with <c>--recursive=false</c> (<see cref="FixAction.Folders"/>); so is mise's config's.</item>
/// <item>A setting: the chezmoi script its <c>apply</c> names, by source path.</item>
/// <item>A package: the scripts in the source repo that mention <c>brew bundle</c>, <c>winget configure</c> or
/// <c>mise install</c>; for mise, its config file too.</item>
/// <item>A toolchain: as a package when its choice is an entry in mise's config or the WinGet configuration; otherwise
/// its installer's own script (<see cref="ToolchainScripts"/>). One that needs an administrator password is refused,
/// with the command to run in a terminal, and so is one whose only drift is another install: only a person removes that.</item>
/// <item>A Windows folder: the folders script (<see cref="WindowsFolders.Script"/>), written into the source repo first
/// when it isn't there, since it reads every folder from the spec and a spec written by hand has no other way to get it.
/// Dropbox's folder is refused with the steps: only Dropbox moves it.</item>
/// <item>A font: the fonts script (<see cref="RepoFonts.Script"/>), written first in the same way.</item>
/// </list>
/// A plan with both files and scripts is applied in separate chezmoi runs, <c>before_</c> scripts, then the files, then
/// the other scripts, since chezmoi doesn't keep that order among targets it's named (<see cref="FixStep"/>); the plan's
/// actions are listed in that order.
/// A script whose contents haven't changed won't run again on its own, so its state entry is deleted first.
/// Which bucket holds it depends on the script (see docs/how-it-works.md); the mechanism was tested against
/// chezmoi v2.73.3, and the recordings are in tests/…/Fixtures/chezmoi.
/// </summary>
public sealed class Fixer
{
    /// <summary>Package scripts install software, which can take a long time.</summary>
    public static readonly TimeSpan ApplyTimeout = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The plan is applied where the user is at a terminal (<see cref="Setup.MachineSetup"/>), so an installer that
    /// asks for a password can be run rather than refused.</summary>
    public bool WithTerminal { get; init; }

    private static readonly Dictionary<PackageBackend, (string Marker, string Tool)> PackageScripts = new()
    {
        [PackageBackend.Brew] = ("brew bundle", "Homebrew"),
        [PackageBackend.Winget] = ("winget configure", "WinGet"),
        [PackageBackend.Mise] = ("mise install", "mise"),
    };

    /// <summary>The results <c>hermitcrab status</c> counts as wrong that a fix has nothing to do for: a check that gave no
    /// answer. A fix can't say they're right, so <c>hermitcrab fix</c> names each with its reason and exits 1, whatever else
    /// it fixed. Items for another machine and manual steps aren't among them.</summary>
    public static IReadOnlyList<ItemResult> Unanswered(IEnumerable<ItemResult> results) =>
        [.. results.Where(r => r.State.IsProblem() && !r.State.IsFixable())];

    /// <summary><c>hermitcrab fix</c>'s exit code. 1 when <paramref name="plan"/> refused an item or a check gave no answer
    /// (<see cref="Unanswered"/>): those are still wrong, whatever else the run fixed, with or without <c>--dry-run</c>.
    /// Otherwise 0 when the run <paramref name="succeeded"/>: a dry run, an empty plan, or an apply after which every fixed
    /// item checks ok.</summary>
    public static int ExitCode(FixPlan plan, IReadOnlyCollection<ItemResult> unanswered, bool succeeded) =>
        succeeded && plan.Refused.Count == 0 && unanswered.Count == 0 ? 0 : 1;

    /// <summary>Work out what fixes the drifted and missing results. Everything else is left alone.</summary>
    public async Task<FixPlan> PlanAsync(IEnumerable<ItemResult> results, CheckContext context, CancellationToken ct = default)
    {
        var fixable = results.Where(r => r.State.IsFixable()).ToList();

        // A built-in administrator setting is never fixed here, nor its script looked for: only its own yes elevates reg.exe.
        List<ItemResult> elevated = [.. fixable.Where(r => MachineSetting.Matches(r.Item.Item, context.Target.Os)).Select(r => Refuse(r, MachineSetting.OnlyItsOwnYes))];
        fixable.RemoveAll(r => MachineSetting.Matches(r.Item.Item, context.Target.Os));

        // One an earlier library wrote under a Policies key: its script can only fail, with Windows' "access denied".
        foreach (var r in fixable.ToList())
        {
            if (MachineSetting.Retired(r.Item.Item, context.Target.Os) is { } why)
            {
                elevated.Add(Refuse(r, why));
                fixable.Remove(r);
            }
        }
        if (context.DisabledBackends.Contains(BackendSwitches.Chezmoi))
        {
            return new FixPlan([], [.. elevated, .. fixable.Select(r => Refuse(r, ChezmoiOff))]);
        }

        var refused = new List<ItemResult>(elevated);
        var actions = new List<FixAction>();

        foreach (var dotfile in fixable.Where(r => r.Item.Kind == ItemKind.Dotfile))
        {
            if (dotfile.Item.Native is { } entry)
            {
                actions.Add(new FixAction(
                    dotfile.State == ItemState.Missing
                        ? $"Create ~/{entry.Id} from the source"
                        : $"Overwrite ~/{entry.Id} with the source version, replacing the edits made on disk",
                    BackendResults.Combine(context.Target.HomeDirectory, entry.Id, context.Target),
                    [],
                    [dotfile.Item])
                {
                    Folders = await MissingFoldersAsync(entry.Id, context, ct).ConfigureAwait(false),
                });
            }
            else
            {
                refused.Add(Refuse(dotfile, "chezmoi doesn't manage it, so there's nothing to apply."));
            }
        }

        foreach (var dropbox in fixable.Where(r => r.Item.Item is { Kind: ItemKind.Folder, Folder: WindowsFolders.Dropbox }))
        {
            refused.Add(Refuse(dropbox, DropboxSteps(dropbox.Item.Item.Path!)));
        }

        var scripted = fixable.Where(r => r.Item.Kind is ItemKind.Setting or ItemKind.Package or ItemKind.Toolchain or ItemKind.Font
            || r.Item.Item is { Kind: ItemKind.Folder } folder && folder.Folder != WindowsFolders.Dropbox).ToList();
        if (scripted.Count > 0)
        {
            await PlanScriptsAsync(scripted, context, actions, refused, ct).ConfigureAwait(false);
        }

        foreach (var other in fixable.Where(r => r.Item.Kind is not (ItemKind.Dotfile or ItemKind.Setting or ItemKind.Package or ItemKind.Toolchain or ItemKind.Folder or ItemKind.Font)))
        {
            refused.Add(Refuse(other, "Only a person can fix this."));
        }

        // In the order the runs apply them, so every list of the plan's commands is in the order they run.
        return new FixPlan([.. Merge(actions).OrderBy(a => a.Step)], refused);
    }

    private const string ChezmoiOff = "chezmoi is turned off in Settings › Backends, and every fix runs through it.";

    /// <summary>For settings whose check passes: re-run each one's own script that chezmoi has waiting
    /// (<see cref="Setup.MachineSetup.WaitingAsync"/>), as after moving it to a newer version, whose script changed. One with
    /// nothing waiting is left out of the plan, unrefused: it's in place. When chezmoi can't say, each is refused with what
    /// it said, never taken as in place. Built-in administrator settings and retired ones
    /// are never run here, as in <see cref="PlanAsync"/>.</summary>
    public async Task<FixPlan> PlanWaitingScriptsAsync(IReadOnlyList<ItemResult> results, CheckContext context, CancellationToken ct = default)
    {
        var settings = results.Where(r => r.Item.Kind == ItemKind.Setting && !MachineSetting.Matches(r.Item.Item, context.Target.Os)
            && MachineSetting.Retired(r.Item.Item, context.Target.Os) is null).ToList();
        if (settings.Count == 0)
        {
            return new FixPlan([], []);
        }

        if (context.DisabledBackends.Contains(BackendSwitches.Chezmoi))
        {
            // Not "in place" either: with chezmoi off, nothing asked whether its script is waiting. One whose script could
            // never be waiting here (none, a plain run_ one, another machine's) is in place.
            var could = Setup.MachineSetup.CouldWait(settings.Select(r => r.Item), context);
            return new FixPlan([], [.. settings.Where(r => could.Contains(r.Item)).Select(r => Refuse(r, ChezmoiOff))]);
        }

        var (waiting, status) = await Setup.MachineSetup.WaitingAsync(context, settings.Select(r => r.Item), ct).ConfigureAwait(false);
        if (waiting is null)
        {
            // Not "in place": without chezmoi's answer, nothing says the script isn't waiting.
            return new FixPlan([], [.. settings.Select(r => Refuse(r, OnePassword.NeededBy(status) ? OnePassword.TemplateNeedsIt(context.Target)
                : $"Couldn't ask chezmoi whether its script is waiting to run here: {BackendResults.FirstLine(status.Message("chezmoi gave no answer"))}"))]);
        }

        var scripted = settings.Where(r => waiting.Contains(r.Item)).ToList();
        var actions = new List<FixAction>();
        var refused = new List<ItemResult>();
        if (scripted.Count > 0)
        {
            await PlanScriptsAsync(scripted, context, actions, refused, ct).ConfigureAwait(false);
        }

        return new FixPlan([.. Merge(actions).OrderBy(a => a.Step)], refused);
    }

    /// <summary>What applying the plan would change in the dotfiles, without changing anything:
    /// <c>chezmoi apply --dry-run --verbose</c> over the plan's dotfile targets and mise's config. Script re-runs don't appear in a
    /// dry run (their state is only cleared when the plan is applied), so the plan's own descriptions cover those.</summary>
    public async Task<string> PreviewAsync(FixPlan plan, CheckContext context, CancellationToken ct = default)
    {
        // mise's config is a file too, written to fix its tools, so what that would change in it is shown.
        var miseConfig = BackendResults.Combine(context.Target.HomeDirectory, MiseConfigParser.TargetPath, context.Target);
        var files = plan.Actions
            .Where(a => a.ClearState.Count == 0 && (a.Items.All(i => i.Kind == ItemKind.Dotfile) || a.Target == miseConfig))
            .ToList();
        if (files.Count == 0)
        {
            return "";
        }

        var run = await RunAsync(context, ["apply", "--dry-run", "--verbose", "--force", .. TargetArguments(files)], QueryTimeout, ct).ConfigureAwait(false);
        // The user's own files, so printable but not redacted, as the TUI's fix confirmation and Log show it.
        return run.Ok ? ToolText.Printable(run.Stdout)
            : $"(chezmoi couldn't preview the change: {(OnePassword.NeededBy(run) ? OnePassword.TemplateNeedsIt(context.Target) : BackendResults.FirstLine(run.Message("no output")))})";
    }

    /// <summary>What a person does to put Dropbox's folder at <paramref name="path"/>: Dropbox asks for the folder to put
    /// its own in.</summary>
    internal static string DropboxSteps(string path)
    {
        var normalized = WindowsFolders.Normalize(path);
        var at = normalized.LastIndexOf('\\');
        var parent = at > 2 ? normalized[..at] : at == 2 ? normalized[..3] : normalized;
        return $"Only Dropbox moves its folder. In Dropbox, open Settings › Sync › Dropbox folder location › Move, and choose {parent}: Dropbox puts its folder inside it, as {normalized}. If Dropbox isn't signed in here yet, sign in first.";
    }

    /// <summary>Apply the plan: write the scripts it adds to the repo, then each of its runs (<see cref="Runs"/>) in turn:
    /// delete the run's scripts' state entries, then one <c>chezmoi apply</c> over its targets. It stops at the first run
    /// that fails, so the scripts never run over files that weren't written, and their state is left as it was.
    /// Re-check the items afterwards; this only reports whether chezmoi itself succeeded. <c>onOutputLine</c> gets
    /// each line chezmoi (and the scripts it runs) prints, as it arrives; the outcome's output is every run's.</summary>
    public async Task<FixOutcome> ApplyAsync(FixPlan plan, CheckContext context, Action<string>? onOutputLine = null, CancellationToken ct = default)
    {
        if (plan.IsEmpty)
        {
            return new FixOutcome(true, "Nothing to apply.", "");
        }

        // --force: chezmoi otherwise stops to ask before overwriting a file edited by hand, and with no terminal
        // the question hits end-of-input and the whole apply fails. The user has already confirmed this plan,
        // whose descriptions say which files get overwritten, so HermitCrab's confirmation stands in for chezmoi's.
        return await ApplyRunsAsync(plan, context, Runs(plan.Actions), ApplyArguments,
            arguments => RunAsync(context, arguments, ApplyTimeout, ct, onOutputLine),
            apply => OnePassword.NeededBy(apply) ? OnePassword.TemplateNeedsIt(context.Target)
                : apply.Failure == CliFailure.ExitCode ? $"chezmoi apply failed: {BackendResults.FirstLine(apply.Message("no output"))}"
                : BackendResults.Why(apply, "chezmoi"),
            ct).ConfigureAwait(false);
    }

    /// <summary>Apply everything, with the terminal: clear the state of the plan's scripts, so the drifted and missing
    /// items' scripts run again, then one <c>chezmoi apply</c> of the whole source, which also runs every script chezmoi
    /// hasn't run yet (all of them, on a new machine) in chezmoi's order. Its output goes straight to the terminal, and a
    /// script's <c>sudo</c> can ask for a password there. Only from a plain terminal, never the TUI.
    /// <para>No <c>--force</c> unless <paramref name="overwrite"/>: with <paramref name="terminal"/>, chezmoi asks about
    /// each file changed since it last wrote it; without one, <c>--no-tty</c> makes such a file fail the apply rather than
    /// be overwritten. A file chezmoi never wrote it doesn't ask about at all (<see cref="Setup.MachineSetup.LocalChangesAsync"/>).</para></summary>
    public Task<FixOutcome> ApplyAllAsync(FixPlan plan, CheckContext context, bool terminal, bool overwrite = false, CancellationToken ct = default)
    {
        string[] tty = terminal ? [] : ["--no-tty"];
        string[] force = overwrite ? ["--force"] : [];
        return ApplyWithTerminalAsync(plan, context, [plan.Actions], _ => [.. tty, "apply", .. force], ct);
    }

    // Package prerequisites use setup's overwrite and terminal policy, even if the plan includes mise's config.
    internal static Task<FixOutcome> ApplyPrerequisitesAsync(FixPlan plan, CheckContext context, bool terminal, bool overwrite, CancellationToken ct)
    {
        string[] tty = terminal ? [] : ["--no-tty"];
        string[] force = overwrite ? ["--force"] : [];
        return plan.IsEmpty
            ? Task.FromResult(new FixOutcome(true, "Nothing to install.", ""))
            : ApplyWithTerminalAsync(plan, context, Runs(plan.Actions), run => [.. tty, "apply", .. force, .. TargetArguments(run)], ct);
    }

    /// <summary>Apply the plan as <see cref="ApplyAsync"/> does, with the terminal: chezmoi's and the scripts' output goes
    /// straight to it, and an installer's question or password prompt reaches the person there. Only from a plain
    /// terminal, never the TUI, and only for a plan the person has already said yes to. <paramref name="environment"/> is
    /// layered over chezmoi's, and so its scripts': a PATH read again after an install, say.</summary>
    public Task<FixOutcome> ApplyInTerminalAsync(
        FixPlan plan, CheckContext context, CancellationToken ct = default, IReadOnlyDictionary<string, string>? environment = null) =>
        plan.IsEmpty
            ? Task.FromResult(new FixOutcome(true, "Nothing to apply.", ""))
            : ApplyWithTerminalAsync(plan, context, Runs(plan.Actions), ApplyArguments, ct, environment);

    // The runs as ApplyRunsAsync makes them, with the terminal: chezmoi's output and any prompt are the person's, so only
    // the exit code comes back.
    private static Task<FixOutcome> ApplyWithTerminalAsync(
        FixPlan plan, CheckContext context, IReadOnlyList<IReadOnlyList<FixAction>> runs, Func<IReadOnlyList<FixAction>, string[]> arguments,
        CancellationToken ct, IReadOnlyDictionary<string, string>? environment = null) =>
        ApplyRunsAsync(plan, context, runs, arguments,
            args => ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target), exe =>
                new CommandRequest(exe, ["--source", context.SourceDirectory, .. args])
                {
                    Timeout = ApplyTimeout,
                    Interactive = true,
                    Environment = environment,
                }, ct),
            apply => apply.Failure == CliFailure.ExitCode
                ? $"chezmoi apply failed (exit code {apply.ExitCode}); what it said is above."
                : BackendResults.Why(apply, "chezmoi"),
            ct);

    /// <summary>The chezmoi runs that apply <paramref name="actions"/>, in order: <c>before_</c> scripts, then the files,
    /// then the other scripts (<see cref="FixStep"/>). One run when they're all files or all scripts.</summary>
    internal static IReadOnlyList<IReadOnlyList<FixAction>> Runs(IReadOnlyList<FixAction> actions) =>
        actions.All(a => a.Step == FixStep.File) || actions.All(a => a.Step != FixStep.File)
            ? [actions]
            : [.. actions.GroupBy(a => a.Step).OrderBy(g => g.Key).Select(g => (IReadOnlyList<FixAction>)[.. g])];

    // Write the scripts the plan adds to the repo, then each run in turn: delete its scripts' state entries, so chezmoi
    // runs them again, then apply its targets. Stops at the first run that fails, with what every run so far printed: a
    // later run's scripts then keep the state they had, so nothing counts as run that didn't run.
    private static async Task<FixOutcome> ApplyRunsAsync(
        FixPlan plan, CheckContext context, IReadOnlyList<IReadOnlyList<FixAction>> runs, Func<IReadOnlyList<FixAction>, string[]> arguments,
        Func<string[], Task<CliResult>> chezmoi, Func<CliResult, string> failure, CancellationToken ct)
    {
        if (await WriteScriptsAsync(plan, context, ct).ConfigureAwait(false) is { } notWritten)
        {
            return notWritten;
        }

        var output = new List<string>();
        string Output() => string.Join('\n', output.Where(s => s.Length > 0));
        foreach (var run in runs)
        {
            if (await ClearStateAsync(run, context, ct).ConfigureAwait(false) is { } notCleared)
            {
                output.Add(notCleared.Output);
                return notCleared with { Output = Output() };
            }

            var apply = await chezmoi(arguments(run)).ConfigureAwait(false);
            output.Add(apply.Stdout.Trim());
            output.Add(apply.Stderr.Trim());
            if (!apply.Ok)
            {
                return new FixOutcome(false, failure(apply), Output());
            }
        }

        return new FixOutcome(true, "chezmoi apply finished.", Output());
    }

    /// <summary>The chezmoi commands applying <paramref name="action"/> alone runs, as a person would type them: the state
    /// deletions, then the apply. Built from the same arguments <see cref="ApplyAsync"/> passes; a plan's actions are in the
    /// order its runs apply them, so its actions' commands, one after another, are in the order they run. None for an action that
    /// first writes a script into the repo: without that file, its apply would do nothing, and its description says what
    /// the fix writes.</summary>
    public static IReadOnlyList<string> Commands(FixAction action, CheckContext context)
    {
        if (action.Writes.Count > 0)
        {
            return [];
        }

        string Line(string[] args) => string.Join(' ', new[] { "chezmoi", "--source", context.SourceDirectory, "--no-tty" }.Concat(args).Select(w => ShellWord(w, context.Target.Os)));
        return [.. action.ClearState.Select(c => Line(ClearArguments(c.Bucket, c.Key))), Line(ApplyArguments([action]))];
    }

    private static string[] ApplyArguments(IEnumerable<FixAction> actions) => ["apply", "--force", .. TargetArguments(actions)];

    // The targets to name, after any missing folders above them. chezmoi doesn't create a target's missing parent (it fails
    // with "no such file or directory"), so those folders are named too, with --recursive=false: that applies only the
    // folder itself, not everything the source has in it. Never --parent-dirs: that also applies every parent that IS
    // there, replacing a symlinked ~/.config with a plain folder and changing a private_ folder's permissions, and
    // chezmoi before v2.53.0 doesn't know it. Every target named is a file, a symlink or a script, which recursion doesn't
    // touch, and a fix whose folders are all there passes exactly what it did before.
    private static string[] TargetArguments(IEnumerable<FixAction> actions)
    {
        var list = actions.ToList();
        var folders = list.SelectMany(a => a.Folders).Distinct(StringComparer.Ordinal).ToList();
        var targets = list.Select(a => a.Target).Distinct(StringComparer.Ordinal);
        return folders.Count == 0 ? [.. targets] : ["--recursive=false", .. folders, .. targets];
    }

    /// <summary>The folders above <paramref name="relativePath"/> (under the home folder, forward slashes) that aren't there,
    /// outermost first, as full paths. The search stops at the first one that is there in any form: a folder, a file, or a
    /// link (a symlink or junction, never followed), so only a folder that is really missing is ever named. Empty when the
    /// transport can't say.</summary>
    internal static async Task<IReadOnlyList<string>> MissingFoldersAsync(string relativePath, CheckContext context, CancellationToken ct)
    {
        var folders = new List<string>();
        var parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var depth = parts.Length - 1; depth > 0; depth--)
        {
            var folder = BackendResults.Combine(context.Target.HomeDirectory, string.Join('/', parts[..depth]), context.Target);
            PathKind kind;
            try
            {
                kind = await context.Transport.GetPathKindAsync(folder, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or UnauthorizedAccessException)
            {
                break;
            }

            if (kind != PathKind.None)
            {
                break;
            }

            folders.Insert(0, folder);
        }

        return folders;
    }

    /// <summary>Which run applies <paramref name="script"/>'s target.</summary>
    internal static FixStep StepOf(ChezmoiScript script) => script.Before ? FixStep.ScriptBeforeFiles : FixStep.ScriptAfterFiles;

    private static string[] ClearArguments(string bucket, string key) => ["state", "delete", $"--bucket={bucket}", $"--key={key}"];

    // Quoted only when it has to be, so the common case reads as typed; on Windows for PowerShell, as TerminalCommand is.
    private static string ShellWord(string word, TargetOs os) =>
        word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || (os == TargetOs.Windows ? "-_./=:\\" : "-_./=:@~+,").Contains(c)) ? word
        : os == TargetOs.Windows ? $"'{word.Replace("'", "''", StringComparison.Ordinal)}'"
        : ShellQuote(word);

    // Write the scripts the plan adds to the repo. Null when that worked.
    private static async Task<FixOutcome?> WriteScriptsAsync(FixPlan plan, CheckContext context, CancellationToken ct)
    {
        foreach (var (path, text) in plan.Actions.SelectMany(a => a.Writes).DistinctBy(w => w.Path))
        {
            try
            {
                await context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                return new FixOutcome(false, $"Couldn't write {path}: {ex.Message}", "");
            }
            catch (UnauthorizedAccessException ex)
            {
                return new FixOutcome(false, $"Couldn't write {path}: {ex.Message}", "");
            }
        }

        return null;
    }

    // Delete the state entry of each of the run's scripts, so chezmoi runs it again. Null when that worked.
    private static async Task<FixOutcome?> ClearStateAsync(IEnumerable<FixAction> run, CheckContext context, CancellationToken ct)
    {
        foreach (var (bucket, key) in run.SelectMany(a => a.ClearState).Distinct())
        {
            var cleared = await RunAsync(context, ClearArguments(bucket, key), QueryTimeout, ct).ConfigureAwait(false);
            if (!cleared.Ok)
            {
                return new FixOutcome(false,
                    $"Couldn't clear chezmoi's record of a script ({bucket}): {BackendResults.FirstLine(cleared.Message("no output"))}",
                    cleared.Stdout + cleared.Stderr);
            }
        }

        return null;
    }

    private async Task PlanScriptsAsync(
        List<ItemResult> scripted, CheckContext context, List<FixAction> actions, List<ItemResult> refused, CancellationToken ct)
    {
        var listing = await RunAsync(context, ["managed", "--include=scripts", "--path-style=source-relative"], QueryTimeout, ct).ConfigureAwait(false);
        var dump = listing.Ok
            ? await RunAsync(context, ["state", "dump", "--format=json"], QueryTimeout, ct).ConfigureAwait(false)
            : default;
        var state = dump.Ok ? ChezmoiState.Parse(dump.Stdout) : null;

        if (!listing.Ok || state is null)
        {
            var why = !listing.Ok ? listing : dump;
            refused.AddRange(scripted.Select(r => Refuse(r,
                OnePassword.NeededBy(why) ? OnePassword.TemplateNeedsIt(context.Target)
                    : $"Couldn't read chezmoi's scripts or state: {BackendResults.FirstLine(why.Message("chezmoi gave no answer"))}")));
            return;
        }

        var scripts = listing.Stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ChezmoiScript.FromSourcePath)
            .OfType<ChezmoiScript>()
            .ToList();

        FixAction Rerun(ChezmoiScript script, CatalogItem item) => new(
            $"Re-run {script.SourcePath}",
            BackendResults.Combine(context.Target.HomeDirectory, script.TargetName, context.Target),
            state.ToClear(script),
            [item])
        {
            Step = StepOf(script),
        };

        foreach (var setting in scripted.Where(r => r.Item.Kind == ItemKind.Setting))
        {
            if (setting.Item.Item.Apply is not { Length: > 0 } apply)
            {
                refused.Add(Refuse(setting, "It has no `apply` script in hermitcrab.yaml."));
                continue;
            }

            var wanted = apply.Trim().Replace('\\', '/');
            while (wanted.StartsWith("./", StringComparison.Ordinal))
            {
                wanted = wanted[2..];
            }

            var script = scripts.FirstOrDefault(s => string.Equals(s.SourcePath, wanted, StringComparison.Ordinal));

            if (script is null)
            {
                refused.Add(Refuse(setting,
                    $"Its `apply` names {apply}, which isn't a chezmoi script in the source repo. Name the script's source path, such as .chezmoiscripts/run_onchange_{setting.Id}.sh."));
                continue;
            }

            actions.Add(Rerun(script, setting.Item));
        }

        // Every folder is set by the one script, which reads them all from the spec.
        var folders = scripted.Where(r => r.Item.Kind == ItemKind.Folder).ToList();
        if (folders.Count > 0)
        {
            var moves = string.Join(", ", folders.Select(f => $"{WindowsFolders.Display(f.Item.Item.Folder)} to {f.Item.Item.Path}"));
            await PlanOwnScriptAsync(folders, WindowsFolders.SourcePath, WindowsFolders.TargetName, WindowsFolders.Script(),
                $"moves {moves}. Files in the old folders stay where they are; sign out and back in afterwards.").ConfigureAwait(false);
        }

        // So is every font, from the repo's fonts/. One the spec names and fonts/ doesn't have, no script can install.
        var fonts = new List<ItemResult>();
        foreach (var font in scripted.Where(r => r.Item.Kind == ItemKind.Font))
        {
            if (font.Item.Native is null)
            {
                refused.Add(Refuse(font, $"There's no {font.Item.Item.Path} in the repo to install."));
            }
            else
            {
                fonts.Add(font);
            }
        }

        if (fonts.Count > 0)
        {
            var os = context.Target.Os;
            await PlanOwnScriptAsync(fonts, RepoFonts.SourcePath(os), RepoFonts.TargetName(os), RepoFonts.Script(os),
                $"installs {string.Join(", ", fonts.Select(f => f.Item.Item.Path))} for this user.").ConfigureAwait(false);
        }

        // One action for items a script HermitCrab writes fixes together. A repo without the script gets it, written when
        // the plan is applied.
        async Task PlanOwnScriptAsync(List<ItemResult> items, string sourcePath, string targetName, string text, string does)
        {
            var path = BackendResults.Combine(context.SourceDirectory, sourcePath, context.Target);
            if (scripts.FirstOrDefault(s => string.Equals(s.TargetName, targetName, StringComparison.OrdinalIgnoreCase)) is { } script)
            {
                actions.Add(Rerun(script, items[0].Item) with
                {
                    Description = $"Re-run {script.SourcePath}, which {does}",
                    Items = [.. items.Select(i => i.Item)],
                });
            }
            else if (await context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not null)
            {
                // The file is there but chezmoi doesn't run it (ignored, most likely): it's the person's, never overwritten.
                refused.AddRange(items.Select(i => Refuse(i,
                    $"{sourcePath} is in the repo, but chezmoi doesn't run it; is it in .chezmoiignore? HermitCrab doesn't write over it.")));
            }
            else
            {
                actions.Add(new FixAction(
                    $"Add {sourcePath} to the repo (uncommitted) and run it: it {does}",
                    BackendResults.Combine(context.Target.HomeDirectory, targetName, context.Target),
                    [],
                    [.. items.Select(i => i.Item)])
                {
                    Writes = [(path, text)],
                    Step = StepOf(ChezmoiScript.FromSourcePath(sourcePath)!),
                });
            }
        }

        // A toolchain the chosen installer has right is drifted only by other installs, which a fix would leave there.
        var toolchains = new List<ItemResult>();
        foreach (var toolchain in scripted.Where(r => r.Item.Kind == ItemKind.Toolchain))
        {
            if (toolchain.Toolchain is { Installer: ItemState.Ok })
            {
                refused.Add(Refuse(toolchain,
                    "Its own installer has it as the spec says; what's drifted is the other installs, and HermitCrab never removes one. The detail says how to remove each."));
            }
            else
            {
                toolchains.Add(toolchain);
            }
        }

        foreach (var toolchain in toolchains.Where(t => t.Item.Item.Backend is null))
        {
            var item = toolchain.Item.Item;
            if (RuntimeCatalog.Find(item.Runtime)?.Installer(item, context.Target.Os) is not { Script: { } name } install)
            {
                refused.Add(Refuse(toolchain, "Its installer has no script to run."));
                continue;
            }

            var targetName = ToolchainScripts.TargetName(name, context.Target.Os);
            if (scripts.FirstOrDefault(s => string.Equals(s.TargetName, targetName, StringComparison.Ordinal)) is not { } script)
            {
                refused.Add(Refuse(toolchain,
                    $"No chezmoi script in the source repo installs it: {ToolchainScripts.SourcePath(name, context.Target.Os)} isn't there. Adding the toolchain from Add packages, toolchains or settings (a) writes it."));
                continue;
            }

            // Its tool comes from an MSI only an administrator installs. A fix doesn't ask for one through UAC: that would
            // leave the fix waiting on a prompt the user may never see.
            if (toolchain.NeedsPerson == PersonNeeded.Administrator && RuntimeCatalog.MsiFor(install) is { } msi)
            {
                refused.Add(Refuse(toolchain,
                    $"{install.Owner} comes from an MSI an administrator installs once, and this session isn't elevated, so it isn't run from here. As an administrator, run in PowerShell: {string.Join("; ", msi.AdminCommands)}. Then, as you: {TerminalCommand(script, state, context)}"));
                continue;
            }

            if (install.Sudo && !WithTerminal)
            {
                refused.Add(Refuse(toolchain,
                    $"{install.Owner} needs an administrator password, which a fix from HermitCrab can't type, so it isn't run from here. In a terminal, run: {TerminalCommand(script, state, context)}"));
                continue;
            }

            actions.Add(Rerun(script, toolchain.Item));
        }

        var packages = scripted.Where(r => r.Item.Kind == ItemKind.Package)
            .Concat(toolchains.Where(t => t.Item.Item.Backend is not null))
            .ToList();
        if (packages.Count == 0)
        {
            return;
        }

        // A package is installed by whichever script runs its package manager. Read each script's source once.
        var contents = new Dictionary<ChezmoiScript, string>();
        foreach (var script in scripts)
        {
            var text = await context.Transport.ReadFileAsync(
                BackendResults.Combine(context.SourceDirectory, script.SourcePath, context.Target), ct).ConfigureAwait(false);
            contents[script] = text ?? "";
        }

        foreach (var package in packages)
        {
            if (package.Item.Item.Backend is not { } backend || !PackageScripts.TryGetValue(backend, out var marker))
            {
                refused.Add(Refuse(package, "Its package manager isn't known."));
                continue;
            }

            // mise's config serves every OS, so a repo has its script for each; only this OS's would run here.
            var installers = scripts
                .Where(s => contents[s].Contains(marker.Marker, StringComparison.Ordinal))
                .Where(s => backend != PackageBackend.Mise || IsPowerShell(s) == (context.Target.Os == TargetOs.Windows))
                .ToList();
            if (installers.Count == 0)
            {
                refused.Add(Refuse(package,
                    $"No chezmoi script in the source repo runs `{marker.Marker}`, so nothing can install it. Add a run_onchange_ script that does."));
                continue;
            }

            actions.AddRange(installers.Select(s => Rerun(s, package.Item)));

            // mise installs what the config on disk lists, so the repo's config goes there first; the script is an
            // after_ one, which chezmoi runs once the files are written.
            if (backend == PackageBackend.Mise)
            {
                actions.Add(new FixAction(
                    $"Write ~/{MiseConfigParser.TargetPath} from the source where it differs, replacing any edits made on disk",
                    BackendResults.Combine(context.Target.HomeDirectory, MiseConfigParser.TargetPath, context.Target),
                    [],
                    [package.Item])
                {
                    Folders = await MissingFoldersAsync(MiseConfigParser.TargetPath, context, ct).ConfigureAwait(false),
                });
            }
        }
    }

    // One action per target: three packages fixed by the same script are one re-run of it.
    private static List<FixAction> Merge(List<FixAction> actions) =>
        [.. actions
            .GroupBy(a => a.Target, StringComparer.Ordinal)
            .Select(g => g.First() with
            {
                ClearState = [.. g.SelectMany(a => a.ClearState).Distinct()],
                Items = [.. g.SelectMany(a => a.Items).Distinct()],
                Writes = [.. g.SelectMany(a => a.Writes).DistinctBy(w => w.Path)],
                Folders = [.. g.SelectMany(a => a.Folders).Distinct(StringComparer.Ordinal)],
            })];

    /// <summary>What re-runs <paramref name="script"/> from a terminal, where its installer can ask for a password: the
    /// same state deletion and apply a fix does.</summary>
    /// <remarks>On Windows it's for PowerShell: single quotes doubled inside, and <c>;</c> between the commands, since
    /// Windows PowerShell 5.1 has no <c>&amp;&amp;</c>.</remarks>
    internal static string TerminalCommand(ChezmoiScript script, ChezmoiState state, CheckContext context)
    {
        var windows = context.Target.Os == TargetOs.Windows;
        string Quote(string text) => windows ? $"'{text.Replace("'", "''", StringComparison.Ordinal)}'" : ShellQuote(text);
        var chezmoi = $"chezmoi --source {Quote(context.SourceDirectory)}";
        var target = BackendResults.Combine(context.Target.HomeDirectory, script.TargetName, context.Target);
        return string.Join(windows ? "; " : " && ", state.ToClear(script)
            .Select(c => $"{chezmoi} state delete --bucket={c.Bucket} --key={Quote(c.Key)}")
            .Append($"{chezmoi} apply {Quote(target)}"));
    }

    private static string ShellQuote(string text) => $"'{text.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    private static bool IsPowerShell(ChezmoiScript script) => script.TargetName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

    private static ItemResult Refuse(ItemResult result, string why) => result with { Summary = $"Can't fix: {why}" };

    private static Task<CliResult> RunAsync(
        CheckContext context, string[] args, TimeSpan timeout, CancellationToken ct, Action<string>? onOutputLine = null) =>
        ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target), exe =>
            new CommandRequest(exe, ["--source", context.SourceDirectory, "--no-tty", .. args])
            {
                Timeout = timeout,
                OnOutputLine = onOutputLine,
            }, ct);
}
