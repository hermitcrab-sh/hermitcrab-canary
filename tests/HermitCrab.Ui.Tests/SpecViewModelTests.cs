using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// The view keys <c>]</c> and <c>[</c>, and the Spec view over <see cref="SpecRig"/>'s repo: which files it lists and
/// how it marks them for this machine, the Status selection's lines, the uncommitted ones, its keys, and <c>e</c>
/// handing the file to an editor.
/// </summary>
[TestClass]
public sealed class SpecViewModelTests
{
    private static readonly KeyPress Next = KeyPress.Of(']');
    private static readonly KeyPress Previous = KeyPress.Of('[');
    private static readonly KeyPress Escape = KeyPress.Named(KeyName.Escape);
    private static readonly KeyPress Tab = KeyPress.Named(KeyName.Tab);

    private static async Task<List<ShellView>> Walk(ShellViewModel shell, KeyPress key, int times)
    {
        var seen = new List<ShellView>();
        for (var i = 0; i < times; i++)
        {
            await shell.HandleKeyAsync(key);
            seen.Add(shell.View);
        }

        return seen;
    }

    [TestMethod]
    public async Task Close_bracket_steps_through_the_views_in_tab_order_and_round_again()
    {
        var shell = await SpecRig.Shell(SpecRig.Build(), settings: true);

        (await Walk(shell, Next, 5)).Should().Equal(ShellView.Spec, ShellView.Log, ShellView.Settings, ShellView.Status, ShellView.Spec);
    }

    [TestMethod]
    public async Task Open_bracket_steps_back_and_round_the_other_way()
    {
        var shell = await SpecRig.Shell(SpecRig.Build(), settings: true);

        (await Walk(shell, Previous, 5)).Should().Equal(ShellView.Settings, ShellView.Log, ShellView.Spec, ShellView.Status, ShellView.Settings);
    }

