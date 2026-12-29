using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>
/// <c>hermitcrab reset</c>, over a fake machine: what it deletes and keeps, each kind of work in the local repo that may
/// exist nowhere else, every refusal, a git check that can't run, and a reset that stops partway and is run again.
/// </summary>
[TestClass]
public sealed class StartOverTests
{
    private const string Home = "/Users/tester";
    private const string Tree = Home + "/.local/share/chezmoi";
    private const string ConfigFolder = Home + "/.config/chezmoi";
    private const string Config = ConfigFolder + "/chezmoi.toml";
    private const string State = ConfigFolder + "/chezmoistate.boltdb";
    private const string ChezmoiCache = Home + "/.cache/chezmoi";
    private const string OurCache = Home + "/Library/Caches/hermitcrab";
    private const string Prefs = Home + "/Library/Application Support/HermitCrab/preferences.json";
    private const string FirstRun = Home + "/Library/Application Support/HermitCrab/first-run.txt";
    private const string Undo = Home + "/Library/Application Support/HermitCrab/undo/com.apple.finder.CreateDesktop";
    private const string Dotfile = Home + "/.zshrc";
    private const string Fleet = "fleet/test-mac.yaml";

    private static readonly IReadOnlyList<OwnFile> Own = [new(Prefs, "HermitCrab's settings"), new(FirstRun, "the setup questions HermitCrab asks only once")];

    /// <summary>A set-up Mac: chezmoi's repo committed and pushed, its config, state and cache, HermitCrab's cache and
    /// preferences, a value saved for undoing a setting, and a dotfile chezmoi wrote. Each git answer can be changed.</summary>
    private sealed class Machine
    {
        public FakeTransport Transport { get; } = new();

        public string Source { get; set; } = Tree;
        public string Status { get; set; } = "";
        public string Remotes { get; set; } = "origin\n";
        public string Branches { get; set; } = "main\n";
        public Dictionary<string, string> Ahead { get; } = new() { ["main"] = "0" };
        public string Detached { get; set; } = "0";
        public string Stashes { get; set; } = "";
        public string Cdup { get; set; } = "";
        public bool HasCommits { get; set; } = true;
        public string? Identity { get; set; }
        public CliResult? GitFails { get; set; }
        public string RemoteUrl { get; set; } = "git@github.com:tester/dotfiles.git";
        public string Tracking { get; set; } = "refs/remotes/origin/HEAD\nrefs/remotes/origin/main\n";

        /// <summary>What the remote says it has, as git ls-remote --heads prints it; by default the branch, at the commit
        /// this computer knows.</summary>
        public CliResult LsRemote { get; set; } = Results.Ok("abc123\trefs/heads/main\n");

        /// <summary>The local repo's commits, all of them on origin/main as this computer last heard.</summary>
        public int Commits { get; set; } = 3;

        /// <summary>The commits this computer has: origin/main as it last fetched it, and what a fetch brings.</summary>
        public HashSet<string> Local { get; } = ["abc123"];

        /// <summary>The commits that have all of the local repo's in them: origin/main as last fetched, and any the remote
        /// moved on to from there.</summary>
        public HashSet<string> Covering { get; } = ["abc123"];

        /// <summary>How git fetch goes: when it works, it brings every commit the remote listed.</summary>
        public CliResult Fetch { get; set; } = Results.Ok();

        public string CacheDir { get; set; } = ChezmoiCache;
        public string? GitFailsAt { get; set; }
        public bool NotARepo { get; set; }

        /// <summary>What purge leaves of the repo, as a file it couldn't remove; null: it removes all of it.</summary>
        public string? PurgeLeaves { get; set; }

        public Machine()
        {
            Transport
                .WithFile(Tree + "/.git/HEAD", "ref: refs/heads/main\n")
                .WithFile(Tree + "/hermitcrab.yaml", "items: []\n")
                .WithFile(Config, "[data]\nprofile = \"work\"\n")
                .WithFile(State, "bolt")
                .WithFile(ChezmoiCache + "/http/x", "cached")
                .WithFile(OurCache + "/counterparts.json", "{}")
                .WithFile(Prefs, "{}")
                .WithFile(FirstRun, "github\n")
                .WithFile(Undo, "boolean\n1\n")
                .WithFile(Dotfile, "export X=1\n");

            Transport
                .Expect(c => c.Executable == "chezmoi" && c.Arguments.Contains("dump-config"), _ => Results.Ok($$"""
                    { "sourceDir": "{{Source}}", "workingTree": "{{Tree}}", "cacheDir": "{{CacheDir}}",
                      "persistentState": "{{State}}", "destDir": "{{Home}}",
                      "age": { "identity": "{{Identity ?? ""}}", "identities": [] } }
                    """))
                .Expect(c => c.Executable == "chezmoi" && c.Arguments.Contains("data"), Results.Ok($$"""{ "chezmoi": { "configFile": "{{Config}}" } }"""))
                .Expect(c => c.Executable == "chezmoi" && c.Arguments.Contains("purge"), c =>
                {
                    var leaves = PurgeLeaves is { } p ? Transport.Files.GetValueOrDefault(p) : null;
                    Transport.RemoveTree(After(c, "--working-tree"));
                    Transport.RemoveTree(After(c, "--source"));
                    Transport.RemoveTree(After(c, "--cache"));
                    if (leaves is not null)
                    {
                        Transport.WithFile(PurgeLeaves!, leaves);
                    }

                    // As the real one: it removes what it can and exits 0.
                    return Results.Ok();
                })
                .Expect(c => c.Executable == "git", c => Git(c.Arguments.Skip(2).ToArray()));
        }

