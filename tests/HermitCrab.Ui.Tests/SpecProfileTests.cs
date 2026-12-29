using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// The Spec view in a repo with profiles (<see cref="SpecRig.BuildProfiles"/>): each file tagged with the profiles it's
/// for, an item's or template block's first line tagged where it's for other profiles than its file, this machine's
/// profile marked, and <c>p</c> stepping the filter through all, every machine and each profile. A repo without profiles
/// has none of it.
/// </summary>
[TestClass]
public sealed class SpecProfileTests
{
    private static readonly KeyPress P = KeyPress.Of('p');

    private static async Task<ShellViewModel> OpenSpec(StatusRig.Rig rig)
    {
        var shell = await SpecRig.Shell(rig);
        await shell.HandleKeyAsync(KeyPress.Of(']'));
        return shell;
    }

    private static List<string> Shown(SpecViewModel spec) => [.. spec.Nodes.SelectMany(n => n.Children).Select(n => n.Label)];

    private static async Task<SpecViewModel> ShowFile(ShellViewModel shell, string path)
    {
        await shell.Spec.SelectAsync(shell.Spec.Nodes.SelectMany(n => n.Children).Single(n => n.File!.Path == path));
        return shell.Spec;
    }

    [TestMethod]
    public async Task Each_file_is_tagged_with_its_profiles_and_a_shared_one_with_every_machine()
    {
        var spec = (await OpenSpec(SpecRig.BuildProfiles())).Spec;

        spec.Nodes.SelectMany(n => n.Children).Select(n => (n.Label, n.Tag, n.IsMine)).Should().Equal(
            ("hermitcrab.yaml", "shared", false),
            ("Brewfile", "shared", false),
            ("Brewfile.work", "work", true),
            ("Brewfile.home", "home", false),
            ("config.toml.tmpl", "shared", false),
            ("install-packages.sh", "shared", false),
            ("caps-to-escape.sh", "home", false),
            ("test-mac.yaml", "", false));
        spec.Nodes.Should().AllSatisfy(g => g.Tag.Should().BeEmpty("a group has no tag"));
    }

