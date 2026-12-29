using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// A built-in administrator setting on a Windows desktop, through <c>f</c>: the same question the Enter menu's apply
/// opens, then Windows' approval and reg.exe (a fake registry), then a check, each shown on the item. Its check is the
/// real one, run through the fake transport against the fake registry, so a value Windows kept checks ok and one it
/// refused stays drifted. Whatever happens, the item is checked again, and how it went stays on it until its next check.
/// </summary>
[TestClass]
public sealed class AdministratorFixTests
{
    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);

    private sealed record Rig(ShellViewModel Shell, StatusViewModel Status, FakeTransport Transport, FakeMachineRegistry Registry)
    {
        public ItemViewModel Item(string id = "widgets") => Status.Find(id)!;

        public int Checks(string id = "widgets") =>
            Transport.Calls.Count(c => c.Arguments.LastOrDefault() == Item(id).Item.Item.Check);

        public async Task Press(params KeyPress[] keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }
    }

    private static Tweak Choice(string id) => TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == id);

    // The registry value a choice sets: 1 for On and Allowed, except the sign-in blur, whose flag is the other way round,
    // and the Settings Home Page, whose Off is its one string (read as 1) and On no value at all.
    private static int? ValueOf(Tweak choice) => choice.MachineSlot == "windows-settings-home-page" ? (choice.Choice == "Off" ? 1 : null)
        : (choice.Choice is "On" or "Allowed") != (choice.MachineSlot == "windows-login-blur") ? 1 : 0;

    /// <param name="settings">Item id and library choice, each over the one fake registry value.</param>
    private static async Task<Rig> Build(int? current, SessionKind session = SessionKind.Desktop, params (string Id, string Tweak)[] settings)
    {
        if (settings.Length == 0)
        {
            settings = [("widgets", "windows-widgets-blocked")];
        }

        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, Session = session, HomeDirectory = @"C:\Users\tester" };
        var registry = new FakeMachineRegistry { Current = current };
        var items = new List<CatalogItem>();
        foreach (var (id, tweak) in settings)
        {
            var choice = Choice(tweak);
            items.Add(StatusRig.Catalog(new SpecItem(id, ItemKind.Setting) { Tweak = choice.Id, Check = choice.Check }));
            transport.Hold(c => c.Arguments.LastOrDefault() == choice.Check,
                _ => Task.FromResult(registry.Current == ValueOf(choice) ? Results.Ok() : Results.Fail("")));
        }

        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState(transport.Target.Hostname));
        var workspace = new Workspace(context, items, [], checker: new Checker([new SettingBackend()]));
        var status = new StatusViewModel(workspace, ImmediateDispatcher.Instance, new StatusRig.ManualClock(StatusRig.Noon));
        var shell = new ShellViewModel(status, () => { })
        {
            PlanMachineSetting = (item, undo) => MachineSetting.PlanAsync(transport, transport.Target, item, undo, registry),
        };
        await status.CheckAsync();
        status.Select(status.Find(settings[0].Id)!);
        return new Rig(shell, status, transport, registry);
    }

    private const string WidgetsByHand = "Windows doesn't let apps change this one. Set it yourself: Edit group policy › Computer "
        + "Configuration › Administrative Templates › Windows Components › Widgets › Allow widgets: {0}. Then press r.";

    [TestMethod]
    public async Task Not_in_place_it_is_drifted_waiting_on_an_administrator_and_its_fix_line_says_what_f_does()
    {
        var rig = await Build(current: 1);

        rig.Item().Result!.State.Should().Be(ItemState.Drifted);
        rig.Item().Result!.NeedsPerson.Should().Be(PersonNeeded.Administrator);
        rig.Item().Summary.Should().Be(MachineSetting.NotInPlace);
        rig.Item().IsFixable.Should().BeTrue();
        await rig.Status.Detail.ShowAsync(rig.Item());
        rig.Status.Detail.FixPath.Should().Be("f asks Windows for administrator approval, then reg.exe sets it for all users.");
    }

    [TestMethod]
    public async Task The_enter_menu_lists_it_as_the_fix_with_f_and_keeps_a_and_undo()
    {
        var rig = await Build(current: 1);

        await rig.Press(Enter);

        var menu = rig.Shell.Menu!;
        menu.Actions.Select(a => (a.Key, a.Label)).Should().Contain(("f", "Fix · apply as administrator…")).And.Contain(("u", "Undo as administrator…"));
        menu.For('a').Should().BeSameAs(menu.For('f'), "a still applies it");
    }

    [TestMethod]
    public async Task F_asks_the_same_question_and_after_its_yes_the_row_shows_the_fix_then_its_outcome()
    {
        var rig = await Build(current: 1);

        await rig.Press(KeyPress.Of('f'));
        rig.Shell.Question!.Title.Should().Be("Apply for all users?");
        rig.Shell.Question.Commands.Should().Equal(@"reg.exe add HKLM\SOFTWARE\Policies\Microsoft\Dsh /v AllowNewsAndInterests /t REG_DWORD /d 0 /f /reg:64");
        rig.Shell.Question.Footer.Should().Be("Windows may refuse apps this one even with approval; if so, the item says which Group Policy to set. This affects all users.");
        await rig.Press(Enter);
        rig.Registry.Writes.Should().Be(0, "no is the default");

        var prompt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Registry.Prompt = () => prompt.Task;
        await rig.Press(KeyPress.Of('f'));
        var yes = rig.Shell.HandleKeyAsync(KeyPress.Of('y'));
        rig.Item().IsBusy.Should().BeTrue("the row spins while Windows asks");
        rig.Item().Fix!.Text.Should().Be("Asking Windows for administrator approval; then reg.exe sets it for all users.");
        rig.Status.Message.Should().Be("Fixing widgets: Windows asks for administrator approval.");

        prompt.SetResult();
        await yes;

        rig.Item().IsBusy.Should().BeFalse();
        rig.Item().Result!.State.Should().Be(ItemState.Ok);
        rig.Item().Fix!.Stage.Should().Be(FixStage.Fixed);
        rig.Item().Fix!.Text.Should().StartWith("Fixed: reg.exe finished in");
        rig.Status.Message.Should().Be("Fixed widgets.");
    }

    /// <summary>The Settings Home Page is the signed-in user's own policy: the question, its footer, the fix line and the
    /// row's progress say it's for their account, and reg.exe names their hive by SID, never HKCU.</summary>
    [TestMethod]
    public async Task Settings_home_page_asks_for_your_account_and_writes_your_hive_by_sid()
    {
        var rig = await Build(null, SessionKind.Desktop, ("settings-home", "windows-settings-home-page-off"));
        var item = rig.Item("settings-home");
        item.Result!.NeedsPerson.Should().Be(PersonNeeded.Administrator);
        await rig.Status.Detail.ShowAsync(item);
        rig.Status.Detail.FixPath.Should().Be("f asks Windows for administrator approval, then reg.exe sets it for your account.");

        await rig.Press(KeyPress.Of('f'));
        rig.Shell.Question!.Title.Should().Be("Apply for your account?");
        rig.Shell.Question.Commands.Should().Equal(@"reg.exe add HKU\S-1-5-21-1004336348-1177238915-682003330-1001\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer /v SettingsPageVisibility /t REG_SZ /d hide:home /f /reg:64");
        rig.Shell.Question.Footer.Should().Be("Windows keeps this as a policy, which only an administrator can change, so it asks for administrator approval. This affects only your account.");

        var prompt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Registry.Prompt = () => prompt.Task;
        var yes = rig.Shell.HandleKeyAsync(KeyPress.Of('y'));
        rig.Item("settings-home").Fix!.Text.Should().Be("Asking Windows for administrator approval; then reg.exe sets it for your account.");
        prompt.SetResult();
        await yes;

        rig.Item("settings-home").Result!.State.Should().Be(ItemState.Ok);
        rig.Registry.Current.Should().Be(1);
    }

    /// <summary>f again while Windows' approval is open (or the fix is being checked) asks nothing more.</summary>
    [TestMethod]
    public async Task F_again_while_its_fix_runs_asks_no_second_question()
    {
        var rig = await Build(current: 1);
        var prompt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Registry.Prompt = () => prompt.Task;
        await rig.Press(KeyPress.Of('f'));
        var yes = rig.Shell.HandleKeyAsync(KeyPress.Of('y'));

        await rig.Press(KeyPress.Of('f'));

        rig.Shell.Question.Should().BeNull("no second approval question");
        rig.Status.Message.Should().Be("widgets is already being fixed.");
        prompt.SetResult();
        await yes;
        rig.Registry.Writes.Should().Be(1);
        rig.Item().Fix!.Stage.Should().Be(FixStage.Fixed);
    }

    /// <summary>The owner's Windows 11 PC: approved, reg.exe exits 1 for AllowNewsAndInterests. The item stays drifted with
    /// the policy to set by hand, and once that's done, r finds it set.</summary>
    [TestMethod]
    [DataRow("windows-widgets-blocked", 1, "Disabled")]
    [DataRow("windows-widgets-allowed", 0, "Enabled")]
    public async Task Widgets_refused_even_as_an_administrator_stays_drifted_with_the_policy_until_r_finds_it_set(string tweak, int before, string policy)
    {
        var rig = await Build(before, SessionKind.Desktop, ("widgets", tweak));
        rig.Registry.Exit = 1;

        await rig.Press(KeyPress.Of('f'), KeyPress.Of('y'));

        var byHand = string.Format(WidgetsByHand, policy);
        rig.Checks().Should().Be(2, "checked again after the refusal");
        rig.Item().Result!.State.Should().Be(ItemState.Drifted, "nothing looks applied");
        rig.Item().IsBusy.Should().BeFalse();
        rig.Item().Fix!.Stage.Should().Be(FixStage.Failed);
        rig.Item().Fix!.Text.Should().Be(byHand);
        rig.Status.Message.Should().Be(byHand);

        rig.Registry.Current = ValueOf(Choice(tweak));   // set by hand in Group Policy
        await rig.Press(KeyPress.Of('r'));

        rig.Item().Result!.State.Should().Be(ItemState.Ok);
        rig.Item().Fix.Should().BeNull("the message goes with the item's next check");
    }

    [TestMethod]
    public async Task Another_setting_refused_says_Windows_refused_it_even_as_an_administrator_with_the_exit_code()
    {
        var rig = await Build(0, SessionKind.Desktop, ("long-paths", "windows-long-paths-on"));
        rig.Registry.Exit = 5;

        await rig.Press(KeyPress.Of('f'), KeyPress.Of('y'));

        rig.Checks("long-paths").Should().Be(2);
        rig.Item("long-paths").Fix!.Text.Should().Be("Windows refused the change even as an administrator: reg.exe exited 5. "
            + "Group Policy or device management may still be able to set it.");
        rig.Item("long-paths").Result!.State.Should().Be(ItemState.Drifted);
    }

    [TestMethod]
    public async Task A_value_Windows_didnt_keep_is_checked_again_and_says_so()
    {
        var rig = await Build(0, SessionKind.Desktop, ("long-paths", "windows-long-paths-on"));
        rig.Registry.Keeps = false;

        await rig.Press(KeyPress.Of('f'), KeyPress.Of('y'));

        rig.Checks("long-paths").Should().Be(2);
        rig.Item("long-paths").Fix!.Text.Should().Be("reg.exe finished, but Windows didn't keep the value. Group Policy or device management may be setting it.");
        rig.Item("long-paths").Result!.State.Should().Be(ItemState.Drifted);
    }

    [TestMethod]
    public async Task A_refused_approval_is_checked_again_and_kept_on_the_item()
    {
        var rig = await Build(current: 1);
        rig.Registry.Declined = true;

        await rig.Press(KeyPress.Of('f'), KeyPress.Of('y'));

        rig.Checks().Should().Be(2);
        rig.Item().Fix!.Stage.Should().Be(FixStage.Failed);
        rig.Item().Fix!.Text.Should().Be("Windows approval was refused. Nothing changed.");
        rig.Item().IsBusy.Should().BeFalse();
    }

    /// <summary>The row was out of date (set outside HermitCrab since its check): f has nothing to run, so it checks it again
    /// rather than leave the row stale however often it's pressed.</summary>
    [TestMethod]
    public async Task Already_in_that_state_checks_the_stale_row_again()
    {
        var rig = await Build(current: 1);
        rig.Registry.Current = 0;

        await rig.Press(KeyPress.Of('f'));

        rig.Shell.Question.Should().BeNull("nothing to approve");
        rig.Registry.Writes.Should().Be(0);
        rig.Checks().Should().Be(2);
        rig.Item().Result!.State.Should().Be(ItemState.Ok);
        rig.Item().Fix!.Stage.Should().Be(FixStage.Fixed);
        rig.Item().Fix!.Text.Should().Be("It checks ok: Widgets is already in that state, so nothing ran.");
        rig.Status.Message.Should().Be("widgets checks ok: nothing needed to change.");
    }

    [TestMethod]
    public async Task A_setting_changed_since_the_question_opened_is_checked_again()
    {
        var rig = await Build(current: 1);
        await rig.Press(KeyPress.Of('f'));
        rig.Registry.Current = 0;   // changed while the question was open

        await rig.Press(KeyPress.Of('y'));

        rig.Registry.Writes.Should().Be(0);
        rig.Checks().Should().Be(2);
        rig.Item().Result!.State.Should().Be(ItemState.Ok, "the check says where it stands");
        rig.Item().Fix!.Text.Should().Be("It checks ok now. The setting changed. Review it again.");
    }

    [TestMethod]
    public async Task An_exception_from_the_change_is_checked_again_and_said_on_the_item()
    {
        var rig = await Build(current: 1);
        rig.Registry.Prompt = () => throw new InvalidOperationException("The handle is invalid.");

        await rig.Press(KeyPress.Of('f'), KeyPress.Of('y'));

        rig.Checks().Should().Be(2);
        rig.Item().IsBusy.Should().BeFalse();
        rig.Item().Fix!.Stage.Should().Be(FixStage.Failed);
        rig.Item().Fix!.Text.Should().Be("reg.exe didn't finish: The handle is invalid.");
    }

    /// <summary>A check of the whole machine still running when the fix's own check ends: its older answer (drifted, read
    /// before reg.exe ran) lands last, and must not put the row back.</summary>
    [TestMethod]
    public async Task An_older_check_landing_after_the_fixs_check_doesnt_put_the_old_answer_back()
    {
        var rig = await Build(current: 1);
        var late = new TaskCompletionSource<CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var check = rig.Item().Item.Item.Check;
        rig.Transport.Hold(c => c.Arguments.LastOrDefault() == check && !answered.Task.IsCompleted, _ =>
        {
            answered.TrySetResult();
            return late.Task;
        });
        var whole = rig.Status.CheckAsync();
        await answered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await rig.Press(KeyPress.Of('f'), KeyPress.Of('y'));
        rig.Item().Result!.State.Should().Be(ItemState.Ok);

        late.SetResult(Results.Fail(""));   // what the registry held when that check read it
        await whole;

        rig.Item().Result!.State.Should().Be(ItemState.Ok, "the fix's check is the newer answer");
        rig.Item().Fix!.Stage.Should().Be(FixStage.Fixed);
        rig.Item().IsBusy.Should().BeFalse();
    }

    /// <summary>Riley's case: r while the fix's own check runs. That check's answer is dropped as the older one, so the fix
    /// ends judged from the answer before it ("still drifted"); r's answer, landing after, must not leave that standing
    /// beside an ok row.</summary>
    [TestMethod]
    public async Task A_check_started_during_the_fixs_check_replaces_an_outcome_judged_from_the_old_answer()
    {
        var rig = await Build(current: 1);
        var check = rig.Item().Item.Item.Check;
        var fixCheck = new TaskCompletionSource<CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rCheck = new TaskCompletionSource<CliResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixCheckStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        rig.Transport.Hold(c => c.Arguments.LastOrDefault() == check && ++calls <= 2, _ =>
        {
            if (calls == 1)
            {
                fixCheckStarted.TrySetResult();
                return fixCheck.Task;
            }

            return rCheck.Task;
        });
        await rig.Press(KeyPress.Of('f'));
        var yes = rig.Shell.HandleKeyAsync(KeyPress.Of('y'));
        await fixCheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var r = rig.Status.CheckAsync([rig.Item()]);

        fixCheck.SetResult(Results.Ok());   // the older check: dropped
        await yes;
        rCheck.SetResult(Results.Ok());
        await r;

        rig.Item().Result!.State.Should().Be(ItemState.Ok);
        rig.Item().Fix.Should().BeNull("the newer check's answer replaces how the fix was judged");
        rig.Item().IsBusy.Should().BeFalse();
    }

    [TestMethod]
    public async Task Over_SSH_f_says_on_the_item_to_open_HermitCrab_on_the_Windows_desktop()
    {
        var rig = await Build(1, SessionKind.Ssh);

        await rig.Press(KeyPress.Of('f'));

        rig.Shell.Question.Should().BeNull();
        rig.Registry.Writes.Should().Be(0);
        rig.Item().Fix!.Stage.Should().Be(FixStage.CantFix);
        rig.Item().Fix!.Text.Should().Be("Open HermitCrab on this PC's Windows desktop: only there can it ask Windows for administrator approval.");
        rig.Status.Message.Should().Be(rig.Item().Fix!.Text);
    }

    /// <summary>F, Fix all and <c>:fix</c> never set one: each is left out, says so on itself, and the message line says to
    /// press f on each.</summary>
    [TestMethod]
    public async Task F_and_Fix_all_leave_administrator_settings_out_and_say_to_press_f_on_each()
    {
        var rig = await Build(1, SessionKind.Desktop, ("widgets", "windows-widgets-blocked"), ("long-paths", "windows-long-paths-off"));
        rig.Item("widgets").Result!.State.Should().Be(ItemState.Drifted);
        rig.Item("long-paths").Result!.State.Should().Be(ItemState.Drifted, "both choices want 0, and the registry holds 1");

        await rig.Status.FixGroupAsync();
        rig.Status.Message.Should().Be("2 settings need administrator approval: press f on each one.", "left out before any planning");

        await rig.Status.FixAllAsync();
        rig.Status.PendingFix.Should().BeNull("nothing it may fix is left to ask about");
        rig.Status.Message.Should().Be("2 settings need administrator approval: press f on each one.");

        foreach (var id in new[] { "widgets", "long-paths" })
        {
            rig.Item(id).Fix!.Stage.Should().Be(FixStage.CantFix);
            rig.Item(id).Fix!.Text.Should().Be($"Can't fix: {MachineSetting.OnlyItsOwnYes}");
        }

        rig.Registry.Writes.Should().Be(0);
        rig.Shell.Question.Should().BeNull();
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Adding_one_says_to_press_f_on_it()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        var workspace = new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("winbox")), [], []);
        var choice = Choice("windows-widgets-blocked");

        var added = await new RepoActions(workspace).AddItemAsync(ItemKind.Setting, "widgets", null, choice.Check, tweak: choice.Id);

        added.Summary.Should().Be("Added widgets. Press f on it to set it; Windows asks for administrator approval.");
    }
}