        private CliResult Fetched()
        {
            if (Fetch.Ok)
            {
                Local.UnionWith(LsRemote.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')[0]));
            }

            return Fetch;
        }

        private CliResult Git(string[] args)
        {
            if (GitFailsAt is { } at && string.Join(' ', args).StartsWith(at, StringComparison.Ordinal))
            {
                return GitFails ?? Results.Fail("fatal: something went wrong");
            }

            if (NotARepo)
            {
                return Results.Fail("fatal: not a git repository (or any of the parent directories): .git", 128);
            }

            return args switch
            {
                ["rev-parse", "--show-cdup"] => Results.Ok(Cdup),
                ["rev-parse", "--verify", ..] => HasCommits ? Results.Ok("abc123\n") : Results.Fail("", 1),
                // As git does: what it ignores shows only when asked for.
                ["status", ..] => Results.Ok(args.Contains("--ignored") ? Status
                    : string.Concat(Status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("!!", StringComparison.Ordinal)).Select(l => l + "\n"))),
                ["remote"] => Results.Ok(Remotes),
                ["remote", "get-url", _] => Results.Ok(RemoteUrl + "\n"),
                ["ls-remote", "--heads", "origin"] => LsRemote,
                ["cat-file", "-e", var commit] => Local.Contains(commit.Replace("^{commit}", "")) ? Results.Ok() : Results.Fail("fatal: Not a valid object name", 128),
                ["fetch", "--no-tags", "--no-write-fetch-head", "--refmap=", "origin", ..] => Fetched(),
                ["for-each-ref", _, "refs/remotes"] => Results.Ok(Tracking),
                ["for-each-ref", ..] => Results.Ok(Branches),
                // The commits on no remote branch the remote still has: none once origin/main is confirmed.
                // As git does: a commit it hasn't got is an error; otherwise none are left once a tip has them all.
                ["rev-list", "--count", "--branches", "HEAD", "--not", .. var tips] => tips.All(Local.Contains)
                    ? Results.Ok((tips.Any(Covering.Contains) ? 0 : Commits) + "\n")
                    : Results.Fail($"fatal: bad revision '^{tips.First(t => !Local.Contains(t))}'", 128),
                ["rev-list", "--count", "HEAD", ..] => Results.Ok(Detached + "\n"),
                ["rev-list", "--count", var branch, ..] => Results.Ok(Ahead.GetValueOrDefault(branch["refs/heads/".Length..], "0") + "\n"),
                ["stash", "list"] => Results.Ok(Stashes),
                _ => Results.Fail($"unexpected git {string.Join(' ', args)}"),
            };
        }

        public Task<ResetPlan> PlanAsync() => StartOver.PlanAsync(Transport, Own);

        public bool Has(string path) => Transport.GetPathKindAsync(path).Result != PathKind.None;

        public IReadOnlyList<CommandRequest> Purges => [.. Transport.Calls.Where(c => c.Arguments.Contains("purge"))];
    }

    private static string After(CommandRequest c, string flag) => c.Arguments[c.Arguments.ToList().IndexOf(flag) + 1];

    private static void NothingDeleted(Machine m)
    {
        m.Purges.Should().BeEmpty("nothing is purged when reset refuses");
        foreach (var path in new[] { Tree + "/hermitcrab.yaml", Config, State, ChezmoiCache + "/http/x", OurCache + "/counterparts.json", Prefs, FirstRun })
        {
            m.Has(path).Should().BeTrue($"{path} stays when reset refuses");
        }
    }

    private static void Kept(Machine m)
    {
        m.Has(Undo).Should().BeTrue("the values saved for undoing settings are the only way back for a setting");
        m.Has(Dotfile).Should().BeTrue("the dotfiles chezmoi wrote stay");
        m.Transport.Calls.Should().NotContain(c => c.Executable == "defaults" || c.Arguments.Contains("apply") || c.Arguments.Contains("push") || c.Executable == "gh",
            "no setting is undone, nothing is applied, and nothing is sent anywhere");
    }

    // ---- a clean machine ----

    [TestMethod]
    public async Task A_clean_repo_shows_each_path_and_asks_yes_or_no()
    {
        var plan = await new Machine().PlanAsync();

        plan.Delete.Select(d => d.Path).Should().Equal(Tree, Config, State, ConfigFolder, ChezmoiCache, OurCache, Prefs, FirstRun);
        plan.Unsaved.Should().BeEmpty();
        plan.Stop.Should().BeNull();
        plan.Stays.Should().Contain(s => s.Contains(Home + "/Library/Application Support/HermitCrab/undo") && s.Contains("No setting is undone"));
        plan.Stays.Should().Contain(s => s.Contains("GitHub sign-in")).And.Contain(s => s.Contains("chezmoi and mise"));
        plan.ConfirmedRemote.Should().Be("origin on github.com", "the remote answered with the branch");
        plan.Stays.Should().Contain("The repo on origin on github.com: HermitCrab checked just now that it has every commit here.");
        StartOver.Decide(plan, yes: false, discardChanges: false, hasTerminal: true).Should().Be(new ResetDecision(true, ResetAsk.YesNo, null));
        StartOver.Decide(plan, yes: true, discardChanges: false, hasTerminal: false).Should().Be(new ResetDecision(true, ResetAsk.None, null));
        StartOver.Describe(plan).Should().Contain("Nothing in the local repo is lost: everything in it is committed and pushed.");
        StartOver.Describe(plan)[0].Should().Be("Would be deleted:", "it's said before the question, when nothing is deleted yet");
    }

