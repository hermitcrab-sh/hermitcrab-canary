using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A file of HermitCrab's own that reset deletes and only its caller knows the place of (the preferences, the
/// setup questions it asks once), with what it is in plain words.</summary>
public sealed record OwnFile(string Path, string What);

/// <summary>How one thing is cleared.</summary>
public enum ResetHow
{
    /// <summary>chezmoi purge removes it: the local repo, chezmoi's cache.</summary>
    ChezmoiPurge,

    /// <summary>HermitCrab deletes this one file: chezmoi's config file or state, a file of HermitCrab's own.</summary>
    DeleteFile,

    /// <summary>HermitCrab deletes the folder and everything in it: its own cache.</summary>
    DeleteFolder,

    /// <summary>HermitCrab removes the folder only if nothing is left in it: chezmoi's config folder.</summary>
    RemoveFolderIfEmpty,
}

/// <summary>One thing reset deletes: a full path on this computer, what it is, and how it goes. <see cref="Details"/> names
/// what's in it worth knowing about: this computer's fleet file, uncommitted.</summary>
public sealed record ResetTarget(string Path, string What, ResetHow How)
{
    public IReadOnlyList<string> Details { get; init; } = [];
}

/// <summary>A kind of work in the local repo that may exist nowhere else.</summary>
public enum UnsavedKind
{
    Uncommitted,
    Untracked,
    Ignored,
    NotPushed,
    Stashed,
    NoRemote,

    /// <summary>A key chezmoi's config names is in the local repo and isn't committed and pushed.</summary>
    Key,

    /// <summary>Everything looked pushed, but the remote didn't confirm it still has it: it didn't answer, says the repo
    /// isn't there, or no longer has the branch.</summary>
    Unconfirmed,

    /// <summary>The check couldn't run, so anything may be lost.</summary>
    Unchecked,
}

/// <summary>Work that would be lost, in plain words.</summary>
public sealed record UnsavedWork(UnsavedKind Kind, string Words);

/// <summary>What <c>hermitcrab reset</c> would do on this computer, for a person to read before saying yes.</summary>
/// <param name="Delete">What's deleted, in the order it goes: only what's there.</param>
/// <param name="Kept">Files reset leaves where they are on purpose, by full path: everything in chezmoi's config folder
/// that chezmoi didn't make, and the keys chezmoi's config names.</param>
/// <param name="Stays">What else is left alone, in plain words.</param>
/// <param name="Unsaved">Work that may exist nowhere else; empty when nothing would be lost.</param>
/// <param name="Repo">The local repo (chezmoi's working tree), when it's there.</param>
/// <param name="Stop">Why reset won't go ahead at all; null when it can.</param>
/// <param name="Notes">More to know: chezmoi isn't installed, a reset that stopped partway.</param>
/// <param name="Own">The caller's files, kept to look again just before deleting.</param>
public sealed record ResetPlan(
    IReadOnlyList<ResetTarget> Delete,
    IReadOnlyList<string> Kept,
    IReadOnlyList<string> Stays,
    IReadOnlyList<UnsavedWork> Unsaved,
    string? Repo,
    string? Stop,
    IReadOnlyList<string> Notes,
    IReadOnlyList<OwnFile> Own)
{
    public bool NothingToClear => Delete.Count == 0;

    public bool WouldLoseWork => Unsaved.Count > 0;

    /// <summary>What chezmoi purge is pointed at: the source, the working tree and the cache.</summary>
    internal ChezmoiPaths? Chezmoi { get; init; }

    /// <summary>The remote that answered just now with every commit the local repo has, by name and host only
    /// (<c>origin on github.com</c>); null when none did, or there's no local repo to check.</summary>
    public string? ConfirmedRemote { get; init; }
}

/// <summary>What the person has to answer before reset runs.</summary>
public enum ResetAsk
{
    /// <summary>Nothing: <c>--yes</c>.</summary>
    None,

    /// <summary>y or n, No by default.</summary>
    YesNo,

    /// <summary>The word <see cref="StartOver.Word"/>, because work would be lost.</summary>
    TypeWord,
}

/// <summary>Whether reset may go ahead, and what it asks first; <paramref name="Refusal"/> says why not.</summary>
public sealed record ResetDecision(bool Go, ResetAsk Ask, string? Refusal);

/// <summary>How a reset went: what was cleared, what's still there and why, and what was kept on purpose.</summary>
public sealed record ResetOutcome(
    bool Ok, IReadOnlyList<ResetTarget> Cleared, IReadOnlyList<(ResetTarget Target, string Why)> Left, IReadOnlyList<string> Kept, string? Refusal = null)
{
    /// <summary>As <see cref="ResetPlan.ConfirmedRemote"/>, checked again just before deleting.</summary>
    public string? ConfirmedRemote { get; init; }
}

/// <summary>Where chezmoi keeps its setup, as it reports it.</summary>
internal sealed record ChezmoiPaths(string Source, string Tree, string Cache, string ConfigFolder, IReadOnlyList<string> ConfigFiles, string State, IReadOnlyList<string> Keys)
{
    /// <summary>The cache folder is chezmoi's own, so purge may delete it whole.</summary>
    public bool CacheIsOwn { get; init; }
}

/// <summary>
/// <c>hermitcrab reset</c>: put this computer back to where HermitCrab's first run begins. chezmoi purge clears the local
/// repo and chezmoi's cache, pointed at them and away from chezmoi's config folder, which purge would otherwise delete
/// whole; there HermitCrab deletes chezmoi's config file and state and nothing else, and removes the folder only once it's
/// empty. HermitCrab clears its own cache, preferences and first-run memory. Nothing installed, no dotfile in the home
/// folder, nothing on GitHub, no key chezmoi's config names, and none of the values saved for undoing settings is touched,
/// and no setting is undone. Only ever for this computer, and only after a person has seen exactly what goes; work that
/// exists nowhere else needs the word typed.
/// </summary>
public static class StartOver
{
    /// <summary>What a person types to reset when work would be lost.</summary>
    public const string Word = "reset";

    /// <summary>Beside the undo folder, which reset never deletes: what a reset that stopped partway left, so the next one
    /// can finish it.</summary>
    public const string UnfinishedFileName = "reset-unfinished.txt";

    /// <summary>The names chezmoi gives its config file, one for each format it reads.</summary>
    public static readonly IReadOnlyList<string> ConfigFileNames = ["chezmoi.toml", "chezmoi.yaml", "chezmoi.json", "chezmoi.jsonc"];

    /// <summary>chezmoi's state database, beside its config unless its config says otherwise.</summary>
    public const string StateFileName = "chezmoistate.boltdb";

    private static readonly TimeSpan QuickTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A purge on Windows can take a while: a big repo's objects, a virus scanner looking at each.</summary>
    public static readonly TimeSpan PurgeTimeout = TimeSpan.FromMinutes(10);

