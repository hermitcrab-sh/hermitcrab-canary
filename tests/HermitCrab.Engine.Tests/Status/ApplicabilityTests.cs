using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Status;

[TestClass]
public sealed class ApplicabilityTests
{
    private static readonly TargetInfo MacDesktop = new FakeTransport().Target;

    private static readonly TargetInfo MacOverSsh = MacDesktop with
    {
        Session = SessionKind.Ssh,
        SessionDetail = "Logged in over SSH.",
    };

    private static readonly TargetInfo WindowsDesktop = MacDesktop with { Os = TargetOs.Windows };

    private static CatalogItem Item(SpecItem item) => new(item, null) { InSpec = true };

    [TestMethod]
    public void An_item_for_another_os_says_which_os_it_is_for()
    {
        var item = Item(new SpecItem("caps-to-escape", ItemKind.Setting) { Os = [TargetOs.MacOS], Check = "true" });

        Applicability.CantCheckHere(item, MacDesktop).Should().BeNull();

        var result = Applicability.CantCheckHere(item, WindowsDesktop)!;
        result.State.Should().Be(ItemState.CantCheckHere);
        result.Summary.Should().Be("Only for macOS; this machine runs Windows.");
    }

    [TestMethod]
    public void A_package_is_checked_only_where_its_package_manager_runs()
    {
        var brew = Item(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew });
        var winget = Item(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget });

        Applicability.CantCheckHere(brew, MacDesktop).Should().BeNull();
        Applicability.CantCheckHere(brew, WindowsDesktop)!.Summary.Should().StartWith("Homebrew packages are checked on macOS and Linux");
        Applicability.CantCheckHere(winget, WindowsDesktop).Should().BeNull();
        Applicability.CantCheckHere(winget, MacDesktop)!.Summary.Should().StartWith("WinGet packages are checked on Windows");
    }

    [TestMethod]
    public void A_local_session_item_over_ssh_explains_with_the_session_evidence()
    {
        var item = Item(new SpecItem("dock-autohide", ItemKind.Setting) { Check = "true", Session = SessionRequirement.Local });

        Applicability.CantCheckHere(item, MacDesktop).Should().BeNull();
        Applicability.CantCheckHere(item, MacOverSsh)!.Summary
            .Should().Be("Needs a logged-in desktop session. Logged in over SSH.");
    }

    [TestMethod]
    public void State_keys_round_trip_and_display_order_covers_every_state()
    {
        foreach (var state in Enum.GetValues<ItemState>())
        {
            ItemStates.FromKey(state.Key()).Should().Be(state);
        }

        ItemStates.FromKey("bogus").Should().BeNull();
        ItemStates.DisplayOrder.Should().BeEquivalentTo(Enum.GetValues<ItemState>());
        ItemStates.DisplayOrder[0].Should().Be(ItemState.Drifted);
        ItemState.CantCheckHere.Label().Should().Be("can't check here");
    }

    [TestMethod]
    public void A_problem_is_drifted_missing_or_a_failed_check_and_nothing_else()
    {
        Enum.GetValues<ItemState>().Where(s => s.IsProblem())
            .Should().BeEquivalentTo([ItemState.Drifted, ItemState.Missing, ItemState.CheckFailed]);
    }

    [TestMethod]
    public void An_item_for_another_profile_says_which_profile_it_is_for()
    {
        var item = Item(new SpecItem("docker-signin", ItemKind.Manual) { Profiles = ["standard"] });
        var both = Item(new SpecItem("vpn", ItemKind.Manual) { Profiles = ["standard", "work"] });

        Applicability.CantCheckHere(item, MacDesktop, "standard").Should().BeNull();
        Applicability.CantCheckHere(item, MacDesktop, "minimal-dev")!.Summary.Should().Be("Only for the standard profile; this machine is minimal-dev.");
        Applicability.CantCheckHere(item, MacDesktop)!.Summary.Should().Be("Only for the standard profile; this machine has no profile set.");
        Applicability.CantCheckHere(both, MacDesktop, "home")!.Summary.Should().Be("Only for the standard and work profiles; this machine is home.");
        Applicability.CantCheckHere(Item(new SpecItem("any", ItemKind.Manual)), MacDesktop).Should().BeNull("no profiles means every profile");
    }

    [TestMethod]
    public void A_mise_tool_is_checked_on_every_os()
    {
        var node = Item(new SpecItem("node", ItemKind.Package) { Backend = PackageBackend.Mise });

        Applicability.CantCheckHere(node, MacDesktop).Should().BeNull();
        Applicability.CantCheckHere(node, WindowsDesktop).Should().BeNull();
        Applicability.CantCheckHere(node, MacDesktop with { Os = TargetOs.Linux }).Should().BeNull();
    }
}
