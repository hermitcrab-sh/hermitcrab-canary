using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>Where <see cref="SetupRun"/> talks to the user and runs its commands: a plain terminal (the CLI) or a test.</summary>
public interface ISetupHost
{
    /// <summary>Show a line of progress or of the plan. A terminal may wrap it to fit.</summary>
    void Say(string text);

    /// <summary>Show a line someone may copy, a command or a shell profile's line, exactly as it is: never wrapped, so it
    /// pastes as the one line it is.</summary>
    void SayWhole(string text) => Say(text);

    /// <summary>Ask a yes-or-no question; no is the default. False when there's no one to ask.</summary>
    bool Confirm(string question);

    /// <summary>Ask the user to pick one of <paramref name="choices"/>; null when they don't, or there's no one to ask.</summary>
    string? Choose(string question, IReadOnlyList<string> choices);

    /// <summary>The PATH the commands HermitCrab starts get. Setting it changes it for everything started afterwards.</summary>
    string? Path { get; set; }

    /// <summary>There's a terminal the commands HermitCrab starts can ask in: chezmoi about a file changed here, an
    /// installer for a password.</summary>
    bool HasTerminal { get; }

    /// <summary>Offer the interactive Windows app picker after setup.</summary>
    bool OffersWindowsCleanup => false;

    /// <summary>How the prerequisite step is shown; null says it as lines (<see cref="PrerequisiteLines"/>).</summary>
    IPrerequisiteView? PrerequisiteView => null;

    /// <summary>This machine has been asked <paramref name="question"/> (<see cref="SetupRun.AskedGitHub"/>,
    /// <see cref="SetupRun.AskedWingetConfigure"/>) before, at any start: it isn't asked again. False when nothing is kept.</summary>
    bool WasAsked(string question) => false;

    /// <summary>Keep that <paramref name="question"/> has been asked, for every start after this one.</summary>
    void RememberAsked(string question)
    {
    }

    /// <summary>While the result is held, Ctrl+C stops only the command that has the terminal, not HermitCrab: a sign-in
    /// the person cancels is a no, and setup goes on. Null where there's no terminal to press it in.</summary>
    IDisposable? HoldInterrupts() => null;
}

/// <summary>What <c>hermitcrab setup</c> was asked to do.</summary>
/// <param name="Repo">The repo to clone (a GitHub username or a URL); null uses the repo chezmoi already has.</param>
/// <param name="Profile">This machine's profile, for a repo that has them.</param>
/// <param name="Source">The source directory, instead of chezmoi's.</param>
/// <param name="Yes">Don't ask: install, rename and apply. A shell profile chezmoi doesn't manage is still left alone.</param>
/// <param name="ManageShellProfile">Start managing an unmanaged shell profile without asking, to add its lines.</param>
/// <param name="OverwriteLocalChanges">Let the apply replace files changed here with the repo's version without asking
/// (<c>chezmoi apply --force</c>). Without it nothing is ever replaced unasked: see <see cref="MachineSetup.LocalChangesAsync"/>.</param>
/// <param name="OnePassword">Guide the user through 1Password before chezmoi reads the repo.</param>
public sealed record SetupOptions(
    string? Repo = null, string? Profile = null, string? Source = null, bool Yes = false, bool ManageShellProfile = false, bool OverwriteLocalChanges = false,
    bool OnePassword = false);

/// <summary>
/// A clean machine to set up, from a plain terminal: HermitCrab's prerequisites, the spec repo, the package scripts' order,
/// the shell's lines, required package setup and a full <c>chezmoi apply</c>, then where every item stands. <c>hermitcrab setup</c>
/// runs all of it; the TUI runs <see cref="PrerequisitesAsync"/> before it starts, and hands the terminal over for
/// <see cref="MachineAsync(Workspace,SetupOptions,CancellationToken)"/>, since both run installers that ask for a password.
///
/// <para>Each step shows what it will do and asks once, unless <see cref="SetupOptions.Yes"/> says not to. Without a
/// terminal and without it, nothing is installed or applied.</para>
/// </summary>
public sealed partial class SetupRun(ITransport transport, ISetupHost host)
{
    /// <summary>Exit codes: everything is set up, apart from manual steps.</summary>
    public const int Done = 0;

    /// <summary>Something is left: a prerequisite, an item, or the apply itself failed, or the user said no.</summary>
    public const int Left = 1;

    /// <summary>The repo couldn't be got or loaded.</summary>
    public const int NoRepo = 2;

