using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Tests.Fleet;

/// <summary>The design's "Last local result: ✓ ok · Sep 30 09:14" for items that can't be checked over SSH.</summary>
[TestClass]
public sealed class LastLocalResultTests
{
    private static readonly DateTimeOffset Desktop = new(2026, 9, 30, 9, 14, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OverSsh = new(2026, 10, 29, 20, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OverSshAgain = OverSsh.AddHours(1);

    private static ItemResult Result(string id, ItemState state) =>
        new(new CatalogItem(new SpecItem(id, ItemKind.Setting) { Check = "true" }, null), state, "");

    [TestMethod]
    public void Cant_check_here_keeps_the_earlier_real_result_with_its_own_time()
    {
        var fleet = new FleetState("demo-mac")
            .WithResults([Result("dock-autohide", ItemState.Ok), Result(".zshrc", ItemState.Ok)], Desktop)
            .WithResults([Result("dock-autohide", ItemState.CantCheckHere), Result(".zshrc", ItemState.Drifted)], OverSsh);

        fleet.LastResult("dock-autohide").Should().Be((ItemState.Ok, (DateTimeOffset?)Desktop));
        fleet.LastResult(".zshrc").Should().Be((ItemState.Drifted, (DateTimeOffset?)OverSsh));
        fleet.LastResult("never-checked").Should().BeNull();
    }

    [TestMethod]
    public void An_item_never_checked_locally_stays_cant_check_here()
    {
        var fleet = new FleetState("demo-mac")
            .WithResults([Result("Microsoft.PowerToys", ItemState.CantCheckHere)], OverSsh);

        fleet.LastResult("Microsoft.PowerToys").Should().Be((ItemState.CantCheckHere, (DateTimeOffset?)OverSsh));
    }

    [TestMethod]
    public void Checking_again_over_ssh_changes_nothing_but_the_timestamp()
    {
        var once = new FleetState("demo-mac")
            .WithResults([Result("dock-autohide", ItemState.Ok)], Desktop)
            .WithResults([Result("dock-autohide", ItemState.CantCheckHere)], OverSsh);
        var twice = once.WithResults([Result("dock-autohide", ItemState.CantCheckHere)], OverSshAgain);

        twice.SameAs(once).Should().BeTrue("the carried result keeps its own time, so nothing needs rewriting");
        twice.LastResult("dock-autohide").Should().Be((ItemState.Ok, (DateTimeOffset?)Desktop));
    }

    [TestMethod]
    public void A_carried_result_is_written_with_its_time_and_reads_back()
    {
        var fleet = new FleetState("demo-mac")
            .WithResults([Result("dock-autohide", ItemState.Ok), Result("git", ItemState.Ok)], Desktop)
            .WithResults([Result("dock-autohide", ItemState.CantCheckHere), Result("git", ItemState.Ok)], OverSsh);

        var yaml = FleetFile.Serialize(fleet);

        yaml.Should().Contain("  dock-autohide: ok 2026-09-30T09:14:00Z\n").And.Contain("  git: ok\n");
        var back = FleetFile.Parse(yaml, "demo-mac");
        back.Diagnostics.Should().BeEmpty();
        back.State!.SameAs(fleet).Should().BeTrue();
        back.State.LastResult("dock-autohide").Should().Be((ItemState.Ok, (DateTimeOffset?)Desktop));
        back.State.LastResult("git").Should().Be((ItemState.Ok, (DateTimeOffset?)OverSsh));
    }

    [TestMethod]
    public void A_bad_timestamp_keeps_the_state_and_warns()
    {
        var result = FleetFile.Parse("checked: 2026-10-29T20:00:00Z\nresults:\n  dock: ok last-tuesday\n", "demo-mac");

        result.State!.LastResult("dock").Should().Be((ItemState.Ok, (DateTimeOffset?)OverSsh));
        result.Diagnostics.Should().ContainSingle().Which.Message
            .Should().Be("Result for `dock` has `last-tuesday` where a timestamp should be; ignoring the time.");
    }
}
