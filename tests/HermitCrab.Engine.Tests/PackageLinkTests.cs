using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>A Homebrew package linked to the WinGet package for the same app (<see cref="PackageLinks"/>): the comment
/// that says so, the one item the catalog makes of the two, and each way <see cref="RepoActions.AddPackagesAsync"/> writes
/// a link.</summary>
[TestClass]
public sealed class PackageLinkTests
{
    private const string AwsCli = "properties:\n  configurationVersion: 0.2.0\n  resources:\n    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";

    private static PackageRef Formula(string id) => new(PackageSourceKind.BrewFormula, id);

    private static PackageRef Cask(string id) => new(PackageSourceKind.BrewCask, id);

    private static PackageRef Winget(string id) => new(PackageSourceKind.Winget, id);

    private static IReadOnlyList<CatalogItem> Catalog(TargetOs? os, string brewfile, string? winget = AwsCli, string spec = "items: []\n")
    {
        List<NativeSource> sources = [BrewfileParser.Parse(brewfile)];
        if (winget is not null)
        {
            sources.Add(WingetConfigurationParser.Parse(winget).ToNativeSource(Workspace.WingetConfigurationName));
        }

        return ItemCatalog.Build(SpecLoader.Parse(spec).Spec!, sources, null, os).Items;
    }

    // ---- the comment ----

    [TestMethod]
    public void A_link_is_a_plain_winget_id_in_the_lines_comment_and_nothing_else_counts()
    {
        string? Link(string line) => BrewfileParser.Parse(line).Entries.Single().Link;

        Link("brew \"awscli\" # winget: Amazon.AWSCLI").Should().Be("Amazon.AWSCLI");
        Link("brew \"awscli\"   #winget:Amazon.AWSCLI").Should().Be("Amazon.AWSCLI");
        Link("cask \"firefox\" # the browser; winget: Mozilla.Firefox.").Should().Be("Mozilla.Firefox", "a sentence's full stop isn't part of it");
        Link("brew \"awscli\", args: [\"with-#hash\"] # WinGet: Amazon.AWSCLI").Should().Be("Amazon.AWSCLI", "a # in a string isn't the comment");
        Link("cask \"firefox\" # winget: Mozilla.Firefox\r").Should().Be("Mozilla.Firefox", "a CRLF file");

        Link("brew \"awscli\"").Should().BeNull();
        Link("brew \"awscli\" # see winget.run").Should().BeNull();
        Link("brew \"awscli\" # notwinget: Amazon.AWSCLI").Should().BeNull("only the word on its own");
        Link("brew \"awscli\" # winget: Amazon/AWSCLI").Should().BeNull("not written like a WinGet id");
        Link("brew \"awscli\" # winget: $(rm -rf ~)").Should().BeNull("the file is untrusted");
        Link("brew \"awscli\" # winget: " + new string('a', 200)).Should().BeNull("longer than any id");
        Link("brew \"winget: Amazon.AWSCLI\"").Should().BeNull("the name isn't a comment");
        BrewfileParser.Parse("mas \"Xcode\", id: 497799835 # winget: Foo.Bar").Entries.Single().Link.Should().BeNull("only a formula or cask has one");
    }