    /// <summary>The last apply's outcome, for whoever shows the status screen next.</summary>
    public MachineSetupOutcome? Outcome { get; private set; }

    public string? CleanupSummary { get; private set; }

    /// <summary>Whether to keep the setup on GitHub, asked on a machine with no spec repo yet (<see cref="GitHubAsync"/>).
    /// Kept only once the person says no: a sign-in that was cancelled or failed is offered again at the next start.</summary>
    public const string AskedGitHub = "github";

    /// <summary>Whether to turn on WinGet's configuration, offered once: declined or not turned on, it isn't offered again.</summary>
    public const string AskedWingetConfigure = "winget-configure";

    /// <summary>Every step, in order. Returns one of the exit codes.</summary>
    public async Task<int> RunAsync(SetupOptions options, CancellationToken ct = default)
    {
        if (options.OnePassword && options.Yes)
        {
            host.Say("1Password needs your approval. Run setup with --1password without --yes.");
            return Left;
        }

        if (!await PrerequisitesAsync(options.Yes, ct).ConfigureAwait(false)
            || options.OnePassword && !await SetUpOnePasswordAsync(ct).ConfigureAwait(false))
        {
            return Left;
        }

        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        host.Say("");
        host.Say("== The spec repo");
        var source = options.Source ?? await RepoSetup.SourceDirectoryAsync(transport, target, ct).ConfigureAwait(false);
        if (source is null)
        {
            host.Say("chezmoi couldn't say where its source directory is. Pass --source DIR.");
            return NoRepo;
        }

        if (options.Repo is { } repo)
        {
            if (await RepoSetup.IsRepoAsync(transport, target, source, ct).ConfigureAwait(false))
            {
                host.Say($"{source} is already a repo, so it's used as it is; nothing was cloned.");
            }
            else
            {
                // A private repo on GitHub needs the sign-in before the clone.
                if (GitHub.IsHttps(repo))
                {
                    await GitHubAsync(source, options.Yes, ct).ConfigureAwait(false);
                }

                host.Say($"Cloning {RepoSetup.Shown(repo)} into {source}…");
                var cloned = await RepoSetup.CloneAsync(transport, target, source, repo, ct).ConfigureAwait(false);
                if (!cloned.Ok && !cloned.NeedsOnePassword && await MaybePrivateAsync(repo, options.Yes, ct).ConfigureAwait(false))
                {
                    host.Say($"Cloning {RepoSetup.Shown(repo)} into {source} again…");
                    cloned = await RepoSetup.CloneAsync(transport, target, source, repo, ct).ConfigureAwait(false);
                }

                if (cloned.NeedsOnePassword && CanGuide(target, options))
                {
                    return await ResumeAfterOnePasswordAsync(source, options.Profile, ct).ConfigureAwait(false)
                        ? await LoadMachineAsync(source, options, ct).ConfigureAwait(false) : Left;
                }

                if (!cloned.Ok)
                {
                    host.Say(cloned.Problem!);
                    return NoRepo;
                }

                host.Say(cloned.Summary ?? "Cloned.");
                if (cloned.NeedsProfile)
                {
                    var profile = options.Profile ?? host.Choose("The repo has profiles. Which kind of machine is this?", cloned.ProfileChoices!);
                    if (profile is null)
                    {
                        host.Say($"The repo has profiles ({string.Join(", ", cloned.ProfileChoices!)}); pass --profile to choose this machine's.");
                        return NoRepo;
                    }

                    var chosen = await RepoSetup.ChooseProfileAsync(transport, target, source, profile, ct).ConfigureAwait(false);
                    if (chosen.NeedsOnePassword && CanGuide(target, options))
                    {
                        return await ResumeAfterOnePasswordAsync(source, profile, ct).ConfigureAwait(false)
                            ? await LoadMachineAsync(source, options, ct).ConfigureAwait(false) : Left;
                    }

                    host.Say(chosen.Problem ?? chosen.Summary!);
                    if (!chosen.Ok)
                    {
                        return NoRepo;
                    }
                }
            }
        }
        else if (!await RepoSetup.IsRepoAsync(transport, target, source, ct).ConfigureAwait(false)
            && await transport.ReadFileAsync(BackendResults.Combine(source, SpecLoader.FileName, target), ct).ConfigureAwait(false) is null)
        {
            // An empty source would load as a repo with nothing in it, and "set up" would be true of nothing.
            host.Say($"There's no spec repo at {source}. Name one to clone: hermitcrab setup <github-user-or-repo-url>.");
            return NoRepo;
        }

        return await MachineAsync(source, options, ct).ConfigureAwait(false);
    }