    [TestMethod]
    public async Task Without_preferences_the_brackets_skip_settings()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());

        (await Walk(shell, Next, 3)).Should().Equal(ShellView.Spec, ShellView.Log, ShellView.Status);
        (await Walk(shell, Previous, 2)).Should().Equal(ShellView.Log, ShellView.Spec);
        shell.NextView(1).Should().Be(ShellView.Log);
    }

    [TestMethod]
    public async Task The_brackets_are_commands_with_their_own_keys_in_the_hints_and_the_palette()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());

        shell.Commands.Single(c => c.Id == "view.next").Key.Should().Be("]");
        shell.Commands.Single(c => c.Id == "view.prev").Key.Should().Be("[");
        shell.Commands.Single(c => c.Id == "view.next").Label().Should().Be("Next view · Spec");
        shell.Hints(LayoutMode.Wide).Should().Contain(("[ ]", "views"));
        shell.Commands.Where(c => c.Key.Length > 0).GroupBy(c => c.Key).Where(g => g.Count() > 1).Should().BeEmpty();
    }

    [TestMethod]
    public async Task The_brackets_type_into_the_command_line_rather_than_switch_views()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        await shell.HandleKeyAsync(KeyPress.Of(':'));

        await shell.HandleKeyAsync(Next);

        shell.View.Should().Be(ShellView.Status);
        shell.CommandLine.Text.Should().Be("]");
    }

    [TestMethod]
    public async Task The_spec_view_lists_the_files_hermitcrab_uses_grouped_and_marked_for_this_mac_of_the_work_profile()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());

        await shell.HandleKeyAsync(Next);

        var spec = shell.Spec;
        spec.Nodes.Select(n => n.Label).Should().Equal("Spec", "Packages", "mise", "chezmoi scripts", "Machines");
        spec.Nodes.SelectMany(n => n.Children).Select(n => (n.File!.Path, n.File.Applies, n.Mark)).Should().Equal(
            ("hermitcrab.yaml", true, "✓"),
            ("Brewfile", true, "~"),
            ("Brewfile.work", true, "✓"),
            ("Brewfile.home", false, "+"),
            ("configuration.dsc.yaml", false, ""),
            ("dot_config/mise/config.toml", true, "✓"),
            (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", true, "✓"),
            (".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", false, ""),
            (".chezmoiscripts/run_onchange_caps-to-escape.sh.tmpl", true, "✓"),
            ("fleet/test-mac.yaml", true, "✓"));
        spec.Nodes.SelectMany(n => n.Children).Single(n => n.File!.Path == "Brewfile.home").File!.For.Should().Be("home profile · macOS and Linux");
        spec.Nodes.SelectMany(n => n.Children).Select(n => n.Label).Should().Equal("hermitcrab.yaml", "Brewfile", "Brewfile.work", "Brewfile.home",
            "configuration.dsc.yaml", "config.toml", "install-packages.sh", "install-packages.ps1", "caps-to-escape.sh", "test-mac.yaml");
    }

    [TestMethod]
    public async Task On_windows_the_winget_files_and_powershell_scripts_apply_and_the_brewfiles_dont()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        foreach (var file in new[] { "hermitcrab.yaml", "Brewfile", "Brewfile.work", "configuration.dsc.yaml", "configuration.work.dsc.yaml", "configuration.home.dsc.yaml",
                     ".chezmoiscripts\\run_onchange_before_install-packages.sh.tmpl", ".chezmoiscripts\\run_onchange_before_install-packages.ps1.tmpl" })
        {
            transport.WithFile($"C:\\repo\\{file}", "x\n");
        }

        var context = new CheckContext(transport, transport.Target, "C:\\repo", new FleetState("test-pc")) { Profile = "work" };
        var workspace = new Workspace(context, [], []) { RepoProfiles = ["work", "home"] };

        var files = await SpecFiles.ListAsync(workspace);

        files.Select(f => (f.Path, f.Applies)).Should().Equal(
            ("hermitcrab.yaml", true),
            ("Brewfile", false),
            ("Brewfile.work", false),
            ("configuration.dsc.yaml", true),
            ("configuration.work.dsc.yaml", true),
            ("configuration.home.dsc.yaml", false),
            (".chezmoiscripts/run_onchange_before_install-packages.sh.tmpl", false),
            (".chezmoiscripts/run_onchange_before_install-packages.ps1.tmpl", true));
    }

    [TestMethod]
    public async Task The_fleet_file_isnt_a_change_as_the_save_step_doesnt_count_it()
    {
        var rig = SpecRig.Build();

        var changes = await SpecFiles.ChangesAsync(rig.Workspace.Context);

        changes.Should().BeEquivalentTo(new Dictionary<string, FileChange> { ["Brewfile"] = FileChange.Modified, ["Brewfile.home"] = FileChange.New });
    }

    [TestMethod]
    public async Task The_status_selection_opens_its_brewfile_at_its_line_and_only_that_line_is_marked()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));

        await shell.HandleKeyAsync(Next);

        var spec = shell.Spec;
        spec.SelectedPath.Should().Be("Brewfile");
        spec.ContentTitle.Should().Be("[2] Brewfile");
        spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(3);
        spec.Lines.Single(l => l.IsItem).Text.Should().Be("brew \"ripgrep\"");
        spec.MarkedItem.Should().Be("ripgrep");
        spec.FirstItemLine.Should().Be(3);
        spec.Lines.Select(l => l.Number).Should().Equal(1, 2, 3, 4);
    }

    [TestMethod]
    public async Task In_hermitcrab_yaml_the_items_whole_entry_is_marked_but_not_the_blank_line_and_comment_before_the_next()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));
        await shell.HandleKeyAsync(Next);

        await shell.Spec.SelectAsync(shell.Spec.Nodes[0].Children[0]);

        shell.Spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(3, 4, 5, 6);
    }

    [TestMethod]
    public async Task A_settings_entry_runs_to_the_end_of_the_file_and_opens_before_its_script()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "caps-to-escape"));

        await shell.HandleKeyAsync(Next);

        shell.Spec.SelectedPath.Should().Be("hermitcrab.yaml");
        shell.Spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal(9, 10, 11, 12, 13);

        await shell.Spec.SelectAsync(shell.Spec.Nodes[3].Children[2]);
        shell.Spec.Lines.Where(l => l.IsItem).Select(l => l.Number).Should().Equal([1, 2], "a setting's own script is all its");
    }

    [TestMethod]
    public async Task An_item_no_file_lists_marks_nothing()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == ".zshrc"));

        await shell.HandleKeyAsync(Next);

        shell.Spec.SelectedPath.Should().Be("hermitcrab.yaml");
        shell.Spec.Lines.Should().NotContain(l => l.IsItem);
        shell.Spec.MarkedItem.Should().BeNull();
    }

    [TestMethod]
    public async Task The_uncommitted_lines_are_marked_and_counted_and_a_new_file_is_new_throughout()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        await shell.HandleKeyAsync(Next);
        var spec = shell.Spec;

        await spec.SelectAsync(spec.Nodes[1].Children.Single(n => n.Label == "Brewfile"));
        spec.Lines.Where(l => l.IsChanged).Select(l => l.Number).Should().Equal(3);
        spec.Caption.Should().Be("applies here · macOS and Linux · 1 line changed, not committed");

        await spec.SelectAsync(spec.Nodes[1].Children.Single(n => n.Label == "Brewfile.home"));
        spec.Lines.Should().OnlyContain(l => l.IsChanged);
        spec.Caption.Should().Be("not for this machine · home profile · macOS and Linux · new, not committed");

        await spec.SelectAsync(spec.Nodes[0].Children[0]);
        spec.Lines.Should().NotContain(l => l.IsChanged);
        spec.Caption.Should().Be("applies here · every machine");
    }

    [TestMethod]
    public async Task Lines_taken_out_after_the_last_line_show_as_an_unnumbered_end()
    {
        var rig = StatusRig.Build(items: [SpecRig.Ripgrep], profile: "work", repoProfiles: ["work", "home"]);
        rig.Transport.Expect(c => c.Executable == "git" && c.Arguments.Contains("diff") && c.Arguments.Contains("Brewfile"),
            Results.Ok("@@ -5,2 +4,0 @@\n-brew \"wget\"\n-brew \"curl\"\n"));
        var shell = await SpecRig.Shell(SpecRig.Build(rig));
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));

        await shell.HandleKeyAsync(Next);

        shell.Spec.Lines.Should().HaveCount(5);
        shell.Spec.Lines[^1].Should().Match<SpecLine>(l => l.IsEnd && l.NumberText == "" && l.Change == "-" && l.RemovedBefore == 2);
        shell.Spec.Lines[3].NumberText.Should().Be("4");
        shell.Spec.Caption.Should().EndWith("2 lines changed, not committed");
    }

    [TestMethod]
    public async Task A_group_shows_what_its_files_are_for()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        await shell.HandleKeyAsync(Next);

        await shell.Spec.SelectAsync(shell.Spec.Nodes[1]);

        shell.Spec.Lines.Should().BeEmpty();
        shell.Spec.ContentTitle.Should().Be("[2] Packages");
        shell.Spec.About.Should().StartWith("What Homebrew and WinGet install");
    }

    [TestMethod]
    public async Task Tab_and_enter_go_to_the_file_esc_back_to_the_files_and_then_to_status()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        await shell.HandleKeyAsync(Next);
        shell.Spec.Focus.Should().Be(SpecPane.Files);

        await shell.HandleKeyAsync(Tab);
        shell.Spec.Focus.Should().Be(SpecPane.Content);
        await shell.HandleKeyAsync(Escape);
        shell.Spec.Focus.Should().Be(SpecPane.Files);
        await shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        shell.Spec.Focus.Should().Be(SpecPane.Content);
        await shell.HandleKeyAsync(Escape);
        await shell.HandleKeyAsync(Escape);

        shell.View.Should().Be(ShellView.Status);
    }

    [TestMethod]
    public async Task J_and_k_move_through_the_files_and_the_file_on_show_follows()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        await shell.HandleKeyAsync(Next);
        shell.Spec.SelectedPath.Should().Be("hermitcrab.yaml");

        await shell.HandleKeyAsync(KeyPress.Of('j'));
        await shell.HandleKeyAsync(KeyPress.Of('j'));
        await shell.Spec.Showing;

        shell.Spec.SelectedPath.Should().Be("Brewfile");
        shell.Spec.Lines.Should().HaveCount(4);
    }

    [TestMethod]
    public async Task The_files_tree_and_the_files_scroller_take_their_own_moving_keys()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        await shell.HandleKeyAsync(Next);

        shell.OwnerOf(KeyPress.Of('j')).Should().Be(KeyOwner.Control);
        shell.OwnerOf(KeyPress.Of('l')).Should().Be(KeyOwner.Control, "the tree folds its groups");
        shell.OwnerOf(Next).Should().Be(KeyOwner.Shell);
        shell.OwnerOf(KeyPress.Of('e')).Should().Be(KeyOwner.Shell);
        await shell.HandleKeyAsync(Tab);
        shell.OwnerOf(KeyPress.Named(KeyName.PageDown)).Should().Be(KeyOwner.Control);
        shell.OwnerOf(KeyPress.Of('G')).Should().Be(KeyOwner.Control);
        shell.OwnerOf(KeyPress.Of('l')).Should().Be(KeyOwner.Shell);
    }

    [TestMethod]
    public async Task E_hands_the_file_on_show_to_the_editor()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        var edited = new List<string>();
        shell.EditFile = path =>
        {
            edited.Add(path);
            return true;
        };
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));
        await shell.HandleKeyAsync(Next);

        await shell.HandleKeyAsync(KeyPress.Of('e'));

        edited.Should().Equal("/repo/Brewfile");
    }

    [TestMethod]
    public async Task E_without_an_editor_says_so_and_where_the_file_is()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        shell.EditFile = _ => false;
        await shell.HandleKeyAsync(Next);

        await shell.HandleKeyAsync(KeyPress.Of('e'));

        shell.Status.Message.Should().Be("No editor found: set $EDITOR (or $VISUAL). The file is at /repo/hermitcrab.yaml");
    }

    [TestMethod]
    public async Task E_on_a_group_asks_for_a_file()
    {
        var shell = await SpecRig.Shell(SpecRig.Build());
        var edited = 0;
        shell.EditFile = _ => ++edited > 0;
        await shell.HandleKeyAsync(Next);
        await shell.Spec.SelectAsync(shell.Spec.Nodes[1]);

        await shell.HandleKeyAsync(KeyPress.Of('e'));

        edited.Should().Be(0);
        shell.Status.Message.Should().Be("Choose a file to edit first.");
    }

    [TestMethod]
    public async Task The_machines_group_lists_every_fleet_file_last_without_the_save_steps_changed_mark()
    {
        var shell = await SpecRig.Shell(SpecRig.WithFleet(SpecRig.Build()));

        await shell.HandleKeyAsync(Next);

        var spec = shell.Spec;
        spec.Nodes.Select(n => n.Label).Should().Equal("Spec", "Packages", "mise", "chezmoi scripts", "Machines");
        spec.Nodes[^1].Children.Select(n => (n.Label, n.IsMuted, n.Mark, n.Tag)).Should().Equal(
            ("test-mac.yaml", false, "✓", ""),
            ("build-box.yaml", true, "", ""));
    }

    [TestMethod]
    public async Task A_fleet_file_shows_read_only_and_e_says_hermitcrab_writes_it()
    {
        var shell = await SpecRig.Shell(SpecRig.WithFleet(SpecRig.Build()));
        var edited = 0;
        shell.EditFile = _ => ++edited > 0;
        await shell.HandleKeyAsync(Next);

        await shell.Spec.SelectAsync(shell.Spec.Nodes[^1].Children[0]);

        shell.Spec.Lines.Select(l => l.Text).Should().Contain(["host: test-mac", "  ripgrep: ok"], "it's the file the check wrote");
        shell.Spec.Lines.Should().NotContain(l => l.IsChanged, "the save step leaves the fleet file out, so its lines aren't marked either");
        shell.Spec.Caption.Should().Be("applies here · this machine · HermitCrab writes it");
        shell.Hints(LayoutMode.Wide).Should().NotContain(("e", "edit"));
        await shell.HandleKeyAsync(KeyPress.Of('e'));
        edited.Should().Be(0);
        shell.Status.Message.Should().Be("HermitCrab writes fleet/test-mac.yaml itself; it isn't for editing.");

        await shell.Spec.SelectAsync(shell.Spec.Nodes[^1].Children[1]);
        shell.Spec.Caption.Should().Be("not for this machine · build-box · HermitCrab writes it");
    }

    [TestMethod]
    public async Task A_fleet_file_is_a_machines_so_a_profile_filter_leaves_the_group_out()
    {
        var shell = await SpecRig.Shell(SpecRig.WithFleet(SpecRig.Build()));
        await shell.HandleKeyAsync(Next);

        await shell.Spec.CycleProfileAsync();

        shell.Spec.Filter.Should().Be(ProfileFilter.EveryMachine);
        shell.Spec.Nodes.Select(n => n.Label).Should().NotContain("Machines");
        await shell.Spec.CycleProfileAsync(-1);
        shell.Spec.Nodes[^1].Label.Should().Be("Machines");
    }

    [TestMethod]
    public async Task With_no_fleet_folder_there_is_no_machines_group()
    {
        var rig = SpecRig.Build();
        rig.Transport.Expect(c => c.Executable == "git" && c.Arguments.Contains("ls-files"), Results.Ok(""));
        var shell = await SpecRig.Shell(rig);
        await rig.Transport.DeleteFileAsync("/repo/fleet/test-mac.yaml");   // the check wrote it

        await shell.HandleKeyAsync(Next);

        shell.Spec.Nodes.Select(n => n.Label).Should().Equal("Spec", "Packages", "mise", "chezmoi scripts");
    }

    [TestMethod]
    public async Task Coming_back_from_the_editor_opens_the_spec_view_at_the_file_edited()
    {
        var rig = SpecRig.Build();
        var shell = await SpecRig.Shell(rig);
        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "ripgrep"));

        await shell.ShowSpecAsync("Brewfile.work");

        shell.View.Should().Be(ShellView.Spec);
        shell.Spec.SelectedPath.Should().Be("Brewfile.work");
    }
}
