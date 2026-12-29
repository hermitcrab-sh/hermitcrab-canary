using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// "Not in setup" in the Status view: a group at the end of the Items list and a line in the States pane, filled in the
/// background after the checks from what the package managers say is installed. The scan is a fake: nothing is asked of
/// a real package manager, and nothing is installed, uninstalled or added for real.
/// </summary>
[TestClass]
public sealed class NotInSetupViewModelTests
{
    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);
    private static readonly KeyPress Delete = KeyPress.Named(KeyName.Delete);

    private static InstalledPackage Formula(string id, string? homepage = null) =>
        new(new PackageRef(PackageSourceKind.BrewFormula, id)) { Version = "1.0", Homepage = homepage };

    private static InstalledPackage Cask(string id) => new(new PackageRef(PackageSourceKind.BrewCask, id)) { Version = "2.0" };

    // git and ghostty are in the rig's spec; ripgrep and firefox aren't.
    private static InstalledScanResult Installed(params InstalledPackage[] more) => new(
    [
        new InstalledToolScan(InstalledScan.Homebrew,
            [Formula("git"), Cask("ghostty"), Formula("ripgrep", "https://github.com/BurntSushi/ripgrep"), Cask("firefox"), .. more]),
    ]);

    private sealed class Rig
    {
        public Rig(InstalledScanResult? answer = null)
        {
            Status = StatusRig.Build();
            Answer = answer ?? Installed();
            Shell = new ShellViewModel(Status.Status, () => { }) { Uninstall = Uninstalled.Add, AddInstalled = Added.Add };
        }

        public StatusRig.Rig Status { get; }

        public StatusViewModel S => Status.Status;

        public ShellViewModel Shell { get; }

        public InstalledScanResult Answer { get; set; }

        public int Scans { get; private set; }

        public List<UninstallPlan> Uninstalled { get; } = [];

        public List<InstalledPackage> Added { get; } = [];

        public void Enable(InstalledScanResult? earlier = null) =>
            S.EnableNotInSetup(_ =>
            {
                Scans++;
                return Task.FromResult(Answer);
            }, earlier);

        public async Task CheckAsync()
        {
            await S.CheckAsync();
            await S.NotInSetupLoading;
        }

        public NotInSetupGroupViewModel Group => S.NotInSetupGroup!;

        public void Open()
        {
            S.Selected = Group;
            S.Expand();
        }

        public NotInSetupItemViewModel Row(string id) => Group.Rows.OfType<NotInSetupItemViewModel>().Single(r => r.Id == id);

        public async Task Press(params KeyPress[] keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }
    }

    [TestMethod]
    public async Task Off_until_the_host_turns_it_on_so_the_list_and_states_are_as_before()
    {
        var rig = new Rig();
        await rig.S.CheckAsync();

        rig.S.Rows.Should().NotContain(r => r is NotInSetupGroupViewModel);
        rig.S.StateLines.Should().Equal(rig.S.Groups);
        rig.Scans.Should().Be(0);
    }

    [TestMethod]
    public async Task The_group_ends_the_list_closed_says_its_looking_and_is_asked_only_once_the_checks_are_done()
    {
        var rig = new Rig();
        rig.Enable();

        rig.S.Rows[^1].Should().BeSameAs(rig.Group);
        rig.Group.IsExpanded.Should().BeFalse();
        rig.Group.Header.Should().Be("Not in setup (looking…)");
        rig.Group.CountText.Should().Be("…");
        rig.S.StateLines.Should().HaveCount(7).And.EndWith([rig.Group, rig.S.LeftOutGroup!]);
        rig.Scans.Should().Be(0, "nothing is asked before the checks");

        await rig.CheckAsync();

        rig.Scans.Should().Be(1);
        rig.Group.Header.Should().Be("Not in setup (2)");
        rig.Group.IsLooking.Should().BeFalse();
        rig.S.Rows.Should().NotContain(r => r is NotInSetupItemViewModel, "the group starts closed");
        rig.Open();
        rig.S.Rows.OfType<NotInSetupItemViewModel>().Select(r => (r.Id, r.KindLabel, r.BackendLabel)).Should().Equal(("firefox", "cask", "brew"), ("ripgrep", "formula", "brew"));
        rig.S.Rows.Should().NotContain(rig.S.LeftOutGroup!, "nothing is left out yet");
    }

    [TestMethod]
    public async Task No_count_badge_fix_all_or_recorded_result_sees_what_isnt_in_the_setup()
    {
        var without = new Rig();
        await without.S.CheckAsync();
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();

        rig.S.Groups.Select(g => (g.Group, g.Count)).Should().Equal(without.S.Groups.Select(g => (g.Group, g.Count)));
        rig.S.Items.Select(i => i.Id).Should().Equal(without.S.Items.Select(i => i.Id));
        rig.S.Items.Where(i => i.IsFixable).Select(i => i.Id).Should().Equal(without.S.Items.Where(i => i.IsFixable).Select(i => i.Id));
        rig.Status.Workspace.Context.Fleet.Results.Keys.Should().NotContain(["ripgrep", "firefox"]);
    }

    [TestMethod]
    public async Task A_whole_check_or_one_of_a_package_asks_again_and_a_dotfiles_check_doesnt()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();

        rig.Answer = Installed(Formula("wget"));
        await rig.S.CheckAsync([rig.S.Find(".zshrc")!]);
        await rig.S.NotInSetupLoading;
        rig.Scans.Should().Be(1);

        await rig.S.CheckAsync([rig.S.Find("git")!]);
        await rig.S.NotInSetupLoading;
        rig.Scans.Should().Be(2);
        rig.Group.Count.Should().Be(3);
    }

    [TestMethod]
    public async Task A_reload_shows_the_last_answer_at_once_as_looking_again()
    {
        var rig = new Rig();
        rig.Enable(earlier: Installed());

        rig.Group.Header.Should().Be("Not in setup (2, looking again…)");
        rig.Scans.Should().Be(0);
    }

    [TestMethod]
    public async Task A_tool_that_couldnt_say_is_a_line_and_the_rest_are_kept()
    {
        var rig = new Rig(new InstalledScanResult(
        [
            .. Installed().Tools,
            new InstalledToolScan(InstalledScan.Mise, [], "mise couldn't list its tools: it timed out."),
        ]));
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();

        rig.Group.Count.Should().Be(2);
        rig.Group.Rows.OfType<NotInSetupNoteViewModel>().Should().ContainSingle()
            .Which.Should().Match<NotInSetupNoteViewModel>(n => n.IsProblem && n.Text == "mise couldn't list its tools: it timed out.");
    }

    [TestMethod]
    public async Task Everything_installed_being_in_the_setup_says_so()
    {
        var rig = new Rig(new InstalledScanResult([new InstalledToolScan(InstalledScan.Homebrew, [Formula("git")])]));
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();

        rig.Group.Header.Should().Be("Not in setup (0)");
        rig.Group.Rows.Cast<NotInSetupNoteViewModel>().Select(n => n.Text).Should().Equal("Everything installed here is in the setup.");
    }

    [TestMethod]
    public async Task On_windows_the_programs_winget_cant_install_again_are_one_line_with_how_many()
    {
        var rig = new Rig(new InstalledScanResult([new InstalledToolScan(InstalledScan.WinGet, [])]) { NotReinstallable = 3 });
        rig.Enable();
        await rig.CheckAsync();

        rig.Group.Rows.Cast<NotInSetupNoteViewModel>().Select(n => n.Text).Should().Equal(
            "3 programs on this PC that WinGet can't install again, so not listed.",
            "Everything else installed here is in the setup.");

        rig.Answer = new InstalledScanResult([new InstalledToolScan(InstalledScan.WinGet, [Formula("ripgrep")])]) { NotReinstallable = 1 };
        await rig.CheckAsync();
        rig.Group.Rows.OfType<NotInSetupNoteViewModel>().Select(n => n.Text)
            .Should().Equal("1 program on this PC that WinGet can't install again, so not listed.");
    }

    [TestMethod]
    public async Task Leaving_one_out_moves_it_to_left_out_in_the_fleet_file_and_b_brings_it_back()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();

        await rig.S.SetLeftOutAsync(rig.Row("firefox"), leave: true);

        rig.Group.Count.Should().Be(1);
        rig.S.LeftOutGroup!.Count.Should().Be(1);
        rig.S.LeftOutGroup.CountText.Should().Be("1");
        rig.S.Rows.Should().Contain(rig.S.LeftOutGroup);
        rig.Status.Transport.Files["/repo/fleet/test-mac.yaml"].Should().Contain("left-out:\n  cask:\n  - firefox\n");
        rig.S.Message.Should().Be("Left firefox out on this machine, in fleet/test-mac.yaml. Left out here lists it; ↵ there brings it back.");

        var left = rig.S.LeftOutGroup.Rows.Cast<NotInSetupItemViewModel>().Single();
        left.IsLeftOut.Should().BeTrue();
        await rig.S.SetLeftOutAsync(left, leave: false);

        rig.Group.Count.Should().Be(2);
        rig.S.Rows.Should().NotContain(rig.S.LeftOutGroup);
        rig.Status.Transport.Files["/repo/fleet/test-mac.yaml"].Should().NotContain("left-out");
        rig.S.Message.Should().Be("firefox is back in Not in setup.");
    }

    [TestMethod]
    public async Task The_filter_finds_its_packages_by_name_kind_and_source()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();

        rig.S.Filter = ItemFilter.Parse("rip");
        rig.S.Rows.OfType<NotInSetupItemViewModel>().Select(r => r.Id).Should().Equal("ripgrep");
        rig.S.Filter = ItemFilter.Parse("kind:cask");
        rig.S.Rows.OfType<NotInSetupItemViewModel>().Select(r => r.Id).Should().Equal("firefox");
        rig.S.Filter = ItemFilter.Parse("nothing-like-it");
        rig.S.Rows.Should().NotContain(r => r is NotInSetupGroupViewModel, "a group none of whose packages match isn't shown");
    }

    /// <summary>Seen with "jq" and three apps in the group: the header said "(3)" while one row matched. Both groups say
    /// it as the state groups do, "(1 of 3)", while looking again too, and go back to the plain count without a filter.</summary>
    [TestMethod]
    public async Task With_a_filter_both_headers_count_what_it_leaves_as_the_state_groups_do()
    {
        var rig = new Rig(Installed(Formula("jq"), Formula("python@3.10")));
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();
        await rig.S.SetLeftOutAsync(rig.Row("firefox"), leave: true);
        rig.Group.Header.Should().Be("Not in setup (3)");

        rig.S.Filter = ItemFilter.Parse("jq");
        rig.Group.Header.Should().Be("Not in setup (1 of 3)");
        rig.S.Rows.OfType<NotInSetupItemViewModel>().Select(r => r.Id).Should().Equal("jq");

        rig.S.Filter = ItemFilter.Parse("fire");
        rig.S.LeftOutGroup!.Header.Should().Be("Left out here (1 of 1)");
        rig.Group.Header.Should().Be("Not in setup (0 of 3)");

        rig.S.Filter = ItemFilter.Parse("p");
        rig.Group.IsLooking = true;
        rig.Group.Header.Should().Be("Not in setup (2 of 3, looking again…)");

        rig.S.Filter = ItemFilter.None;
        rig.Group.Header.Should().Be("Not in setup (3, looking again…)");
        rig.S.LeftOutGroup.Header.Should().Be("Left out here (1)");
    }

    [TestMethod]
    public async Task F_and_c_on_one_fix_and_edit_nothing_and_say_so_plainly()
    {
        var rig = new Rig();
        var edits = new List<CatalogItem>();
        rig.Shell.EditItem = item =>
        {
            edits.Add(item);
            return Task.CompletedTask;
        };
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();
        rig.S.Selected = rig.Row("ripgrep");
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Press(KeyPress.Of('f'));
        rig.S.Message.Should().Be("Nothing to fix there: only drifted and missing items can be fixed.");
        await rig.Press(KeyPress.Of('c'));
        rig.S.Message.Should().Be("Select an item in the repo to edit first.");

        edits.Should().BeEmpty("no edit form opens");
        rig.S.IsChecking.Should().BeFalse();
        rig.S.PendingFix.Should().BeNull("no fix asks to start");
        rig.Shell.Question.Should().BeNull();
        rig.Status.Transport.Calls.Should().HaveCount(calls, "no fix ran a command");
        rig.S.Selected.Should().BeSameAs(rig.Row("ripgrep"));
    }

    [TestMethod]
    public async Task Its_packages_have_no_stage_so_only_stage_none_finds_them()
    {
        var rig = new Rig(Installed(Formula("python@3.10")));
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();

        rig.S.Filter = ItemFilter.Parse("stage:10");
        rig.S.Rows.Should().NotContain(r => r is NotInSetupItemViewModel || r is NotInSetupGroupViewModel, "stage:10 isn't text in the id");
        rig.S.Filter = ItemFilter.Parse("stage:none");
        rig.S.Rows.OfType<NotInSetupItemViewModel>().Select(r => r.Id).Should().Equal("firefox", "python@3.10", "ripgrep");
        rig.S.Filter = ItemFilter.Parse("-stage:10 python");
        rig.S.Rows.OfType<NotInSetupItemViewModel>().Select(r => r.Id).Should().Equal("python@3.10");
    }

    [TestMethod]
    public async Task Its_states_line_selects_its_header_and_h_and_l_fold_it()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();

        rig.S.SelectedStateLine = rig.Group;
        rig.S.Selected.Should().BeSameAs(rig.Group);
        rig.S.Expand();
        rig.Group.IsExpanded.Should().BeTrue();
        rig.S.Selected = rig.Row("ripgrep");
        rig.S.SelectedStateLine.Should().BeSameAs(rig.Group, "a package's line in the States pane is its group's");
        rig.S.Collapse();
        rig.Group.IsExpanded.Should().BeFalse();
        rig.S.Selected.Should().BeSameAs(rig.Group);
        rig.S.SelectedStateLine = rig.S.LeftOutGroup;
        rig.S.Selected.Should().BeSameAs(rig.Group, "left out isn't listed while it's empty");
    }

    [TestMethod]
    public async Task The_detail_says_what_installed_it_its_version_homepage_and_that_the_setup_hasnt_it()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();

        rig.Row("ripgrep").Facts.Should().Equal(
            new NotInSetupFact("installed by", "Homebrew formula"),
            new NotInSetupFact("version", "1.0"),
            new NotInSetupFact("homepage", "https://github.com/BurntSushi/ripgrep"),
            new NotInSetupFact("setup", "not in it"));
        rig.Row("firefox").Facts.Should().NotContain(f => f.Key == "homepage", "nothing is looked up for it");
    }

    [TestMethod]
    public async Task Enter_offers_add_leave_out_homepage_and_uninstall_and_nothing_that_acts_on_spec_items()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();
        rig.S.Selected = rig.Row("ripgrep");

        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.Menu);
        rig.Shell.Menu!.Actions.Select(a => (a.Key, a.Label)).Should().Equal(
            ("a", "Add to the setup…"),
            ("x", "Leave it out on this machine"),
            ("o", "Open its homepage · https://github.com/BurntSushi/ripgrep"),
            ("u", "Uninstall…"));
        rig.Shell.Menu.Title.Should().Be("ripgrep");
        rig.Shell.ActionsForNotInSetup(rig.Row("firefox")).Select(a => a.Key).Should().Equal(["a", "x", "u"], "no homepage was named");
    }

    [TestMethod]
    public async Task Add_opens_the_add_screen_on_the_package()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();

        await rig.Shell.ActionsForNotInSetup(rig.Row("ripgrep")).Single(a => a.Key == "a").Run();

        rig.Added.Select(p => p.Ref).Should().Equal(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"));
    }

    [TestMethod]
    public async Task Uninstall_asks_first_shows_the_command_and_says_nothing_installs_it_again()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();

        await rig.Shell.ActionsForNotInSetup(rig.Row("ripgrep")).Single(a => a.Key == "u").Run();

        rig.Uninstalled.Should().BeEmpty("only after a yes");
        var question = rig.Shell.Question!;
        question.Title.Should().Be("Uninstall ripgrep?");
        question.Commands.Should().ContainSingle().Which.Should().Contain("brew uninstall").And.Contain("ripgrep");
        question.Details.Should().StartWith("It isn't in the setup, so nothing installs it again.");
    }

    [TestMethod]
    public async Task Delete_on_one_removes_nothing_from_the_spec()
    {
        var rig = new Rig();
        List<string> removed = [];
        rig.Shell.RemoveItem = i =>
        {
            removed.Add(i.Id);
            return Task.CompletedTask;
        };
        rig.Enable();
        await rig.CheckAsync();
        rig.Open();
        rig.S.Selected = rig.Row("ripgrep");

        await rig.Press(Delete);

        removed.Should().BeEmpty();
        rig.Shell.Question.Should().BeNull();
    }

    [TestMethod]
    public async Task Enter_on_the_header_opens_and_closes_the_group()
    {
        var rig = new Rig();
        rig.Enable();
        await rig.CheckAsync();
        rig.S.Selected = rig.Group;

        await rig.Press(Enter);
        rig.Group.IsExpanded.Should().BeTrue();
        await rig.Press(Enter);
        rig.Group.IsExpanded.Should().BeFalse();
    }

    [TestMethod]
    public async Task Adding_from_the_list_writes_the_package_line_uncommitted()
    {
        var status = StatusRig.Build();
        status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        List<string?> finished = [];
        var form = new AddItemViewModel(new RepoActions(status.Workspace), finished.Add,
            () => new PackageSearch([], status.Workspace.Items)) { SearchDelay = TimeSpan.Zero };

        await form.AddInstalledAsync(Formula("ripgrep"));

        form.Package!.Ref.Should().Be(new PackageRef(PackageSourceKind.BrewFormula, "ripgrep"));
        form.PackageWrites.Should().StartWith("Writes brew \"ripgrep\" to Brewfile");
        await form.AddAsync();
        form.Problem.Should().BeNull();
        status.Transport.Files["/repo/Brewfile"].Should().EndWith("brew \"ripgrep\"\n");
        status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("commit"));
    }
}
