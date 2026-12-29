using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Tests.Backends;

/// <summary>Settings › Backends: a tool turned off isn't run, and its items say why.</summary>
[TestClass]
public sealed class BackendSwitchTests
{
    private static CatalogItem Package(string id, PackageBackend backend) =>
        new(new SpecItem(id, ItemKind.Package) { Backend = backend }, new NativeEntry(id)) { InSpec = true };

    private static readonly CatalogItem Dotfile =
        new(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" }, new NativeEntry(".zshrc")) { InSpec = true };

    private static readonly CatalogItem Setting = new(new SpecItem("caps", ItemKind.Setting) { Check = "true" }, null) { InSpec = true };

    private static CheckContext Context(FakeTransport transport, params string[] off) =>
        new(transport, transport.Target, "/repo", new FleetState("test-mac"))
        {
            DisabledBackends = off.ToHashSet(StringComparer.OrdinalIgnoreCase),
        };

    [TestMethod]
    public void Each_tool_has_the_items_it_checks()
    {
        BackendSwitches.NameFor(Package("git", PackageBackend.Brew)).Should().Be("brew");
        BackendSwitches.NameFor(Package("Git.Git", PackageBackend.Winget)).Should().Be("winget");
        BackendSwitches.NameFor(Dotfile).Should().Be("chezmoi");
        BackendSwitches.NameFor(Setting).Should().BeNull("a setting runs its own check");
    }

    [TestMethod]
    public async Task A_tool_turned_off_runs_nothing_and_its_items_say_why()
    {
        var transport = new FakeTransport();

        var results = await Checker.Default().CheckAsync([Package("git", PackageBackend.Brew)], Context(transport, "brew")).ToListAsync();

        results.Should().ContainSingle();
        results[0].State.Should().Be(ItemState.CantCheckHere);
        results[0].Summary.Should().Be("brew is turned off in Settings › Backends.");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void A_tool_that_is_on_is_left_alone()
    {
        var transport = new FakeTransport();

        BackendSwitches.TurnedOff(Package("git", PackageBackend.Brew), Context(transport, "winget")).Should().BeNull();
        BackendSwitches.TurnedOff(Setting, Context(transport, "chezmoi", "brew", "winget")).Should().BeNull();
    }

    [TestMethod]
    public async Task With_chezmoi_off_every_fix_is_refused_and_chezmoi_isnt_run()
    {
        var transport = new FakeTransport();
        var missing = new ItemResult(Package("git", PackageBackend.Brew), ItemState.Missing, "Not installed.");

        var plan = await new Fixer().PlanAsync([missing], Context(transport, "chezmoi"));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Should().ContainSingle().Which.Summary.Should().Contain("chezmoi is turned off");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public async Task The_fleet_file_keeps_the_last_real_result_while_a_tool_is_off()
    {
        var item = Package("git", PackageBackend.Brew);
        var at = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var fleet = new FleetState("test-mac").WithResults([new ItemResult(item, ItemState.Ok, "")], at);
        var turnedOff = (await Checker.Default().CheckAsync([item], Context(new FakeTransport(), "brew")).ToListAsync())[0];

        var after = fleet.WithResults([turnedOff], at.AddDays(1));

        after.LastResult("git")!.Value.State.Should().Be(ItemState.Ok);
    }
}
