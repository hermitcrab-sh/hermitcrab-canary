using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// What a fix shows on its items, from the key to the outcome: planning, waiting its turn, chezmoi running (for how
/// long, and its latest lines), checking again, and then fixed, still not right, failed or can't be fixed, kept on the
/// item until its next check or fix. The plan's and apply's chezmoi are held open (<see cref="Held"/>), so each stage
/// can be seen while it lasts.
/// </summary>
[TestClass]
public sealed class FixProgressTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>A chezmoi command held open until the test finishes it, printing what the test prints meanwhile.</summary>
    private sealed class Held
    {
        private readonly TaskCompletionSource<CliResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CommandRequest? _request;

        public int Runs { get; private set; }

        public Task<CliResult> Run(CommandRequest request)
        {
            _request = request;
            Runs++;
            _started.TrySetResult();
            return _result.Task;
        }

        public Task Started => _started.Task.WaitAsync(Patience);

        public void Print(string line) => _request!.OnOutputLine!(line);

        public void Finish(CliResult result) => _result.SetResult(result);

        public void Throw(Exception ex) => _result.SetException(ex);
    }

    private static bool IsApply(CommandRequest c) => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run");

    // The usual six, with the Brewfile's script, so ghostty (missing) and git can be planned; checked once.
    private static async Task<StatusRig.Rig> Build(IReadOnlyList<CatalogItem>? items = null, TargetOs os = TargetOs.MacOS)
    {
        var rig = StatusRig.Build(items: items, os: os);
        rig.Transport
            .Expect(c => c.Arguments.Contains("diff"), Results.Ok(""))
            .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh.tmpl", "brew bundle --file=Brewfile --no-upgrade\n");
        await rig.Status.CheckAsync();
        return rig;
    }

    private static void ChezmoiKnowsTheScripts(StatusRig.Rig rig, string listing = ".chezmoiscripts/run_onchange_install-packages.sh.tmpl\n") =>
        rig.Transport
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(listing))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));

    private static ItemViewModel Item(StatusRig.Rig rig, string id) => rig.Status.Find(id)!;

    [TestMethod]
    public async Task From_the_key_the_row_spins_and_the_detail_says_the_fix_is_being_worked_out()
    {
        var rig = await Build();
        var listing = new Held();
        rig.Transport.Hold(c => c.Arguments.Contains("managed"), listing.Run)
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(ghostty);

        var fixing = rig.Status.FixSelectedAsync();
        await listing.Started;

        ghostty.IsBusy.Should().BeTrue("the row spins from the moment f is pressed, while the plan is still being worked out");
        ghostty.Fix.Should().Be(new FixProgress(FixStage.Planning, "Working out what to run…"));

        listing.Finish(Results.Fail("no scripts"));
        await fixing;
        ghostty.IsBusy.Should().BeFalse();
    }

    [TestMethod]
    public async Task While_chezmoi_runs_the_detail_says_for_how_long_and_shows_its_latest_lines_as_the_Log_has_them()
    {
        var rig = await Build();
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        var zshrc = Item(rig, ".zshrc");
        rig.Status.Select(zshrc);

        var fixing = rig.Status.FixSelectedAsync();
        await apply.Started;

        zshrc.IsBusy.Should().BeTrue();
        zshrc.Fix!.Stage.Should().Be(FixStage.Fixing);
        zshrc.Fix.Text.Should().Be("Fixing: chezmoi apply is running, 0s so far.");
        zshrc.Fix.LogNote.Should().Be("All of chezmoi's output goes to the Log (L).", "it says where the rest is before there's any");
        zshrc.Fix.Output.Should().BeEmpty();
        rig.Status.Message.Should().Be("Fixing .zshrc: chezmoi apply is running. The Log (L) has its output.");

        rig.Clock.Now += TimeSpan.FromSeconds(75);
        rig.Status.RefreshClock();
        zshrc.Fix.Text.Should().Be("Fixing: chezmoi apply is running, 1m 15s so far.", "the clock's tick brings it up to date");

        apply.Print("one");
        apply.Print("two");
        apply.Print("\u001b[31mthree\u001b[0m");
        apply.Print("");
        apply.Print("token ghp_0123456789abcdefghijklmnopqrstuvwxyzAB");
        zshrc.Fix.Output.Should().HaveCount(3, "only the latest few lines").And.StartWith(["two", "three"]);
        zshrc.Fix.Output[2].Should().NotContain("ghp_0123456789", "a token is hidden, as the Log hides it");
        rig.Status.Log.Lines.TakeLast(3).Where(l => l.Length > 0).Should().Equal(zshrc.Fix.Output.Skip(1),
            "the detail shows only what the Log shows");

        rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);
        apply.Finish(Results.Ok());
        await fixing;
    }

    [TestMethod]
    public async Task Every_item_the_fix_covers_shows_it_not_only_the_selected_one()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig);
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        rig.Status.Select(Item(rig, ".zshrc"));

        var fixing = rig.Status.FixItemsAsync([Item(rig, ".zshrc"), Item(rig, "ghostty")]);
        await apply.Started;

        foreach (var id in new[] { ".zshrc", "ghostty" })
        {
            Item(rig, id).IsBusy.Should().BeTrue(id);
            Item(rig, id).Fix!.Stage.Should().Be(FixStage.Fixing, id);
        }

        apply.Finish(Results.Ok());
        await fixing;
    }

    [TestMethod]
    public async Task A_fix_that_worked_says_fixed_on_the_item_and_keeps_it_until_its_next_check()
    {
        var rig = await Build();
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        var zshrc = Item(rig, ".zshrc");
        rig.Status.Select(zshrc);

        var fixing = rig.Status.FixSelectedAsync();
        await apply.Started;
        rig.Clock.Now += TimeSpan.FromSeconds(42);
        rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);
        apply.Finish(Results.Ok("wrote ~/.zshrc\n"));
        await fixing;

        zshrc.IsBusy.Should().BeFalse();
        zshrc.Group.Should().Be(DisplayGroup.Ok);
        zshrc.Fix.Should().Be(new FixProgress(FixStage.Fixed, "Fixed: chezmoi apply finished in 42s, and it checks ok."));
        rig.Status.Message.Should().Be("Fixed .zshrc.");
        rig.Status.MessageTone.Should().Be(MessageTone.Ok);

        await rig.Status.CheckAsync([Item(rig, "git")]);
        zshrc.Fix.Should().NotBeNull("another item's check leaves it");

        await rig.Status.CheckAsync([zshrc]);
        zshrc.Fix.Should().BeNull("its own next check replaces how the fix ended");
    }

    [TestMethod]
    public async Task A_fix_after_which_the_item_is_still_wrong_says_what_is_still_wrong()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig);
        rig.Transport.Expect(IsApply, Results.Ok("brew bundle: nothing to do\n"));
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(ghostty);

        await rig.Status.FixSelectedAsync();

        ghostty.Group.Should().Be(DisplayGroup.Missing);
        ghostty.Fix.Should().Be(new FixProgress(FixStage.StillWrong, "chezmoi apply finished, but it's still missing: Not installed."));
        rig.Status.Message.Should().Be("chezmoi apply finished, but ghostty isn't right yet.");
    }

    [TestMethod]
    public async Task A_failed_fix_says_so_on_the_item_with_the_reason_and_chezmois_last_lines()
    {
        var rig = await Build();
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        var zshrc = Item(rig, ".zshrc");
        rig.Status.Select(zshrc);

        var fixing = rig.Status.FixSelectedAsync();
        await apply.Started;
        apply.Print("chezmoi: /Users/tester/.zshrc: permission denied");
        apply.Finish(Results.Fail("chezmoi: /Users/tester/.zshrc: permission denied"));
        await fixing;

        zshrc.IsBusy.Should().BeFalse();
        zshrc.Fix!.Stage.Should().Be(FixStage.Failed);
        zshrc.Fix.Text.Should().Be("chezmoi apply failed: chezmoi: /Users/tester/.zshrc: permission denied");
        zshrc.Fix.Output.Should().Equal("chezmoi: /Users/tester/.zshrc: permission denied");
        zshrc.Fix.LogNote.Should().Be("The Log (L) has all of chezmoi's output.");
        rig.Status.MessageTone.Should().Be(MessageTone.Failed);
    }

    [TestMethod]
    public async Task F_on_an_item_it_cant_fix_says_why_on_the_item_and_in_the_message_line()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig, "");
        var shell = new ShellViewModel(rig.Status, () => { });

        foreach (var (id, why) in new[]
        {
            ("git", "Nothing to fix: it's in place."),
            ("dock-autohide", "Can't fix it: its check gave no answer, so nothing says what's wrong. defaults didn't answer in time and was stopped. r checks it again."),
            ("1password-signin", "Nothing to fix: only a person can do this. ␣ ticks it once it's done."),
        })
        {
            rig.Status.Select(Item(rig, id));
            await shell.HandleKeyAsync(KeyPress.Of('f'));

            Item(rig, id).Fix.Should().Be(new FixProgress(FixStage.CantFix, why), id);
            rig.Status.Message.Should().Be(why, id);
            Item(rig, id).IsBusy.Should().BeFalse(id);
        }

        // Fixable, but the plan refuses it: no chezmoi script runs its apply.
        rig.Status.Select(Item(rig, "caps-to-escape"));
        await shell.HandleKeyAsync(KeyPress.Of('f'));
        var caps = Item(rig, "caps-to-escape");
        caps.Fix!.Stage.Should().Be(FixStage.CantFix);
        caps.Fix.Text.Should().StartWith("Can't fix: Its `apply` names .chezmoiscripts/run_onchange_caps-to-escape.sh");
        rig.Status.Message.Should().Be(caps.Fix.Text);
        caps.IsBusy.Should().BeFalse();
    }

    /// <summary>A setting moved to a newer version (v) checks ok, but its changed script hasn't run here, which chezmoi
    /// reports as R: f runs it, as the move said it would. With nothing waiting it's in place, and f runs nothing.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task F_on_a_setting_in_place_runs_its_script_only_while_chezmoi_has_it_waiting(bool waiting)
    {
        var rig = await Build();
        var caps = Item(rig, "caps-to-escape");
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "The check exited 0.", null);
        await rig.Status.CheckAsync([caps]);
        caps.Group.Should().Be(DisplayGroup.Ok, "the test needs it in place");
        rig.Transport.Expect(c => c.Arguments.Contains("status"), Results.Ok(waiting ? "MM .zshrc\n R .chezmoiscripts/caps-to-escape.sh\n R .chezmoiscripts/other.sh\n" : " R .chezmoiscripts/other.sh\n"));
        ChezmoiKnowsTheScripts(rig, ".chezmoiscripts/run_onchange_caps-to-escape.sh\n.chezmoiscripts/run_onchange_other.sh\n");
        rig.Transport.Expect(IsApply, Results.Ok());
        var shell = new ShellViewModel(rig.Status, () => { });
        rig.Status.Select(caps);

        await shell.HandleKeyAsync(KeyPress.Of('f'));

        caps.IsBusy.Should().BeFalse();
        caps.Group.Should().Be(DisplayGroup.Ok);
        if (waiting)
        {
            rig.Transport.Calls.Where(IsApply).Should().ContainSingle()
                .Which.Arguments.Should().Contain("/Users/tester/.chezmoiscripts/caps-to-escape.sh").And.NotContain(a => a.Contains("other", StringComparison.Ordinal));
            caps.Fix!.Stage.Should().Be(FixStage.Fixed);
        }
        else
        {
            rig.Transport.Calls.Should().NotContain(c => IsApply(c));
            caps.Fix.Should().Be(new FixProgress(FixStage.CantFix, "Nothing to fix: it's in place."));
            rig.Status.Message.Should().Be("Nothing to fix: it's in place.");
        }
    }

    /// <summary>A setting in place checks ok whatever its script did, so when f runs its waiting script and chezmoi apply
    /// fails, the item says it failed, in chezmoi's words, not that it's fixed.</summary>
    [TestMethod]
    public async Task F_on_a_setting_in_place_whose_script_fails_shows_failed()
    {
        var rig = await Build();
        var caps = Item(rig, "caps-to-escape");
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "The check exited 0.", null);
        await rig.Status.CheckAsync([caps]);
        rig.Transport.Expect(c => c.Arguments.Contains("status"), Results.Ok(" R .chezmoiscripts/caps-to-escape.sh\n"));
        ChezmoiKnowsTheScripts(rig, ".chezmoiscripts/run_onchange_caps-to-escape.sh\n");
        rig.Transport.Expect(IsApply, Results.Fail("chezmoi: .chezmoiscripts/caps-to-escape.sh: exit status 1"));
        rig.Status.Select(caps);

        await rig.Status.FixSelectedAsync();

        caps.IsBusy.Should().BeFalse();
        caps.Group.Should().Be(DisplayGroup.Ok);
        caps.Fix!.Stage.Should().Be(FixStage.Failed);
        caps.Fix.Text.Should().Contain("exit status 1");
    }

    /// <summary>When chezmoi can't say whether a setting's script is waiting, f on the setting in place says so, with
    /// chezmoi's words, and runs nothing: "in place" would claim what nothing checked.</summary>
    [TestMethod]
    public async Task F_on_a_setting_in_place_says_when_chezmoi_cant_tell_whether_its_script_is_waiting()
    {
        var rig = await Build();
        var caps = Item(rig, "caps-to-escape");
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "The check exited 0.", null);
        await rig.Status.CheckAsync([caps]);
        rig.Transport.Expect(c => c.Arguments.Contains("status"), Results.Fail("chezmoi: timeout obtaining persistent state lock"));
        ChezmoiKnowsTheScripts(rig, ".chezmoiscripts/run_onchange_caps-to-escape.sh\n");
        rig.Status.Select(caps);

        await rig.Status.FixSelectedAsync();

        rig.Transport.Calls.Should().NotContain(c => IsApply(c));
        caps.IsBusy.Should().BeFalse();
        caps.Fix!.Stage.Should().Be(FixStage.CantFix);
        caps.Fix.Text.Should().Be("Can't fix: Couldn't ask chezmoi whether its script is waiting to run here: chezmoi: timeout obtaining persistent state lock");
    }

    /// <summary>f on a setting in place is taken on like any fix: pressed again while it waits behind another fix, or
    /// while its own script runs, it does nothing more; its script runs once, and once chezmoi has run it nothing is
    /// left queued, so f says it's in place.</summary>
    [TestMethod]
    public async Task F_twice_on_a_setting_in_place_runs_its_script_once_and_leaves_nothing_queued()
    {
        var rig = await Build();
        var caps = Item(rig, "caps-to-escape");
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "The check exited 0.", null);
        await rig.Status.CheckAsync([caps]);
        caps.Group.Should().Be(DisplayGroup.Ok, "the test needs it in place");
        static bool RunsCaps(CommandRequest c) => IsApply(c) && c.Arguments.Contains("/Users/tester/.chezmoiscripts/caps-to-escape.sh");
        rig.Transport.Expect(c => c.Arguments.Contains("status"), _ => Results.Ok(rig.Transport.Calls.Any(RunsCaps) ? "" : " R .chezmoiscripts/caps-to-escape.sh\n"));
        ChezmoiKnowsTheScripts(rig, ".chezmoiscripts/run_onchange_caps-to-escape.sh\n.chezmoiscripts/run_onchange_install-packages.sh.tmpl\n");
        var zshrcApply = new Held();
        var capsApply = new Held();
        rig.Transport.Hold(c => IsApply(c) && c.Arguments.Contains("/Users/tester/.zshrc"), zshrcApply.Run)
            .Hold(RunsCaps, capsApply.Run);
        rig.Status.Select(Item(rig, ".zshrc"));
        var fixingZshrc = rig.Status.FixSelectedAsync();
        await zshrcApply.Started;

        rig.Status.Select(caps);
        var fixingCaps = rig.Status.FixSelectedAsync();
        caps.Fix!.Stage.Should().Be(FixStage.Waiting);
        var whileWaiting = rig.Status.FixSelectedAsync();
        whileWaiting.IsCompleted.Should().BeTrue("nothing more was queued");
        rig.Status.Message.Should().Be("caps-to-escape is already being fixed.");
        caps.Fix!.Stage.Should().Be(FixStage.Waiting);

        rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);
        zshrcApply.Finish(Results.Ok());
        await fixingZshrc;
        await capsApply.Started;
        var whileRunning = rig.Status.FixSelectedAsync();
        whileRunning.IsCompleted.Should().BeTrue("nothing more was queued");
        rig.Status.Message.Should().Be("caps-to-escape is already being fixed.");

        capsApply.Finish(Results.Ok());
        await fixingCaps.WaitAsync(Patience);
        capsApply.Runs.Should().Be(1);
        caps.Fix!.Stage.Should().Be(FixStage.Fixed);
        rig.Status.Items.Should().OnlyContain(i => !i.IsBusy);

        await rig.Status.FixSelectedAsync();
        caps.Fix.Should().Be(new FixProgress(FixStage.CantFix, "Nothing to fix: it's in place."), "nothing was left queued, and its script has run");
        rig.Transport.Calls.Count(RunsCaps).Should().Be(1);
    }

    [TestMethod]
    public async Task An_install_that_needs_a_password_says_which_key_fixes_it_in_the_terminal_pane()
    {
        var dotnet = StatusRig.Catalog(new SpecItem("dotnet-10", ItemKind.Toolchain) { Runtime = "dotnet", Via = ToolchainInstaller.Official, Version = "10" });
        var rig = await Build(items: [dotnet]);
        rig.Backend.Answers["dotnet-10"] = (ItemState.Missing, "No .NET SDK 10 in /usr/local/share/dotnet.", null);
        await rig.Status.CheckAsync();
        ChezmoiKnowsTheScripts(rig, ".chezmoiscripts/run_onchange_after_install-dotnet-pkg.sh.tmpl\n");
        var shell = new ShellViewModel(rig.Status, () => { }) { RunsInPane = true };
        List<string> inTerminal = [];
        shell.FixWithTerminal = items =>
        {
            inTerminal.AddRange(items.Select(i => i.Id));
            return Task.CompletedTask;
        };
        var item = Item(rig, "dotnet-10");
        rig.Status.Select(item);

        await shell.HandleKeyAsync(KeyPress.Of('f'));

        item.Fix!.Stage.Should().Be(FixStage.CantFix);
        item.Fix.Text.Should().Contain("needs an administrator password").And.EndWith("↵ f fixes it in a terminal pane here.");
        item.Fix.InTerminal.Should().BeTrue();
        rig.Status.Message.Should().EndWith("↵ f fixes it in a terminal pane here.");
        rig.Transport.Calls.Should().NotContain(c => IsApply(c));

        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        shell.Menu!.Actions.Should().Contain(a => a.Key == "f" && a.Label.Contains("in a terminal pane here"));
        await shell.HandleKeyAsync(KeyPress.Of('f'));
        inTerminal.Should().Equal("dotnet-10");
    }

    [TestMethod]
    public async Task A_second_fix_waits_its_turn_and_is_planned_only_once_the_first_has_finished()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig);
        var first = new Held();
        rig.Transport.Hold(c => IsApply(c) && c.Arguments.Contains("/Users/tester/.zshrc"), first.Run)
            .Expect(IsApply, Results.Ok("brew bundle\n"));
        var zshrc = Item(rig, ".zshrc");
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(zshrc);
        var fixingZshrc = rig.Status.FixSelectedAsync();
        await first.Started;

        var listing = new Held();   // ghostty's planning, once its turn comes
        rig.Transport.Hold(c => c.Arguments.Contains("managed"), listing.Run);
        rig.Status.Select(ghostty);
        var fixingGhostty = rig.Status.FixSelectedAsync();

        ghostty.IsBusy.Should().BeTrue();
        ghostty.Fix.Should().Be(new FixProgress(FixStage.Waiting, "Waiting for another fix to finish; chezmoi runs one at a time."));
        rig.Status.Message.Should().Be("ghostty: waiting for the fix that's running to finish.");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("dump"),
            "planning reads chezmoi's state, which the running apply holds locked: it waits its turn");
        rig.Transport.Calls.Count(IsApply).Should().Be(1, "one chezmoi apply at a time");

        rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "Installed.", null);
        first.Finish(Results.Ok());
        await fixingZshrc;
        await listing.Started;
        ghostty.Fix.Should().Be(new FixProgress(FixStage.Planning, "Working out what to run…"), "its turn came: no longer waiting");
        listing.Finish(Results.Ok(".chezmoiscripts/run_onchange_install-packages.sh.tmpl\n"));
        await fixingGhostty.WaitAsync(Patience);

        zshrc.Fix!.Stage.Should().Be(FixStage.Fixed);
        ghostty.Fix!.Stage.Should().Be(FixStage.Fixed);
        rig.Transport.Calls.Count(IsApply).Should().Be(2);
        rig.Status.Items.Should().OnlyContain(i => !i.IsBusy);
    }

    [TestMethod]
    public async Task Asking_again_for_an_item_already_waiting_or_running_does_nothing_more()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig);
        var first = new Held();
        rig.Transport.Hold(c => IsApply(c) && c.Arguments.Contains("/Users/tester/.zshrc"), first.Run)
            .Expect(IsApply, Results.Ok());
        var zshrc = Item(rig, ".zshrc");
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(zshrc);
        var fixing = rig.Status.FixSelectedAsync();
        await first.Started;

        var again = rig.Status.FixSelectedAsync();
        rig.Status.Message.Should().Be(".zshrc is already being fixed.");
        again.IsCompleted.Should().BeTrue("nothing more was queued");

        rig.Status.Select(ghostty);
        var waiting = rig.Status.FixSelectedAsync();
        var waitingAgain = rig.Status.FixSelectedAsync();
        waitingAgain.IsCompleted.Should().BeTrue();
        ghostty.Fix!.Stage.Should().Be(FixStage.Waiting);

        first.Finish(Results.Ok());
        await fixing;
        await waiting.WaitAsync(Patience);
        first.Runs.Should().Be(1);
        rig.Transport.Calls.Count(IsApply).Should().Be(2, "one for each item, however often it was asked for");
    }

    [TestMethod]
    public async Task Quitting_while_a_fix_runs_or_waits_asks_first_as_it_did()
    {
        var rig = await Build();
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        var quits = 0;
        var shell = new ShellViewModel(rig.Status, () => quits++);
        rig.Status.Select(Item(rig, ".zshrc"));
        var fixing = rig.Status.FixSelectedAsync();
        await apply.Started;

        await shell.HandleKeyAsync(KeyPress.Of('q'));
        quits.Should().Be(0);
        rig.Status.Message.Should().Be("A check or fix is still running. Press q again to quit anyway.");
        await shell.HandleKeyAsync(KeyPress.Of('q'));
        quits.Should().Be(1);

        apply.Finish(Results.Ok());
        await fixing;
    }

    [TestMethod]
    public async Task An_exception_in_a_fix_never_leaves_a_row_spinning()
    {
        var rig = await Build();
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        var zshrc = Item(rig, ".zshrc");
        rig.Status.Select(zshrc);

        var fixing = rig.Status.FixSelectedAsync();
        await apply.Started;
        apply.Throw(new IOException("The pipe has been ended."));
        var thrown = async () => await fixing;

        await thrown.Should().ThrowAsync<IOException>("the shell turns it into the message line, as before");
        zshrc.IsBusy.Should().BeFalse();
        zshrc.Fix.Should().Be(new FixProgress(FixStage.Failed, "The fix stopped: The pipe has been ended."));

        // Thrown while the plan is worked out, too.
        rig.Transport.Hold(c => c.Arguments.Contains("managed"), _ => Task.FromException<CliResult>(new InvalidOperationException("chezmoi went away")));
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(ghostty);
        var planning = async () => await rig.Status.FixSelectedAsync();
        await planning.Should().ThrowAsync<InvalidOperationException>();
        ghostty.IsBusy.Should().BeFalse();
        ghostty.Fix!.Stage.Should().Be(FixStage.Failed);
    }

    [TestMethod]
    public async Task Another_items_detail_waits_for_the_running_fix_before_it_works_out_its_own()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig);
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);
        rig.Status.Select(Item(rig, ".zshrc"));
        await rig.Status.Detail.ShowAsync(Item(rig, ".zshrc"));
        var fixing = rig.Status.FixSelectedAsync();
        await apply.Started;
        var before = rig.Transport.Calls.Count(c => c.Arguments.Contains("dump"));

        rig.Status.Select(Item(rig, "ghostty"));

        rig.Transport.Calls.Count(c => c.Arguments.Contains("dump")).Should().Be(before,
            "a second chezmoi reading the state while the apply holds it gives up after a second");
        rig.Status.Detail.FixPath.Should().BeNull("not \"Can't fix: Couldn't read chezmoi's scripts or state\"");

        var planned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Status.Detail.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DetailViewModel.FixPath) && rig.Status.Detail.FixPath is not null)
            {
                planned.TrySetResult();
            }
        };
        apply.Finish(Results.Ok());
        await fixing;
        await planned.Task.WaitAsync(Patience);
        rig.Status.Detail.FixPath.Should().Be("Re-run .chezmoiscripts/run_onchange_install-packages.sh.tmpl");
    }

    [TestMethod]
    public async Task Fix_all_after_its_yes_shows_every_item_it_fixes()
    {
        var rig = await Build();
        ChezmoiKnowsTheScripts(rig, "");
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);

        await rig.Status.FixAllAsync();
        rig.Status.PendingFix.Should().NotBeNull();
        Item(rig, ".zshrc").IsBusy.Should().BeFalse("nothing runs while the question is open");
        Item(rig, "ghostty").Fix!.Stage.Should().Be(FixStage.CantFix, "no script installs it, and it says so");

        var fixing = rig.Status.ConfirmFixAsync();
        await apply.Started;
        Item(rig, ".zshrc").Fix!.Stage.Should().Be(FixStage.Fixing);

        apply.Finish(Results.Ok());
        await fixing;
        Item(rig, ".zshrc").IsBusy.Should().BeFalse();
    }

    /// <summary>John's Windows PC: .NET 10 and 11, both from WinGet, which the one configuration script installs. Each
    /// shows its own state through the fix and after it.</summary>
    [TestMethod]
    public async Task Dotnet_10_and_11_sharing_one_install_script_each_show_their_own_state()
    {
        static CatalogItem DotNet(string major) => StatusRig.Catalog(new SpecItem($"dotnet-{major}", ItemKind.Toolchain)
        {
            Runtime = "dotnet", Via = ToolchainInstaller.Official, Version = major, Backend = PackageBackend.Winget,
        }) with { Native = new NativeEntry($"Microsoft.DotNet.SDK.{major}") };
        var rig = StatusRig.Build(items: [DotNet("10"), DotNet("11")], os: TargetOs.Windows);
        rig.Backend.Answers["dotnet-10"] = (ItemState.Missing, "Microsoft.DotNet.SDK.10 isn't installed.", null);
        rig.Backend.Answers["dotnet-11"] = (ItemState.Missing, "Microsoft.DotNet.SDK.11 isn't installed.", null);
        rig.Transport
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"))
            // A Windows target's paths are joined with backslashes.
            .WithFile(@"/repo\.chezmoiscripts\run_onchange_before_install-packages.ps1.tmpl", "winget configure --file configuration.dsc.yaml\n");
        await rig.Status.CheckAsync();
        var ten = Item(rig, "dotnet-10");
        var eleven = Item(rig, "dotnet-11");
        var apply = new Held();
        rig.Transport.Hold(IsApply, apply.Run);

        var fixing = rig.Status.FixGroupAsync(rig.Status.Groups.Single(g => g.Group == DisplayGroup.Missing));
        await apply.Started;

        ten.Fix!.Stage.Should().Be(FixStage.Fixing);
        eleven.Fix!.Stage.Should().Be(FixStage.Fixing, "one run of the shared script fixes both");
        rig.Status.Log.Lines.Should().Contain("── chezmoi apply: dotnet-10, dotnet-11 ──");
        apply.Print("Microsoft.DotNet.SDK.10 installed");
        ten.Fix.Output.Should().Equal("Microsoft.DotNet.SDK.10 installed");
        eleven.Fix.Output.Should().Equal("Microsoft.DotNet.SDK.10 installed");

        // 10 went in; 11's installer failed inside the configuration, which winget configure reports and goes on.
        rig.Backend.Answers["dotnet-10"] = (ItemState.Ok, "10.0.101", null);
        apply.Finish(Results.Ok());
        await fixing;

        ten.Group.Should().Be(DisplayGroup.Ok);
        ten.Fix!.Stage.Should().Be(FixStage.Fixed);
        eleven.Group.Should().Be(DisplayGroup.Missing);
        eleven.Fix.Should().Be(new FixProgress(FixStage.StillWrong, "chezmoi apply finished, but it's still missing: Microsoft.DotNet.SDK.11 isn't installed."));
        rig.Status.Message.Should().Be("chezmoi apply finished, but dotnet-11 isn't right yet.");
        rig.Transport.Calls.Count(IsApply).Should().Be(1);

        // Fixing 11 alone, then 10's own check, each changes only its own.
        var retry = new Held();
        rig.Transport.Hold(IsApply, retry.Run);
        rig.Status.Select(eleven);
        var again = rig.Status.FixSelectedAsync();
        await retry.Started;
        eleven.Fix!.Stage.Should().Be(FixStage.Fixing);
        ten.Fix!.Stage.Should().Be(FixStage.Fixed, "10 isn't part of this fix");
        rig.Backend.Answers["dotnet-11"] = (ItemState.Ok, "11.0.100", null);
        retry.Finish(Results.Ok());
        await again;
        eleven.Fix!.Stage.Should().Be(FixStage.Fixed);
        ten.Fix!.Stage.Should().Be(FixStage.Fixed);
    }
}