    public static string UnfinishedFile(TargetInfo target)
    {
        var undo = SettingUndo.Folder(target);
        return BackendResults.Combine(undo[..undo.LastIndexOfAny(['/', '\\'])], UnfinishedFileName, target);
    }

    /// <summary>Look, without changing anything: what chezmoi and HermitCrab have here, whether it's safe to delete, and
    /// what would be lost. <paramref name="extraStays"/> adds to what's kept (the caller's logs).</summary>
    public static async Task<ResetPlan> PlanAsync(ITransport transport, IReadOnlyList<OwnFile> own, IReadOnlyList<string>? extraStays = null, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var delete = new List<ResetTarget>();
        var kept = new List<string>();
        var unsaved = new List<UnsavedWork>();
        var notes = new List<string>();
        string? stop = null, repo = null, confirmed = null;
        var unfinished = await UnfinishedAsync(transport, target, ct).ConfigureAwait(false);

        var (chezmoi, problem) = await ChezmoiPathsAsync(transport, target, ct).ConfigureAwait(false);
        if (chezmoi is null && problem is null)
        {
            notes.Add("chezmoi isn't installed, so HermitCrab can't ask it where its setup is: anything of chezmoi's still here stays.");
        }

        stop = problem;
        if (chezmoi is not null)
        {
            var c = chezmoi;
            async Task Add(ResetTarget t, bool folder)
            {
                var kind = await transport.GetPathKindAsync(t.Path, ct).ConfigureAwait(false);
                if (kind == PathKind.None)
                {
                    return;
                }

                stop ??= Unsafe(t, kind, folder, target);
                delete.Add(t);
            }

            await Add(new ResetTarget(c.Tree, "chezmoi's source: the local copy of your repo", ResetHow.ChezmoiPurge), folder: true).ConfigureAwait(false);
            foreach (var file in c.ConfigFiles)
            {
                await Add(new ResetTarget(file, "chezmoi's config, with this computer's profile", ResetHow.DeleteFile), folder: false).ConfigureAwait(false);
            }

            await Add(new ResetTarget(c.State, "chezmoi's state: which of its scripts have run here", ResetHow.DeleteFile), folder: false).ConfigureAwait(false);

            // purge deletes the cache folder whole, so only one that is chezmoi's own goes; any other is kept, and purge
            // is pointed away from it.
            var cacheThere = await transport.GetPathKindAsync(c.Cache, ct).ConfigureAwait(false) != PathKind.None;
            c = chezmoi = c with { CacheIsOwn = CacheIsChezmois(c, own, target) };
            if (cacheThere && !c.CacheIsOwn)
            {
                notes.Add($"{c.Cache} is where chezmoi's config puts its cache, but it isn't a folder of chezmoi's own (one named chezmoi, apart from the repo, chezmoi's config and HermitCrab's folders), and purge would delete it whole. It's kept; delete chezmoi's files in it yourself if you want them gone.");
            }

            await KeepOthersAsync(transport, target, c, delete, kept, ct).ConfigureAwait(false);
            if (cacheThere && !c.CacheIsOwn && !kept.Contains(c.Cache, PathComparer(target)))
            {
                kept.Add(c.Cache);
            }

            if (await transport.GetPathKindAsync(c.ConfigFolder, ct).ConfigureAwait(false) is var folderKind and not PathKind.None)
            {
                var folder = new ResetTarget(c.ConfigFolder, "chezmoi's config folder, once nothing else is in it", ResetHow.RemoveFolderIfEmpty);
                stop ??= Unsafe(folder, folderKind, true, target);
                if (!kept.Any(k => Inside(k, c.ConfigFolder, target) || PathComparer(target).Equals(k, c.ConfigFolder)))
                {
                    delete.Add(folder);
                }
            }

            if (c.CacheIsOwn)
            {
                await Add(new ResetTarget(c.Cache, "chezmoi's cache", ResetHow.ChezmoiPurge), folder: true).ConfigureAwait(false);
            }

            var tree = delete.FirstOrDefault(d => d.Path == c.Tree);
            if (stop is null && tree is not null)
            {
                repo = c.Tree;
                var check = await CheckRepoAsync(transport, target, c.Tree, ct).ConfigureAwait(false);
                if (check.NotARepo is { } notARepo)
                {
                    if (unfinished.Contains(c.Tree, PathComparer(target)))
                    {
                        // No longer a repo git can look at, so nothing is said to be committed and pushed.
                        repo = null;
                        notes.Add($"{c.Tree} is what's left of the local repo after the last reset stopped partway; this one finishes it.");
                    }
                    else
                    {
                        stop = notARepo;
                    }
                }

                unsaved.AddRange(check.Unsaved);
                confirmed = check.Confirmed;
                if (check.Details.Count > 0)
                {
                    delete[delete.IndexOf(tree)] = tree with { Details = check.Details };
                }

                foreach (var key in c.Keys.Where(k => Inside(k, c.Tree, target)))
                {
                    if (await transport.GetPathKindAsync(key, ct).ConfigureAwait(false) != PathKind.None && !check.Saved(Relative(key, c.Tree)))
                    {
                        unsaved.Add(new(UnsavedKind.Key, $"{key}, a key chezmoi's config names, isn't committed and pushed: it may be the only copy, and without it the repo's encrypted files can't be read"));
                    }
                }
            }

            foreach (var key in c.Keys.Where(k => c.CacheIsOwn && Inside(k, c.Cache, target)))
            {
                if (await transport.GetPathKindAsync(key, ct).ConfigureAwait(false) != PathKind.None)
                {
                    stop ??= $"{key}, a key chezmoi's config names, is inside chezmoi's cache, which chezmoi deletes whole. Nothing was changed. Move the key somewhere else, and point chezmoi's config at it, before trying again.";
                }
            }
        }

        var cache = HermitCrabCache.Directory(target);
        switch (await transport.GetPathKindAsync(cache, ct).ConfigureAwait(false))
        {
            case PathKind.Directory:
                delete.Add(new ResetTarget(cache, "HermitCrab's cache: package indexes, the package matches it remembered, and the library update it downloaded", ResetHow.DeleteFolder));
                break;
            case PathKind.Link or PathKind.File:
                stop ??= $"{cache}, where HermitCrab keeps its cache, isn't a folder of its own (it's a link or a file). Nothing was changed. Remove it yourself if you're sure.";
                break;
        }

        foreach (var file in own)
        {
            // A link is deleted itself, never what it points to, so a preferences file kept in a dotfiles repo stays there.
            if (await transport.GetPathKindAsync(file.Path, ct).ConfigureAwait(false) is PathKind.File or PathKind.Link)
            {
                delete.Add(new ResetTarget(file.Path, file.What, ResetHow.DeleteFile));
            }
        }

        List<string> stays =
        [
            "Installed apps and tools, chezmoi and mise among them.",
            $"The dotfiles chezmoi already wrote to {target.HomeDirectory}: they stay as they are.",
            // Said to be there only when it answered just now with everything the local repo has.
            confirmed is { } remote
                ? $"The repo on {remote}: HermitCrab checked just now that it has every commit here."
                : "Nothing on GitHub or any other remote is touched.",
            "git's name and email, and your GitHub sign-in.",
            $"What was saved for undoing settings, in {SettingUndo.Folder(target)}. No setting is undone.",
            .. extraStays ?? [],
        ];

        return new ResetPlan(delete, kept, stays, stop is null ? unsaved : [], repo, stop, notes, own)
        {
            Chezmoi = chezmoi,
            ConfirmedRemote = stop is null ? confirmed : null,
        };
    }