    [TestMethod]
    public void Linking_adds_the_comment_keeps_one_already_there_and_replaces_an_older_link()
    {
        string Linked(string line) => PackageLinks.WithLink(line, Formula("awscli"), "Amazon.AWSCLI", "Brewfile").Text!;

        Linked("brew \"awscli\"\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" # pinned for work\n").Should().Be("brew \"awscli\" # pinned for work; winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" # winget: Old.Id\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" # winget: Amazon.AWSCLI\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        Linked("brew \"awscli\" #\n").Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
    }

    [TestMethod]
    public void Linking_changes_only_that_line_keeping_every_other_line_comment_and_crlf()
    {
        const string brewfile = "# my tools\r\ntap \"homebrew/bundle\"\r\nbrew \"git\" # always\r\nbrew \"awscli\"\r\nif OS.mac?\r\n  cask \"firefox\"\r\nend\r\n";

        var (text, problem) = PackageLinks.WithLink(brewfile, Formula("awscli"), "Amazon.AWSCLI", "Brewfile");

        problem.Should().BeNull();
        text.Should().Be("# my tools\r\ntap \"homebrew/bundle\"\r\nbrew \"git\" # always\r\nbrew \"awscli\" # winget: Amazon.AWSCLI\r\nif OS.mac?\r\n  cask \"firefox\"\r\nend\r\n");
        PackageLinks.WithoutLink(text!, Formula("awscli"), "Brewfile").Text.Should().Be(brewfile, "taking the link off leaves the file as it was");
    }

    [TestMethod]
    public void Taking_a_link_off_leaves_the_rest_of_the_comment()
    {
        string Unlinked(string line) => PackageLinks.WithoutLink(line, Cask("firefox"), "Brewfile").Text!;

        Unlinked("cask \"firefox\" # pinned; winget: Mozilla.Firefox\n").Should().Be("cask \"firefox\" # pinned\n");
        Unlinked("cask \"firefox\" # winget: Mozilla.Firefox; pinned\n").Should().Be("cask \"firefox\" # pinned\n");
        Unlinked("cask \"firefox\" # a; winget: Mozilla.Firefox; b\n").Should().Be("cask \"firefox\" # a; b\n");
        Unlinked("cask \"firefox\" # winget: Mozilla.Firefox\n").Should().Be("cask \"firefox\"\n");
        Unlinked("cask \"firefox\" # pinned\n").Should().Be("cask \"firefox\" # pinned\n", "nothing to take off");
    }

    [TestMethod]
    public void A_line_found_by_another_name_a_missing_line_and_a_bad_id_are_handled()
    {
        PackageLinks.WithLink("cask \"homebrew/cask/firefox\"\n", Cask("firefox"), "Mozilla.Firefox", "Brewfile").Text
            .Should().Be("cask \"homebrew/cask/firefox\" # winget: Mozilla.Firefox\n", "a tap's name by its short one");
        PackageLinks.WithLink("brew \"aws\"\n", Formula("awscli"), "Amazon.AWSCLI", "Brewfile", ["aws"]).Text
            .Should().Be("brew \"aws\" # winget: Amazon.AWSCLI\n", "an alias the search knows it by");

        PackageLinks.WithLink("brew \"git\"\n", Formula("awscli"), "Amazon.AWSCLI", "Brewfile")
            .Should().Be(((string?)null, "Brewfile has no line for awscli, so it isn't linked."));
        PackageLinks.WithLink("brew \"awscli\"\n", Formula("awscli"), "Amazon AWSCLI", "Brewfile").Problem
            .Should().Be("Amazon AWSCLI isn't written like a WinGet id, so it isn't linked.");
    }

    // ---- the catalog ----

    [TestMethod]
    public void On_windows_the_winget_item_stands_for_both_and_homebrews_has_no_row()
    {
        var items = Catalog(TargetOs.Windows, "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");

        items.Select(i => i.Id).Should().Equal("git", "Amazon.AWSCLI");
        var aws = items.Single(i => i.Id == "Amazon.AWSCLI");
        aws.Item.Backend.Should().Be(PackageBackend.Winget, "this OS's package, with its own id");
        aws.Linked!.Id.Should().Be("awscli");
        aws.Linked.Item.Backend.Should().Be(PackageBackend.Brew);
        aws.Linked.Native!.Location!.Value.Line.Should().Be(2);
        Applicability.CantCheckHere(aws, new FakeTransport().Target with { Os = TargetOs.Windows }).Should().BeNull("it's checked here");
    }

    [TestMethod]
    public void On_a_mac_and_linux_the_homebrew_item_stands_for_both()
    {
        foreach (var os in new[] { TargetOs.MacOS, TargetOs.Linux })
        {
            var items = Catalog(os, "brew \"awscli\" # winget: Amazon.AWSCLI\n");

            items.Should().ContainSingle(os.ToString());
            items[0].Id.Should().Be("awscli");
            items[0].Linked!.Id.Should().Be("Amazon.AWSCLI");
        }
    }

    [TestMethod]
    public void A_link_whose_winget_package_isnt_in_the_repo_is_no_link_and_without_an_os_nothing_folds()
    {
        var stale = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Amazon.AWSCLI\n", winget: null);
        stale.Should().ContainSingle().Which.Linked.Should().BeNull("the WinGet package was taken out: the Homebrew one is a row of its own again");

        var other = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Other.Thing\n");
        other.Select(i => i.Id).Should().BeEquivalentTo(["awscli", "Amazon.AWSCLI"]);
        other.Should().OnlyContain(i => i.Linked == null);

        Catalog(null, "brew \"awscli\" # winget: Amazon.AWSCLI\n").Should().HaveCount(2);
    }

    [TestMethod]
    public void Two_lines_linking_one_winget_package_give_it_to_the_first_and_ids_match_without_case()
    {
        var items = Catalog(TargetOs.MacOS, "brew \"awscli\" # winget: amazon.awscli\nbrew \"aws-shell\" # winget: Amazon.AWSCLI\n");

        items.Single(i => i.Id == "awscli").Linked!.Id.Should().Be("Amazon.AWSCLI");
        items.Single(i => i.Id == "aws-shell").Linked.Should().BeNull();
        items.Should().HaveCount(2);
    }

    [TestMethod]
    public void A_spec_entry_on_either_side_keeps_its_id_and_note()
    {
        const string spec = "items:\n  - id: awscli\n    kind: package\n    backend: brew\n    note: for the deploy scripts\n";
        var items = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Amazon.AWSCLI\n", spec: spec);

        var aws = items.Should().ContainSingle().Which;
        aws.Id.Should().Be("Amazon.AWSCLI");
        aws.Linked!.Id.Should().Be("awscli");
        aws.Linked.InSpec.Should().BeTrue();
        aws.Linked.Item.Note.Should().Be("for the deploy scripts");
    }

    [TestMethod]
    public void The_workspace_lists_one_item_per_app_and_knows_every_package_for_what_is_already_listed()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var items = Catalog(TargetOs.Windows, "brew \"awscli\" # winget: Amazon.AWSCLI\n");
        var workspace = new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), items, []);

        workspace.Items.Should().ContainSingle();
        workspace.AllItems.Select(i => i.Id).Should().Equal("Amazon.AWSCLI", "awscli");
        new RepoActions(workspace).AlreadyListed(new PackageHit(Formula("awscli"), "awscli"), new PackageDestination("Brewfile", null))
            .Should().Be("awscli is already in Brewfile.", "the linked package is still in the repo");
        new RepoActions(workspace).ForeignPackages.Should().BeEmpty("a linked Homebrew package isn't one to find a Windows package for");
    }

    // ---- writing ----

    private static string Path(TargetOs os, string file) => os == TargetOs.Windows ? $"/repo\\{file}" : $"/repo/{file}";

    private static (RepoActions Actions, FakeTransport Transport) Repo(TargetOs os, string brewfile, string? winget = null, string spec = "items: []\n")
    {
        var transport = new FakeTransport().WithFile(Path(os, "hermitcrab.yaml"), spec).WithFile(Path(os, "Brewfile"), brewfile);
        if (winget is not null)
        {
            transport.WithFile(Path(os, "configuration.dsc.yaml"), winget);
        }

        transport.Target = transport.Target with { Os = os, HomeDirectory = os == TargetOs.Windows ? "C:\\Users\\t" : "/Users/t" };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"));
        return (new RepoActions(new Workspace(context, Catalog(os, brewfile, winget, spec), [])), transport);
    }

    private static string Reloaded(FakeTransport transport, TargetOs os) => transport.Files[Path(os, "Brewfile")];

    [TestMethod]
    public async Task Adding_a_package_with_its_pair_links_the_two_and_they_load_as_one_item()
    {
        var (actions, transport) = Repo(TargetOs.MacOS, "brew \"git\"\n");

        var result = await actions.AddPackagesAsync(
        [
            new PackageAddition(new PackageHit(Cask("firefox"), "firefox"), new PackageDestination("Brewfile", null)) { Counterpart = Winget("Mozilla.Firefox") },
            new PackageAddition(new PackageHit(Winget("Mozilla.Firefox"), "Mozilla Firefox"), new PackageDestination("configuration.dsc.yaml", null, ThisMachine: false)),
        ]);

        result.Problem.Should().BeNull();
        result.Summary.Should().EndWith("Linked cask \"firefox\" in Brewfile to Mozilla.Firefox, so the two show as one.");
        var brewfile = Reloaded(transport, TargetOs.MacOS);
        brewfile.Should().Be("brew \"git\"\ncask \"firefox\" # winget: Mozilla.Firefox\n");
        Catalog(TargetOs.MacOS, brewfile, transport.Files["/repo/configuration.dsc.yaml"]).Select(i => (i.Id, i.Linked?.Id))
            .Should().Equal(("git", null), ("firefox", "Mozilla.Firefox"));
    }

    [TestMethod]
    public async Task On_windows_adding_the_winget_package_for_another_oses_links_the_original_line_in_place()
    {
        const string brewfile = "brew \"git\"\r\nbrew \"awscli\" # for deploys\r\n";
        var (actions, transport) = Repo(TargetOs.Windows, brewfile);

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(new PackageHit(Winget("Amazon.AWSCLI"), "AWS CLI"), new PackageDestination("configuration.dsc.yaml", null)) { Counterpart = Formula("awscli") }]);

        result.Problem.Should().BeNull();
        Reloaded(transport, TargetOs.Windows).Should().Be("brew \"git\"\r\nbrew \"awscli\" # for deploys; winget: Amazon.AWSCLI\r\n", "CRLF, the other line and the comment stay");
        transport.Files[Path(TargetOs.Windows, "configuration.dsc.yaml")].Should().Contain("id: Amazon.AWSCLI");
    }

    [TestMethod]
    public async Task A_package_in_the_repo_already_is_only_linked_and_nothing_else_is_written()
    {
        var (actions, transport) = Repo(TargetOs.Windows, "brew \"awscli\"\n", AwsCli);
        var addition = new PackageAddition(new PackageHit(Winget("Amazon.AWSCLI"), "AWS CLI"), new PackageDestination("configuration.dsc.yaml", null)) { Counterpart = Formula("awscli") };

        actions.LinksOnly(addition).Should().BeTrue();
        actions.LinkFile(addition.Package.Ref, addition.Counterpart!).Should().Be("Brewfile");
        var result = await actions.AddPackagesAsync([addition]);

        result.Problem.Should().BeNull();
        result.Summary.Should().Be("Linked brew \"awscli\" in Brewfile to Amazon.AWSCLI, so the two show as one.");
        transport.Files[Path(TargetOs.Windows, "configuration.dsc.yaml")].Should().Be(AwsCli, "already listed: not written again");
        Reloaded(transport, TargetOs.Windows).Should().Be("brew \"awscli\" # winget: Amazon.AWSCLI\n");
        transport.Files.Keys.Should().BeEquivalentTo([Path(TargetOs.Windows, "hermitcrab.yaml"), Path(TargetOs.Windows, "Brewfile"), Path(TargetOs.Windows, "configuration.dsc.yaml")]);
        transport.Files[Path(TargetOs.Windows, "hermitcrab.yaml")].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task On_a_mac_a_listed_formula_found_for_a_winget_package_is_linked_on_its_own_line()
    {
        var (actions, transport) = Repo(TargetOs.MacOS, "brew \"git\"\nbrew \"awscli\"\n", AwsCli);

        var result = await actions.AddPackagesAsync(
            [new PackageAddition(new PackageHit(Formula("awscli"), "awscli"), new PackageDestination("Brewfile", null)) { Counterpart = Winget("Amazon.AWSCLI") }]);

        result.Problem.Should().BeNull();
        Reloaded(transport, TargetOs.MacOS).Should().Be("brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n");
    }

    [TestMethod]
    public async Task A_link_that_cant_be_made_writes_nothing_at_all()
    {
        var (actions, transport) = Repo(TargetOs.MacOS, "brew \"git\"\n");
        var before = transport.Files.ToDictionary(f => f.Key, f => f.Value);

        var notInRepo = await actions.AddPackagesAsync(
            [new PackageAddition(new PackageHit(Cask("firefox"), "firefox"), new PackageDestination("Brewfile", null)) { Counterpart = Winget("Mozilla.Firefox") }]);
        var notAPair = await actions.AddPackagesAsync(
            [new PackageAddition(new PackageHit(Cask("firefox"), "firefox"), new PackageDestination("Brewfile", null)) { Counterpart = Formula("git") }]);

        notInRepo.Problem.Should().Be("Mozilla.Firefox isn't in the repo, so cask \"firefox\" can't be linked to it.");
        notAPair.Problem.Should().Be("firefox and git can't be linked: a link is between a Homebrew package and a WinGet one.");
        transport.Files.Should().BeEquivalentTo(before, "the cask isn't added either: the batch writes everything or nothing");
    }

    [TestMethod]
    public async Task A_winget_package_linked_to_another_line_already_isnt_linked_again_but_the_same_link_is_fine()
    {
        const string brewfile = "brew \"awscli\" # winget: Amazon.AWSCLI\nbrew \"awsv2\"\n";
        var (actions, transport) = Repo(TargetOs.Windows, brewfile, AwsCli);
        var before = transport.Files.ToDictionary(f => f.Key, f => f.Value);
        var awscli = new PackageHit(Winget("Amazon.AWSCLI"), "AWS CLI");

        var other = await actions.AddPackagesAsync(
            [new PackageAddition(awscli, new PackageDestination("configuration.dsc.yaml", null)) { Counterpart = Formula("awsv2") }]);
        var same = await actions.AddPackagesAsync(
            [new PackageAddition(awscli, new PackageDestination("configuration.dsc.yaml", null)) { Counterpart = Formula("awscli") }]);

        other.Problem.Should().Be("Amazon.AWSCLI is linked to brew \"awscli\" already, so brew \"awsv2\" isn't linked to it.");
        same.Problem.Should().BeNull("confirming the link the repo has is no conflict");
        transport.Files.Should().BeEquivalentTo(before, "the first writes nothing, and the second finds the link there already");
    }

    // ---- removing ----

    private const string GitAndAwsCli = "properties:\n  configurationVersion: 0.2.0\n  resources:\n"
        + "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Git.Git\n      settings:\n        id: Git.Git\n        source: winget\n"
        + "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";

    [TestMethod]
    public async Task On_windows_removing_only_the_winget_package_takes_the_link_off_the_brewfile_line_that_stays()
    {
        const string brewfile = "brew \"git\"\r\nbrew \"awscli\" # for deploys; winget: Amazon.AWSCLI\r\n";
        var (actions, transport) = Repo(TargetOs.Windows, brewfile, GitAndAwsCli);
        var aws = Catalog(TargetOs.Windows, brewfile, GitAndAwsCli).Single(i => i.Id == "Amazon.AWSCLI");
        aws.Linked!.Id.Should().Be("awscli");

        var result = await actions.RemoveAsync(aws);

        result.Problem.Should().BeNull();
        result.Summary.Should().StartWith("Removed Amazon.AWSCLI from configuration.dsc.yaml.")
            .And.EndWith("brew \"awscli\" stays in Brewfile, for macOS and Linux, no longer linked.");
        Reloaded(transport, TargetOs.Windows).Should().Be("brew \"git\"\r\nbrew \"awscli\" # for deploys\r\n", "only the link goes: the line, its comment and CRLF stay");
        var configuration = transport.Files[Path(TargetOs.Windows, "configuration.dsc.yaml")];
        configuration.Should().Contain("Git.Git").And.NotContain("Amazon.AWSCLI");
        Catalog(TargetOs.Windows, Reloaded(transport, TargetOs.Windows), configuration).Single(i => i.Id == "awscli").Linked.Should().BeNull();
    }

    [TestMethod]
    public async Task Removing_both_takes_each_out_of_its_own_file_and_the_spec_in_one_go()
    {
        const string brewfile = "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n";
        const string spec = "items:\n  - id: awscli\n    kind: package\n    backend: brew\n    note: For deploys.\n";
        var (actions, transport) = Repo(TargetOs.Windows, brewfile, GitAndAwsCli, spec);
        var aws = Catalog(TargetOs.Windows, brewfile, GitAndAwsCli, spec).Single(i => i.Id == "Amazon.AWSCLI");

        var result = await actions.RemoveAsync(aws, withLinked: true);

        result.Problem.Should().BeNull();
        result.Summary.Should().StartWith("Removed Amazon.AWSCLI and awscli from ").And.NotContain("no longer linked").And.NotContain("for Windows");
        Reloaded(transport, TargetOs.Windows).Should().Be("brew \"git\"\n");
        transport.Files[Path(TargetOs.Windows, "configuration.dsc.yaml")].Should().NotContain("Amazon.AWSCLI");
        transport.Files[Path(TargetOs.Windows, "hermitcrab.yaml")].Should().Be("items: []\n", "the note on the Homebrew side goes with it");
    }

    /// <summary>The configuration's only package goes as in a single removal, leaving <c>resources: []</c>, with or
    /// without its Homebrew side.</summary>
    [TestMethod]
    [DataRow(true, "brew \"git\"\n")]
    [DataRow(false, "brew \"git\"\nbrew \"awscli\"\n")]
    public async Task The_configurations_only_package_can_be_removed_with_or_without_its_link(bool both, string brewfileAfter)
    {
        const string brewfile = "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n";
        var (actions, transport) = Repo(TargetOs.Windows, brewfile, AwsCli);
        var aws = Catalog(TargetOs.Windows, brewfile, AwsCli).Single(i => i.Id == "Amazon.AWSCLI");

        var result = await actions.RemoveAsync(aws, withLinked: both);

        result.Problem.Should().BeNull();
        Reloaded(transport, TargetOs.Windows).Should().Be(brewfileAfter);
        transport.Files[Path(TargetOs.Windows, "configuration.dsc.yaml")].Should().Be("properties:\n  configurationVersion: 0.2.0\n  resources: []\n");
    }

    [TestMethod]
    public async Task On_a_mac_removing_only_the_homebrew_package_takes_its_line_and_the_link_and_the_winget_one_stays()
    {
        const string brewfile = "brew \"git\"\nbrew \"awscli\" # winget: Amazon.AWSCLI\n";
        var (actions, transport) = Repo(TargetOs.MacOS, brewfile, GitAndAwsCli);
        var aws = Catalog(TargetOs.MacOS, brewfile, GitAndAwsCli).Single(i => i.Id == "awscli");

        var result = await actions.RemoveAsync(aws);

        result.Problem.Should().BeNull();
        result.Summary.Should().StartWith("Removed awscli from the Brewfile.").And.EndWith("Amazon.AWSCLI stays in configuration.dsc.yaml, for Windows.");
        Reloaded(transport, TargetOs.MacOS).Should().Be("brew \"git\"\n");
        var configuration = transport.Files[Path(TargetOs.MacOS, "configuration.dsc.yaml")];
        configuration.Should().Be(GitAndAwsCli);
        Catalog(TargetOs.MacOS, Reloaded(transport, TargetOs.MacOS), configuration).Should().Contain(i => i.Id == "Amazon.AWSCLI" && i.Linked == null,
            "it's its own item again, for Windows");
    }
}
