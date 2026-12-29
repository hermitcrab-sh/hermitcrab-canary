using HermitCrab.Engine;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>A Homebrew package and a WinGet one the Brewfile links (<see cref="PackageLinks"/>), as the status screen
/// shows them: one row, saying it has both, with each OS's package in the detail pane, and both files marked.</summary>
[TestClass]
public sealed class LinkedPackageTests
{
    private const string Configuration = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n";

    private const string Brewfile = "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n";

    // The rig's machine is a Mac: the Homebrew package is this OS's, and WinGet's is linked to it.
    private static IReadOnlyList<CatalogItem> Items() => ItemCatalog.Build(
        new MachineSpec([]),
        [BrewfileParser.Parse(Brewfile), WingetConfigurationParser.Parse(Configuration).ToNativeSource(Workspace.WingetConfigurationName)],
        null,
        TargetOs.MacOS).Items;

    [TestMethod]
    public async Task A_linked_pair_is_one_row_with_both_backends_and_isnt_counted_as_cant_check()
    {
        var rig = StatusRig.Build(items: Items());
        await rig.Status.CheckAsync();

        rig.Status.Items.Select(i => i.Id).Should().BeEquivalentTo(["git", "awscli", "Git.Git"], "Amazon.AWSCLI has no row of its own");
        var aws = rig.Status.Items.Single(i => i.Id == "awscli");
        aws.BackendLabel.Should().Be("brew + winget");
        aws.BackendName.Should().Be("brew");
        aws.Group.Should().Be(DisplayGroup.Ok, "it's checked as this OS's package");
        rig.Status.Items.Where(i => i.Group == DisplayGroup.CantCheck).Select(i => i.Id).Should().Equal("Git.Git");
        rig.Workspace.Context.Fleet.Results.Keys.Should().BeEquivalentTo(["git", "awscli", "Git.Git"], "the fleet file records the item by its own id, and nothing for the linked one");
    }

    [TestMethod]
    public async Task The_detail_pane_shows_each_oses_package_and_its_file()
    {
        var rig = StatusRig.Build(items: Items());
        await rig.Status.CheckAsync();

        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "awscli"));

        rig.Status.Detail.Facts.Should().ContainInOrder(
            ("kind", "package · brew + winget"),
            ("mac", "brew \"awscli\" · Brewfile"),
            ("windows", "winget Amazon.AWSCLI · configuration.dsc.yaml"));
        rig.Status.Detail.Facts.Should().NotContain(f => f.Key == "source", "the two lines say where each comes from");
        rig.Status.Detail.Facts.Should().Contain(("page", "https://formulae.brew.sh/formula/awscli"), "its page is known without asking anything");
        rig.Status.Detail.Plan.Should().Contain(("linked", "configuration.dsc.yaml · Amazon.AWSCLI, for Windows"));
    }

    [TestMethod]
    public async Task Filtering_finds_a_linked_package_by_either_backend_or_either_id()
    {
        var rig = StatusRig.Build(items: Items());
        await rig.Status.CheckAsync();
        var aws = rig.Status.Items.Single(i => i.Id == "awscli");

        ItemFilter.Parse("backend:winget").Matches(aws).Should().BeTrue();
        ItemFilter.Parse("backend:brew").Matches(aws).Should().BeTrue();
        ItemFilter.Parse("AWSCLI").Matches(aws).Should().BeTrue("the linked id");
        ItemFilter.Parse("backend:mise").Matches(aws).Should().BeFalse();
    }

    [TestMethod]
    public async Task The_repo_pane_highlights_both_files_but_only_its_own_counts_its_state()
    {
        var rig = StatusRig.Build(items: Items());
        rig.Backend.Answers["awscli"] = (ItemState.Missing, "Not installed.", null);
        await rig.Status.CheckAsync();

        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "awscli"));
        var files = RepoTree.Files(rig.Status);

        files.Single(f => f.Key == "Brewfile").IsHighlighted.Should().BeTrue();
        files.Single(f => f.Key == "configuration.dsc.yaml").IsHighlighted.Should().BeTrue();
        files.Single(f => f.Key == "Brewfile").Worst.Should().Be(DisplayGroup.Missing);
        files.Single(f => f.Key == "configuration.dsc.yaml").Worst.Should().Be(DisplayGroup.CantCheck, "Git.Git can't be checked here; the missing awscli is the Brewfile's");
    }

    /// <summary>A pair in a profile's files is highlighted in those files, not in the shared ones the repo may not have.</summary>
    [TestMethod]
    public async Task The_repo_pane_highlights_both_profile_files_of_a_pair_in_them()
    {
        var items = ItemCatalog.Build(
            new MachineSpec([]),
            [BrewfileParser.Parse(Brewfile, "Brewfile.home").ForProfile("home"),
                WingetConfigurationParser.Parse(Configuration).ToNativeSource("configuration.home.dsc.yaml").ForProfile("home")],
            "home",
            TargetOs.MacOS).Items;
        var rig = StatusRig.Build(profile: "home", repoProfiles: ["home"], items: items);
        await rig.Status.CheckAsync();

        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "awscli"));
        var files = RepoTree.Files(rig.Status);

        files.Select(f => f.Key).Should().Contain(["Brewfile.home", "configuration.home.dsc.yaml"]).And.NotContain(["Brewfile", "configuration.dsc.yaml"]);
        files.Single(f => f.Key == "Brewfile.home").IsHighlighted.Should().BeTrue();
        files.Single(f => f.Key == "configuration.home.dsc.yaml").IsHighlighted.Should().BeTrue("the linked side's file");
    }

    [TestMethod]
    public void The_spec_tab_marks_the_linked_packages_lines_in_its_own_file_and_leaves_the_text_alone()
    {
        var aws = Items().Single(i => i.Id == "awscli");

        SpecFiles.ItemLines(new SpecFile(SpecFileGroup.Packages, "Brewfile", true, "every machine"), Brewfile, aws).Should().Equal(2);
        SpecFiles.ItemLines(new SpecFile(SpecFileGroup.Packages, "configuration.dsc.yaml", false, "every machine"), Configuration, aws).Should().Equal(4, 5, 6, 7, 8);
    }
}