    /// <summary>The cache folder chezmoi purge may delete whole: named chezmoi, as chezmoi's own default is, and neither
    /// inside nor holding the repo, chezmoi's config folder or HermitCrab's own folders.</summary>
    private static bool CacheIsChezmois(ChezmoiPaths c, IReadOnlyList<OwnFile> own, TargetInfo target)
    {
        var same = PathComparer(target);
        bool Overlaps(string other) => same.Equals(c.Cache, other) || Inside(c.Cache, other, target) || Inside(other, c.Cache, target);
        IEnumerable<string> others =
        [
            c.Tree, c.Source, c.ConfigFolder, HermitCrabCache.Directory(target), Parent(SettingUndo.Folder(target)),
            .. own.Select(o => Parent(o.Path)),
        ];
        var home = target.HomeDirectory.TrimEnd('/', '\\');
        return string.Equals(Name(c.Cache), "chezmoi", StringComparison.OrdinalIgnoreCase)
            && !others.Any(o => o.Length > 0 && Overlaps(o))
            && !same.Equals(c.Cache.TrimEnd('/', '\\'), home) && !Inside(home, c.Cache, target);
    }

    /// <summary>Whether reset goes ahead, and what it asks. With <paramref name="yes"/> nothing is asked, but only when nothing
    /// would be lost, unless <paramref name="discardChanges"/> too. Without a terminal and without <paramref name="yes"/>,
    /// nothing can be asked, so nothing is done.</summary>
    public static ResetDecision Decide(ResetPlan plan, bool yes, bool discardChanges, bool hasTerminal)
    {
        if (plan.Stop is { } stop)
        {
            return new ResetDecision(false, ResetAsk.None, stop);
        }

        if (plan.NothingToClear)
        {
            return new ResetDecision(false, ResetAsk.None, null);
        }

        if (yes)
        {
            return plan.WouldLoseWork && !discardChanges
                ? new ResetDecision(false, ResetAsk.None, "Nothing was changed: there's work that may exist nowhere else, and --yes alone doesn't delete that. Save it first, or pass --discard-changes too to lose it.")
                : new ResetDecision(true, ResetAsk.None, null);
        }

        if (!hasTerminal)
        {
            return new ResetDecision(false, ResetAsk.None, "Nothing was changed: there's no terminal to answer in. Run hermitcrab reset in a terminal, or pass --yes.");
        }

        return new ResetDecision(true, plan.WouldLoseWork ? ResetAsk.TypeWord : ResetAsk.YesNo, null);
    }

    /// <summary>The question, as it's asked.</summary>
    public static string Question(ResetAsk ask) => ask == ResetAsk.TypeWord
        ? $"Type {Word} to delete it anyway, or press ↵ to stop:"
        : "Start over on this computer? [y/N]";

    /// <summary>Whether <paramref name="answer"/> says go: y for a yes-or-no question (No by default), the word itself when
    /// work would be lost.</summary>
    public static bool Accepts(ResetAsk ask, string? answer) => ask switch
    {
        ResetAsk.None => true,
        ResetAsk.YesNo => answer?.Trim() is "y" or "Y" or "yes" or "Yes",
        _ => answer?.Trim() == Word,
    };