    [TestMethod]
    public async Task It_clears_everything_it_showed_and_nothing_else()
    {
        var m = new Machine();
        var outcome = await StartOver.RunAsync(m.Transport, await m.PlanAsync(), discardUnsaved: false);

        outcome.Ok.Should().BeTrue();
        foreach (var path in new[] { Tree, Config, State, ConfigFolder, ChezmoiCache, OurCache, Prefs, FirstRun })
        {
            m.Has(path).Should().BeFalse($"{path} is cleared");
        }

        Kept(m);
        m.Has(StartOver.UnfinishedFile(m.Transport.Target)).Should().BeFalse("a finished reset leaves no note of an unfinished one");
        StartOver.Done(outcome)[0].Should().Contain("run hermitcrab to start it");
        StartOver.Done(outcome)[^1].Should().Contain("repo on origin on github.com is still there").And.Contain("delete it on GitHub yourself");
    }

    [TestMethod]
    public async Task Purge_is_pointed_at_the_repo_and_cache_and_away_from_the_config_folder()
    {
        var m = new Machine();
        await StartOver.RunAsync(m.Transport, await m.PlanAsync(), discardUnsaved: false);

        var purge = m.Purges.Should().ContainSingle().Subject;
        After(purge, "--working-tree").Should().Be(Tree);
        After(purge, "--cache").Should().Be(ChezmoiCache);
        After(purge, "--config").Should().StartWith("temp-", "purge deletes its config file's folder whole, so it's given one that isn't there");
        After(purge, "--persistent-state").Should().StartWith("temp-");
        purge.Arguments.Should().NotContain(a => a.StartsWith(ConfigFolder, StringComparison.Ordinal));
        purge.Arguments.Should().Contain("--force");
    }

    // ---- chezmoi's config folder and keys ----

    [TestMethod]
    public async Task A_key_beside_chezmoi_config_survives_and_is_named()
    {
        var m = new Machine();
        m.Transport.WithFile(ConfigFolder + "/key.txt", "AGE-SECRET-KEY-1TEST").WithFolder(ConfigFolder + "/extra");
        var plan = await m.PlanAsync();

        plan.Kept.Should().Equal(ConfigFolder + "/extra", ConfigFolder + "/key.txt");
        plan.Delete.Select(d => d.Path).Should().NotContain(ConfigFolder, "the folder holds files reset didn't make");
        StartOver.Describe(plan).Should().Contain("  " + ConfigFolder + "/key.txt").And.NotContain(l => l.Contains("AGE-SECRET-KEY"));

        var outcome = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: false);

