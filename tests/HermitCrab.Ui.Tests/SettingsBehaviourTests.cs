using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>The settings with real behaviour behind them: turning a backend off, group by, and committing ticks.</summary>
[TestClass]
public sealed class SettingsBehaviourTests
{
    private static readonly IReadOnlyList<BackendStatus> Found =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
        new("winget", false, null, "not used on macOS"),
    ];

    private static async Task<(StatusRig.Rig Rig, SettingsViewModel Settings, HermitCrabPreferences Prefs)> Build(StatusOptions? options = null)
    {
        var rig = StatusRig.Build(options: options);
        await rig.Status.CheckAsync();
        var prefs = new HermitCrabPreferences();
        var settings = new SettingsViewModel(prefs, "/prefs/preferences.json", rig.Status, _ => Task.FromResult(Found));
        await settings.LoadAsync();
        return (rig, settings, prefs);
    }

    private static void Pick(SettingsViewModel settings, string label) =>
        settings.Selected = settings.Rows.Single(r => r.Label == label);

    private static ItemViewModel Item(StatusRig.Rig rig, string id) => rig.Status.Items.Single(i => i.Id == id);

    [TestMethod]
    public async Task Turning_a_backend_off_makes_its_items_cant_check_and_on_again_brings_them_back()
    {
        var (rig, settings, prefs) = await Build();
        var ghostty = Item(rig, "ghostty");
        ghostty.Group.Should().Be(DisplayGroup.Missing);

        Pick(settings, "brew");
        settings.Activate();
        await settings.BackendsApplied;

        prefs.Status.DisabledBackends.Should().Equal("brew");
        settings.Selected.IsOn.Should().BeFalse();
        ghostty.Result!.State.Should().Be(ItemState.CantCheckHere);
        ghostty.Summary.Should().Be("brew is turned off in Settings › Backends.");
        ghostty.IsFixable.Should().BeFalse();
        Item(rig, "caps-to-escape").Group.Should().Be(DisplayGroup.Drifted, "settings don't go through brew");

        settings.Activate();
        await settings.BackendsApplied;

        prefs.Status.DisabledBackends.Should().BeEmpty();
        ghostty.Group.Should().Be(DisplayGroup.Missing);
    }

    [TestMethod]
    public async Task Only_the_items_a_backend_change_touches_are_checked_again()
    {
        var (rig, settings, _) = await Build();
        Item(rig, ".zshrc").Result!.Summary.Should().StartWith("Differs");
        rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "changed since the last check", null);

        Pick(settings, "brew");
        settings.Activate();
        await settings.BackendsApplied;

        Item(rig, ".zshrc").Result!.Summary.Should().StartWith("Differs", "turning brew off has nothing to do with dotfiles");
    }

    [TestMethod]
    public async Task A_backend_this_OS_doesnt_use_cant_be_turned_off()
    {
        var (_, settings, prefs) = await Build();

        Pick(settings, "winget");
        settings.Selected.CanToggle.Should().BeFalse();
        settings.Activate();

        prefs.Status.DisabledBackends.Should().BeEmpty();
        settings.Selected.IsOn.Should().BeTrue();
    }

    [TestMethod]
    public async Task Space_on_group_by_moves_through_the_choices_and_regroups_the_list()
    {
        var (rig, settings, prefs) = await Build();
        var row = settings.Rows.Single(r => r.IsChoice);
        row.Choices.Select(c => c.Label).Should().Equal("state", "kind", "backend", "stage");
        Pick(settings, "Group status by");

        settings.Activate();

        prefs.Status.GroupBy.Should().Be(GroupBy.Kind);
        rig.Status.Options.GroupBy.Should().Be(GroupBy.Kind);
        rig.Status.Rows[0].Should().BeOfType<GroupViewModel>().Which.Title.Should().Be("Dotfiles");
        row.Choices.Select(c => c.IsSelected).Should().Equal(false, true, false, false);

        settings.Activate();
        settings.Activate();
        prefs.Status.GroupBy.Should().Be(GroupBy.Stage);
        settings.Activate();

        prefs.Status.GroupBy.Should().Be(GroupBy.State, "it wraps around");
    }

    /// <summary>A radio button writes false to the one it replaces. That must not be taken for a choice.</summary>
    [TestMethod]
    public async Task A_radio_being_unchecked_changes_nothing_and_a_radio_being_checked_chooses_it()
    {
        var (_, settings, prefs) = await Build();
        var row = settings.Rows.Single(r => r.IsChoice);

        row.Choices[2].IsSelected = true;
        prefs.Status.GroupBy.Should().Be(GroupBy.Backend);

        row.Choices[0].IsSelected = false;   // the radio it replaced, as Avalonia writes it after the change
        prefs.Status.GroupBy.Should().Be(GroupBy.Backend);
    }

    [TestMethod]
    public void The_new_settings_start_harmless_and_survive_a_save()
    {
        var prefs = new HermitCrabPreferences();
        prefs.Status.CommitTicks.Should().BeFalse("nothing writes to the user's git history unless they ask");
        prefs.Status.GroupBy.Should().Be(GroupBy.State);
        prefs.Status.DisabledBackends.Should().BeEmpty();

        prefs.Status.GroupBy = GroupBy.Backend;
        prefs.Status.DisabledBackends = ["brew"];
        prefs.Status.CommitTicks = true;
        var options = new JsonSerializerOptions { TypeInfoResolver = HermitCrabPreferences.JsonResolver };
        var json = JsonSerializer.Serialize(prefs, options);
        var back = JsonSerializer.Deserialize<HermitCrabPreferences>(json, options)!;

        json.Should().Contain("\"backend\"", "by name, so the file can be read and edited");
        back.Status.GroupBy.Should().Be(GroupBy.Backend);
        back.Status.DisabledBackends.Should().Equal("brew");
        back.Status.CommitTicks.Should().BeTrue();
    }

    private static StatusRig.Rig WithGit(StatusRig.Rig rig, string status = " M fleet/test-mac.yaml\n", bool commitWorks = true)
    {
        rig.Transport
            .Expect(c => c.Arguments.Contains("add"), Results.Ok())
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(status))
            .Expect(c => c.Arguments.Contains("commit"), commitWorks ? Results.Ok() : Results.Fail("Author identity unknown"));
        return rig;
    }

    private static IEnumerable<IReadOnlyList<string>> Git(StatusRig.Rig rig) =>
        rig.Transport.Calls.Where(c => c.Executable == "git").Select(c => c.Arguments);

    [TestMethod]
    public async Task A_tick_commits_only_the_fleet_file_with_the_item_and_host_named_and_never_pushes()
    {
        var rig = WithGit(StatusRig.Build(options: new StatusOptions(CommitTicks: true)));
        await rig.Status.CheckAsync();
        rig.Status.Select(Item(rig, "1password-signin"));

        await rig.Status.ToggleTickAsync();

        Git(rig).Should().HaveCount(3);
        Git(rig).Last().Should().Equal("-C", "/repo", "commit", "-m", "Tick 1password-signin on test-mac", "--only", "--", "fleet/test-mac.yaml");
        Git(rig).Should().NotContain(a => a.Contains("push"));
        rig.Status.Log.Lines.Should().Contain("committed: Tick 1password-signin on test-mac");

        rig.Status.Select(Item(rig, "1password-signin"));   // the tick moved it to Ok, which is closed
        await rig.Status.ToggleTickAsync();

        Git(rig).Last().Should().Contain("Untick 1password-signin on test-mac");
    }

    [TestMethod]
    public async Task The_commit_comes_after_the_recheck_has_written_the_new_state()
    {
        var rig = StatusRig.Build(options: new StatusOptions(CommitTicks: true));
        string? atCommit = null;
        rig.Transport.Expect(c => c.Arguments.Contains("add"), Results.Ok())
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(" M x\n"))
            .Expect(c => c.Arguments.Contains("commit"), _ =>
            {
                atCommit = rig.Transport.Files.Single(f => f.Key.Contains("/fleet/")).Value;
                return Results.Ok();
            });
        await rig.Status.CheckAsync();
        rig.Status.Select(Item(rig, "1password-signin"));

        await rig.Status.ToggleTickAsync();

        Item(rig, "1password-signin").Group.Should().Be(DisplayGroup.Ok);
        atCommit.Should().Contain("1password-signin: ok", "the file committed already has the tick's result");
    }

    [TestMethod]
    public async Task A_commit_that_fails_says_why_and_the_tick_is_still_saved()
    {
        var rig = WithGit(StatusRig.Build(options: new StatusOptions(CommitTicks: true)), commitWorks: false);
        await rig.Status.CheckAsync();
        rig.Status.Select(Item(rig, "1password-signin"));

        await rig.Status.ToggleTickAsync();

        rig.Status.Message.Should().Be("Saved, but not committed: Author identity unknown");
        rig.Workspace.Context.Fleet.IsTicked("1password-signin").Should().BeTrue();
    }

    [TestMethod]
    public async Task With_the_setting_off_a_tick_never_runs_git()
    {
        var rig = StatusRig.Build(options: new StatusOptions(CommitTicks: false));
        await rig.Status.CheckAsync();
        rig.Status.Select(Item(rig, "1password-signin"));

        await rig.Status.ToggleTickAsync();

        Git(rig).Should().BeEmpty();
        rig.Workspace.Context.Fleet.IsTicked("1password-signin").Should().BeTrue();
    }
}