    /// <summary>Clear what <paramref name="plan"/> showed, once a person has said yes to it. It looks again first and goes
    /// ahead only if it's still safe and nothing would be lost that the person hadn't agreed to lose
    /// (<paramref name="discardUnsaved"/>). Every step is tried; what's still there afterwards is said with why, and running
    /// it again finishes the job.</summary>
    public static async Task<ResetOutcome> RunAsync(ITransport transport, ResetPlan plan, bool discardUnsaved, CancellationToken ct = default)
    {
        var now = await PlanAsync(transport, plan.Own, ct: ct).ConfigureAwait(false);
        if (now.Stop is { } stop)
        {
            return new ResetOutcome(false, [], [], now.Kept, stop);
        }

        // Only what the person was shown is deleted: anything that turned up since stops it, as does work they didn't see,
        // even when they typed the word for what they did see.
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var same = PathComparer(target);
        var unseen = now.Delete.Select(d => d.Path).Where(p => !plan.Delete.Any(d => same.Equals(d.Path, p))).ToList();
        if (unseen.Count > 0)
        {
            return new ResetOutcome(false, [], [], now.Kept,
                $"Nothing was changed: since the list was shown, there's more to delete ({string.Join(", ", unseen)}). Run hermitcrab reset again to see it.");
        }

        var unseenWork = now.Unsaved.Where(u => !plan.Unsaved.Contains(u)).ToList();
        if (now.WouldLoseWork && (!discardUnsaved || unseenWork.Count > 0))
        {
            return new ResetOutcome(false, [], [], now.Kept,
                $"Nothing was changed: since it was checked, there's work that may exist nowhere else ({(unseenWork.Count > 0 ? unseenWork : now.Unsaved)[0].Words}). Run hermitcrab reset again to see it.");
        }

        var cleared = new List<ResetTarget>();
        var left = new List<(ResetTarget, string)>();
        var purged = now.Delete.Where(d => d.How == ResetHow.ChezmoiPurge).ToList();
        if (purged.Count > 0 && now.Chezmoi is { } paths)
        {
            // Written first: a purge that stops partway can leave the repo without its .git, which the next reset would
            // otherwise refuse as not a git repo.
            await MarkUnfinishedAsync(transport, target, [paths.Tree], ct).ConfigureAwait(false);
            var purge = await PurgeAsync(transport, target, paths, ct).ConfigureAwait(false);
            var why = purge.Ok ? null : $"chezmoi purge failed: {BackendResults.FirstLine(purge.Message($"it exited {purge.ExitCode}"))}";

            // purge carries on past a file it isn't allowed to remove and still exits 0, so what's gone is looked at, not assumed.
            foreach (var folder in purged)
            {
                if (await GoneAsync(transport, folder.Path, ct).ConfigureAwait(false))
                {
                    cleared.Add(folder);
                }
                else
                {
                    left.Add((folder, why ?? "chezmoi purge left it: a file in it may be open in another program, or not yours to delete."));
                }
            }
        }

        foreach (var item in now.Delete.Where(d => d.How != ResetHow.ChezmoiPurge))
        {
            try
            {
                switch (item.How)
                {
                    case ResetHow.DeleteFolder:
                        await transport.DeleteDirectoryAsync(item.Path, recursive: true, ct).ConfigureAwait(false);
                        break;
                    case ResetHow.RemoveFolderIfEmpty:
                        // Only once its files are gone, and only if nothing else came into it meanwhile.
                        if (await transport.ListDirectoryAsync(item.Path, ct).ConfigureAwait(false) is { Count: > 0 } inside)
                        {
                            left.Add((item, $"it isn't empty: {string.Join(", ", inside)} is still in it."));
                            continue;
                        }

                        await transport.DeleteDirectoryAsync(item.Path, recursive: false, ct).ConfigureAwait(false);
                        break;
                    default:
                        await transport.DeleteFileAsync(item.Path, ct).ConfigureAwait(false);
                        break;
                }

                if (await GoneAsync(transport, item.Path, ct).ConfigureAwait(false))
                {
                    cleared.Add(item);
                }
                else
                {
                    left.Add((item, "it's still there after deleting it."));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left.Add((item, $"{e.Message.TrimEnd('.')}: a file in it may be open in another program."));
            }
        }

        if (left.Count == 0)
        {
            await ForgetUnfinishedAsync(transport, target, ct).ConfigureAwait(false);
        }

        var stillKept = new List<string>();
        foreach (var path in now.Kept)
        {
            if (!await GoneAsync(transport, path, ct).ConfigureAwait(false))
            {
                stillKept.Add(path);
            }
        }

        return new ResetOutcome(left.Count == 0, cleared, left, stillKept) { ConfirmedRemote = now.ConfirmedRemote };
    }

    /// <summary>The screen a person reads before saying yes: what's deleted with full paths, what's kept and where, what
    /// else stays, and what would be lost and how to save it.</summary>
    public static IReadOnlyList<string> Describe(ResetPlan plan)
    {
        var lines = new List<string>();
        if (plan.Delete.Count > 0)
        {
            // Before the question, and above a refusal too: nothing is deleted yet.
            lines.Add("Would be deleted:");
            foreach (var d in plan.Delete)
            {
                lines.Add($"  {d.Path}");
                lines.Add($"      {d.What}");
                lines.AddRange(d.Details.Select(x => $"      {x}"));
            }
        }
        else
        {
            lines.Add("Nothing to delete: HermitCrab and chezmoi have no setup on this computer.");
        }

        if (plan.Kept.Count > 0)
        {
            lines.Add("");
            lines.Add("Kept where they are (reset deletes only what chezmoi and HermitCrab made):");
            lines.AddRange(plan.Kept.Select(k => $"  {k}"));
        }

        lines.Add("");
        lines.Add("Also kept:");
        lines.AddRange(plan.Stays.Select(s => $"  - {s}"));
        if (plan.Notes.Count > 0)
        {
            lines.Add("");
            lines.AddRange(plan.Notes);
        }

        if (plan.Stop is not null)
        {
            return lines;
        }

        if (plan.WouldLoseWork)
        {
            lines.Add("");
            lines.Add(plan.Repo is { } repo
                ? $"This would lose work that may exist nowhere else, in {repo}:"
                : "This would lose something that may exist nowhere else:");
            lines.AddRange(plan.Unsaved.Select(u => $"  - {u.Words}"));
            lines.AddRange(Advice(plan.Unsaved.Select(u => u.Kind).ToHashSet()));
        }
        else if (plan.Repo is not null)
        {
            lines.Add("");
            lines.Add("Nothing in the local repo is lost: everything in it is committed and pushed.");
        }

        return lines;
    }

    /// <summary>What's said once it's done: that it's done, what was kept and where, how the first run starts again, and
    /// that the repo on GitHub is still there. Partway, what was and wasn't cleared.</summary>
    public static IReadOnlyList<string> Done(ResetOutcome outcome)
    {
        if (outcome.Refusal is { } refusal)
        {
            return [refusal];
        }

        var lines = new List<string>();
        if (!outcome.Ok)
        {
            lines.Add("Not finished.");
            if (outcome.Cleared.Count > 0)
            {
                lines.Add("Cleared:");
                lines.AddRange(outcome.Cleared.Select(c => $"  {c.Path}"));
            }

            lines.Add("Still here:");
            foreach (var (left, why) in outcome.Left)
            {
                lines.Add($"  {left.Path}");
                lines.Add($"      {why}");
            }
        }

        if (outcome.Kept.Count > 0)
        {
            lines.Add(outcome.Ok ? "Kept where they are:" : "Kept where they are, on purpose:");
            lines.AddRange(outcome.Kept.Select(k => $"  {k}"));
        }

        if (!outcome.Ok)
        {
            lines.Add("Close any program that may be using these, then run hermitcrab reset again to finish.");
            return lines;
        }

        lines.Insert(0, "Done. This computer is back where HermitCrab's first run begins: run hermitcrab to start it.");
        lines.Add(outcome.ConfirmedRemote is { } remote
            ? $"Your repo on {remote} is still there (checked just before deleting), and the first run can use it again. For a completely blank start, delete it {(remote.EndsWith(" on github.com", StringComparison.OrdinalIgnoreCase) ? "on GitHub" : "there")} yourself."
            : "Nothing on GitHub was touched. If your repo is there, the first run can use it again; for a completely blank start, delete it on GitHub yourself.");
        return lines;
    }

    // ---- chezmoi's setup ----

    /// <summary>Where chezmoi keeps its setup, as chezmoi itself reports it. <c>dump-config</c> answers even when the repo's
    /// own data is broken. The config file's path comes from <c>chezmoi data</c>, which needs the repo to read: without it,
    /// the config folder is the state's (chezmoi keeps them together), and the config file is whichever of chezmoi's names
    /// is there. Null with no problem: chezmoi isn't installed.</summary>
    private static async Task<(ChezmoiPaths? Paths, string? Problem)> ChezmoiPathsAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        var dump = await ChezmoiAsync(transport, target, ["--no-tty", "dump-config", "--format", "json"], ct).ConfigureAwait(false);
        if (dump.Failure == CliFailure.NotStarted)
        {
            return (null, null);
        }

        if (!dump.Ok)
        {
            return (null, $"HermitCrab couldn't ask chezmoi where its setup is: {BackendResults.FirstLine(dump.Message("chezmoi dump-config gave no answer."))} Nothing was changed.");
        }

        string source, tree, cache, state;
        var keys = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(dump.Stdout);
            var root = doc.RootElement;
            source = Text(root, "sourceDir");
            tree = Text(root, "workingTree") is { Length: > 0 } w ? w : source;
            cache = Text(root, "cacheDir");
            state = Text(root, "persistentState");
            if (root.TryGetProperty("age", out var age) && age.ValueKind == JsonValueKind.Object)
            {
                keys.Add(Text(age, "identity"));
                if (age.TryGetProperty("identities", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    keys.AddRange(ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!));
                }
            }
        }
        catch (JsonException)
        {
            return (null, "HermitCrab couldn't read chezmoi's answer about where its setup is. Nothing was changed.");
        }