    [TestMethod]
    public async Task An_items_first_line_is_tagged_with_its_profiles_and_this_machines_marked()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), "hermitcrab.yaml");

        spec.Lines.Where(l => l.Tag.Length > 0).Select(l => (l.Number, l.Tag, l.IsMine)).Should().Equal((6, "work", true), (11, "home", false));
        spec.Lines.Where(l => l.Profiles.Count > 0).Select(l => l.Number).Should().Equal(6, 7, 8, 9, 11, 12, 13, 14, 15, 16);
        spec.Lines.Single(l => l.Number == 3).Profiles.Should().BeEmpty("ripgrep is every machine's");
        spec.Lines.Should().AllSatisfy(l => l.IsMuted.Should().BeFalse("the filter starts at all"));
    }

    [TestMethod]
    public async Task A_line_of_a_profile_file_isnt_tagged_as_the_file_is()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), "Brewfile.work");

        spec.Lines.Single().Profiles.Should().Equal("work");
        spec.Lines.Single().Tag.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_mise_template_reads_unrendered_so_its_profile_blocks_lines_are_tagged()
    {
        var spec = await ShowFile(await OpenSpec(SpecRig.BuildProfiles()), "dot_config/mise/config.toml.tmpl");

        spec.Lines.Where(l => l.Tag.Length > 0).Select(l => (l.Number, l.Tag)).Should().Equal((4, "work"));
    }

    [TestMethod]
    public async Task P_steps_all_every_machine_each_profile_and_round_and_capital_p_goes_back()
    {
        var shell = await OpenSpec(SpecRig.BuildProfiles());
        var spec = shell.Spec;
        spec.Profiles.Should().Equal("work", "home");

        var seen = new List<string> { spec.FilesCaption };
        for (var i = 0; i < 4; i++)
        {
            await shell.HandleKeyAsync(P);
            seen.Add(spec.FilesCaption);
        }

        seen.Should().Equal("p profile: all", "p profile: shared", "p profile: work (this machine)", "p profile: home", "p profile: all");
        await shell.HandleKeyAsync(KeyPress.Of('P'));
        spec.Filter.Should().Be(ProfileFilter.For("home"));
        shell.Hints(LayoutMode.Wide).Should().Contain(("p", "profile"));
    }

    [TestMethod]
    public async Task Every_machine_shows_the_shared_files_and_mutes_the_profiles_items()
    {
        var shell = await OpenSpec(SpecRig.BuildProfiles());
        var spec = await ShowFile(shell, "hermitcrab.yaml");

        await shell.HandleKeyAsync(P);

        spec.Filter.Should().Be(ProfileFilter.EveryMachine);
        Shown(spec).Should().Equal("hermitcrab.yaml", "Brewfile", "config.toml.tmpl", "install-packages.sh");
        spec.Lines.Where(l => l.IsMuted).Select(l => l.Number).Should().Equal(6, 7, 8, 9, 11, 12, 13, 14, 15, 16);
        spec.Caption.Should().EndWith(" · showing shared");
    }

    [TestMethod]
    public async Task A_profile_shows_its_files_and_the_shared_files_with_lines_for_it_and_mutes_the_rest()
    {
        var shell = await OpenSpec(SpecRig.BuildProfiles());
        var spec = await ShowFile(shell, "hermitcrab.yaml");

        await shell.HandleKeyAsync(P);
        await shell.HandleKeyAsync(P);

        spec.Filter.Should().Be(ProfileFilter.For("work"));
        Shown(spec).Should().Equal("hermitcrab.yaml", "Brewfile.work", "config.toml.tmpl");
        spec.Lines.Where(l => !l.IsMuted).Select(l => l.Number).Should().Equal(6, 7, 8, 9);

        await shell.HandleKeyAsync(P);

        Shown(spec).Should().Equal("hermitcrab.yaml", "Brewfile.home", "caps-to-escape.sh");
        spec.Lines.Where(l => !l.IsMuted).Select(l => l.Number).Should().Equal(11, 12, 13, 14, 15, 16);
    }

    [TestMethod]
    public async Task A_file_the_filter_leaves_out_gives_way_to_the_first_it_keeps()
    {
        var shell = await OpenSpec(SpecRig.BuildProfiles());
        var spec = await ShowFile(shell, "Brewfile");

        await shell.HandleKeyAsync(P);
        await shell.HandleKeyAsync(P);

        spec.SelectedPath.Should().Be("hermitcrab.yaml", "the shared Brewfile has nothing for work");
        spec.Lines.Should().NotBeEmpty();
    }

    [TestMethod]
    public async Task A_repo_without_profiles_has_no_tags_no_filter_and_p_does_nothing()
    {
        var shell = await OpenSpec(SpecRig.BuildWithoutProfiles());
        var spec = shell.Spec;

        spec.HasProfiles.Should().BeFalse();
        spec.FilesCaption.Should().BeEmpty();
        spec.Nodes.SelectMany(n => n.Children).Should().AllSatisfy(n => n.Tag.Should().BeEmpty());
        spec.Lines.Should().AllSatisfy(l => l.Tag.Should().BeEmpty());
        Shown(spec).Should().Equal("hermitcrab.yaml", "Brewfile", "configuration.dsc.yaml", "config.toml", "install-packages.sh", "install-packages.ps1", "caps-to-escape.sh", "test-mac.yaml");

        var caption = spec.Caption;
        await shell.HandleKeyAsync(P);

        spec.Filter.Should().Be(ProfileFilter.All);
        spec.Caption.Should().Be(caption);

        await spec.CycleProfileAsync();
        spec.Filter.Should().Be(ProfileFilter.All, "the view model steps no filter without profiles, whoever asks");
        shell.Hints(LayoutMode.Wide).Select(h => h.Key).Should().NotContain("p");
    }

    [TestMethod]
    public async Task A_profile_block_in_mise_s_template_alone_doesnt_give_a_repo_profiles()
    {
        var rig = SpecRig.BuildWithoutProfiles();
        rig.Transport.WithFile("/repo/dot_config/mise/config.toml", SpecRig.MiseTemplate);
        var spec = await ShowFile(await OpenSpec(rig), "dot_config/mise/config.toml");

        spec.HasProfiles.Should().BeFalse("the repo asks no profile question and no item names one");
        spec.Lines.Should().AllSatisfy(l => l.Tag.Should().BeEmpty());
    }
}
