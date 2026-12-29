using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fix;

[TestClass]
public sealed class FixerTests
{
    // The recorded state dump's home directory is /home/tester, so the fake target lives there too.
    private static FakeTransport Target() => WithTarget(new FakeTransport());

    private static FakeTransport WithTarget(FakeTransport transport)
    {
        transport.Target = transport.Target with { HomeDirectory = "/home/tester" };
        return transport;
    }

    /// <summary>chezmoi is called as `chezmoi --source DIR --no-tty VERB …`; match on the verb.</summary>
    private static bool Chezmoi(CommandRequest c, params string[] verb) =>
        c.Arguments.Count >= 3 + verb.Length && c.Arguments.Skip(3).Take(verb.Length).SequenceEqual(verb);

    private static FakeTransport WithScripts(FakeTransport transport) => transport
        .Expect(c => Chezmoi(c, "managed"), Results.Ok(Fixture.Read("chezmoi/managed-scripts-source.txt")))
        .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok(Fixture.Read("chezmoi/state-dump-scripts.json")))
        .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh", "#!/bin/sh\nbrew bundle --file=Brewfile --no-upgrade\n")
        .WithFile("/repo/.chezmoiscripts/run_onchange_caps-to-escape.sh", "#!/bin/sh\nhidutil property --set '…'\n")
        .WithFile("/repo/.chezmoiscripts/run_once_setup.sh", "#!/bin/sh\necho setup\n");

    private static ItemResult Result(SpecItem item, ItemState state, NativeEntry? native = null) =>
        new(Item(item, native), state, "");

    private static readonly SpecItem Caps = new("caps-to-escape", ItemKind.Setting)
    {
        Check = "true",
        Apply = ".chezmoiscripts/run_onchange_caps-to-escape.sh",
    };

    /// <summary>With chezmoi turned off, a setting in place with a script of its own is refused with the reason every fix
    /// gives, never taken as in place, and chezmoi isn't asked; one whose script could never be waiting (none, a plain
    /// run_ one, another OS's) has nothing waiting.</summary>
    [TestMethod]
    public async Task With_chezmoi_off_a_setting_in_place_with_a_script_is_refused_not_in_place()
    {
        var transport = Target();
        var context = Context(transport) with { DisabledBackends = new HashSet<string>(["chezmoi"], StringComparer.OrdinalIgnoreCase) };
        var plain = new SpecItem("plain", ItemKind.Setting) { Check = "true" };
        var always = new SpecItem("always", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_always.sh" };
        var windows = Caps with { Id = "windows", Os = [TargetOs.Windows] };

        var plan = await new Fixer().PlanWaitingScriptsAsync(
            [Result(Caps, ItemState.Ok), Result(plain, ItemState.Ok), Result(always, ItemState.Ok), Result(windows, ItemState.Ok)], context);

        plan.Actions.Should().BeEmpty();
        plan.Refused.Should().ContainSingle().Which.Should().Match<ItemResult>(r => r.Id == "caps-to-escape"
            && r.Summary == "Can't fix: chezmoi is turned off in Settings › Backends, and every fix runs through it.");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void A_failed_check_is_unanswered_and_nothing_status_calls_right_or_a_fix_can_plan_is()
    {
        var results = Enum.GetValues<ItemState>()
            .Select(state => new ItemResult(Item(new SpecItem(state.Key(), ItemKind.Package) { Backend = PackageBackend.Winget }), state, $"{state.Label()}."))
            .Append(new ItemResult(Item(new SpecItem("python", ItemKind.Toolchain)), ItemState.CheckFailed, "WinGet couldn't run.")
            {
                NeedsPerson = PersonNeeded.Administrator,
            })
            .ToList();

        var unanswered = Fixer.Unanswered(results);

        unanswered.Select(r => r.Id).Should().Equal("check-failed", "python");
        unanswered.Should().OnlyContain(r => r.State.IsProblem(), "status exits 1 for each of them");
        results.Except(unanswered).Should().OnlyContain(r => !r.State.IsProblem() || r.State.IsFixable(),
            "the rest status calls right, or the fix plan takes them");
        Fixer.Unanswered([Result(Caps, ItemState.Ok), Result(Caps, ItemState.CantCheckHere), Result(Caps, ItemState.Manual)])
            .Should().BeEmpty("a repo that needs nothing here is still nothing to fix");
    }

    // A dotfile chezmoi manages is planned; one it doesn't is refused. Neither needs a chezmoi call to plan.
    private static readonly ItemResult Zshrc =
        Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));

    private static readonly ItemResult Unmanaged = Result(new SpecItem(".vimrc", ItemKind.Dotfile) { Path = "~/.vimrc" }, ItemState.Missing);

    [TestMethod]
    public async Task A_refused_item_fails_the_fix_even_when_the_rest_was_fixed_or_only_previewed()
    {
        var plan = await new Fixer().PlanAsync([Zshrc, Unmanaged], Context(Target()));

        plan.Actions.Should().ContainSingle();
        plan.Refused.Select(r => r.Id).Should().Equal(".vimrc");
        Fixer.ExitCode(plan, [], succeeded: true).Should().Be(1, "an apply that fixed .zshrc still left .vimrc wrong, and so would a dry run");
        Fixer.ExitCode(plan, [], succeeded: false).Should().Be(1);
    }

    [TestMethod]
    public async Task Everything_refused_fails_the_fix()
    {
        var plan = await new Fixer().PlanAsync([Unmanaged], Context(Target()));

        plan.IsEmpty.Should().BeTrue();
        Fixer.ExitCode(plan, [], succeeded: true).Should().Be(1, "nothing to apply isn't nothing wrong");
    }

    [TestMethod]
    public async Task A_fix_with_nothing_refused_or_unanswered_passes_when_it_succeeded()
    {
        var plan = await new Fixer().PlanAsync([Zshrc, Result(Caps, ItemState.Ok), Result(Caps, ItemState.CantCheckHere), Result(Caps, ItemState.Manual)],
            Context(Target()));
        var unanswered = Fixer.Unanswered([Zshrc, Result(Caps, ItemState.Ok), Result(Caps, ItemState.CantCheckHere), Result(Caps, ItemState.Manual)]);

        plan.Refused.Should().BeEmpty("ok, another machine's and manual items aren't refusals");
        Fixer.ExitCode(plan, unanswered, succeeded: true).Should().Be(0, "a dry run or an apply after which .zshrc checks ok");
        Fixer.ExitCode(plan, unanswered, succeeded: false).Should().Be(1, "an apply that failed, or a declined one");
        Fixer.ExitCode(new FixPlan([], []), [], succeeded: true).Should().Be(0, "nothing to fix");
        Fixer.ExitCode(plan, [Result(Caps, ItemState.CheckFailed)], succeeded: true).Should().Be(1, "a check that gave no answer");
    }

    [TestMethod]
    [DataRow(".chezmoiscripts/run_onchange_after_install-packages.sh.tmpl", ".chezmoiscripts/install-packages.sh", ScriptRun.OnChange, false)]
    [DataRow(".chezmoiscripts/run_once_before_setup.sh", ".chezmoiscripts/setup.sh", ScriptRun.Once, true)]
    [DataRow(".chezmoiscripts/run_before_prepare.sh", ".chezmoiscripts/prepare.sh", ScriptRun.Always, true)]
    [DataRow("run_bootstrap.ps1", "bootstrap.ps1", ScriptRun.Always, false)]
    [DataRow("private_dot_config/exact_tools/run_onchange_x.sh", ".config/tools/x.sh", ScriptRun.OnChange, false)]
    public void A_scripts_source_path_gives_its_target_name_run_kind_and_whether_it_runs_before_the_files(string source, string target, ScriptRun run, bool before)
    {
        ChezmoiScript.FromSourcePath(source).Should().Be(new ChezmoiScript(source, target, run) { Before = before });
    }

    [TestMethod]
    public void Every_recorded_script_maps_to_the_target_name_chezmoi_listed()
    {
        var fromSource = Fixture.Read("chezmoi/managed-scripts-source.txt")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => ChezmoiScript.FromSourcePath(p)!.TargetName);

        fromSource.Should().BeEquivalentTo(Fixture.Read("chezmoi/managed-scripts-target.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        ChezmoiScript.FromSourcePath("dot_zshrc").Should().BeNull("only run_ files are scripts");
    }

    [TestMethod]
    public void Clearing_picks_the_bucket_that_actually_tracks_each_kind_of_script()
    {
        var state = ChezmoiState.Parse(Fixture.Read("chezmoi/state-dump-scripts.json"))!;

        state.ToClear(ChezmoiScript.FromSourcePath(".chezmoiscripts/run_onchange_install-packages.sh")!)
            .Should().Equal(("entryState", "/home/tester/.chezmoiscripts/install-packages.sh"));
        state.ToClear(ChezmoiScript.FromSourcePath(".chezmoiscripts/run_once_setup.sh")!)
            .Should().ContainSingle().Which.Bucket.Should().Be("scriptState");
        state.ToClear(ChezmoiScript.FromSourcePath("run_always.sh")!).Should().BeEmpty();
        ChezmoiState.Parse("not json").Should().BeNull();
    }

    [TestMethod]
    public async Task A_dotfile_is_fixed_by_applying_just_that_file()
    {
        var transport = Target();
        var zshrc = Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));

        var plan = await new Fixer().PlanAsync([zshrc], Context(transport));

        plan.Refused.Should().BeEmpty();
        var action = plan.Actions.Should().ContainSingle().Which;
        action.Target.Should().Be("/home/tester/.zshrc");
        action.ClearState.Should().BeEmpty();
        action.Description.Should().Be("Overwrite ~/.zshrc with the source version, replacing the edits made on disk");
        transport.Calls.Should().BeEmpty("a dotfile needs no script lookup");

        var missing = await new Fixer().PlanAsync([zshrc with { State = ItemState.Missing }], Context(transport));
        missing.Actions.Single().Description.Should().Be("Create ~/.zshrc from the source");
    }

    [TestMethod]
    public async Task A_setting_reruns_the_script_its_apply_names_after_clearing_its_entry_state()
    {
        var plan = await new Fixer().PlanAsync([Result(Caps, ItemState.Drifted)], Context(WithScripts(Target())));

        var action = plan.Actions.Should().ContainSingle().Which;
        action.Description.Should().Be("Re-run .chezmoiscripts/run_onchange_caps-to-escape.sh");
        action.Target.Should().Be("/home/tester/.chezmoiscripts/caps-to-escape.sh");
        action.ClearState.Should().Equal(("entryState", "/home/tester/.chezmoiscripts/caps-to-escape.sh"));
    }

    [TestMethod]
    public async Task Packages_share_one_rerun_of_the_script_that_runs_their_package_manager()
    {
        var git = Result(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, ItemState.Missing, new NativeEntry("git"));
        var jq = Result(new SpecItem("jq", ItemKind.Package) { Backend = PackageBackend.Brew }, ItemState.Missing, new NativeEntry("jq"));

        var plan = await new Fixer().PlanAsync([git, jq], Context(WithScripts(Target())));

        var action = plan.Actions.Should().ContainSingle("both packages are installed by the same script").Which;
        action.Description.Should().Be("Re-run .chezmoiscripts/run_onchange_install-packages.sh");
        action.Items.Select(i => i.Id).Should().Equal("git", "jq");
        action.ClearState.Should().Equal(("entryState", "/home/tester/.chezmoiscripts/install-packages.sh"));
    }

    [TestMethod]
    public async Task What_it_cant_fix_is_refused_with_the_reason_never_guessed()
    {
        var winget = Result(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget }, ItemState.Missing, new NativeEntry("Git.Git"));
        var noApply = Result(Caps with { Id = "dock", Apply = null }, ItemState.Drifted);
        var wrongApply = Result(Caps with { Id = "keys", Apply = "scripts/macos/keys.sh" }, ItemState.Drifted);
        var manual = Result(new SpecItem("signin", ItemKind.Manual), ItemState.Manual);
        var ok = Result(Caps with { Id = "fine" }, ItemState.Ok);

        var plan = await new Fixer().PlanAsync([winget, noApply, wrongApply, manual, ok], Context(WithScripts(Target())));

        plan.Actions.Should().BeEmpty();
        plan.Refused.ToDictionary(r => r.Id, r => r.Summary).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["Git.Git"] = "Can't fix: No chezmoi script in the source repo runs `winget configure`, so nothing can install it. Add a run_onchange_ script that does.",
            ["dock"] = "Can't fix: It has no `apply` script in hermitcrab.yaml.",
            ["keys"] = "Can't fix: Its `apply` names scripts/macos/keys.sh, which isn't a chezmoi script in the source repo. Name the script's source path, such as .chezmoiscripts/run_onchange_keys.sh.",
        }, "manual and ok items aren't fixable, so they're neither planned nor refused");
    }

    private static readonly ItemResult Git =
        Result(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew }, ItemState.Missing, new NativeEntry("git"));

    private static bool ApplyOf(CommandRequest c, string target) => Chezmoi(c, "apply") && c.Arguments.Contains(target);

    /// <summary>chezmoi applies the targets it's named in path order and ignores after_ (chezmoi v2.73.3 and v2.75.0):
    /// named with mise's config, mise's after_ install script ran first, found no config, and installed nothing. So the
    /// files are one run and the scripts another, after it; each script's state is cleared just before its run.</summary>
    [TestMethod]
    public async Task Apply_writes_the_files_first_then_clears_each_scripts_state_and_runs_the_scripts()
    {
        var transport = WithScripts(Target())
            .Expect(c => Chezmoi(c, "state", "delete"), Results.Ok())
            .Expect(c => ApplyOf(c, "/home/tester/.zshrc"), Results.Ok("wrote .zshrc\n"))
            .Expect(c => Chezmoi(c, "apply"), Results.Ok("installed git\n"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([Git, Zshrc], Context(transport));

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        plan.Actions.Select(a => a.Target).Should().Equal(["/home/tester/.zshrc", "/home/tester/.chezmoiscripts/install-packages.sh"],
            "the plan lists them in the order they run, so the commands shown are too");
        outcome.Should().Be(new FixOutcome(true, "chezmoi apply finished.", "wrote .zshrc\ninstalled git"));
        var changes = transport.Calls.Where(c => Chezmoi(c, "state", "delete") || Chezmoi(c, "apply")).Select(c => c.Arguments.Skip(3)).ToList();
        changes.Should().HaveCount(3);
        changes[0].Should().Equal("apply", "--force", "/home/tester/.zshrc");
        changes[1].Should().Equal("state", "delete", "--bucket=entryState", "--key=/home/tester/.chezmoiscripts/install-packages.sh");
        changes[2].Should().Equal("apply", "--force", "/home/tester/.chezmoiscripts/install-packages.sh");
        transport.Calls.Where(c => Chezmoi(c, "apply")).Should().OnlyContain(c => c.Timeout == Fixer.ApplyTimeout);
        plan.Actions.SelectMany(a => Fixer.Commands(a, Context(transport))).Should().Equal(
            "chezmoi --source /repo --no-tty apply --force /home/tester/.zshrc",
            "chezmoi --source /repo --no-tty state delete --bucket=entryState --key=/home/tester/.chezmoiscripts/install-packages.sh",
            "chezmoi --source /repo --no-tty apply --force /home/tester/.chezmoiscripts/install-packages.sh");
    }

    /// <summary>A failed files run stops the fix: the scripts don't run over files that weren't written, and their state
    /// isn't cleared, so nothing counts as run that didn't.</summary>
    [TestMethod]
    public async Task A_failed_files_run_stops_before_the_scripts_and_their_state_is_left_alone()
    {
        var transport = WithScripts(Target())
            .Expect(c => ApplyOf(c, "/home/tester/.zshrc"), Results.Fail("chezmoi: .zshrc: permission denied"))
            .Expect(c => Chezmoi(c, "apply"), Results.Ok("installed git\n"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([Zshrc, Git], Context(transport));

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().Be("chezmoi apply failed: chezmoi: .zshrc: permission denied");
        outcome.Output.Should().Be("chezmoi: .zshrc: permission denied");
        transport.Calls.Should().ContainSingle(c => Chezmoi(c, "apply"));
        transport.Calls.Should().NotContain(c => Chezmoi(c, "state", "delete"));
    }

    /// <summary>A before_ script still runs before the files: its own run, first. Every run's output is kept.</summary>
    [TestMethod]
    public async Task A_before_script_runs_before_the_files_and_the_other_scripts_after_them()
    {
        var prepare = new SpecItem("prepare", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_onchange_before_prepare.sh" };
        var transport = Target()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".chezmoiscripts/run_onchange_before_prepare.sh\n.chezmoiscripts/run_onchange_install-packages.sh\n"))
            .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{\"entryState\":{\"/home/tester/.chezmoiscripts/prepare.sh\":{},\"/home/tester/.chezmoiscripts/install-packages.sh\":{}}}"))
            .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh", "#!/bin/sh\nbrew bundle --file=Brewfile --no-upgrade\n")
            .WithFile("/repo/.chezmoiscripts/run_onchange_before_prepare.sh", "#!/bin/sh\necho prepare\n")
            .Expect(c => Chezmoi(c, "state", "delete"), Results.Ok())
            .Expect(c => ApplyOf(c, "/home/tester/.chezmoiscripts/prepare.sh"), Results.Ok("prepared\n"))
            .Expect(c => ApplyOf(c, "/home/tester/.zshrc"), Results.Ok("wrote .zshrc\n"))
            .Expect(c => Chezmoi(c, "apply"), Results.Ok("installed git\n"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([Git, Zshrc, Result(prepare, ItemState.Drifted)], Context(transport));

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        outcome.Output.Should().Be("prepared\nwrote .zshrc\ninstalled git");
        transport.Calls.Where(c => Chezmoi(c, "state", "delete") || Chezmoi(c, "apply")).Select(c => string.Join(' ', c.Arguments.Skip(3))).Should().Equal(
            "state delete --bucket=entryState --key=/home/tester/.chezmoiscripts/prepare.sh",
            "apply --force /home/tester/.chezmoiscripts/prepare.sh",
            "apply --force /home/tester/.zshrc",
            "state delete --bucket=entryState --key=/home/tester/.chezmoiscripts/install-packages.sh",
            "apply --force /home/tester/.chezmoiscripts/install-packages.sh");
        plan.Actions.Select(a => a.Step).Should().Equal(FixStep.ScriptBeforeFiles, FixStep.File, FixStep.ScriptAfterFiles);
    }

    /// <summary>Only files, or only scripts (a before_ one among them), is one run, as it always was.</summary>
    [TestMethod]
    public async Task A_plan_of_only_files_or_only_scripts_is_one_run()
    {
        var gitconfig = Result(new SpecItem(".gitconfig", ItemKind.Dotfile) { Path = "~/.gitconfig" }, ItemState.Missing, new NativeEntry(".gitconfig"));
        var files = Target().Expect(c => Chezmoi(c, "apply"), Results.Ok());
        var fixer = new Fixer();
        await fixer.ApplyAsync(await fixer.PlanAsync([Zshrc, gitconfig], Context(files)), Context(files));
        files.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal("apply", "--force", "/home/tester/.zshrc", "/home/tester/.gitconfig");

        var scripts = Target()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(".chezmoiscripts/run_onchange_before_prepare.sh\n.chezmoiscripts/run_onchange_install-packages.sh\n"))
            .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{}"))
            .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh", "#!/bin/sh\nbrew bundle --file=Brewfile --no-upgrade\n")
            .Expect(c => Chezmoi(c, "apply"), Results.Ok());
        var prepare = new SpecItem("prepare", ItemKind.Setting) { Check = "true", Apply = ".chezmoiscripts/run_onchange_before_prepare.sh" };
        await fixer.ApplyAsync(await fixer.PlanAsync([Git, Result(prepare, ItemState.Drifted)], Context(scripts)), Context(scripts));
        scripts.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal(
            "apply", "--force", "/home/tester/.chezmoiscripts/prepare.sh", "/home/tester/.chezmoiscripts/install-packages.sh");
    }

    [TestMethod]
    public async Task A_failed_state_clear_stops_before_anything_is_applied()
    {
        var transport = WithScripts(Target()).Expect(c => Chezmoi(c, "state", "delete"), Results.Fail("chezmoi: timeout obtaining persistent state lock"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([Result(Caps, ItemState.Drifted)], Context(transport));

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().Be("Couldn't clear chezmoi's record of a script (entryState): chezmoi: timeout obtaining persistent state lock");
        transport.Calls.Should().NotContain(c => Chezmoi(c, "apply"));
    }

    [TestMethod]
    public async Task Preview_dry_runs_only_the_dotfiles_and_never_touches_script_state()
    {
        var transport = WithScripts(Target()).Expect(c => Chezmoi(c, "apply"), Results.Ok(Fixture.Read("chezmoi/diff-zshrc.txt")));
        var zshrc = Result(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, ItemState.Drifted, new NativeEntry(".zshrc"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([zshrc, Result(Caps, ItemState.Drifted)], Context(transport));

        var preview = await fixer.PreviewAsync(plan, Context(transport));

        preview.Should().Contain("+export EDITOR=vim");
        transport.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal("apply", "--dry-run", "--verbose", "--force", "/home/tester/.zshrc");
        transport.Calls.Should().NotContain(c => Chezmoi(c, "state", "delete"));
    }

    /// <summary>Pane [5] shows these to be typed: a path with an apostrophe has to survive the target's own shell.</summary>
    [TestMethod]
    public void A_fixs_commands_are_quoted_for_the_targets_shell()
    {
        FixAction Action(string target) => new("Re-run it", target, [("entryState", target)], []);

        var mac = Target();
        Fixer.Commands(Action("/home/o'neil/.chezmoiscripts/install.sh"), Context(mac)).Should().Equal(
            "chezmoi --source /repo --no-tty state delete --bucket=entryState '--key=/home/o'\\''neil/.chezmoiscripts/install.sh'",
            "chezmoi --source /repo --no-tty apply --force '/home/o'\\''neil/.chezmoiscripts/install.sh'");

        var windows = Target();
        windows.Target = windows.Target with { Os = TargetOs.Windows };
        Fixer.Commands(Action(@"C:\Users\o'neil\.chezmoiscripts\install.ps1"), Context(windows)).Should().Equal(
            @"chezmoi --source /repo --no-tty state delete --bucket=entryState '--key=C:\Users\o''neil\.chezmoiscripts\install.ps1'",
            @"chezmoi --source /repo --no-tty apply --force 'C:\Users\o''neil\.chezmoiscripts\install.ps1'");
        Fixer.Commands(Action(@"C:\Users\t\.chezmoiscripts\install.ps1"), Context(windows))[1].Should().Be(
            @"chezmoi --source /repo --no-tty apply --force C:\Users\t\.chezmoiscripts\install.ps1", "a plain path isn't quoted");
    }

    private static FakeTransport WithMiseScripts(FakeTransport transport) => transport
        .Expect(c => Chezmoi(c, "managed"), Results.Ok(
            ".chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl\n.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl\n"))
        .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok("{\"entryState\":{\"/home/tester/.chezmoiscripts/install-mise-tools.sh\":{}}}"))
        .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl", RepoSetup.MiseScript)
        .WithFile("/repo/.chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl", RepoSetup.MiseWindowsScript);

    private static ItemResult MiseTool(string id, ItemState state) =>
        Result(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Mise }, state, new NativeEntry(id));

    /// <summary>mise installs what the config on disk lists, so a fix writes the repo's config and reruns this OS's script.</summary>
    [TestMethod]
    public async Task A_mise_tool_is_fixed_by_its_config_and_this_oss_install_script()
    {
        var plan = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing), MiseTool("go", ItemState.Drifted)], Context(WithMiseScripts(Target())));

        plan.Refused.Should().BeEmpty();
        plan.Actions.Select(a => (a.Description, a.Target)).Should().Equal(
            ("Write ~/.config/mise/config.toml from the source where it differs, replacing any edits made on disk", "/home/tester/.config/mise/config.toml"),
            ("Re-run .chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl", "/home/tester/.chezmoiscripts/install-mise-tools.sh"));
        plan.Actions[1].ClearState.Should().Equal(("entryState", "/home/tester/.chezmoiscripts/install-mise-tools.sh"));
        plan.Actions.Should().OnlyContain(a => a.Items.Select(i => i.Id).SequenceEqual(new[] { "node", "go" }));

        var windows = WithMiseScripts(Target())
            .WithFile(@"/repo\.chezmoiscripts\run_onchange_after_install-mise-tools.sh.tmpl", RepoSetup.MiseScript)
            .WithFile(@"/repo\.chezmoiscripts\run_onchange_after_install-mise-tools.ps1.tmpl", RepoSetup.MiseWindowsScript);
        windows.Target = windows.Target with { Os = TargetOs.Windows };   // which reads the scripts at Windows paths
        var onWindows = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing)], Context(windows));
        onWindows.Actions[1].Description.Should().Be("Re-run .chezmoiscripts/run_onchange_after_install-mise-tools.ps1.tmpl");
    }

    [TestMethod]
    public async Task A_mise_tool_with_no_script_running_mise_install_is_refused()
    {
        var plan = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing)], Context(WithScripts(Target())));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Single().Summary.Should().Be(
            "Can't fix: No chezmoi script in the source repo runs `mise install`, so nothing can install it. Add a run_onchange_ script that does.");
    }

    [TestMethod]
    public async Task Preview_shows_what_writing_mises_config_would_change()
    {
        var transport = WithMiseScripts(Target()).WithFolder("/home/tester/.config/mise").Expect(c => Chezmoi(c, "apply"), Results.Ok("diff\n"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([MiseTool("node", ItemState.Missing)], Context(transport));

        await fixer.PreviewAsync(plan, Context(transport));

        transport.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal(
            "apply", "--dry-run", "--verbose", "--force", "/home/tester/.config/mise/config.toml");
    }

    /// <summary>chezmoi doesn't create a missing parent of a target it's named, and the apply fails ("open
    /// C:/Users/…/.config/mise/config.toml: The system cannot find the path specified"). So every apply that names targets
    /// names the missing folders too, outermost first, without recursion: the folder itself, not everything the source
    /// has in it. The shown commands, the apply and the dry run all say the same.</summary>
    [TestMethod]
    public async Task A_dotfile_whose_folders_are_missing_names_them_first_without_recursion()
    {
        var transport = Target()
            .Expect(c => Chezmoi(c, "apply", "--dry-run"), Results.Ok("diff\n"))
            .Expect(c => Chezmoi(c, "apply"), Results.Ok());
        var gitConfig = Result(new SpecItem(".config/git/config", ItemKind.Dotfile) { Path = "~/.config/git/config" }, ItemState.Missing, new NativeEntry(".config/git/config"));
        var fixer = new Fixer();
        var plan = await fixer.PlanAsync([gitConfig, Zshrc], Context(transport));

        plan.Actions[0].Folders.Should().Equal("/home/tester/.config", "/home/tester/.config/git");
        plan.Actions[1].Folders.Should().BeEmpty("the home folder itself is never named");
        Fixer.Commands(plan.Actions[0], Context(transport)).Should().Equal(
            "chezmoi --source /repo --no-tty apply --force --recursive=false /home/tester/.config /home/tester/.config/git /home/tester/.config/git/config");
        Fixer.Commands(plan.Actions[1], Context(transport)).Should().Equal("chezmoi --source /repo --no-tty apply --force /home/tester/.zshrc");

        await fixer.PreviewAsync(plan, Context(transport));
        (await fixer.ApplyAsync(plan, Context(transport))).Ok.Should().BeTrue();

        var applies = transport.Calls.Where(c => Chezmoi(c, "apply")).Select(c => c.Arguments.Skip(3).ToList()).ToList();
        applies.Should().HaveCount(2);
        applies[0].Should().Equal("apply", "--dry-run", "--verbose", "--force", "--recursive=false",
            "/home/tester/.config", "/home/tester/.config/git", "/home/tester/.config/git/config", "/home/tester/.zshrc");
        applies[1].Should().Equal("apply", "--force", "--recursive=false",
            "/home/tester/.config", "/home/tester/.config/git", "/home/tester/.config/git/config", "/home/tester/.zshrc");
    }

    /// <summary>Only a folder that isn't there at all is named. Naming one that is there would apply it: a symlinked
    /// ~/.config would become a plain folder, and a private_ folder's permissions would change. So the search stops at
    /// anything there, a link included, and never follows it; with every folder there, the apply is what it always was.</summary>
    [TestMethod]
    [DataRow("link", "/home/tester/.config", new[] { "/home/tester/.config/mise" })]
    [DataRow("link", "/home/tester/.config/mise", new string[0])]
    [DataRow("folder", "/home/tester/.config", new[] { "/home/tester/.config/mise" })]
    [DataRow("folder", "/home/tester/.config/mise", new string[0])]
    [DataRow("file", "/home/tester/.config", new[] { "/home/tester/.config/mise" })]
    public async Task Only_a_folder_that_isnt_there_at_all_is_named(string kind, string path, string[] named)
    {
        var transport = WithMiseScripts(Target());
        _ = kind switch
        {
            "link" => transport.WithLink(path),
            "folder" => transport.WithFolder(path),
            _ => transport.WithFile(path, ""),
        };

        var plan = await new Fixer().PlanAsync([MiseTool("node", ItemState.Missing)], Context(transport));

        var config = plan.Actions.Single(a => a.Target == "/home/tester/.config/mise/config.toml");
        config.Folders.Should().Equal(named);
        Fixer.Commands(config, Context(transport)).Single().Should().Be(named.Length == 0
            ? "chezmoi --source /repo --no-tty apply --force /home/tester/.config/mise/config.toml"
            : $"chezmoi --source /repo --no-tty apply --force --recursive=false {string.Join(' ', named)} /home/tester/.config/mise/config.toml");
        plan.Actions.Single(a => a.Target != config.Target).Folders.Should().BeEmpty("a script's target isn't a file in a folder: ~/.chezmoiscripts is never made");
    }

    [TestMethod]
    public async Task On_windows_the_missing_folders_are_windows_paths()
    {
        var transport = Target();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        transport.WithFolder(@"C:\Users\tester\.config");
        var miseConfig = Result(new SpecItem(".config/mise/config.toml", ItemKind.Dotfile), ItemState.Missing, new NativeEntry(".config/mise/config.toml"));

        var plan = await new Fixer().PlanAsync([miseConfig], Context(transport));

        Fixer.Commands(plan.Actions.Single(), Context(transport)).Should().Equal(
            @"chezmoi --source /repo --no-tty apply --force --recursive=false C:\Users\tester\.config\mise C:\Users\tester\.config\mise\config.toml");
    }

    /// <summary><c>hermitcrab fix</c>, F and Fix all never set a built-in administrator setting: the fixer refuses it with
    /// the reason, without looking for a script or asking chezmoi anything.</summary>
    [TestMethod]
    public async Task An_administrator_setting_is_refused_with_its_reason_and_no_script_is_looked_for()
    {
        var choice = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == "windows-long-paths-on");
        var transport = Target();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        var setting = new ItemResult(Item(new SpecItem("long-paths", ItemKind.Setting) { Tweak = choice.Id, Check = choice.Check }),
            ItemState.Drifted, MachineSetting.NotInPlace) { NeedsPerson = PersonNeeded.Administrator };

        var plan = await new Fixer().PlanAsync([setting], Context(transport));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Should().ContainSingle().Which.Summary.Should().Be($"Can't fix: {MachineSetting.OnlyItsOwnYes}");
        transport.Calls.Should().BeEmpty("no chezmoi, no script search, nothing elevated");
    }

    /// <summary>A published library setting whose script writes a Policies key a normal account can't: it stays in the
    /// library, so a spec that has it, bare or pinned, still loads, but its fix is refused in plain words instead of running
    /// a script that can only end in "access denied". The built-in Settings Home Page has ids of its own.</summary>
    [TestMethod]
    [DataRow("windows-hide-settings-home-off", "", "add \"Settings Home Page\" again from the library, where it's now an Administrator setting (windows-settings-home-page-on or -off)")]
    [DataRow("windows-hide-settings-home-on", "@1", "add \"Settings Home Page\" again from the library")]
    [DataRow("windows-standby-fix-on", "@1", "Microsoft documents that policy only for the whole PC")]
    [DataRow("windows-standby-fix-off", "", "Microsoft documents that policy only for the whole PC")]
    [DataRow("windows-new-outlook-on", "@1", "turning the move to the new Outlook off")]
    public async Task A_published_setting_that_writes_a_policies_key_is_refused_in_plain_words_bare_or_pinned(string id, string pin, string why)
    {
        var transport = Target();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        var published = LibraryLoader.BuiltIn.Settings.Single(t => t.Id == id && t.Version == 1);
        var yaml = $"items:\n  - id: {id}\n    kind: setting\n    os: windows\n    tweak: {id}{pin}\n    check: '{published.Check.Replace("'", "''", StringComparison.Ordinal)}'\n";
        var loaded = SpecLoader.Parse(yaml);
        loaded.Diagnostics.Should().NotContain(d => d.Severity == DiagnosticSeverity.Error);
        var old = loaded.Spec!.Items.Single();
        TweakCatalog.ForSetting(old, TargetOs.Windows).Should().BeSameAs(published, "it keeps its link, and its Undo");

        var plan = await new Fixer().PlanAsync([new ItemResult(Item(old), ItemState.Drifted, "not set")], Context(transport));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Should().ContainSingle().Which.Summary.Should().StartWith("Can't fix: ").And.Contain(why).And.Contain("press del on it");
        transport.Calls.Should().BeEmpty();

        var builtIn = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == "windows-settings-home-page-off");
        var current = new ItemResult(Item(old with { Tweak = builtIn.Id, Check = builtIn.Check }), ItemState.Drifted, MachineSetting.NotInPlace);
        (await new Fixer().PlanAsync([current], Context(transport))).Refused.Single().Summary
            .Should().Be($"Can't fix: {MachineSetting.OnlyItsOwnYes}");
    }
}
