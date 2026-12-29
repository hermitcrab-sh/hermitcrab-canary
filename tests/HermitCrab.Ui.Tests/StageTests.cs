using System.Text.Json;
using System.Text.Json.Serialization;
using HermitCrab.Engine;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>An item's setup stage on the status screen: its label in the list, the detail's line, grouping by stage, the
/// <c>stage:</c> filter, and a linked pair whose halves have different stages.</summary>
[TestClass]
public sealed class StageTests
{
    private static CatalogItem Staged(CatalogItem item, int stage) => item with { Item = item.Item with { Stage = stage } };

    // The rig's six, with two stages: ghostty and caps-to-escape in 10, git in 2.
    private static IReadOnlyList<CatalogItem> WithStages() =>
        [StatusRig.Zshrc, Staged(StatusRig.Caps, 10), Staged(StatusRig.Ghostty, 10), StatusRig.Dock, StatusRig.Signin, Staged(StatusRig.Git, 2)];

    private static async Task<StatusRig.Rig> Build(GroupBy by = GroupBy.State, IReadOnlyList<CatalogItem>? items = null)
    {
        var rig = StatusRig.Build(options: new StatusOptions(GroupBy: by), items: items ?? WithStages());
        await rig.Status.CheckAsync();
        return rig;
    }

    private static List<string> Rows(StatusRig.Rig rig) =>
        [.. rig.Status.Rows.Select(r => r is GroupViewModel g ? g.Header : ((ItemViewModel)r).Id)];

    private static ItemViewModel Item(StatusRig.Rig rig, string id) => rig.Status.Items.Single(i => i.Id == id);

    private const string Brewfile = "brew \"awscli\" # winget: Amazon.AWSCLI\n";

    private const string Configuration = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";