    /// <summary>Step 1: detect HermitCrab's prerequisites, show what's missing with the commands that install it, ask
    /// once, install, detect again and put what was installed on <see cref="ISetupHost.Path"/>. True when git and
    /// chezmoi are here, so the rest can run. Says nothing when everything is already here.</summary>
    public async Task<bool> PrerequisitesAsync(bool yes, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        // What setup can go on without is offered only to a person, once: never with --yes or without a terminal, which
        // behave as they always have.
        var optional = !yes && host.HasTerminal && !host.WasAsked(AskedWingetConfigure);
        var startPath = host.Path;
        var plan = await DetectAsync(target, c => Prerequisites.DetectAsync(transport, target, c, optional), ct).ConfigureAwait(false);
        if (plan.IsComplete)
        {
            return true;
        }

        var offered = plan.ToInstall.Any(i => i.Name == Prerequisites.WingetConfigure);
        var before = plan;
        plan = await OfferAsync(plan, "== What HermitCrab needs first", yes, c => Prerequisites.DetectAsync(transport, target, c, optional), ct).ConfigureAwait(false);
        if (offered && plan.Items.Any(i => i.Name == Prerequisites.WingetConfigure && i.State != PrerequisiteState.Present))
        {
            // Declined, or it didn't turn on: the WinGet packages' own check says what to run, and setup doesn't ask at
            // every start.
            host.RememberAsked(AskedWingetConfigure);
        }

        if (NewWindowNote(target, before, plan, startPath) is { } note)
        {
            host.Say(note);
        }

        if (!plan.CanSetUp)
        {
            host.Say($"HermitCrab needs {string.Join(" and ", plan.Items.Where(i => i.Name is Prerequisites.Git or Prerequisites.Chezmoi && i.State != PrerequisiteState.Present).Select(i => i.Name))} before it can set this machine up.");
        }

        return plan.CanSetUp;
    }

    // On Windows, what was just installed and is found only through a PATH this process didn't start with: the window it
    // was started from by typing its name keeps the old PATH, and no program can change that. Worded to be true in the
    // window install.ps1 ran it from too, which install.ps1 brings up to date afterwards.
    private string? NewWindowNote(TargetInfo target, PrerequisitePlan before, PrerequisitePlan after, string? startPath)
    {
        if (target.Os != TargetOs.Windows || string.Equals(host.Path, startPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var installed = before.ToInstall
            .Where(i => !i.Feature && after.Items.Any(a => a.Name == i.Name && a.State == PrerequisiteState.Present))
            .Select(i => i.Name).ToList();
        return installed.Count == 0 ? null
            : $"{Prerequisites.Listed(installed)} {(installed.Count == 1 ? "works" : "work")} here in HermitCrab now. "
                + $"If a PowerShell window opened before this can't find {(installed.Count == 1 ? "it" : "them")}, open a new one.";
    }

    // Detect; on Windows, when something other than a feature isn't found, read the PATH again as a new window would, put
    // it on host.Path and detect again. WinGet often can't make its Links (no Developer Mode, not an administrator), and
    // then puts its package's own folder on the user's PATH in the registry, which a window opened before it doesn't have.
    // So what's here isn't offered again, and what's started from here on, the TUI child too, finds it.
    private async Task<PrerequisitePlan> DetectAsync(TargetInfo target, Func<CancellationToken, Task<PrerequisitePlan>> detect, CancellationToken ct)
    {
        var plan = await detect(ct).ConfigureAwait(false);
        if (target.Os == TargetOs.Windows && plan.NotPresent.Any(i => !i.Feature)
            && await Prerequisites.PathAsync(transport, target, host.Path, ct).ConfigureAwait(false) is { } path)
        {
            host.Path = path;
            plan = await detect(ct).ConfigureAwait(false);
        }

        return plan;
    }

    // Show what's here and what isn't; ask once; install, put what was installed on the PATH, and say how it went.
    // What's here afterwards, detected again with detectAgain.
    private async Task<PrerequisitePlan> OfferAsync(
        PrerequisitePlan plan, string title, bool yes, Func<CancellationToken, Task<PrerequisitePlan>> detectAgain, CancellationToken ct)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var view = host.PrerequisiteView ?? new PrerequisiteLines(host);
        view.Plan(title, plan);
        if (plan.ToInstall.Count > 0)
        {
            if (yes || host.Confirm(Question(plan, target)))
            {
                // The fresh PATH goes into effect before detecting again, and stays for the rest of the run.
                var outcome = await Prerequisites.InstallAsync(transport, target, plan, host.Path, view, ct, detectAgain, usePath: p => host.Path = p).ConfigureAwait(false);
                view.Finished(plan, outcome);
                plan = outcome.After;
            }
            else
            {
                view.Declined();
            }
        }

        return plan;
    }

    // What will be installed, and whether there's a password to type, said plainly before anything is.
    internal static string Question(PrerequisitePlan plan, TargetInfo target)
    {
        var password = !plan.NeedsPassword ? ""
            : target.Os == TargetOs.MacOS ? " Your Mac will ask for your password once."
            : " You'll be asked for your password once.";
        var installs = Prerequisites.Listed(plan.ToInstall.Where(i => !i.Feature).Select(i => i.Name));
        var features = Prerequisites.Listed(plan.ToInstall.Where(i => i.Feature).Select(i => i.Name));
        var slow = plan.ToInstall.Any(i => i.Name == Prerequisites.WingetConfigure) ? $" Turning on {Prerequisites.WingetConfigure} can take several minutes." : "";
        var what = (installs, features) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"Install {installs} and turn on {features}",
            (_, { Length: > 0 }) => $"Turn on {features}",
            _ => $"Install {installs}",
        };
        return $"{what} now?{password}{slow}";
    }

