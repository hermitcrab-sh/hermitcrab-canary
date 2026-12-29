using HermitCrab.Engine;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WindowsSettingsPickerTests
{
    private const string Spec = @"/repo\hermitcrab.yaml";

    private static StatusRig.Rig Target(string? profile = null)
    {
        var rig = StatusRig.Build(items: [], os: TargetOs.Windows, profile: profile);
        rig.Transport.WithChezmoiProfiles(profile).Expect("pwsh", [], Results.Ok("windows-task-view-off\nwindows-widgets\nwindows-taskbar-search-icon-and-label\n"));
        return rig;
    }

    private static WindowsSettingsPicker Open(Workspace workspace, params string[] ids)
    {
        var actions = new RepoActions(workspace);
        var form = ids.Length == 0 ? new AddItemViewModel(actions, _ => { })
            : new AddItemViewModel(actions, _ => { }) { Preset = new WindowsPreset(ids, ["Restore point"], "test") };
        form.Browse();
        return form.WindowsPicker!;
    }

    private static async Task<Workspace> Reload(FakeTransport target)
    {
        var loaded = await Workspace.LoadAsync(target, "/repo");
        loaded.Workspace.Should().NotBeNull();
        return loaded.Workspace!;
    }

    [TestMethod]
    public void Groups_by_slot_with_all_choices_and_searches_synonyms_and_categories()
    {
        var rig = Target();
        var picker = Open(rig.Workspace);
        picker.Rows.Should().HaveCount(TweakCatalog.LibraryFor(TargetOs.Windows).DistinctBy(t => t.Slot).Count());
        picker.Rows.Select(r => r.Category).Distinct().Should().BeEquivalentTo(picker.Sections.Skip(3));
        picker.Query = "taskbar search";
        var row = picker.Rows.Single(r => r.Candidate.Slot == "windows-taskbar-search");
        row.Choices.Select(c => c.Choice).Should().BeEquivalentTo("Hidden", "Icon only", "Icon and label", "Search box");
        row.Current.Should().Be("Icon and label");
        picker.Query = "ADS";
        picker.Rows.Should().Contain(r => r.Candidate.Slot == "windows-advertising-id");
        picker.Query = "spyware";
        picker.Rows.Should().Contain(r => r.Candidate.Slot == "windows-diagnostic-data");
        picker.Query = "Bing";
        picker.Rows.Should().Contain(r => r.Candidate.Slot == "windows-search-suggestions");
        picker.Section = "File Explorer";
        picker.Rows.Should().BeEmpty();
        picker.Query = "";
        picker.Rows.Should().NotBeEmpty().And.OnlyContain(r => r.Category == "File Explorer");
        rig.Transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Entire_preset_round_trips_as_individual_profile_pins_with_no_apply_or_cleanup()
    {
        var rig = Target("work");
        var picker = Open(rig.Workspace);
        var probes = rig.Transport.Calls.Count;
        picker.Preview();
        picker.ShowsNotes.Should().BeTrue();
        picker.Attribution.Should().Contain("Raphire/Win11Debloat");
        foreach (var note in WindowsRecommendations.Notes)
        {
            picker.Notes.Should().Contain(note);
        }

        picker.Customize();
        picker.Error.Should().BeNull();
        picker.Count.Should().Be(WindowsRecommendations.TweakIds.Count);
        picker.Rows.Single(r => r.Candidate.Id == "windows-copilot-user-off").Requirement.Should().Be("Administrator approval · your account");
        picker.Rows.Single(r => r.Candidate.Id == "windows-copilot-device-off").Requirement.Should().Be("Administrator approval · all users");
        picker.Rows.Single(r => r.Candidate.Id == "windows-copilot-off").Requirement.Should().Be("Current user");
        picker.Rows.Select(r => r.Candidate.Id).Should().BeEquivalentTo(WindowsRecommendations.TweakIds);
        picker.Rows.Select(r => r.Candidate.Slot).Should().OnlyHaveUniqueItems();
        picker.Rows.Single(r => r.Candidate.Slot == "windows-widgets").Current.Should().Be("Not configured");
        picker.Rows.Where(r => r.Candidate.Id.Contains("recall")).Select(r => r.Candidate.Id).Should().Equal("windows-recall-pin-hidden");
        await picker.ConfirmAsync();
        picker.Review();
        rig.Transport.Files.Should().BeEmpty();
        await picker.ConfirmAsync();
        picker.Error.Should().BeNull();
        rig.Transport.Calls.Should().HaveCount(probes);
        var workspace = await Reload(rig.Transport);
        var settings = new RepoActions(workspace).WindowsSettings;
        settings.Select(i => i.Tweak).Should().BeEquivalentTo(WindowsRecommendations.TweakIds);
        foreach (var item in settings)
        {
            item.Profiles.Should().Equal("work");
            item.Os.Should().Equal(TargetOs.Windows);
            var pin = TweakCatalog.ForSetting(item, TargetOs.Windows)!;
            pin.Should().NotBeNull();
            rig.Transport.Files[Spec].Should().Contain(pin.Ref.ToString());
            if (pin.MachineSlot is not null)
            {
                MachineSetting.Matches(item, TargetOs.Windows).Should().BeTrue();
                item.Apply.Should().BeNull();
            }
            else
            {
                var script = rig.Transport.Files[@"/repo\" + item.Apply!.Replace('/', '\\')];
                script.Should().Contain("index . \"profile\"").And.Contain("\"work\"").And.Contain("HermitCrab\\undo").And.Contain(pin.Set.Trim());
            }
        }

        var again = Open(workspace);
        again.Section = "Configured";
        again.Rows.Should().HaveCount(settings.Count);
        again.Preview();
        again.Customize();
        again.Count.Should().Be(0);
    }

    [TestMethod]
    public void A_setting_only_a_person_can_change_says_so_and_its_form_has_no_commands_to_edit()
    {
        var actions = new RepoActions(Target().Workspace);
        var form = new AddItemViewModel(actions, _ => { });
        form.Browse();
        form.Query = "copilot key right control";
        var row = form.WindowsPicker!.Rows.Single();

        (row.Name, row.Category, row.Candidate.Choice).Should().Be(("Copilot key", "Input & accessibility", "Right control"));
        row.Requirement.Should().Be("Current user · you choose it in Settings");
        row.Facts.Should().Contain("Windows 11 default Copilot");
        form.WindowsPicker.Single();
        (form.ShowsMachineSetting, form.ShowsEditableSetting, form.Set).Should().Be((true, false, ""));
        form.MachineText.Should().Contain("Windows lets only you change this").And.EndWith("choose Right control.").And.NotContain("administrator");
    }

    [TestMethod]
    [DataRow("missing-id")]
    [DataRow("windows-task-view-off")]
    [DataRow("windows-task-view-on")]
    public async Task Missing_or_conflicting_preset_never_saves_a_subset(string other)
    {
        var rig = Target();
        var picker = Open(rig.Workspace, "windows-task-view-on", other);
        picker.Preview();
        picker.Customize();
        picker.Review();
        await picker.ConfirmAsync();
        picker.Error.Should().Contain(other);
        picker.CanCustomize.Should().BeFalse();
        rig.Transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Keeps_conflicts_until_explicitly_checked_and_saves_only_reviewed_slots_even_after_filtering()
    {
        var rig = Target();
        var first = Open(rig.Workspace);
        first.Query = "task view shown";
        first.Selected!.IsChecked = true;
        first.Review();
        await first.ConfirmAsync();
        first.Error.Should().BeNull();
        var workspace = await Reload(rig.Transport);
        var picker = Open(workspace, "windows-task-view-off", "windows-widgets-blocked", "windows-file-extensions-shown");
        picker.Section = "Needs attention";
        picker.Rows.Should().ContainSingle().Which.Desired.Should().Be("Shown");
        picker.Preview();
        picker.Customize();
        var conflict = picker.Rows.Single(r => r.IsConflict);
        conflict.Status.Should().Be("Keep");
        conflict.Comparison.Should().Contain("Shown").And.Contain("Recommended  Hidden");
        conflict.IsChecked.Should().BeFalse();
        picker.Rows.Single(r => r.Candidate.Slot == "windows-widgets").IsChecked = false;
        picker.Query = "task view";
        picker.Review();
        picker.Rows.Should().ContainSingle().Which.Candidate.Id.Should().Be("windows-file-extensions-shown");
        picker.Back();
        conflict.IsChecked = true;
        picker.Review();
        picker.Rows.Should().HaveCount(2);
        conflict.IsChecked = false;
        conflict.IsChecked.Should().BeTrue("review is read-only");
        await picker.ConfirmAsync();
        picker.Error.Should().BeNull();
        var items = new RepoActions(await Reload(rig.Transport)).WindowsSettings;
        items.Select(i => i.Tweak).Should().BeEquivalentTo("windows-task-view-off", "windows-file-extensions-shown");
        items.Single(i => i.Tweak == "windows-task-view-off").Id.Should().Be("windows-task-view-on");
        var reopened = Open(await Reload(rig.Transport));
        reopened.Section = "Needs attention";
        reopened.Rows.Should().NotContain(r => r.Candidate.Slot == "windows-task-view");
    }

    [TestMethod]
    public async Task Failed_spec_write_restores_replaced_scripts_and_removes_new_ones()
    {
        var rig = Target();
        var initial = Open(rig.Workspace, "windows-task-view-on");
        initial.Preview();
        initial.Customize();
        initial.Review();
        await initial.ConfirmAsync();
        var original = rig.Transport.Files;
        var picker = Open(await Reload(rig.Transport), "windows-task-view-off", "windows-file-extensions-shown");
        picker.Preview();
        picker.Customize();
        picker.Rows.Single(r => r.IsConflict).IsChecked = true;
        picker.Review();
        rig.Transport.FailWrite = path => path == Spec;
        await picker.ConfirmAsync();
        picker.Error.Should().Contain("Couldn't save");
        rig.Transport.Files.Should().BeEquivalentTo(original);
    }

    [TestMethod]
    public async Task Custom_scripts_tampered_checks_and_stale_specs_are_never_overwritten()
    {
        var rig = Target();
        var picker = Open(rig.Workspace, "windows-task-view-on");
        picker.Preview();
        picker.Customize();
        picker.Review();
        await picker.ConfirmAsync();
        var script = rig.Transport.Files.Keys.Single(f => f.EndsWith(".tmpl", StringComparison.Ordinal));
        rig.Transport.WithFile(script, "my private edits");
        var workspace = await Reload(rig.Transport);
        var actions = new RepoActions(workspace);
        var opposite = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == "windows-task-view-off");
        var change = new WindowsChoice(opposite.Ref, opposite.Title);
        var original = rig.Transport.Files;
        (await actions.SaveWindowsSettingsAsync([change])).Ok.Should().BeFalse();
        rig.Transport.Files.Should().BeEquivalentTo(original);
        var tampered = "items:\n  - id: windows-task-view-on\n    kind: setting\n    os: windows\n    check: custom\n    tweak: windows-task-view-on@1\n";
        rig.Transport.WithFile(Spec, tampered);
        (await actions.SaveWindowsSettingsAsync([change])).Problem.Should().Contain("changed on disk");
        var changed = Open(await Reload(rig.Transport));
        changed.Section = "Configured";
        changed.Rows.Should().ContainSingle().Which.Locked.Should().BeTrue();
        changed.Selected!.IsChecked = true;
        changed.Count.Should().Be(0);
        rig.Transport.Files[Spec].Should().Be(tampered);
    }

    private static Workspace ForProfile(StatusRig.Rig rig, string? profile)
    {
        var items = rig.Transport.Files.TryGetValue(Spec, out var yaml)
            ? SpecLoader.Parse(yaml).Spec!.Items.Select(i => StatusRig.Catalog(i)).ToList() : [];
        return new Workspace(rig.Workspace.Context with { Profile = profile }, items, []) { RepoProfiles = ["work", "home"] };
    }

    private static WindowsChoice Choice(string id)
    {
        var tweak = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == id);
        return new WindowsChoice(tweak.Ref, tweak.Title);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("    profiles: [work, home]\n")]
    public async Task Shared_items_stay_locked_and_the_ordinary_editor_discloses_scope(string profiles)
    {
        var rig = Target();
        var shared = new RepoActions(rig.Workspace);
        (await shared.SaveWindowsSettingsAsync([Choice("windows-widgets-allowed")])).Ok.Should().BeTrue();
        rig.Transport.WithFile(Spec, rig.Transport.Files[Spec] + profiles);
        var original = rig.Transport.Files;
        var work = ForProfile(rig, "work");
        var picker = Open(work, "windows-widgets-blocked");
        picker.Preview();
        picker.Customize();
        var row = picker.Rows.Single();
        row.Shared.Should().BeTrue();
        row.Advice.Should().Contain("Shared");
        row.IsChecked = true;
        picker.Count.Should().Be(0);
        var actions = new RepoActions(work);
        (await actions.SaveWindowsSettingsAsync([Choice("windows-widgets-blocked")])).Ok.Should().BeFalse();
        var editor = await actions.BeginEditAsync(work.Items.Single());
        var form = AddItemViewModel.ForEdit(actions, editor, _ => { });
        form.EditNote.Should().Contain(profiles.Length == 0 ? "all profiles" : "work, home");
        rig.Transport.Files.Should().BeEquivalentTo(original);
    }

    [TestMethod]
    public async Task A_repo_with_profiles_but_no_active_profile_is_read_only()
    {
        var rig = Target();
        var workspace = ForProfile(rig, null);
        var picker = Open(workspace);
        picker.Error.Should().Contain("Choose this machine's profile");
        picker.Preview();
        picker.Customize();
        picker.Count.Should().Be(0);
        picker.Selected!.IsChecked = true;
        picker.Count.Should().Be(0);
        var actions = new RepoActions(workspace);
        (await actions.SaveWindowsSettingsAsync([Choice("windows-task-view-off")])).Ok.Should().BeFalse();
        var form = new AddItemViewModel(actions, _ => { });
        form.Browse();
        form.Query = "task view hidden";
        form.UseSelected();
        await form.AddAsync();
        form.Problem.Should().Contain("profile");
        rig.Transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Same_choice_in_two_profiles_gets_independent_ids_scripts_and_updates()
    {
        var rig = Target();
        var setting = Choice("windows-task-view-on");
        foreach (var profile in new[] { "work", "home" })
        {
            var actions = new RepoActions(ForProfile(rig, profile));
            (await actions.SaveWindowsSettingsAsync([setting])).Ok.Should().BeTrue();
        }

        var saved = SpecLoader.Parse(rig.Transport.Files[Spec]).Spec!.Items;
        saved.Should().HaveCount(2);
        saved.Select(i => i.Id).Should().OnlyHaveUniqueItems();
        saved.Select(i => i.Apply).Should().OnlyHaveUniqueItems();
        var homePath = @"/repo\" + saved.Single(i => i.AppliesToProfile("home")).Apply!.Replace('/', '\\');
        var homeScript = rig.Transport.Files[homePath];
        homeScript.Should().Contain("\"home\"").And.NotContain("\"work\"");
        var edit = Open(ForProfile(rig, "work"), "windows-task-view-off");
        edit.Preview();
        edit.Customize();
        edit.Rows.Single().IsChecked = true;
        edit.Review();
        await edit.ConfirmAsync();
        edit.Error.Should().BeNull();
        rig.Transport.Files[homePath].Should().Be(homeScript);
        var updated = SpecLoader.Parse(rig.Transport.Files[Spec]).Spec!.Items;
        updated.Single(i => i.AppliesToProfile("work")).Tweak.Should().Be("windows-task-view-off");
        updated.Single(i => i.AppliesToProfile("home")).Tweak.Should().Be("windows-task-view-on");
    }
}