    // awscli on a Mac, linked to WinGet's Amazon.AWSCLI, each half with the stage given in hermitcrab.yaml.
    private static IReadOnlyList<CatalogItem> Linked(int? brew, int? winget) => ItemCatalog.Build(
        new MachineSpec([
            new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew, Stage = brew },
            new SpecItem("Amazon.AWSCLI", ItemKind.Package) { Backend = PackageBackend.Winget, Stage = winget },
        ]),
        [BrewfileParser.Parse(Brewfile), WingetConfigurationParser.Parse(Configuration).ToNativeSource(Workspace.WingetConfigurationName)],
        null,
        TargetOs.MacOS).Items;

    // ── The label ─────────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task An_item_with_a_stage_says_so_in_full_and_short_and_one_without_says_nothing()
    {
        var rig = await Build();

        Item(rig, "ghostty").Stage.Should().Be(10);
        Item(rig, "ghostty").StageLabel.Should().Be("stage 10");
        Item(rig, "ghostty").ShortStageLabel.Should().Be("s10");
        Item(rig, ".zshrc").Stage.Should().BeNull();
        Item(rig, ".zshrc").StageLabel.Should().BeNull();
        Item(rig, ".zshrc").ShortStageLabel.Should().BeNull();
    }

    [TestMethod]
    public async Task The_stage_column_is_as_wide_as_its_longest_label_and_takes_no_room_without_stages()
    {
        var staged = await Build();
        staged.Status.StageColumnWidth.Should().Be("stage 10".Length);
        staged.Status.ShortStageColumnWidth.Should().Be("s10".Length);

        var plain = StatusRig.Build();
        plain.Status.StageColumnWidth.Should().Be(0);
        plain.Status.ShortStageColumnWidth.Should().Be(0);
    }

    [TestMethod]
    public async Task The_detail_pane_has_a_stage_line_only_for_an_item_with_one()
    {
        var rig = await Build();

        rig.Status.Select(Item(rig, "ghostty"));
        rig.Status.Detail.Facts.Should().Contain(("stage", "10"));

        rig.Status.Select(Item(rig, ".zshrc"));
        rig.Status.Detail.Facts.Should().NotContain(f => f.Key == "stage");
    }

    // ── A linked pair ─────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task A_linked_pair_shows_this_oses_stage_and_the_detail_says_when_the_other_differs()
    {
        var rig = await Build(items: Linked(brew: 10, winget: 20));
        var aws = Item(rig, "awscli");

        aws.StageLabel.Should().Be("stage 10", "on a Mac the Homebrew half is this OS's");
        rig.Status.Select(aws);
        rig.Status.Detail.Facts.Should().Contain(("stage", "10 · its windows package has 20"));
    }

    [TestMethod]
    public async Task A_linked_pair_shows_the_other_halfs_stage_when_only_that_one_has_one()
    {
        var rig = await Build(items: Linked(brew: null, winget: 20));
        var aws = Item(rig, "awscli");

        aws.StageLabel.Should().Be("stage 20");
        rig.Status.Select(aws);
        rig.Status.Detail.Facts.Should().Contain(("stage", "20, from its windows package; setup here doesn't stage it"));
    }

    [TestMethod]
    public async Task A_linked_pair_with_the_same_stage_in_both_halves_says_it_once()
    {
        var rig = await Build(items: Linked(brew: 10, winget: 10));
        var aws = Item(rig, "awscli");

        rig.Status.Select(aws);
        rig.Status.Detail.Facts.Should().Contain(("stage", "10"));
    }

    [TestMethod]
    public async Task A_linked_pair_is_grouped_by_the_stage_it_shows()
    {
        var rig = await Build(GroupBy.Stage, Linked(brew: null, winget: 20));

        Rows(rig).Should().Equal("Stage 20 (1)", "awscli");
    }

    // ── Grouping by stage ─────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task By_stage_the_groups_come_in_ascending_order_with_no_stage_last()
    {
        var rig = await Build(GroupBy.Stage);

        Rows(rig).Should().Equal(
            "Stage 2 (1)", "git",
            "Stage 10 (2)", "caps-to-escape", "ghostty",
            "No stage (3)", ".zshrc", "dock-autohide", "1password-signin");
    }

    [TestMethod]
    public async Task Stage_10_sorts_after_stage_9_not_after_stage_1()
    {
        var rig = await Build(GroupBy.Stage, [Staged(StatusRig.Ghostty, 10), Staged(StatusRig.Git, 9), Staged(StatusRig.Zshrc, 1)]);

        rig.Status.Rows.OfType<GroupViewModel>().Select(g => g.Title).Should().Equal("Stage 1", "Stage 9", "Stage 10");
    }

    [TestMethod]
    public async Task By_stage_F_fixes_the_selected_stage_and_names_it()
    {
        var rig = await Build(GroupBy.Stage);

        rig.Status.Select(Item(rig, "ghostty"));

        rig.Status.SelectedListGroup!.Title.Should().Be("Stage 10");
        rig.Status.SelectedListGroup.Label.Should().Be("stage 10", "F reads: Fix all stage 10");
        rig.Status.SelectedGroup!.Group.Should().Be(DisplayGroup.Missing, "the States pane is still by state");

        rig.Status.Select(Item(rig, ".zshrc"));
        rig.Status.SelectedListGroup!.Label.Should().Be("items with no stage");
    }

    [TestMethod]
    public async Task By_stage_the_filter_applies_inside_the_groups_and_their_counts_say_so()
    {
        var rig = await Build(GroupBy.Stage);

        rig.Status.Filter = ItemFilter.Parse("kind:package");

        Rows(rig).Should().Equal("Stage 2 (1)", "git", "Stage 10 (2)", "ghostty");
        rig.Status.Rows.OfType<GroupViewModel>().Single(g => g.Title == "Stage 10").Items.Count(rig.Status.Filter.Matches)
            .Should().Be(1, "the header reads Stage 10 (1 of 2)");
    }

    [TestMethod]
    public async Task Changing_to_stage_and_back_keeps_the_selected_item()
    {
        var rig = await Build();
        var ghostty = Item(rig, "ghostty");
        rig.Status.Select(ghostty);

        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.Stage };
        Rows(rig)[0].Should().Be("Stage 2 (1)");
        rig.Status.Selected.Should().BeSameAs(ghostty);

        rig.Status.Options = rig.Status.Options with { GroupBy = GroupBy.State };
        Rows(rig)[0].Should().Be("Drifted (2)");
        rig.Status.Selected.Should().BeSameAs(ghostty);
    }

    [TestMethod]
    public async Task Without_any_stages_grouping_by_stage_is_one_group()
    {
        var rig = await Build(GroupBy.Stage, [StatusRig.Zshrc, StatusRig.Git]);

        Rows(rig).Should().Equal("No stage (2)", ".zshrc", "git");
    }

    // ── The filter ────────────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Stage_10_finds_that_stage_and_stage_none_the_items_without_one()
    {
        var rig = await Build();

        rig.Status.Items.Where(ItemFilter.Parse("stage:10").Matches).Select(i => i.Id).Should().BeEquivalentTo(["caps-to-escape", "ghostty"]);
        rig.Status.Items.Where(ItemFilter.Parse("stage:none").Matches).Select(i => i.Id).Should().BeEquivalentTo([".zshrc", "dock-autohide", "1password-signin"]);
        rig.Status.Items.Where(ItemFilter.Parse("-stage:none").Matches).Select(i => i.Id).Should().BeEquivalentTo(["caps-to-escape", "ghostty", "git"]);
        rig.Status.Items.Where(ItemFilter.Parse("STAGE:None").Matches).Should().HaveCount(3, "keys and none in any case");
    }

    [TestMethod]
    public async Task A_stage_is_a_whole_number_not_a_prefix()
    {
        var rig = await Build();

        rig.Status.Items.Where(ItemFilter.Parse("stage:1").Matches).Should().BeEmpty("stage 10 isn't stage 1");
        rig.Status.Items.Where(ItemFilter.Parse("stage:2").Matches).Select(i => i.Id).Should().Equal("git");
        rig.Status.Items.Where(ItemFilter.Parse("stage:ten").Matches).Should().BeEmpty();
        rig.Status.Items.Where(ItemFilter.Parse("stage:").Matches).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_linked_pair_answers_to_either_oses_stage()
    {
        var rig = await Build(items: Linked(brew: 10, winget: 20));
        var aws = Item(rig, "awscli");

        ItemFilter.Parse("stage:10").Matches(aws).Should().BeTrue();
        ItemFilter.Parse("stage:20").Matches(aws).Should().BeTrue();
        ItemFilter.Parse("stage:30").Matches(aws).Should().BeFalse();
        ItemFilter.Parse("stage:none").Matches(aws).Should().BeFalse();
    }

    [TestMethod]
    public async Task The_filter_with_stage_and_other_words_needs_them_all()
    {
        var rig = await Build();

        rig.Status.Items.Where(ItemFilter.Parse("stage:10 kind:package").Matches).Select(i => i.Id).Should().Equal("ghostty");
    }

    // ── The saved preference ──────────────────────────────────────────────────────────────────────────────

    private static readonly JsonSerializerOptions Options = new()
    {
        TypeInfoResolver = HermitCrabPreferences.JsonResolver,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [TestMethod]
    public void Grouping_by_stage_survives_a_save()
    {
        var prefs = new HermitCrabPreferences();
        prefs.Status.GroupBy = GroupBy.Stage;

        var back = JsonSerializer.Deserialize<HermitCrabPreferences>(JsonSerializer.Serialize(prefs, Options), Options)!;

        back.Status.GroupBy.Should().Be(GroupBy.Stage);

        back.Status.GroupBy = GroupBy.Kind;
        JsonSerializer.Deserialize<HermitCrabPreferences>(JsonSerializer.Serialize(back, Options), Options)!.Status.GroupBy.Should().Be(GroupBy.Kind);
    }

    [TestMethod]
    public void An_older_hermitcrab_reads_a_file_grouped_by_stage_and_keeps_its_other_settings()
    {
        var prefs = new HermitCrabPreferences();
        prefs.Status.GroupBy = GroupBy.Stage;
        prefs.Status.CommitTicks = true;
        var json = JsonSerializer.Serialize(prefs, Options);

        json.Should().Contain("\"groupBy\":\"state\"").And.Contain("\"groupByStage\":true");
        var old = JsonSerializer.Deserialize<OldPreferences>(json, OldOptions)!;
        old.Status.GroupBy.Should().Be(OldGroupBy.State);
        old.Status.CommitTicks.Should().BeTrue("nothing else went back to its default");
    }

    [TestMethod]
    public void The_older_reader_here_does_fail_on_a_grouping_it_doesnt_know()
    {
        // What the test above guards against: had stage been written as groupBy, this is how an older HermitCrab
        // would have read it.
        var read = () => JsonSerializer.Deserialize<OldPreferences>("{\"status\":{\"groupBy\":\"stage\"}}", OldOptions);

        read.Should().Throw<JsonException>();
    }

    [TestMethod]
    public void Changing_the_grouping_never_passes_through_another()
    {
        var prefs = new HermitCrabPreferences();
        var seen = new List<GroupBy>();
        prefs.Status.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StatusPreferences.GroupBy))
            {
                seen.Add(prefs.Status.GroupBy);
            }
        };

        prefs.Status.GroupBy = GroupBy.Kind;
        prefs.Status.GroupBy = GroupBy.Stage;
        prefs.Status.GroupBy = GroupBy.Backend;

        seen.Distinct().Should().Equal([GroupBy.Kind, GroupBy.Stage, GroupBy.Backend], "never a grouping in between, such as state on the way to stage");
    }

    private static readonly JsonSerializerOptions OldOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // HermitCrab's preferences as they were before grouping by stage, with what this test reads.
    private sealed class OldPreferences
    {
        public OldStatus Status { get; set; } = new();
    }

    private sealed class OldStatus
    {
        public OldGroupBy GroupBy { get; set; }

        public bool CommitTicks { get; set; }
    }

    [JsonConverter(typeof(JsonStringEnumConverter<OldGroupBy>))]
    private enum OldGroupBy
    {
        State,
        Kind,
        Backend,
    }
}