    /// <summary>Step 1b, on a machine with no spec repo yet (none at <paramref name="source"/>, or at chezmoi's source
    /// when null): ask whether to keep the setup on GitHub, and on yes install the GitHub CLI and sign in with it
    /// (<see cref="SignInToGitHubAsync"/>). Never with <paramref name="yes"/> or without a terminal; never on a machine
    /// that has a repo, is signed in already or said no before. A sign-in that was cancelled or failed is asked about
    /// again at the next start, so a second machine is never left unable to clone a private repo. Whatever the answer or
    /// the outcome, setup goes on.</summary>
    public async Task GitHubAsync(string? source, bool yes, CancellationToken ct = default)
    {
        if (yes || !host.HasTerminal || host.WasAsked(AskedGitHub))
        {
            return;
        }

        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        source ??= await RepoSetup.SourceDirectoryAsync(transport, target, ct).ConfigureAwait(false);
        if (source is null || await RepoSetup.IsRepoAsync(transport, target, source, ct).ConfigureAwait(false)
            || await transport.ReadFileAsync(BackendResults.Combine(source, SpecLoader.FileName, target), ct).ConfigureAwait(false) is not null
            || (await GitHub.AccountAsync(transport, target, ct).ConfigureAwait(false)).Login is not null)
        {
            return;
        }

        if ((await SignInAsync(firstRun: true, ct).ConfigureAwait(false)).Declined)
        {
            host.RememberAsked(AskedGitHub);
        }
    }

    /// <summary>A github.com clone over HTTPS failed while gh isn't signed in. GitHub answers a private repo as it does one
    /// that doesn't exist, so it may be private: in a terminal, without <paramref name="yes"/>, offer to sign in, and say
    /// whether it did (the clone is worth trying again); otherwise say what to do, and ask nothing.</summary>
    private async Task<bool> MaybePrivateAsync(string repo, bool yes, CancellationToken ct)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        if (!GitHub.IsHttps(repo) || (await GitHub.AccountAsync(transport, target, ct).ConfigureAwait(false)).Login is not null)
        {
            return false;
        }

        if (yes || !host.HasTerminal)
        {
            host.Say("If it's private, sign in to GitHub first: run hermitcrab setup again in a terminal without --yes, which offers to sign you in, or run gh auth login.");
            return false;
        }

