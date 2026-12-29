using HermitCrab.Engine.Status;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>"Group status by": the Items list by kind or backend, while the States pane and the board stay by state.</summary>
[TestClass]
public sealed class GroupByTests
{
    private static async Task<StatusRig.Rig> Build(GroupBy by)
    {
        var rig = StatusRig.Build(options: new StatusOptions(GroupBy: by));
        await rig.Status.CheckAsync();
        return rig;
    }

    private static List<string> Rows(StatusRig.Rig rig) =>
        [.. rig.Status.Rows.Select(r => r is GroupViewModel g ? g.Header : ((ItemViewModel)r).Id)];

    private static ItemViewModel Item(StatusRig.Rig rig, string id) => rig.Status.Items.Single(i => i.Id == id);

    [TestMethod]
    public async Task By_kind_the_list_has_a_group_per_kind_in_the_designs_order()
    {
        var rig = await Build(GroupBy.Kind);

        Rows(rig).Should().Equal(
            "Dotfiles (1)", ".zshrc",
            "Packages (2)", "ghostty", "git",
            "Settings (2)", "caps-to-escape", "dock-autohide",
            "Manual (1)", "1password-signin");
    }

    [TestMethod]
    public async Task By_backend_the_tools_are_alphabetical_with_you_last()
    {
        var rig = await Build(GroupBy.Backend);

        Rows(rig).Should().Equal(
            "brew (2)", "ghostty", "git",
            "chezmoi (1)", ".zshrc",
            "defaults (1)", "dock-autohide",
            "hidutil (1)", "caps-to-escape",
            "you (1)", "1password-signin");
    }

    [TestMethod]
    public async Task In_a_mixed_group_what_needs_attention_comes_first_and_moves_as_results_change()
    {
        var rig = StatusRig.Build(options: new StatusOptions(GroupBy: GroupBy.Kind));
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        rig.Backend.Answers["git"] = (ItemState.Missing, "Not installed.", null);
        await rig.Status.CheckAsync();
        Rows(rig).Should().ContainInOrder("Packages (2)", "git", "ghostty");

        rig.Backend.Answers["git"] = (ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();

        Rows(rig).Should().ContainInOrder("Packages (2)", "ghostty", "git");
    }

    [TestMethod]
    public async Task The_state_groups_stay_whole_however_the_list_is_grouped()
    {
        var rig = await Build(GroupBy.Backend);

        rig.Status.Groups.First(g => g.Group == DisplayGroup.Drifted).Items.Select(i => i.Id).Should().Equal(".zshrc", "caps-to-escape");
        rig.Status.CountOf(DisplayGroup.Ok).Should().Be(1);
    }

    [TestMethod]
    public async Task Changing_the_grouping_applies_at_once_and_keeps_the_selected_item()
    {
        var rig = await Build(GroupBy.State);
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(ghostty);

        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.Kind };

        Rows(rig)[0].Should().Be("Dotfiles (1)");
        rig.Status.Selected.Should().BeSameAs(ghostty);

        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.State };

        Rows(rig)[0].Should().Be("Drifted (2)");
        rig.Status.Selected.Should().BeSameAs(ghostty);
    }

    [TestMethod]
    public async Task A_selected_state_header_gives_way_when_the_list_stops_showing_it()
    {
        var rig = await Build(GroupBy.State);
        rig.Status.Selected = rig.Status.Groups.First(g => g.Group == DisplayGroup.Missing);

        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.Kind };

        rig.Status.Rows.Should().Contain(rig.Status.Selected!);
    }

    [TestMethod]
    public async Task The_selected_group_is_the_lists_for_F_and_the_state_for_the_States_pane()
    {
        var rig = await Build(GroupBy.Kind);

        rig.Status.Select(Item(rig, "ghostty"));

        rig.Status.SelectedListGroup!.Title.Should().Be("Packages");
        rig.Status.SelectedGroup!.Group.Should().Be(DisplayGroup.Missing);
    }

    [TestMethod]
    public async Task Choosing_a_state_selects_its_first_item_when_the_list_has_no_header_for_it()
    {
        var rig = await Build(GroupBy.Kind);

        rig.Status.SelectedGroup = rig.Status.Groups.First(g => g.Group == DisplayGroup.Manual);

        rig.Status.Selected.Should().BeSameAs(Item(rig, "1password-signin"));
    }

    [TestMethod]
    public async Task A_group_the_user_closed_stays_closed_when_they_come_back_to_that_grouping()
    {
        var rig = await Build(GroupBy.Kind);
        rig.Status.Select(Item(rig, "ghostty"));
        rig.Status.Collapse();
        Rows(rig).Should().Contain("Packages (2)").And.NotContain("ghostty");
        rig.Status.Selected.Should().BeOfType<GroupViewModel>().Which.Title.Should().Be("Packages");

        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.State };
        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.Kind };

        Rows(rig).Should().Contain("Packages (2)").And.NotContain("ghostty");
    }

    [TestMethod]
    public async Task The_filter_applies_inside_the_other_groupings()
    {
        var rig = await Build(GroupBy.Kind);

        rig.Status.Filter = ItemFilter.Parse("git");

        Rows(rig).Should().Equal("Packages (2)", "git");
    }
}