        outcome.Ok.Should().BeTrue();
        m.Transport.Files[ConfigFolder + "/key.txt"].Should().Be("AGE-SECRET-KEY-1TEST", "a key is left exactly where and as it was");
        m.Has(ConfigFolder + "/extra").Should().BeTrue();
        m.Has(Config).Should().BeFalse("chezmoi's own config goes");
        m.Has(State).Should().BeFalse("chezmoi's own state goes");
        outcome.Kept.Should().Contain(ConfigFolder + "/key.txt");
        StartOver.Done(outcome).Should().Contain("  " + ConfigFolder + "/key.txt");
    }

    [TestMethod]
    public async Task A_key_the_config_names_elsewhere_is_kept_and_named()
    {
        var m = new Machine { Identity = Home + "/keys/age.txt" };
        m.Transport.WithFile(Home + "/keys/age.txt", "secret");

        var plan = await m.PlanAsync();
        await StartOver.RunAsync(m.Transport, plan, discardUnsaved: false);

        plan.Kept.Should().Contain(Home + "/keys/age.txt");
        m.Has(Home + "/keys/age.txt").Should().BeTrue();
    }

    [TestMethod]
    public async Task An_ignored_key_in_the_source_folder_needs_the_word_typed()
    {
        var m = new Machine { Identity = Tree + "/key.txt", Status = "!! key.txt\n" };
        m.Transport.WithFile(Tree + "/key.txt", "secret");

        var plan = await m.PlanAsync();

        plan.Unsaved.Should().Contain(u => u.Kind == UnsavedKind.Key && u.Words.Contains(Tree + "/key.txt"));
        plan.Unsaved.Should().Contain(u => u.Kind == UnsavedKind.Ignored && u.Words.Contains("key.txt"));
        StartOver.Decide(plan, false, false, true).Ask.Should().Be(ResetAsk.TypeWord);
    }

    [TestMethod]
    public async Task A_committed_and_pushed_key_in_the_source_folder_isnt_unsaved()
    {
        var m = new Machine { Identity = Tree + "/key.txt" };
        m.Transport.WithFile(Tree + "/key.txt", "secret");

        (await m.PlanAsync()).Unsaved.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_key_in_chezmoi_cache_stops_it()
    {
        var m = new Machine { Identity = ChezmoiCache + "/key.txt" };
        m.Transport.WithFile(ChezmoiCache + "/key.txt", "secret");

        var plan = await m.PlanAsync();

        plan.Stop.Should().Contain("chezmoi's cache");
        await StartOver.RunAsync(m.Transport, plan, discardUnsaved: true);
        NothingDeleted(m);
    }

    // ---- unsaved work ----

    [TestMethod]
    [DataRow(UnsavedKind.Uncommitted, " M Brewfile\n", "", "", "0", "0", "1 changed file not committed: Brewfile")]
    [DataRow(UnsavedKind.Untracked, "?? notes.md\n", "", "", "0", "0", "1 new file git isn't tracking: notes.md")]
    [DataRow(UnsavedKind.Ignored, "!! .env\n", "", "", "0", "0", "1 file git ignores, so in no commit: .env")]
    [DataRow(UnsavedKind.Stashed, "", "stash@{0}: WIP on main\n", "", "0", "0", "1 stash set aside with git stash")]
    [DataRow(UnsavedKind.NotPushed, "", "", "main\nwork\n", "2", "0", "2 commits on no remote, on work")]
    [DataRow(UnsavedKind.NotPushed, "", "", "", "0", "1", "1 commit on no remote, on no branch")]
    public async Task Each_kind_of_unsaved_work_needs_the_word_and_stops_a_plain_yes(UnsavedKind kind, string status, string stashes, string branches, string onWork, string detached, string words)
    {
        var m = new Machine { Status = status, Stashes = stashes, Detached = detached };
        if (branches.Length > 0)
        {
            m.Branches = branches;
        }

        m.Ahead["work"] = onWork;
        var plan = await m.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Should().Be(new UnsavedWork(kind, words));
        StartOver.Decide(plan, false, false, true).Should().Be(new ResetDecision(true, ResetAsk.TypeWord, null));
        StartOver.Decide(plan, yes: true, discardChanges: false, hasTerminal: true).Go.Should().BeFalse();
        StartOver.Decide(plan, yes: true, discardChanges: true, hasTerminal: false).Go.Should().BeTrue();
        var screen = StartOver.Describe(plan);
        // Saving commits and pushes: the way to keep changes and commits, not a stash or an ignored file.
        screen.Any(l => l.Contains("save the repo (s, Save this repo)")).Should().Be(kind is UnsavedKind.Uncommitted or UnsavedKind.Untracked or UnsavedKind.NotPushed);
        screen.Any(l => l.Contains("git stash pop")).Should().Be(kind == UnsavedKind.Stashed);
        screen.Any(l => l.Contains("copy them somewhere outside it")).Should().Be(kind == UnsavedKind.Ignored);
    }

    [TestMethod]
    public async Task A_repo_with_no_remote_is_all_unsaved()
    {
        var plan = await new Machine { Remotes = "" }.PlanAsync();

        plan.Unsaved.Should().ContainSingle(u => u.Kind == UnsavedKind.NoRemote);
        StartOver.Decide(plan, false, false, true).Ask.Should().Be(ResetAsk.TypeWord);
    }

    [TestMethod]
    public async Task A_git_check_that_fails_counts_as_may_be_lost()
    {
        var m = new Machine { GitFailsAt = "stash" };
        var plan = await m.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Kind.Should().Be(UnsavedKind.Unchecked);
        plan.Unsaved[0].Words.Should().Contain("possibly lost");
        StartOver.Decide(plan, false, false, true).Ask.Should().Be(ResetAsk.TypeWord);
        StartOver.Decide(plan, true, false, true).Go.Should().BeFalse();
    }

    [TestMethod]
    public async Task No_git_at_all_counts_as_may_be_lost()
    {
        var plan = await new Machine { GitFailsAt = "rev-parse", GitFails = Results.NotStarted() }.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Words.Should().StartWith("git isn't installed here");
    }

    [TestMethod]
    public async Task HermitCrabs_own_fleet_file_isnt_unsaved_but_is_shown_going()
    {
        var m = new Machine { Status = $"?? {Fleet}\n" };
        m.Transport.WithFile($"{Tree}/{Fleet}", FleetFile.Serialize(new FleetState("test-mac")));

        var plan = await m.PlanAsync();

        plan.Unsaved.Should().BeEmpty();
        plan.Delete[0].Details.Should().ContainSingle().Which.Should().Contain(Fleet);
        StartOver.Describe(plan).Should().Contain(l => l.Contains(Fleet));
    }

    [TestMethod]
    public async Task A_fleet_file_HermitCrab_wouldnt_have_written_is_unsaved()
    {
        var m = new Machine { Status = $" M {Fleet}\n" };
        m.Transport.WithFile($"{Tree}/{Fleet}", "host: test-mac\nmanual:\n  backup: done   # ticked by hand\n");

        (await m.PlanAsync()).Unsaved.Should().ContainSingle().Which.Kind.Should().Be(UnsavedKind.Uncommitted);
    }

    [TestMethod]
    public async Task Another_machines_fleet_file_is_unsaved()
    {
        var m = new Machine { Status = "?? fleet/other-pc.yaml\n" };
        m.Transport.WithFile($"{Tree}/fleet/other-pc.yaml", FleetFile.Serialize(new FleetState("other-pc")));

        (await m.PlanAsync()).Unsaved.Should().ContainSingle().Which.Kind.Should().Be(UnsavedKind.Untracked);
    }

    // ---- the remote, asked whether it still has what looks pushed ----

    private const string Token = "ghp_SECRETTOKEN";

    [TestMethod]
    public async Task A_remote_that_says_the_repo_is_gone_needs_the_word_and_never_shows_a_token()
    {
        var m = new Machine
        {
            RemoteUrl = $"https://tester:{Token}@github.com/tester/dotfiles.git",
            LsRemote = Results.Fail($"remote: Repository not found.\nfatal: repository 'https://tester:{Token}@github.com/tester/dotfiles.git/' not found", 128),
        };

        var plan = await m.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Should().Be(new UnsavedWork(UnsavedKind.Unconfirmed,
            "HermitCrab couldn't confirm that origin on github.com still has this repo: it says the repo isn't there. So this may be the only copy"));
        plan.ConfirmedRemote.Should().BeNull();
        StartOver.Decide(plan, false, false, true).Ask.Should().Be(ResetAsk.TypeWord);
        StartOver.Decide(plan, yes: true, discardChanges: false, hasTerminal: true).Go.Should().BeFalse();
        plan.Stays.Should().NotContain(s => s.Contains("checked just now")).And.Contain("Nothing on GitHub or any other remote is touched.");
        var screen = string.Join('\n', StartOver.Describe(plan));
        screen.Should().NotContain(Token).And.NotContain("Nothing in the local repo is lost");

        var outcome = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: true);
        var said = string.Join('\n', StartOver.Done(outcome));
        said.Should().NotContain(Token).And.NotContain("is still there").And.Contain("Nothing on GitHub was touched");
        var asked = m.Transport.Calls.Where(c => c.Arguments.Contains("ls-remote")).ToList();
        asked.Should().HaveCount(2, "once to show the plan, once more just before deleting");
        asked.Should().AllSatisfy(c => c.Environment.Should()
            .Contain("GIT_TERMINAL_PROMPT", "0").And.Contain("GIT_SSH_COMMAND", "ssh -o BatchMode=yes -o ConnectTimeout=10"));
    }

    [TestMethod]
    public async Task A_remote_that_cant_be_reached_counts_as_not_confirmed()
    {
        foreach (var (answer, why) in new[]
        {
            (Results.TimedOut(), "didn't answer in time"),
            (Results.Fail("ssh: Could not resolve hostname github.com: nodename nor servname provided, or not known", 128), "couldn't be reached"),
        })
        {
            var plan = await new Machine { LsRemote = answer }.PlanAsync();

            plan.Unsaved.Should().ContainSingle().Which.Words.Should().Contain($"origin on github.com still has this repo: it {why}");
            StartOver.Decide(plan, true, false, true).Go.Should().BeFalse("offline, nothing is confirmed");
        }
    }

    [TestMethod]
    public async Task A_remote_without_the_branch_needs_the_word()
    {
        var plan = await new Machine { LsRemote = Results.Ok("777aaa\trefs/heads/other\n") }.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Should().Be(new UnsavedWork(UnsavedKind.Unconfirmed,
            "3 commits may be only on this computer: the remote no longer has origin/main"));
    }

    [TestMethod]
    public async Task A_remote_ahead_of_this_computer_is_confirmed()
    {
        var m = new Machine { LsRemote = Results.Ok("fff999\trefs/heads/main\nddd888\trefs/heads/new\n") };
        m.Covering.Add("fff999");

        var plan = await m.PlanAsync();

        plan.Unsaved.Should().BeEmpty();
        plan.ConfirmedRemote.Should().Be("origin on github.com");
        var fetch = m.Transport.Calls.First(c => c.Arguments.Contains("fetch"));
        fetch.Arguments.Should().Contain("--refmap=", "no remote-tracking ref is moved").And.Contain("--no-write-fetch-head")
            .And.Contain("refs/heads/main").And.Contain("refs/heads/new");
        fetch.Environment.Should().Contain("GIT_TERMINAL_PROMPT", "0");
    }

    [TestMethod]
    public async Task A_remote_that_was_force_pushed_needs_the_word()
    {
        // Same branch name, other commits: origin/main was rewritten since this computer last fetched.
        var plan = await new Machine { LsRemote = Results.Ok("999bad\trefs/heads/main\n") }.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Should().Be(new UnsavedWork(UnsavedKind.Unconfirmed,
            "3 commits may be only on this computer: origin on github.com no longer has them, its branches rewritten since this computer last fetched"));
        plan.ConfirmedRemote.Should().BeNull();
        StartOver.Decide(plan, false, false, true).Ask.Should().Be(ResetAsk.TypeWord);
        plan.Stays.Should().NotContain(s => s.Contains("checked just now"));
    }

    [TestMethod]
    public async Task A_remote_whose_new_commits_cant_be_fetched_isnt_confirmed()
    {
        var plan = await new Machine { LsRemote = Results.Ok("fff999\trefs/heads/main\n"), Fetch = Results.TimedOut() }.PlanAsync();

        plan.Unsaved.Should().ContainSingle().Which.Words.Should().Contain("its branches changed since this computer last fetched, and it didn't answer in time");
    }

    [TestMethod]
    public async Task A_remote_at_the_commit_this_computer_knows_isnt_fetched()
    {
        var m = new Machine();

        (await m.PlanAsync()).Unsaved.Should().BeEmpty();
        m.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("fetch"));
    }

    [TestMethod]
    public async Task A_branch_gone_from_the_remote_whose_commits_are_on_another_is_fine()
    {
        // A feature branch merged and deleted on GitHub: its tracking ref is stale, its commits are on main.
        var plan = await new Machine { Tracking = "refs/remotes/origin/feature\nrefs/remotes/origin/main\n" }.PlanAsync();

        plan.Unsaved.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow(Home + "/.cache")]
    [DataRow(Home + "/Documents")]
    [DataRow(ConfigFolder)]
    public async Task A_cache_folder_that_isnt_chezmois_own_is_kept_and_the_rest_goes(string cache)
    {
        var m = new Machine { CacheDir = cache };
        m.Transport.WithFile(cache + "/someone-elses.txt", "keep me");

        var plan = await m.PlanAsync();

        plan.Stop.Should().BeNull("a shared cache doesn't stop the rest");
        plan.Delete.Select(d => d.Path).Should().NotContain(cache);
        plan.Kept.Should().Contain(cache);
        plan.Notes.Should().Contain(n => n.StartsWith(cache, StringComparison.Ordinal) && n.Contains("isn't a folder of chezmoi's own"));

        var outcome = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: false);

        outcome.Ok.Should().BeTrue();
        m.Transport.Files[cache + "/someone-elses.txt"].Should().Be("keep me");
        After(m.Purges.Single(), "--cache").Should().StartWith("temp-", "purge is pointed away from a cache it would delete whole");
        m.Has(Tree).Should().BeFalse();
        m.Has(Prefs).Should().BeFalse();
    }

    [TestMethod]
    public void A_path_in_a_sentence_keeps_its_spaces_when_wrapped()
    {
        const char nb = StartOver.NoBreakSpace;
        StartOver.KeepPathsWhole("What was saved, in /Users/t/Library/Application Support/HermitCrab/undo. No setting is undone.")
            .Should().Be($"What was saved, in /Users/t/Library/Application{nb}Support/HermitCrab/undo. No setting is undone.");
        StartOver.KeepPathsWhole(@"in C:\Program Files\My App\undo, and more")
            .Should().Be($@"in C:\Program{nb}Files\My{nb}App\undo, and more", "a Windows path too, up to the comma");
        StartOver.KeepPathsWhole("The dotfiles chezmoi wrote to ~/x y: they stay as they are.")
            .Should().Be("The dotfiles chezmoi wrote to ~/x y: they stay as they are.", "a word without a separator isn't the path's");
        StartOver.KeepPathsWhole("written to /Users/t: they/them stay").Should().Be("written to /Users/t: they/them stay", "a colon ends it");
    }

    [TestMethod]
    public void A_remote_is_named_by_its_host_only()
    {
        StartOver.Host($"https://tester:{Token}@github.com/tester/dotfiles.git").Should().Be("github.com");
        StartOver.Host("git@github.com:tester/dotfiles.git").Should().Be("github.com");
        StartOver.Host("ssh://git@gitlab.example:2222/me/dots.git").Should().Be("gitlab.example");
        StartOver.Host("/srv/git/dots.git").Should().BeNull();
        StartOver.Host(@"C:\repos\dots.git").Should().BeNull();
    }

    // ---- refusals ----

    [TestMethod]
    public void The_question_wants_y_or_the_word()
    {
        StartOver.Accepts(ResetAsk.YesNo, "").Should().BeFalse("No is the default");
        StartOver.Accepts(ResetAsk.YesNo, "n").Should().BeFalse();
        StartOver.Accepts(ResetAsk.YesNo, "y").Should().BeTrue();
        StartOver.Accepts(ResetAsk.TypeWord, "y").Should().BeFalse("with work that would be lost, y isn't enough");
        StartOver.Accepts(ResetAsk.TypeWord, "yes").Should().BeFalse();
        StartOver.Accepts(ResetAsk.TypeWord, " reset ").Should().BeTrue();
        StartOver.Question(ResetAsk.TypeWord).Should().Contain("Type reset");
    }

    [TestMethod]
    public async Task Without_a_terminal_or_yes_it_refuses_and_changes_nothing()
    {
        var m = new Machine();
        var plan = await m.PlanAsync();

        var decision = StartOver.Decide(plan, yes: false, discardChanges: false, hasTerminal: false);

        decision.Go.Should().BeFalse();
        decision.Refusal.Should().Contain("no terminal").And.Contain("Nothing was changed");
        NothingDeleted(m);
    }

    [TestMethod]
    public async Task Yes_with_unsaved_work_refuses_unless_discard_changes()
    {
        var plan = await new Machine { Status = "?? notes.md\n" }.PlanAsync();

        StartOver.Decide(plan, yes: true, discardChanges: false, hasTerminal: false).Refusal.Should().Contain("--discard-changes");
    }

    [TestMethod]
    public async Task Work_that_turns_up_after_a_plain_yes_stops_it()
    {
        var m = new Machine();
        var plan = await m.PlanAsync();
        m.Status = "?? new.txt\n";

        var outcome = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: false);

        outcome.Ok.Should().BeFalse();
        outcome.Refusal.Should().Contain("new.txt");
        NothingDeleted(m);
    }

    [TestMethod]
    public async Task Work_that_turns_up_after_the_word_was_typed_stops_it()
    {
        var m = new Machine { Status = " M Brewfile\n" };
        var plan = await m.PlanAsync();
        m.Status = " M Brewfile\n?? new.txt\n";

        var outcome = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: true);

        outcome.Ok.Should().BeFalse("the word was typed for what was shown, not for new.txt");
        outcome.Refusal.Should().Contain("new.txt").And.Contain("Run hermitcrab reset again to see it");
        NothingDeleted(m);
    }

    [TestMethod]
    public async Task Something_to_delete_that_turns_up_after_the_list_stops_it()
    {
        var m = new Machine();
        await m.Transport.DeleteFileAsync(FirstRun);
        var plan = await m.PlanAsync();
        m.Transport.WithFile(FirstRun, "github\n");

        var outcome = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: false);

        outcome.Ok.Should().BeFalse();
        outcome.Refusal.Should().Be($"Nothing was changed: since the list was shown, there's more to delete ({FirstRun}). Run hermitcrab reset again to see it.");
        NothingDeleted(m);
    }

    [TestMethod]
    public async Task With_the_word_typed_unsaved_work_is_deleted()
    {
        var m = new Machine { Status = "?? notes.md\n" };
        var outcome = await StartOver.RunAsync(m.Transport, await m.PlanAsync(), discardUnsaved: true);

        outcome.Ok.Should().BeTrue();
        m.Has(Tree).Should().BeFalse();
        Kept(m);
    }

    [TestMethod]
    public async Task A_source_that_is_a_link_stops_it()
    {
        var m = new Machine();
        m.Transport.RemoveTree(Tree);
        m.Transport.WithLink(Tree);

        var plan = await m.PlanAsync();

        plan.Stop.Should().Contain("is a link");
        StartOver.Decide(plan, true, true, true).Refusal.Should().Be(plan.Stop);
        await StartOver.RunAsync(m.Transport, plan, discardUnsaved: true);
        m.Purges.Should().BeEmpty();
        m.Has(Prefs).Should().BeTrue();
    }

    [TestMethod]
    [DataRow(Home)]
    [DataRow("/Users")]
    public async Task A_source_that_is_the_home_folder_or_holds_it_stops_it(string tree)
    {
        // As chezmoi reports it when the home folder is a git repo and the source has none of its own.
        var t = WithTree(tree);

        var plan = await StartOver.PlanAsync(t, Own);

        plan.Stop.Should().Contain("your home folder or holds it");
        await StartOver.RunAsync(t, plan, discardUnsaved: true);
        t.Calls.Should().NotContain(c => c.Arguments.Contains("purge"));
        t.Files.Should().ContainKey(Dotfile);
    }

    private static FakeTransport WithTree(string tree) => new FakeTransport()
        .WithFile(Dotfile, "x")
        .Expect(c => c.Arguments.Contains("dump-config"), Results.Ok($$"""{ "sourceDir": "{{tree}}", "workingTree": "{{tree}}", "cacheDir": "{{ChezmoiCache}}", "persistentState": "{{State}}" }"""))
        .Expect(c => c.Arguments.Contains("data"), Results.Fail("no data"))
        .Expect(c => c.Executable == "git", Results.Ok(""));

    [TestMethod]
    public async Task A_source_that_isnt_a_git_repo_stops_it()
    {
        var m = new Machine { NotARepo = true };
        var plan = await m.PlanAsync();

        plan.Stop.Should().Contain("isn't a git repo");
        await StartOver.RunAsync(m.Transport, plan, discardUnsaved: true);
        NothingDeleted(m);
    }

    [TestMethod]
    public async Task A_source_inside_another_repo_stops_it()
    {
        var plan = await new Machine { Cdup = "../../\n" }.PlanAsync();

        plan.Stop.Should().Contain("inside another one");
    }

    [TestMethod]
    public async Task Without_chezmoi_and_nothing_of_HermitCrabs_there_is_nothing_to_clear()
    {
        var t = new FakeTransport().Expect(c => c.Executable == "chezmoi" || c.Executable.EndsWith("/chezmoi", StringComparison.Ordinal), Results.NotStarted());

        var plan = await StartOver.PlanAsync(t, Own);

        plan.NothingToClear.Should().BeTrue();
        plan.Notes.Should().Contain(n => n.Contains("chezmoi isn't installed"));
        StartOver.Decide(plan, false, false, false).Should().Be(new ResetDecision(false, ResetAsk.None, null), "nothing to clear is not a refusal");
    }

    [TestMethod]
    public async Task Without_chezmoi_HermitCrabs_own_files_still_go()
    {
        var t = new FakeTransport()
            .WithFile(OurCache + "/x", "{}").WithFile(Prefs, "{}").WithFile(Tree + "/hermitcrab.yaml", "items: []\n")
            .Expect(c => c.Executable.Contains("chezmoi"), Results.NotStarted());

        var plan = await StartOver.PlanAsync(t, Own);
        var outcome = await StartOver.RunAsync(t, plan, discardUnsaved: false);

        plan.Delete.Select(d => d.Path).Should().Equal(OurCache, Prefs);
        outcome.Ok.Should().BeTrue();
        t.Files.Should().ContainKey(Tree + "/hermitcrab.yaml", "without chezmoi to say where its source is, nothing of chezmoi's is guessed at");
    }

    // ---- a reset that stops partway ----

    [TestMethod]
    public async Task A_locked_file_leaves_it_unfinished_and_running_again_finishes()
    {
        var m = new Machine();
        m.Transport.FailDelete = p => p == OurCache + "/counterparts.json";

        var first = await StartOver.RunAsync(m.Transport, await m.PlanAsync(), discardUnsaved: false);

        first.Ok.Should().BeFalse();
        first.Left.Should().ContainSingle().Which.Target.Path.Should().Be(OurCache);
        first.Cleared.Select(c => c.Path).Should().Contain([Tree, Config, State, ChezmoiCache, Prefs, FirstRun]);
        var said = StartOver.Done(first);
        said[0].Should().Be("Not finished.");
        said.Should().Contain("  " + OurCache).And.Contain(l => l.Contains("run hermitcrab reset again"));
        Kept(m);

        m.Transport.FailDelete = null;
        var second = await StartOver.RunAsync(m.Transport, await m.PlanAsync(), discardUnsaved: false);

        second.Ok.Should().BeTrue();
        m.Has(OurCache).Should().BeFalse();
    }

    [TestMethod]
    public async Task A_purge_that_leaves_half_a_repo_is_finished_by_the_next_reset()
    {
        var m = new Machine { PurgeLeaves = Tree + "/hermitcrab.yaml" };

        var first = await StartOver.RunAsync(m.Transport, await m.PlanAsync(), discardUnsaved: false);

        first.Ok.Should().BeFalse("purge exited 0, but the repo is still partly there");
        first.Left.Should().ContainSingle().Which.Target.Path.Should().Be(Tree);
        m.Has(Prefs).Should().BeFalse("every other step still runs");

        // What's left has no .git any more: not a git repo, which a reset that hadn't started this would refuse.
        m.NotARepo = true;
        m.PurgeLeaves = null;
        var plan = await m.PlanAsync();
        plan.Stop.Should().BeNull();
        plan.Notes.Should().Contain(n => n.Contains("last reset stopped partway"));
        plan.Repo.Should().BeNull("git can't look at what's left");
        StartOver.Describe(plan).Should().NotContain(l => l.Contains("committed and pushed"));

        var second = await StartOver.RunAsync(m.Transport, plan, discardUnsaved: false);
        second.Ok.Should().BeTrue();
        m.Has(Tree).Should().BeFalse();
        m.Has(StartOver.UnfinishedFile(m.Transport.Target)).Should().BeFalse();
    }

    // ---- Windows ----

    [TestMethod]
    public async Task On_Windows_chezmois_forward_slashes_become_its_own()
    {
        var t = new FakeTransport
        {
            Target = new TargetInfo(TargetOs.Windows, "Windows 11", "x64", "test-pc", "tester", @"C:\Users\tester", SessionKind.Desktop, "Fake."),
        };
        t.WithFile(@"C:\Users\tester\.local\share\chezmoi\.git\HEAD", "ref")
            .WithFile(@"C:\Users\tester\.config\chezmoi\chezmoi.yaml", "data: {}")
            .Expect(c => c.Arguments.Contains("dump-config"), Results.Ok("""{ "sourceDir": "C:/Users/tester/.local/share/chezmoi", "workingTree": "C:/Users/tester/.local/share/chezmoi", "cacheDir": "C:/Users/tester/.cache/chezmoi", "persistentState": "C:/Users/tester/.config/chezmoi/chezmoistate.boltdb" }"""))
            .Expect(c => c.Arguments.Contains("data"), Results.Ok("""{ "chezmoi": { "configFile": "C:/Users/tester/.config/chezmoi/chezmoi.yaml" } }"""))
            .Expect(c => c.Executable == "git", c => c.Arguments.Contains("remote") ? Results.Ok("origin\n") : c.Arguments.Contains("for-each-ref") ? Results.Ok("") : Results.Ok(c.Arguments.Contains("--count") ? "0" : ""));

        var plan = await StartOver.PlanAsync(t, []);

        plan.Delete.Select(d => d.Path).Should().Equal(@"C:\Users\tester\.local\share\chezmoi", @"C:\Users\tester\.config\chezmoi\chezmoi.yaml", @"C:\Users\tester\.config\chezmoi");
        plan.Stays.Should().Contain(s => s.Contains(@"\AppData\Local\HermitCrab\undo"));
    }
}