        return host.Confirm("If it's private, HermitCrab can sign you in to GitHub and try again. Sign in now?")
            && (await SignInToGitHubAsync(firstRun: false, ct).ConfigureAwait(false)).Login is not null;
    }

    /// <summary>Install the GitHub CLI if it isn't here, through the OS's package manager as a prerequisite is (the plan
    /// with its command, then a yes), and run its own sign-in with the terminal (<see cref="GitHub.SignIn"/>).
    /// <paramref name="firstRun"/> asks first whether to keep the setup on GitHub at all; otherwise (the save step's sign
    /// in, which the person asked for) it asks only before installing. Returns the account signed in to afterwards;
    /// a no, a failed install or a cancelled sign-in leaves it not signed in, and nothing else changes.</summary>
    public async Task<GitHubAccount> SignInToGitHubAsync(bool firstRun, CancellationToken ct = default) =>
        (await SignInAsync(firstRun, ct).ConfigureAwait(false)).Account;

    // SignInToGitHubAsync, and whether the person said no, which is all the first run's question keeps.
    private async Task<(GitHubAccount Account, bool Declined)> SignInAsync(bool firstRun, CancellationToken ct)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var plan = await DetectAsync(target, c => Prerequisites.DetectGitHubCliAsync(transport, target, c), ct).ConfigureAwait(false);
        var view = host.PrerequisiteView ?? new PrerequisiteLines(host);
        host.Say("");
        view.Plan("== GitHub, to keep your setup there", plan);
        // Not signed in, so the first run's question comes again at the next start while there's still no repo.
        var again = firstRun ? " HermitCrab offers it again at the next start." : "";
        if (plan.Items.Any(i => i.State == PrerequisiteState.CantInstall))
        {
            host.Say($"The GitHub CLI can't be installed from here, so you're not signed in to GitHub.{(firstRun ? " Install it, and HermitCrab offers the sign-in at the next start." : "")}");
            return (new GitHubAccount(false, null), false);
        }

        var install = plan.ToInstall.Count > 0;
        var question = firstRun
            ? $"Keep your setup on GitHub? HermitCrab {(install ? "installs the GitHub CLI and signs you in with it" : "signs you in with the GitHub CLI")}, in your browser, "
                + $"so it can make a private repo for your setup and clone it on your next machine.{(plan.NeedsPassword ? " You'll be asked for your password once." : "")}"
                + " Say no to skip it: HermitCrab offers the sign-in again if a clone needs it, and when you save your repo."
            : install ? Question(plan, target) : null;
        if (question is not null && !host.Confirm(question))
        {
            host.Say(firstRun ? "Not signed in to GitHub. HermitCrab offers the sign-in again if a clone needs it, and when you save your repo." : "Not signed in to GitHub.");
            return (new GitHubAccount(!install, null), true);
        }

        if (install)
        {
            var outcome = await Prerequisites.InstallAsync(transport, target, plan, host.Path, view, ct,
                c => Prerequisites.DetectGitHubCliAsync(transport, target, c), usePath: p => host.Path = p).ConfigureAwait(false);
            view.Finished(plan, outcome);
            if (!outcome.After.IsComplete)
            {
                host.Say($"The GitHub CLI didn't install, so you're not signed in to GitHub.{again}");
                return (new GitHubAccount(false, null), false);
            }
        }

        var account = await GitHub.AccountAsync(transport, target, ct).ConfigureAwait(false);
        if (account.Login is not null || account.Gh is not { } gh)
        {
            return (account, false);
        }

        host.Say("gh signs you in: it shows a one-time code, then opens github.com in your browser (or go to github.com/login/device"
            + " on any device) to type it in. Ctrl+C stops it, and HermitCrab carries on.");
        using (host.HoldInterrupts())
        {
            await transport.RunAsync(GitHub.SignIn(gh), ct).ConfigureAwait(false);
        }

        account = await GitHub.AccountAsync(transport, target, ct).ConfigureAwait(false);
        host.Say(account.Login is { } login
            ? $"Signed in to GitHub as {login}."
            : $"Not signed in to GitHub, so setup carries on without it.{again}");
        return (account, false);
    }

    /// <summary>Steps 3 and 4, then the status: put the package scripts first, add the shell's lines, check, show the
    /// plan, ask once, apply everything with the terminal, and check again. Returns one of the exit codes.</summary>
    public async Task<int> MachineAsync(string source, SetupOptions options, CancellationToken ct = default)
    {
        if (CanGuide(await transport.DescribeAsync(ct).ConfigureAwait(false), options)
            && await OnePassword.UsedAsync(transport, source, ct).ConfigureAwait(false)
            && !await SetUpOnePasswordAsync(ct).ConfigureAwait(false))
        {
            return Left;
        }

        return await LoadMachineAsync(source, options, ct).ConfigureAwait(false);
    }

    private async Task<int> LoadMachineAsync(string source, SetupOptions options, CancellationToken ct)
    {
        var load = await Workspace.LoadAsync(transport, source, ct).ConfigureAwait(false);
        foreach (var diagnostic in load.Diagnostics)
        {
            host.Say(diagnostic.Location is null ? diagnostic.ToString() : $"{load.Source}:{diagnostic}");
        }

        return load.Workspace is { } workspace ? await MachineAsync(workspace, options, ct).ConfigureAwait(false) : NoRepo;
    }

    /// <inheritdoc cref="MachineAsync(string,SetupOptions,CancellationToken)"/>
    public async Task<int> MachineAsync(Workspace workspace, SetupOptions options, CancellationToken ct = default)
    {
        var target = workspace.Context.Target;
        var source = workspace.Context.SourceDirectory;

        // Homebrew on Linux only when the Brewfile has something for it, which only the repo says. Without it the Brewfile's
        // packages are left, and the check says why.
        if (await Prerequisites.DetectLinuxHomebrewAsync(transport, target, workspace.AllItems, workspace.Profile, ct).ConfigureAwait(false) is { IsComplete: false } brew)
        {
            host.Say("");
            await OfferAsync(brew, "== Homebrew, for the Brewfile's Linux packages", options.Yes,
                async c => await Prerequisites.DetectLinuxHomebrewAsync(transport, target, workspace.AllItems, workspace.Profile, c).ConfigureAwait(false) ?? new PrerequisitePlan([]),
                ct).ConfigureAwait(false);
        }
        var renames = await ScriptOrder.FindAsync(transport, target, source, ct).ConfigureAwait(false);
        if (renames.Count > 0)
        {
            host.Say("");
            host.Say("== Install order");
            host.Say("chezmoi runs these package scripts among the files, so a setting can run before the app it sets is installed:");
            foreach (var rename in renames)
            {
                host.Say($"  {rename.From} → {rename.To}");
            }

            if (options.Yes || host.Confirm("Rename them, so packages install first? Nothing runs again because of it."))
            {
                var renamed = await ScriptOrder.RenameAsync(transport, target, source, renames, ct).ConfigureAwait(false);
                host.Say(renamed.Problem ?? renamed.Summary!);
            }
            else
            {
                host.Say("Left as they are: packages may install after a setting that needs them.");
            }
        }

        var shell = await ShellAsync(workspace, source, options, ct).ConfigureAwait(false);

        host.Say("");
        host.Say("== Setting up this machine");
        var plan = await MachineSetup.PlanAsync(workspace, ct).ConfigureAwait(false);
        host.Say(Counts(plan.Before));
        foreach (var action in plan.Fix.Actions)
        {
            host.Say($"  {action.Description}");
        }

        foreach (var refused in plan.Fix.Refused)
        {
            host.Say($"  {refused.Id}: {refused.Summary}");
        }

        var code = Left;
        MachineSetupOutcome? outcome = null;
        var packageHost = options.Yes ? null : host;
        var required = plan.Before.Where(r => MachineSetup.RequiredHere(r, workspace.Context)).ToList();
        foreach (var stage in required.Where(r => r.Item.Item.Stage.HasValue).GroupBy(r => r.Item.Item.Stage).OrderBy(g => g.Key))
        {
            host.Say($"  Stage {stage.Key}: {string.Join(", ", stage.Select(r => r.Id))}");
        }

        foreach (var package in required.Where(r => r.Item.Item.Stage is null && MachineSetup.NeedsSetup(r)))
        {
            host.Say($"  Required before continuing: {package.Id}. {package.Summary}");
        }

        foreach (var item in required.Where(r => r.Item.Item.SyncFirst.Count > 0))
        {
            host.Say($"  Read before continuing: {item.Id} · {string.Join(", ", item.Item.Item.SyncFirst)}");
        }

        // An item can check ok while chezmoi hasn't run its script here as it now reads: moved to a newer version (here,
        // or pulled), or never run on this machine at all.
        foreach (var item in plan.WaitingScripts)
        {
            host.Say($"  Its script hasn't run here yet in its current version: {item.Id}");
        }

        // A resumed setup may have only unrun chezmoi scripts left, with no corresponding catalog item.
        var scriptsLeft = (required.Count > 0 && plan.HasPendingScripts) || plan.WaitingScripts.Count > 0;
        // With every check passing, only chezmoi can say whether a script is waiting: without its answer, setup can't say
        // there's nothing to apply.
        var unanswered = false;
        if (!scriptsLeft && plan.Fix.IsEmpty && plan.Before.All(r => r.State is ItemState.Ok or ItemState.Manual or ItemState.CantCheckHere))
        {
            if (plan.WaitingProblem is { } problem)
            {
                host.Say($"Couldn't ask chezmoi which scripts are waiting to run here ({problem}), so nothing was applied: a setting's script may not have run in its current version.");
                unanswered = true;
            }

            if (plan.Before.Any(MachineSetup.PendingSetup) || required.Any(MachineSetup.NeedsPreparation))
            {
                outcome = await MachineSetup.FinishAsync(workspace, new FixOutcome(true, "Nothing to apply.", ""),
                    plan.Before, packageHost, ct, progress: host.Say).ConfigureAwait(false);
            }
            else if (!unanswered)
            {
                host.Say("Everything is already as the repo says; there's nothing to apply.");
                code = Done;
            }
        }
        else if (MayReplaceLocalChanges(plan, options)
            && (options.Yes || host.Confirm(required.Any(r => r.Item.Item.Stage.HasValue)
                ? "Run these stages through chezmoi, then apply the whole source? Installers may ask for your password."
                : "Run chezmoi apply for all of it? It also runs every script chezmoi hasn't run yet, and installers may ask for your password.")))
        {
            outcome = await MachineSetup.ApplyAsync(workspace, plan, host.HasTerminal, options.OverwriteLocalChanges, host.Say, ct,
                currentPath: host.Path, usePath: p => host.Path = p, packageHost: packageHost).ConfigureAwait(false);
        }
        else
        {
            host.Say("Nothing was applied.");
        }

        if (outcome is not null)
        {
            Outcome = outcome;
            host.Say("");
            host.Say(outcome.Summary);
            foreach (var left in outcome.Left.Where(r => r != outcome.PausedFor))
            {
                host.Say($"  left: {left.Id} is {left.State.Label()}. {left.Summary}");
            }

            foreach (var manual in outcome.Manual.Where(r => r != outcome.PausedFor))
            {
                var instruction = MachineSetup.PendingSetup(manual) ? manual.Summary : manual.Item.Item.Note;
                host.Say($"  by hand: {manual.Id}{(instruction is { Length: > 0 } ? $". {instruction}" : "")}");
            }

            // These don't fail setup, so each is named with what its person runs: the fix plan's refusal gives the
            // commands; without one, the check's own words.
            foreach (var waiting in outcome.WaitingOnAPerson)
            {
                var how = plan.Fix.Refused.FirstOrDefault(r => r.Id == waiting.Id)?.Summary ?? waiting.Summary;
                host.Say($"  needs {Who(waiting.NeedsPerson!.Value)}: {waiting.Id}. {how}");
            }

            code = outcome.Ok && !unanswered ? Done : Left;
        }

        if (shell is var (note, lines))
        {
            SayWithLines($"  shell: {note}", lines);
        }

        if (code == Done)
        {
            return await CleanupAsync(workspace, options.Yes, edit: false, ct).ConfigureAwait(false);
        }

        return code;
    }

    /// <summary>Review Windows apps independently, even if this account normally applies an approved list.</summary>
    public Task<int> ReviewWindowsAppsAsync(Workspace workspace, CancellationToken ct = default) =>
        CleanupAsync(workspace, unattended: false, edit: true, ct);

    private async Task<int> CleanupAsync(Workspace workspace, bool unattended, bool edit, CancellationToken ct)
    {
        var cleanup = await WindowsAppCleanup.RunAsync(workspace, host, unattended, edit, ct).ConfigureAwait(false);
        CleanupSummary = cleanup.Summary;
        if (cleanup.Summary is { } summary)
        {
            host.Say(summary);
        }

        return cleanup.Ok ? Done : Left;
    }

    // Whether the apply can go ahead without losing an edit made here. chezmoi asks about a file it wrote that has changed
    // since, but only in a terminal; a file that was here before it managed it, it replaces without asking. So without a
    // terminal, or with --yes, either stops the setup, and in a terminal HermitCrab asks about the second kind itself.
    // Only --overwrite-local-changes replaces them unasked.
    private bool MayReplaceLocalChanges(MachineSetupPlan plan, SetupOptions options)
    {
        if (options.OverwriteLocalChanges)
        {
            if (plan.LocalChanges is { Count: > 0 } replaced)
            {
                host.Say($"--overwrite-local-changes: chezmoi replaces {string.Join(", ", replaced.Select(c => $"~/{c.Path}"))} with the repo's version.");
            }

            return true;
        }

        if (plan.LocalChanges is not { } changes)
        {
            host.Say($"Couldn't ask chezmoi which files were changed here ({plan.LocalChangesProblem}), so nothing was applied: it could replace them. Pass --overwrite-local-changes to apply anyway.");
            return false;
        }

        if (changes.Count == 0)
        {
            return true;
        }

        var unattended = options.Yes || !host.HasTerminal;
        host.Say("");
        host.Say("== Files changed on this machine");
        foreach (var change in changes)
        {
            host.Say(change.WrittenByChezmoi
                ? $"  ~/{change.Path}: changed since chezmoi last wrote it{(unattended ? "." : "; chezmoi asks what to do with it.")}"
                : $"  ~/{change.Path}: here before chezmoi managed it; chezmoi would replace it without asking.");
        }

        const string Keep = "`chezmoi diff` shows the difference, and `chezmoi add` or `chezmoi merge` keeps yours in the repo.";
        if (unattended)
        {
            host.Say($"Nothing was applied, so they're as they were. Run setup in a terminal without --yes to choose, or pass --overwrite-local-changes to replace them with the repo's version. {Keep}");
            return false;
        }

        var unasked = changes.Where(c => !c.WrittenByChezmoi).Select(c => $"~/{c.Path}").ToList();
        if (unasked.Count == 0 || host.Confirm($"Replace {string.Join(", ", unasked)} with the repo's version? Say no to keep {(unasked.Count == 1 ? "it" : "them")}: {Keep}"))
        {
            return true;
        }

        host.Say("Nothing was applied.");
        return false;
    }

    // Add the shell's lines to its profile's chezmoi source, before the apply, so the one apply writes it. What was done,
    // or what to add by hand, for the summary, with the plan the lines are in; null when nothing needs a line.
    private async Task<(string Note, ShellPlan Plan)?> ShellAsync(Workspace workspace, string source, SetupOptions options, CancellationToken ct)
    {
        var target = workspace.Context.Target;
        var plan = await ShellSetup.PlanAsync(transport, target, source, workspace.AllItems, workspace.Profile, ct).ConfigureAwait(false);
        if (plan.IsEmpty)
        {
            return null;
        }

        host.Say("");
        host.Say("== Your shell");
        host.Say($"{string.Join(", ", plan.Lines.Select(l => l.Tool))} need{(plan.Lines.Count == 1 ? "s" : "")} {(plan.Lines.Count == 1 ? "a line" : "lines")} in {plan.Profile}, or what they install isn't found there:");
        foreach (var line in plan.Lines)
        {
            host.SayWhole($"  {line.Line}");
        }

        var manage = plan.State switch
        {
            ProfileState.Managed => options.Yes || host.Confirm($"Add {(plan.Lines.Count == 1 ? "it" : "them")} to {plan.Profile} in the repo?"),
            ProfileState.Unmanaged => options.ManageShellProfile || !options.Yes
                && host.Confirm($"chezmoi doesn't manage {plan.Profile}. Start managing it, to add {(plan.Lines.Count == 1 ? "it" : "them")}? chezmoi add copies it into the repo as it is: say no if it holds a token or password."),
            ProfileState.Absent => options.ManageShellProfile || !options.Yes
                && host.Confirm($"There's no {plan.Profile}. Start one in the repo with just {(plan.Lines.Count == 1 ? "this line" : "these lines")}? Every machine that applies the repo gets it."),
            _ => false,
        };
        if (plan.State == ProfileState.Managed && !manage)
        {
            return ($"left alone. Add to {plan.Profile} by hand:\n{plan.Text}", plan);
        }

        var result = await ShellSetup.ApplyAsync(transport, target, source, plan, manage, ct).ConfigureAwait(false);
        var said = result.Problem ?? result.Summary ?? "";
        SayWithLines(said, plan);
        return said.Length == 0 ? null : (said, plan);
    }

    // A message about the shell's lines that ends with them, for adding by hand (ShellSetup's and the note above): the
    // sentence may wrap, and each line is said whole, so it pastes as one.
    private void SayWithLines(string text, ShellPlan plan)
    {
        var lines = "\n" + plan.Text;
        if (!text.EndsWith(lines, StringComparison.Ordinal))
        {
            host.Say(text);
            return;
        }

        host.Say(text[..^lines.Length]);
        foreach (var line in plan.Lines)
        {
            host.SayWhole(line.Line);
        }
    }

    private static string Who(PersonNeeded person) => person switch
    {
        PersonNeeded.Administrator => "an administrator",
        _ => "a person",
    };

    private static string Counts(IReadOnlyList<ItemResult> results) =>
        $"{results.Count} items now: " + string.Join(", ", ItemStates.DisplayOrder
            .Select(state => (state, count: results.Count(r => r.State == state)))
            .Where(c => c.count > 0)
            .Select(c => $"{c.count} {c.state.Label()}")) + ".";
}
