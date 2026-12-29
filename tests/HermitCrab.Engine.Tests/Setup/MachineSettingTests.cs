using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class MachineSettingTests
{
    private static FakeTransport Windows() => new()
    {
        Target = new FakeTransport().Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" },
    };

    private static SpecItem Setting(Tweak tweak) =>
        new("custom-id", ItemKind.Setting) { Tweak = tweak.Id, Check = tweak.Check, Os = [TargetOs.Windows] };

    [TestMethod]
    public async Task Each_approved_choice_not_in_place_is_drifted_waiting_on_an_administrator_and_restores_an_absent_value()
    {
        MachineSetting.Library.Count(t => t.MachineSlot == SettingsHome).Should().Be(2);
        var choices = MachineSetting.Library.Where(t => t.Category == "Administrator" && t.MachineSlot != SettingsHome).ToList();
        choices.Should().HaveCount(12);
        TweakCatalog.LibraryFor(TargetOs.Windows).Select(t => t.Id).Should().OnlyHaveUniqueItems();
        TweakCatalog.LibraryFor(TargetOs.MacOS).Should().OnlyContain(t => t.MachineSlot == null);
        foreach (var choice in choices)
        {
            var target = Windows().Expect("pwsh", [], Results.Fail("not set"));
            var registry = new FakeMachineRegistry();
            var spec = Setting(choice);
            var result = (await new SettingBackend().CheckAsync([Item(spec)], Context(target))).Single();
            result.State.Should().Be(ItemState.Drifted, "a fix sets it, as for any setting");
            result.NeedsPerson.Should().Be(PersonNeeded.Administrator, "only an administrator's approval does");
            result.Summary.Should().Be(MachineSetting.NotInPlace);
            target.Calls.Single().Arguments.Last().Should().Be(choice.Check);
            var plan = await MachineSetting.PlanAsync(target, target.Target, spec, false, registry);
            plan.Command.Should().StartWith(@"reg.exe add HKLM\").And.EndWith("/f /reg:64");
            target.Files.Should().BeEmpty();
            registry.Writes.Should().Be(0);
            (await plan.Execute!()).Ok.Should().BeTrue();
            var expected = (choice.Choice is "On" or "Allowed") != (choice.MachineSlot == "windows-login-blur") ? 1 : 0;
            registry.Current.Should().Be(expected);
            choice.Check.Should().Contain(choice.Choice is "Allowed" or "Blocked" ? $", {expected})" : $"-eq {expected}");
            target.Files.Values.Single().Should().Be("absent");

            var undo = await MachineSetting.PlanAsync(target, target.Target, spec, true, registry);
            undo.Command.Should().StartWith(@"reg.exe delete HKLM\").And.Contain(" /v ");
            (await undo.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().BeNull();
            target.Files.Should().BeEmpty();
        }
    }

    private const string SettingsHome = "windows-settings-home-page";
    private const string Sid = "S-1-5-21-1004336348-1177238915-682003330-1001";
    private const string HomeKey = $@"HKU\{Sid}\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    /// <summary>The Settings Home Page is the signed-in user's own policy (HKCU's Policies key, which only an administrator
    /// can write). The elevated reg.exe may run as the administrator whose password was typed, so it names the user's hive by
    /// SID, never HKCU, and the question and outcome say it's for their account.</summary>
    [TestMethod]
    public async Task Settings_home_page_is_written_in_the_signed_in_users_own_hive_by_sid_never_hkcu()
    {
        var off = MachineSetting.Library.Single(t => t.Id == "windows-settings-home-page-off");
        var on = MachineSetting.Library.Single(t => t.Id == "windows-settings-home-page-on");
        on.DefaultChoice.Should().Be("On");
        off.Check.Should().Be(@"exit [int](-not ((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer' -ErrorAction SilentlyContinue).'SettingsPageVisibility' -eq 'hide:home'))");
        on.Check.Should().Be(@"exit [int]($null -ne (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer' -ErrorAction SilentlyContinue).'SettingsPageVisibility')",
            "Microsoft documents hide: and showonly:, not show:, so On is no value at all");
        MachineSetting.Who(Setting(off)).Should().Be("your account");

        var target = Windows();
        var registry = new FakeMachineRegistry();
        var hide = await MachineSetting.PlanAsync(target, target.Target, Setting(off), false, registry);
        hide.What.Should().Be("Settings Home Page · Off");
        hide.Command.Should().Be($"reg.exe add {HomeKey} /v SettingsPageVisibility /t REG_SZ /d hide:home /f /reg:64");
        hide.AllUsers.Should().BeFalse();
        hide.Caveat.Should().Be("Windows keeps this as a policy, which only an administrator can change, so it asks for administrator approval.");
        var done = await hide.Execute!();
        done.Should().Be(new SetupResult(null, "Settings Home Page was applied for your account."));
        registry.Current.Should().Be(1);
        target.Files.Values.Single().Should().Be("absent");

        var show = await MachineSetting.PlanAsync(target, target.Target, Setting(on), false, registry);
        show.Command.Should().Be($"reg.exe delete {HomeKey} /v SettingsPageVisibility /f /reg:64");
        var undo = await MachineSetting.PlanAsync(target, target.Target, Setting(off), true, registry);
        undo.What.Should().Be("Restore Settings Home Page · On");
        (await undo.Execute!()).Summary.Should().Be("Settings Home Page was restored for your account.");
        registry.Current.Should().BeNull();
        target.Files.Should().BeEmpty();

        (await MachineSetting.PlanAsync(target, target.Target, Setting(on), false, registry)).InPlace.Should().BeTrue();
        foreach (var sid in new string?[] { null, "S-1-5-18", @"S-1-5-21-1\..\..\HKLM" })
        {
            var unknown = await MachineSetting.PlanAsync(target, target.Target, Setting(off), false, new FakeMachineRegistry { UserSid = sid });
            unknown.What.Should().Be("Couldn't tell which account is signed in, so Settings Home Page isn't changed.");
            unknown.Execute.Should().BeNull();
        }
    }

    /// <summary>The loader skips a library entry with an administrator action's id, so a pin would mean two things: no
    /// administrator action may use an id any library setting has ever been published with (published.lock lists them all,
    /// and lines there are never taken out).</summary>
    [TestMethod]
    public void No_administrator_action_has_an_id_a_library_setting_was_ever_published_with()
    {
        var published = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "published.lock"))
            .Where(l => l.StartsWith("settings ", StringComparison.Ordinal))
            .Select(l => l.Split(' ')[1].Split('@')[0])
            .ToHashSet(StringComparer.Ordinal);
        published.Should().Contain("windows-hide-settings-home-on", "the lock lists the published settings");

        MachineSetting.Library.Select(t => t.Id).Should().NotIntersectWith(published);
        LibraryLoader.BuiltIn.Settings.Select(t => t.Id).Should().NotIntersectWith(MachineSetting.Library.Select(t => t.Id));
    }

    /// <summary>The five published settings that write a Policies key stay in the library, every version, so a spec that
    /// pins one keeps its link and its Undo; the Add screen just doesn't offer them, and Retired names each, bare or pinned.</summary>
    [TestMethod]
    public void Retired_settings_stay_in_the_library_but_the_add_screen_doesnt_offer_them()
    {
        var retired = new[] { "windows-hide-settings-home-on", "windows-hide-settings-home-off", "windows-standby-fix-on", "windows-standby-fix-off", "windows-new-outlook-on" };
        MachineSetting.RetiredScripts.Keys.Should().BeEquivalentTo(retired);
        LibraryLoader.BuiltIn.Settings.Where(t => retired.Contains(t.Id)).Select(t => t.Ref.ToString())
            .Should().BeEquivalentTo(retired.Select(id => id + "@1"));
        TweakCatalog.LibraryFor(TargetOs.Windows).Select(t => t.Id).Should().NotIntersectWith(retired);
        TweakCatalog.LibraryFor(TargetOs.Windows).Should().Contain(t => t.Id == "windows-settings-home-page-off");

        foreach (var id in retired)
        {
            var bare = new SpecItem("x", ItemKind.Setting) { Tweak = id };
            MachineSetting.Retired(bare, TargetOs.Windows).Should().NotBeNull(id);
            MachineSetting.Retired(bare with { TweakVersion = 2 }, TargetOs.Windows).Should().Be(MachineSetting.Retired(bare, TargetOs.Windows));
            MachineSetting.Retired(bare, TargetOs.MacOS).Should().BeNull();
        }

        MachineSetting.Retired(Setting(MachineSetting.Library.Single(t => t.Id == "windows-settings-home-page-off")), TargetOs.Windows).Should().BeNull();
    }

    [TestMethod]
    [DataRow("windows-widgets", @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests")]
    [DataRow("windows-clipboard-history", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowClipboardHistory")]
    [DataRow("windows-clipboard-sync", @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard")]
    public async Task Device_permissions_use_the_documented_policy_and_restore_an_explicit_value(string slot, string key, string name)
    {
        var choices = MachineSetting.Library.Where(t => t.Slot == slot).ToList();
        choices.Select(t => t.Choice).Should().BeEquivalentTo("Allowed", "Blocked");
        foreach (var choice in choices)
        {
            choice.DefaultChoice.Should().Be("Allowed");
            choice.Check.Should().Contain($@"'HKEY_LOCAL_MACHINE\{key}', '{name}'");
            choice.Set.Should().BeEmpty();
            var target = Windows();
            var desired = choice.Choice == "Allowed" ? 1 : 0;
            var registry = new FakeMachineRegistry { Current = 1 - desired };
            var plan = await MachineSetting.PlanAsync(target, target.Target, Setting(choice), false, registry);
            plan.Command.Should().Be($@"reg.exe add HKLM\{key} /v {name} /t REG_DWORD /d {desired} /f /reg:64");
            (await plan.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().Be(desired);

            var other = choices.Single(t => t != choice);
            var undo = await MachineSetting.PlanAsync(target, target.Target, Setting(other), true, registry);
            undo.What.Should().Be($"Restore {other.Title}");
            (await undo.Execute!()).Ok.Should().BeTrue();
            registry.Current.Should().Be(1 - desired);
            target.Files.Should().BeEmpty();
        }
    }

    [TestMethod]
    public async Task Declining_a_write_keeps_the_previous_value_and_undo_can_retry()
    {
        var target = Windows();
        var spec = Setting(MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on"));
        var registry = new FakeMachineRegistry { Current = 0, Declined = true };
        Task<MachineSettingPlan> Plan(bool undo) => MachineSetting.PlanAsync(target, target.Target, spec, undo, registry);

        (await (await Plan(false)).Execute!()).Ok.Should().BeFalse();
        target.Files.Should().BeEmpty();
        (await Plan(true)).Execute.Should().BeNull();
        registry.Declined = false;
        (await (await Plan(false)).Execute!()).Ok.Should().BeTrue();
        registry.Declined = true;
        (await (await Plan(true)).Execute!()).Ok.Should().BeFalse();
        target.Files.Values.Single().Should().Be("0");
        registry.Declined = false;
        (await (await Plan(true)).Execute!()).Ok.Should().BeTrue();
        registry.Current.Should().Be(0);
        target.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Only_an_unchanged_builtin_on_a_local_desktop_can_request_elevation()
    {
        var target = Windows();
        var registry = new FakeMachineRegistry();
        var spec = Setting(MachineSetting.Library.First());
        foreach (var other in new[] { spec with { Check = "other" }, spec with { Tweak = null }, spec with { Apply = "other" },
            spec with { SetupLaunch = "other" }, spec with { SetupWait = true }, spec with { Stage = 20 } })
        {
            (await MachineSetting.PlanAsync(target, target.Target, other, false, registry)).Execute.Should().BeNull();
        }

        foreach (var session in new[] { SessionKind.Headless, SessionKind.Ssh })
        {
            (await MachineSetting.PlanAsync(target, target.Target with { Session = session }, spec, false, registry)).Execute.Should().BeNull();
        }

        var stale = await MachineSetting.PlanAsync(target, target.Target, spec, false, registry);
        registry.Current = 1;
        (await stale.Execute!()).Ok.Should().BeFalse();
        registry.Writes.Should().Be(0);
        target.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Unsupported_registry_types_are_refused_before_confirmation_and_if_the_type_changes_afterwards()
    {
        var target = Windows();
        var registry = new FakeMachineRegistry { Current = IMachineRegistry.UnsupportedType };
        var spec = Setting(MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on"));
        Task<MachineSettingPlan> Plan() => MachineSetting.PlanAsync(target, target.Target, spec, false, registry);

        var blocked = await Plan();
        blocked.What.Should().Be("Unexpected value for Long paths. Nothing changed.");
        blocked.Execute.Should().BeNull();

        registry.Current = 0;
        var approved = await Plan();
        registry.Current = IMachineRegistry.UnsupportedType;
        (await approved.Execute!()).Ok.Should().BeFalse();
        registry.Writes.Should().Be(0);
        target.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_bad_snapshot_or_unexpected_dword_blocks_both_directions()
    {
        var target = Windows();
        var spec = Setting(MachineSetting.Library.First());
        var registry = new FakeMachineRegistry { Current = 42 };
        Task<MachineSettingPlan> Plan(bool undo) => MachineSetting.PlanAsync(target, target.Target, spec, undo, registry);
        (await Plan(false)).Execute.Should().BeNull();
        registry.Current = null;
        (await (await Plan(false)).Execute!()).Ok.Should().BeTrue();
        target.WithFile(target.Files.Keys.Single(), "unexpected");
        (await Plan(true)).Execute.Should().BeNull();
        (await Plan(false)).Execute.Should().BeNull();
        registry.Writes.Should().Be(1);
    }

    private const string WidgetsByHand = "Windows doesn't let apps change this one. Set it yourself: Edit group policy › Computer "
        + "Configuration › Administrative Templates › Windows Components › Widgets › Allow widgets: {0}. Then press r.";

    /// <summary>Current Windows 11 refuses apps AllowNewsAndInterests even elevated: reg.exe, approved, exits non-zero. The
    /// item is told the policy to set by hand, for either choice, and nothing is left saved as if it had been set.</summary>
    [TestMethod]
    [DataRow("windows-widgets-blocked", 1, "Disabled")]
    [DataRow("windows-widgets-allowed", 0, "Enabled")]
    public async Task Widgets_refused_even_as_an_administrator_names_the_group_policy_to_set(string id, int before, string policy)
    {
        var target = Windows();
        var registry = new FakeMachineRegistry { Current = before, Exit = 1 };
        var plan = await MachineSetting.PlanAsync(target, target.Target, Setting(MachineSetting.Library.Single(t => t.Id == id)), false, registry);

        var result = await plan.Execute!();

        result.Problem.Should().Be(string.Format(WidgetsByHand, policy));
        registry.Writes.Should().Be(1, "the write is still tried: it works where Windows allows it");
        registry.Current.Should().Be(before);
        target.Files.Should().BeEmpty("a value saved for undo goes again when nothing changed");

        registry.Exit = 0;
        registry.Keeps = false;
        (await plan.Execute!()).Problem.Should().Be(string.Format(WidgetsByHand, policy), "a value Windows didn't keep is the same refusal");
    }

    /// <summary>The other administrator settings have no policy to name: they say Windows refused, with reg.exe's exit code,
    /// or that the value wasn't kept, and that Group Policy or device management may still set it.</summary>
    [TestMethod]
    public async Task Another_setting_refused_or_not_kept_says_so_with_the_exit_code()
    {
        var target = Windows();
        var registry = new FakeMachineRegistry { Current = 0, Exit = 5 };
        var plan = await MachineSetting.PlanAsync(target, target.Target, Setting(MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on")), false, registry);

        (await plan.Execute!()).Problem.Should().Be("Windows refused the change even as an administrator: reg.exe exited 5. "
            + "Group Policy or device management may still be able to set it.");

        registry.Exit = 0;
        registry.Keeps = false;
        (await plan.Execute!()).Problem.Should().Be("reg.exe finished, but Windows didn't keep the value. Group Policy or device management may be setting it.");
        registry.Current.Should().Be(0);
        target.Files.Should().BeEmpty();

        registry.Declined = true;
        (await plan.Execute!()).Problem.Should().Be("Windows approval was refused. Nothing changed.");
    }

    [TestMethod]
    public async Task A_value_already_in_place_is_a_plan_with_nothing_to_run()
    {
        var target = Windows();
        var plan = await MachineSetting.PlanAsync(target, target.Target, Setting(MachineSetting.Library.Single(t => t.Id == "windows-widgets-blocked")), false,
            new FakeMachineRegistry { Current = 0 });

        plan.What.Should().Be("Widgets is already in that state.");
        plan.InPlace.Should().BeTrue();
        plan.Execute.Should().BeNull();
    }
}