        if (source.Length == 0 || cache.Length == 0)
        {
            return (null, "chezmoi didn't say where its source and cache are. Nothing was changed.");
        }

        string? configFile = null;
        var data = await ChezmoiAsync(transport, target, ["--no-tty", "data", "--format", "json"], ct).ConfigureAwait(false);
        if (data.Ok)
        {
            try
            {
                using var doc = JsonDocument.Parse(data.Stdout);
                if (doc.RootElement.TryGetProperty("chezmoi", out var c) && c.ValueKind == JsonValueKind.Object && Text(c, "configFile") is { Length: > 0 } f)
                {
                    configFile = Native(f, target);
                }
            }
            catch (JsonException)
            {
            }
        }

        var configFolder = configFile is not null ? Parent(configFile)
            : state.Length > 0 ? Parent(Native(state, target))
            : BackendResults.Combine(target.HomeDirectory, ".config/chezmoi", target);
        IReadOnlyList<string> configFiles = configFile is not null
            ? [configFile]
            : [.. ConfigFileNames.Select(n => BackendResults.Combine(configFolder, n, target))];

        source = Native(source, target);
        tree = Native(tree, target);
        if (!PathComparer(target).Equals(source, tree) && !Inside(source, tree, target))
        {
            return (null, $"chezmoi's source {source} isn't inside its working tree {tree}, so HermitCrab can't tell which folder holds the repo. Nothing was changed.");
        }

        return (new ChezmoiPaths(
            source, tree, Native(cache, target), configFolder, configFiles,
            state.Length > 0 ? Native(state, target) : BackendResults.Combine(configFolder, StateFileName, target),
            [.. keys.Where(k => k.Length > 0).Select(k => Native(k.StartsWith("~/", StringComparison.Ordinal) ? BackendResults.Combine(target.HomeDirectory, k[2..], target) : k, target)).Distinct()]), null);

        static string Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    /// <summary>Everything in chezmoi's config folder that isn't its config file or state, and each key chezmoi's config
    /// names outside what's deleted: kept where it is, by path, never read.</summary>
    private static async Task KeepOthersAsync(ITransport transport, TargetInfo target, ChezmoiPaths c, List<ResetTarget> delete, List<string> kept, CancellationToken ct)
    {
        var same = PathComparer(target);
        if (await transport.ListDirectoryAsync(c.ConfigFolder, ct).ConfigureAwait(false) is { } names)
        {
            foreach (var name in names.Order(StringComparer.Ordinal))
            {
                var path = BackendResults.Combine(c.ConfigFolder, name, target);
                // The repo or the cache kept inside the config folder goes as itself, not as something kept.
                if (!delete.Any(d => same.Equals(d.Path, path)) && !same.Equals(path, c.Tree) && !(c.CacheIsOwn && same.Equals(path, c.Cache)))
                {
                    kept.Add(path);
                }
            }
        }

        foreach (var key in c.Keys)
        {
            if (!Inside(key, c.Tree, target) && !(c.CacheIsOwn && Inside(key, c.Cache, target)) && !kept.Contains(key, same)
                && await transport.GetPathKindAsync(key, ct).ConfigureAwait(false) != PathKind.None)
            {
                kept.Add(key);
            }
        }
    }

    /// <summary>Why <paramref name="item"/> mustn't be deleted, or null when it may: a folder not through a link (a file's
    /// link is deleted itself, never what it points to), never the home folder or one that holds it.</summary>
    private static string? Unsafe(ResetTarget item, PathKind kind, bool folder, TargetInfo target)
    {
        var what = item.What.Split(':', ',')[0];
        if (kind == PathKind.Link && folder)
        {
            return $"{item.Path} ({what}) is a link to somewhere else. HermitCrab won't delete through a link: nothing was changed. Point chezmoi at the real folder, or remove the link yourself.";
        }

        if (kind != (folder ? PathKind.Directory : PathKind.File) && kind != PathKind.Link)
        {
            return $"{item.Path} ({what}) is a {(folder ? "file" : "folder")}, not the {(folder ? "folder" : "file")} chezmoi keeps there. Nothing was changed.";
        }

        var home = target.HomeDirectory.TrimEnd('/', '\\');
        return PathComparer(target).Equals(item.Path.TrimEnd('/', '\\'), home) || Inside(home, item.Path, target)
            ? $"chezmoi would delete {item.Path} ({what}), which is your home folder or holds it. Nothing was changed. Check chezmoi's sourceDir, workingTree and cacheDir before trying again."
            : null;
    }

    /// <summary>chezmoi purge, pointed at the repo and the cache only: its config and state flags name a place that isn't
    /// there, so the config folder, which purge would otherwise delete whole, is out of its reach.</summary>
    private static Task<CliResult> PurgeAsync(ITransport transport, TargetInfo target, ChezmoiPaths c, CancellationToken ct) =>
        transport.WithTempDirectoryAsync(async temp =>
        {
            var nowhere = BackendResults.Combine(temp, "none", target);
            return await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target), exe => new CommandRequest(exe,
            [
                "--no-tty",
                "--config", BackendResults.Combine(nowhere, "chezmoi.toml", target),
                "--persistent-state", BackendResults.Combine(nowhere, StateFileName, target),
                "--source", c.Source,
                "--working-tree", c.Tree,
                "--cache", c.CacheIsOwn ? c.Cache : BackendResults.Combine(nowhere, "cache", target),
                "purge", "--force",
            ]) { Timeout = PurgeTimeout }, ct).ConfigureAwait(false);
        });

    /// <summary>Paths reset couldn't clear last time, a line each.</summary>
    private static async Task<IReadOnlyList<string>> UnfinishedAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        try
        {
            return (await transport.ReadFileAsync(UnfinishedFile(target), ct).ConfigureAwait(false) ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static async Task MarkUnfinishedAsync(ITransport transport, TargetInfo target, IReadOnlyList<string> paths, CancellationToken ct)
    {
        try
        {
            await transport.WriteFileAsync(UnfinishedFile(target), string.Concat(paths.Select(p => p + "\n")), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only a rerun of a reset that stops partway needs it, and then only for a repo left without its .git.
        }
    }

    private static async Task ForgetUnfinishedAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        try
        {
            await transport.DeleteFileAsync(UnfinishedFile(target), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- the local repo ----

    /// <param name="NotARepo">Why the folder can't be deleted as a repo: it isn't one, or isn't one of its own.</param>
    /// <param name="Unsaved">What may exist nowhere else.</param>
    /// <param name="Details">What's in it worth naming that isn't unsaved: this computer's fleet file, as HermitCrab wrote it.</param>
    /// <param name="Changed">Repo-relative paths, forward slashes, that aren't committed as they are: changed, untracked, ignored.</param>
    /// <param name="AllPushed">The repo has a remote and every local branch's commits are on it.</param>
    private sealed record RepoCheck(string? NotARepo, IReadOnlyList<UnsavedWork> Unsaved, IReadOnlyList<string> Details, IReadOnlySet<string> Changed, bool AllPushed)
    {
        /// <summary>The remote that answered just now with every commit, by name and host.</summary>
        public string? Confirmed { get; init; }

        /// <summary>The file at <paramref name="relative"/> is committed as it is and pushed.</summary>
        public bool Saved(string relative) => AllPushed && !Changed.Any(c => c == relative || (c.EndsWith('/') && relative.StartsWith(c, StringComparison.Ordinal)));
    }

    /// <summary>What in the repo at <paramref name="tree"/> may exist nowhere else: changes not committed, files git doesn't
    /// track or ignores, commits on no remote on any local branch, stashes, no remote at all. A check that can't run
    /// counts as something lost.</summary>
    private static async Task<RepoCheck> CheckRepoAsync(ITransport transport, TargetInfo target, string tree, CancellationToken ct)
    {
        var unsaved = new List<UnsavedWork>();
        var details = new List<string>();
        var changedPaths = new HashSet<string>(StringComparer.Ordinal);
        string? confirmed = null;
        RepoCheck Unchecked(CliResult failed, string what) => new(null,
            [.. unsaved, new UnsavedWork(UnsavedKind.Unchecked, failed.Failure == CliFailure.NotStarted
                ? "git isn't installed here, so HermitCrab couldn't check the repo for work that's only on this computer. Treat anything in it as possibly lost."
                : $"HermitCrab couldn't check the repo for work that's only on this computer ({what}: {BackendResults.FirstLine(failed.Message("no answer"))}). Treat anything in it as possibly lost.")],
            details, changedPaths, false);

        // Empty at the top of a repo of its own; "../" below one, as a folder inside another repo is.
        var top = await GitAsync(transport, tree, ["rev-parse", "--show-cdup"], ct).ConfigureAwait(false);
        if (!top.Ok)
        {
            return top.Failure == CliFailure.ExitCode && top.Message("").Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
                ? new RepoCheck($"{tree}, chezmoi's source, isn't a git repo, so HermitCrab can't tell whether anything in it is saved anywhere else. Nothing was changed. Look in it, and delete it yourself if nothing in it is needed.", [], [], changedPaths, false)
                : Unchecked(top, "git rev-parse");
        }

        if (top.Stdout.Trim().Length > 0)
        {
            return new RepoCheck($"{tree}, chezmoi's source, isn't a git repo of its own: it's inside another one. HermitCrab won't delete part of another repo. Nothing was changed.", [], [], changedPaths, false);
        }

        // --ignored: a file git ignores is in no commit either, and plain status doesn't show it.
        var status = await GitAsync(transport, tree, ["status", "--porcelain", "--untracked-files=all", "--ignored"], ct).ConfigureAwait(false);
        if (!status.Ok)
        {
            return Unchecked(status, "git status");
        }

        var lines = status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 3).ToList();
        var fleet = FleetFile.RepoPath(FleetFile.NormalizeHost(target.Hostname));
        var changed = new List<string>();
        var untracked = new List<string>();
        var ignored = new List<string>();
        foreach (var line in lines)
        {
            var path = line[3..].Trim('"');
            if (path.IndexOf(" -> ", StringComparison.Ordinal) is var arrow and >= 0)
            {
                path = path[(arrow + 4)..].Trim('"');
            }

            changedPaths.Add(path);
            // This computer's fleet file, as HermitCrab wrote it, is rewritten at every check, so it would always count;
            // anything else in it, or a version HermitCrab wouldn't write, is someone's work.
            if (path == fleet && line[..2] is "??" or " M" or "M " or "MM" or "A " or "AM"
                && await WrittenByHermitCrabAsync(transport, target, tree, fleet, ct).ConfigureAwait(false))
            {
                details.Add($"with {fleet}: this computer's check results, not committed. HermitCrab writes them again at the next check.");
                continue;
            }

            (line[..2] switch { "??" => untracked, "!!" => ignored, _ => changed }).Add(path);
        }

        if (changed.Count > 0)
        {
            unsaved.Add(new(UnsavedKind.Uncommitted, $"{Count(changed.Count, "changed file")} not committed: {Names(changed)}"));
        }

        if (untracked.Count > 0)
        {
            unsaved.Add(new(UnsavedKind.Untracked, $"{Count(untracked.Count, "new file")} git isn't tracking: {Names(untracked)}"));
        }

        if (ignored.Count > 0)
        {
            unsaved.Add(new(UnsavedKind.Ignored, $"{Count(ignored.Count, "file")} git ignores, so in no commit: {Names(ignored)}"));
        }

        var head = await GitAsync(transport, tree, ["rev-parse", "--verify", "--quiet", "HEAD"], ct).ConfigureAwait(false);
        if (!head.Ok && head.Failure != CliFailure.ExitCode)
        {
            return Unchecked(head, "git rev-parse HEAD");
        }

        var hasCommits = head.Ok;
        var remotes = await GitAsync(transport, tree, ["remote"], ct).ConfigureAwait(false);
        if (!remotes.Ok)
        {
            return Unchecked(remotes, "git remote");
        }

        var allPushed = remotes.Stdout.Trim().Length > 0;
        if (hasCommits && !allPushed)
        {
            unsaved.Add(new(UnsavedKind.NoRemote, "the repo has no remote, so every commit in it is only on this computer"));
        }
        else if (hasCommits)
        {
            var branches = await GitAsync(transport, tree, ["for-each-ref", "--format=%(refname:short)", "refs/heads"], ct).ConfigureAwait(false);
            if (!branches.Ok)
            {
                return Unchecked(branches, "git for-each-ref");
            }

            var ahead = new List<string>();
            var total = 0;
            foreach (var branch in branches.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var count = await GitAsync(transport, tree, ["rev-list", "--count", $"refs/heads/{branch}", "--not", "--remotes"], ct).ConfigureAwait(false);
                if (!count.Ok || !int.TryParse(count.Stdout.Trim(), out var n))
                {
                    return Unchecked(count, "git rev-list");
                }

                if (n > 0)
                {
                    total += n;
                    ahead.Add(branch);
                }
            }

            // A detached HEAD's commits, on no branch and no remote.
            var loose = await GitAsync(transport, tree, ["rev-list", "--count", "HEAD", "--not", "--branches", "--remotes"], ct).ConfigureAwait(false);
            if (!loose.Ok || !int.TryParse(loose.Stdout.Trim(), out var detached))
            {
                return Unchecked(loose, "git rev-list");
            }

            if (detached > 0)
            {
                total += detached;
                ahead.Add("no branch");
            }

            if (total > 0)
            {
                allPushed = false;
                unsaved.Add(new(UnsavedKind.NotPushed, $"{Count(total, "commit")} on no remote, on {string.Join(", ", ahead)}"));
            }
            else
            {
                // Pushed, as far as this computer last heard: the remote is asked whether it still has it.
                var (lost, remote) = await ConfirmRemotesAsync(transport, target, tree, remotes.Stdout, ct).ConfigureAwait(false);
                if (lost is not null)
                {
                    allPushed = false;
                    unsaved.Add(lost);
                }

                confirmed = remote;
            }
        }

        var stashes = await GitAsync(transport, tree, ["stash", "list"], ct).ConfigureAwait(false);
        if (!stashes.Ok)
        {
            return Unchecked(stashes, "git stash list");
        }

        var stashed = stashes.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        if (stashed > 0)
        {
            unsaved.Add(new(UnsavedKind.Stashed, $"{Count(stashed, "stash", "stashes")} set aside with git stash"));
        }

        return new RepoCheck(null, unsaved, details, changedPaths, allPushed) { Confirmed = allPushed ? confirmed : null };
    }

    /// <summary>A remote asked with git ls-remote: no prompt, no ssh question, a short wait.</summary>
    public static readonly TimeSpan RemoteTimeout = TimeSpan.FromSeconds(20);

    /// <summary>The local repo's commits are all on remote branches this computer knows of: ask each remote, read-only,
    /// which commits its branches are at now, and count a local commit as saved only when one of those has it. A remote
    /// that moved on since the last fetch is fine (its new commits are fetched as objects alone, no ref changed, to see
    /// that they still hold this computer's); one that was rewritten (force-pushed), that no longer has a branch, that
    /// didn't answer or says the repo isn't there, leaves commits that may be lost. Returns what may be lost, else the
    /// remote that has them all, by name and host. Never shows a remote's URL, or git's own words about it, which can
    /// carry a token.</summary>
    private static async Task<(UnsavedWork? Lost, string? Remote)> ConfirmRemotesAsync(ITransport transport, TargetInfo target, string tree, string remoteNames, CancellationToken ct)
    {
        var tracking = await GitAsync(transport, tree, ["for-each-ref", "--format=%(refname)", "refs/remotes"], ct).ConfigureAwait(false);
        var names = remoteNames.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).OrderByDescending(n => n.Length).ToList();
        var refs = tracking.Ok
            ? tracking.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(r => !r.EndsWith("/HEAD", StringComparison.Ordinal)).ToList()
            : [];
        var byRemote = refs
            .Select(r => (Ref: r, Remote: names.FirstOrDefault(n => r.StartsWith($"refs/remotes/{n}/", StringComparison.Ordinal))))
            .Where(x => x.Remote is not null)
            .GroupBy(x => x.Remote!, x => x.Ref)
            .ToList();

        var tips = new List<(string Commit, string Remote)>();
        var unanswered = new List<string>();
        var gone = new List<string>();
        var named = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in byRemote)
        {
            var url = await GitAsync(transport, tree, ["remote", "get-url", group.Key], ct).ConfigureAwait(false);
            var urlText = url.Ok ? url.Stdout.Trim() : "";
            var shown = named[group.Key] = Host(urlText) is { } host ? $"{group.Key} on {host}" : group.Key;
            var credentials = GitHub.IsHttps(urlText) ? GitHub.Credentials(await GitHub.AccountAsync(transport, target, ct).ConfigureAwait(false)) : null;
            Task<CliResult> AskAsync(IReadOnlyList<string> args) => transport.RunAsync(new CommandRequest("git", ["-C", tree, .. args])
            {
                Timeout = RemoteTimeout,
                Environment = GitHub.With(new Dictionary<string, string>
                {
                    ["GIT_TERMINAL_PROMPT"] = "0",
                    ["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes -o ConnectTimeout=10",
                    ["GCM_INTERACTIVE"] = "never",
                    ["GIT_OPTIONAL_LOCKS"] = "0",
                }, credentials),
            }, ct);

            var heads = await AskAsync(["ls-remote", "--heads", group.Key]).ConfigureAwait(false);
            if (!heads.Ok)
            {
                unanswered.Add($"{shown} still has this repo: it {Why(heads)}");
                continue;
            }

            var listed = heads.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split('\t') is [var commit, var name] ? (Commit: commit.Trim(), Name: name.Trim()) : (Commit: "", Name: ""))
                .Where(h => h.Name.StartsWith("refs/heads/", StringComparison.Ordinal) && h.Commit.Length > 0)
                .ToList();
            foreach (var r in group)
            {
                if (!listed.Any(h => h.Name == $"refs/heads/{r[$"refs/remotes/{group.Key}/".Length..]}"))
                {
                    gone.Add(r);
                }
            }

            // A branch at a commit this computer hasn't got moved on, or was rewritten, since the last fetch: its commits
            // are fetched to tell which, as objects only (no ref, not even FETCH_HEAD, is written).
            var unknown = new List<string>();
            foreach (var head in listed)
            {
                if (!(await GitAsync(transport, tree, ["cat-file", "-e", $"{head.Commit}^{{commit}}"], ct).ConfigureAwait(false)).Ok)
                {
                    unknown.Add(head.Name);
                }
            }

            if (unknown.Count > 0)
            {
                var fetched = await AskAsync(["fetch", "--no-tags", "--no-write-fetch-head", "--refmap=", group.Key, .. unknown]).ConfigureAwait(false);
                if (!fetched.Ok)
                {
                    unanswered.Add($"{shown} still has this repo's commits: its branches changed since this computer last fetched, and it {Why(fetched)} when HermitCrab fetched them");
                    continue;
                }
            }

            tips.AddRange(listed.Select(h => (h.Commit, group.Key)));
        }

        // What's on no branch tip the remotes have now: with none, every commit.
        var left = await GitAsync(transport, tree, ["rev-list", "--count", "--branches", "HEAD", "--not", .. tips.Select(t => t.Commit).Distinct()], ct).ConfigureAwait(false);
        if (!left.Ok || !int.TryParse(left.Stdout.Trim(), out var uncovered))
        {
            return (new UnsavedWork(UnsavedKind.Unconfirmed, "HermitCrab couldn't work out which commits the remote still has, so this may be the only copy"), null);
        }

        if (uncovered == 0 && tips.Count > 0)
        {
            return (null, named[tips[0].Remote]);
        }

        if (unanswered.Count > 0)
        {
            return (new UnsavedWork(UnsavedKind.Unconfirmed, $"HermitCrab couldn't confirm that {string.Join(", or that ", unanswered)}. So this may be the only copy"), null);
        }

        if (byRemote.Count == 0)
        {
            return (new UnsavedWork(UnsavedKind.Unconfirmed, "HermitCrab couldn't confirm that a remote still has this repo: no remote branch is known here. So this may be the only copy"), null);
        }

        return (new UnsavedWork(UnsavedKind.Unconfirmed, gone.Count > 0
            ? $"{Count(uncovered, "commit")} may be only on this computer: the remote no longer has {string.Join(", ", gone.Select(r => r["refs/remotes/".Length..]))}"
            : $"{Count(uncovered, "commit")} may be only on this computer: {string.Join(" and ", named.Values)} no longer has {(uncovered == 1 ? "it" : "them")}, its branches rewritten since this computer last fetched"), null);

        // In plain words, never git's own, which can quote the URL with a token in it.
        static string Why(CliResult result)
        {
            var said = result.Message("");
            return result.Failure switch
            {
                CliFailure.TimedOut => "didn't answer in time",
                CliFailure.NotStarted => "couldn't be asked: git isn't there",
                _ when said.Contains("not found", StringComparison.OrdinalIgnoreCase)
                    || said.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                    || said.Contains("does not appear to be a git repository", StringComparison.OrdinalIgnoreCase) => "says the repo isn't there",
                _ when said.Contains("Authentication", StringComparison.OrdinalIgnoreCase)
                    || said.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
                    || said.Contains("could not read Username", StringComparison.OrdinalIgnoreCase) => "wouldn't let HermitCrab in",
                _ => "couldn't be reached",
            };
        }
    }

    /// <summary>How to keep each kind of unsaved work: saving in HermitCrab commits and pushes, which keeps changes and
    /// commits but not a stash, a file git ignores or a key (never to be committed). Those are copied elsewhere, and reset
    /// names them still, so the typed word is what goes ahead once they're safe.</summary>
    private static IEnumerable<string> Advice(IReadOnlySet<UnsavedKind> kinds)
    {
        var saving = kinds.Overlaps([UnsavedKind.Uncommitted, UnsavedKind.Untracked, UnsavedKind.NotPushed, UnsavedKind.NoRemote, UnsavedKind.Unconfirmed, UnsavedKind.Unchecked]);
        if (saving)
        {
            yield return "To keep changes and commits, open HermitCrab and save the repo (s, Save this repo): it commits and pushes. Then run hermitcrab reset again.";
        }

        if (kinds.Contains(UnsavedKind.Stashed))
        {
            yield return "A stash stays on this computer when you save: put it back with git stash pop first, then save.";
        }

        if (kinds.Contains(UnsavedKind.Ignored) || kinds.Contains(UnsavedKind.Key))
        {
            yield return "Saving doesn't keep files git ignores, or a key, which belongs in no repo: copy them somewhere outside it. Reset still names them after that; type reset then to go ahead.";
        }
    }

    /// <summary>A space that doesn't break a line: what <see cref="KeepPathsWhole"/> puts in a path's own spaces.</summary>
    public const char NoBreakSpace = '\u00A0';

    /// <summary><paramref name="line"/> with the spaces inside each path in it (<c>~/Library/Application Support/…</c>)
    /// made <see cref="NoBreakSpace"/>, so wrapping the sentence never splits a path someone may copy. A path starts at
    /// a word beginning <c>/</c>, <c>~</c> or a drive (<c>C:</c>), and goes on through a space while the next word has a
    /// separator in it and the path so far doesn't end a clause (<c>.</c>, <c>,</c> or <c>:</c>).</summary>
    public static string KeepPathsWhole(string line)
    {
        var words = line.Split(' ');
        var joined = new StringBuilder(words[0]);
        var inPath = StartsPath(words[0]);
        for (var i = 1; i < words.Length; i++)
        {
            var word = words[i];
            var join = inPath && !EndsClause(words[i - 1]) && word.IndexOfAny(['/', '\\']) > 0;
            joined.Append(join ? NoBreakSpace : ' ').Append(word);
            inPath = join || StartsPath(word);
        }

        return joined.ToString();

        static bool StartsPath(string word) => word.Length > 1 && (word[0] is '/' or '~' || (char.IsAsciiLetter(word[0]) && word[1] == ':'));
        static bool EndsClause(string word) => word.Length > 0 && word[^1] is '.' or ',' or ':';
    }

    /// <summary>Only the host of a remote's URL (<c>github.com</c>), never the user, token or path; null for a path.</summary>
    internal static string? Host(string url)
    {
        if (url.Contains("://", StringComparison.Ordinal))
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;
        }

        // scp-like: [user@]host:path, and not a Windows drive (C:\…).
        var colon = url.IndexOf(':');
        if (colon <= 1)
        {
            return null;
        }

        var at = url.LastIndexOf('@', colon);
        var host = url[(at + 1)..colon];
        return host.Length > 0 && !host.Contains('/') && !host.Contains('\\') ? host : null;
    }

    /// <summary>The fleet file is exactly what HermitCrab writes for what it holds: it reads back as itself.</summary>
    private static async Task<bool> WrittenByHermitCrabAsync(ITransport transport, TargetInfo target, string tree, string fleet, CancellationToken ct)
    {
        try
        {
            var text = await transport.ReadFileAsync(BackendResults.Combine(tree, fleet, target), ct).ConfigureAwait(false);
            return text is not null
                && FleetFile.Parse(text, FleetFile.NormalizeHost(target.Hostname)) is { State: { } state, Diagnostics.Count: 0 }
                && FleetFile.Serialize(state) == text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---- helpers ----

    private static Task<CliResult> ChezmoiAsync(ITransport transport, TargetInfo target, IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target), exe => new CommandRequest(exe, arguments) { Timeout = QuickTimeout }, ct);

    private static Task<CliResult> GitAsync(ITransport transport, string tree, IReadOnlyList<string> arguments, CancellationToken ct) =>
        transport.RunAsync(new CommandRequest("git", ["-C", tree, .. arguments])
        {
            Timeout = QuickTimeout,
            Environment = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0", ["GIT_OPTIONAL_LOCKS"] = "0" },
        }, ct);

    private static async Task<bool> GoneAsync(ITransport transport, string path, CancellationToken ct) =>
        await transport.GetPathKindAsync(path, ct).ConfigureAwait(false) == PathKind.None;

    /// <summary>chezmoi writes forward slashes on Windows too (<c>C:/Users/me/.local/share/chezmoi</c>).</summary>
    private static string Native(string path, TargetInfo target) =>
        (target.Os == TargetOs.Windows ? path.Replace('/', '\\') : path).TrimEnd('/', '\\') is { Length: > 0 } p ? p : path;

    private static string Parent(string path) => path[..Math.Max(path.LastIndexOfAny(['/', '\\']), 1)];

    private static string Name(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    private static string Relative(string path, string folder) => path.Replace('\\', '/')[(folder.Replace('\\', '/').TrimEnd('/').Length + 1)..];

    /// <summary>Case doesn't tell paths apart on Windows and, by default, on a Mac: compared the careful way.</summary>
    private static StringComparer PathComparer(TargetInfo target) =>
        target.Os == TargetOs.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary><paramref name="path"/> is inside <paramref name="folder"/>, below it.</summary>
    private static bool Inside(string path, string folder, TargetInfo target)
    {
        static string Slashed(string p) => p.Replace('\\', '/').TrimEnd('/') + "/";
        var (p, f) = (Slashed(path), Slashed(folder));
        return p.Length > f.Length && p.StartsWith(f, target.Os == TargetOs.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    private static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 5 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(5))} and {names.Count - 5} more";
}
