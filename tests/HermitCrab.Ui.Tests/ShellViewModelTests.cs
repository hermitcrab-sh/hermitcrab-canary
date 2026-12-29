using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class ShellViewModelTests
{
    private sealed record Rig(ShellViewModel Shell, StatusRig.Rig Status)
    {
        public int Quits { get; set; }

        public Task Press(params KeyPress[] keys) => PressAll(keys);

        public Task Type(string text) => PressAll([.. text.Select(KeyPress.Of)]);

        private async Task PressAll(IEnumerable<KeyPress> keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }
    }

    private static async Task<Rig> Build(StatusOptions? options = null)
    {
        var status = StatusRig.Build(options: options);
        await status.Status.CheckAsync();
        Rig? rig = null;
        var shell = new ShellViewModel(status.Status, () => rig!.Quits++);
        rig = new Rig(shell, status);
        return rig;
    }

    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);
    private static readonly KeyPress Escape = KeyPress.Named(KeyName.Escape);
    private static readonly KeyPress Tab = KeyPress.Named(KeyName.Tab);

    [TestMethod]
    [DataRow(156, LayoutMode.Wide)]
    [DataRow(120, LayoutMode.Wide)]
    [DataRow(119, LayoutMode.Narrow)]
    [DataRow(80, LayoutMode.Narrow)]
    [DataRow(60, LayoutMode.Narrow)]
    [DataRow(59, LayoutMode.Compact)]
    public async Task The_layout_follows_the_designs_breakpoints(int columns, LayoutMode layout)
    {
        var rig = await Build();

        rig.Shell.Resize(columns, 30);

        rig.Shell.Layout.Should().Be(layout);
    }

    [TestMethod]
    public async Task Tab_cycles_the_panes_the_layout_shows_and_a_narrower_terminal_takes_focus_back_to_the_list()
    {
        var rig = await Build();

        await rig.Press(Tab);
        rig.Shell.Focus.Should().Be(Pane.Detail);
        await rig.Press(Tab, Tab, Tab);
        rig.Shell.Focus.Should().Be(Pane.Repo, "it wraps round: Detail, Diff, States, Repo");
        await rig.Press(KeyPress.Named(KeyName.Tab, shift: true));
        rig.Shell.Focus.Should().Be(Pane.States);
        await rig.Press(KeyPress.Of('5'));
        rig.Shell.Focus.Should().Be(Pane.Diff);

        rig.Shell.Resize(80, 24);
        rig.Shell.Focus.Should().Be(Pane.Items, "the narrow layout has no diff pane");
        await rig.Press(Tab, Tab);
        rig.Shell.Focus.Should().Be(Pane.Items, "narrow has only the list and the detail");
    }

    [TestMethod]
    public async Task J_and_k_move_the_list_but_belong_to_a_focused_detail_pane()
    {
        var rig = await Build();
        var first = rig.Shell.Status.Selected;

        await rig.Press(KeyPress.Of('j'));
        rig.Shell.Status.SelectedItem!.Id.Should().Be("caps-to-escape");

        await rig.Press(KeyPress.Of('4'));
        rig.Shell.OwnerOf(KeyPress.Of('j')).Should().Be(KeyOwner.Control, "the detail's scroll viewer scrolls itself");
        await rig.Press(KeyPress.Of('j'), KeyPress.Of('j'));
        rig.Shell.Status.SelectedItem!.Id.Should().Be("caps-to-escape", "the selection stays put while the detail has focus");

        await rig.Press(Escape, KeyPress.Of('k'));
        rig.Shell.Focus.Should().Be(Pane.Items);
        rig.Shell.Status.Selected.Should().BeSameAs(first);
    }

    [TestMethod]
    public async Task The_palette_offers_only_what_would_do_something_and_runs_the_choice()
    {
        var rig = await Build();
        rig.Shell.Status.Selected = rig.Shell.Status.Find("1password-signin");

        await rig.Press(KeyPress.CtrlOf('p'));

        rig.Shell.Overlay.Should().Be(Overlay.Palette);
        var labels = rig.Shell.Palette!.Results.Select(r => r.Label).ToList();
        labels.Should().Contain("Tick or untick · 1password-signin");
        labels.Should().NotContain(l => l.StartsWith("Fix selected", StringComparison.Ordinal), "a manual step can't be fixed");
        labels.Should().Contain("Board view");

        await rig.Type("tick");
        rig.Shell.Palette!.Results.Select(r => r.Label).Should().Equal("Tick or untick · 1password-signin");
        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Status.Find("1password-signin")!.Group.Should().Be(DisplayGroup.Ok, "Enter ran the tick and waited for it");
    }

    [TestMethod]
    public async Task The_command_line_completes_ids_with_what_needs_fixing_first_and_runs()
    {
        var rig = await Build();
        rig.Status.Transport.Expect(c => c.Arguments.Contains("apply"), _ =>
        {
            rig.Status.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);
            return Results.Ok("wrote ~/.zshrc\n");
        });

        await rig.Type(":fix ");
        rig.Shell.Overlay.Should().Be(Overlay.CommandLine);
        rig.Shell.CommandLine.Completions.Select(c => c.Text).Take(3).Should().Equal("ghostty", ".zshrc", "caps-to-escape");
        rig.Shell.CommandLine.Completions.Select(c => c.Text).Should().EndWith(["--all", "--group=drifted", "--group=missing"]);

        await rig.Type(".z");
        rig.Shell.CommandLine.Ghost.Should().Be("shrc");
        await rig.Press(Tab);
        rig.Shell.CommandLine.Text.Should().Be("fix .zshrc ");
        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Status.Find(".zshrc")!.Group.Should().Be(DisplayGroup.Ok);
        rig.Shell.Status.Log.Lines.Should().Contain("wrote ~/.zshrc");
    }

    [TestMethod]
    public async Task A_command_line_that_names_nothing_real_says_so_and_changes_nothing()
    {
        var rig = await Build();

        await rig.Type(":fix nosuch");
        await rig.Press(Enter);
        rig.Shell.Status.Message.Should().Be("No item called `nosuch`.");

        await rig.Type(":frobnicate");
        await rig.Press(Enter);
        rig.Shell.Status.Message.Should().StartWith("Unknown command `frobnicate`.");
        rig.Status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));
    }

    [TestMethod]
    public async Task Fix_all_asks_first_and_n_applies_nothing()
    {
        var rig = await Build();
        rig.Status.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        rig.Status.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "fine", null);
        rig.Status.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        await rig.Shell.Status.CheckAsync();

        await rig.Press(KeyPress.Of('A'));
        rig.Shell.Overlay.Should().Be(Overlay.Confirm);

        await rig.Press(KeyPress.Of('j'));
        rig.Shell.Overlay.Should().Be(Overlay.Confirm, "only y or n answers it");

        await rig.Press(KeyPress.Of('n'));
        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Status.Message.Should().Be("Fix all cancelled; nothing changed.");
        rig.Status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task A_key_that_cant_act_on_the_selection_says_why()
    {
        var rig = await Build();
        rig.Shell.Status.Selected = rig.Shell.Status.Find("1password-signin");

        await rig.Press(KeyPress.Of('f'));
        rig.Shell.Status.Message.Should().Be("Nothing to fix: only a person can do this. ␣ ticks it once it's done.");

        rig.Shell.Status.Selected = rig.Shell.Status.Find(".zshrc");
        await rig.Press(KeyPress.Of(' '));
        rig.Shell.Status.Message.Should().Be("Only manual steps and wishes can be ticked.");


    }

    [TestMethod]
    public async Task V_shows_the_board_and_h_j_k_l_move_between_columns_and_cards()
    {
        var rig = await Build();
        var status = rig.Shell.Status;

        await rig.Press(KeyPress.Of('v'));
        rig.Shell.Board.Should().BeTrue();
        status.SelectedItem!.Id.Should().Be(".zshrc", "the selection is kept");

        await rig.Press(KeyPress.Of('j'));
        status.SelectedItem!.Id.Should().Be("caps-to-escape");
        await rig.Press(KeyPress.Of('l'));
        status.SelectedItem!.Id.Should().Be("ghostty", "the Missing column has one card, so the second row clamps to it");
        await rig.Press(KeyPress.Of('l'), KeyPress.Of('l'));
        status.SelectedItem!.Id.Should().Be("1password-signin");
        rig.Shell.BoardColumn.Should().Be(3);
        await rig.Press(KeyPress.Of('l'));
        rig.Shell.BoardColumn.Should().Be(3, "Manual is the last column; Ok is only counted");

        rig.Shell.Hints(rig.Shell.Layout).Select(h => h.Key).Should().StartWith(["h/l", "j/k"]);

        await rig.Press(KeyPress.Named(KeyName.Escape));
        rig.Shell.Board.Should().BeFalse();
        status.SelectedItem!.Id.Should().Be("1password-signin");
    }

    [TestMethod]
    public async Task The_board_starts_on_a_card_when_the_selection_was_in_ok_and_is_off_under_60_columns()
    {
        var rig = await Build();
        rig.Shell.Status.Select(rig.Shell.Status.Find("git")!);

        await rig.Press(KeyPress.Of('v'));
        rig.Shell.Status.SelectedItem!.Id.Should().Be(".zshrc", "Ok has no column, so the first card is selected");

        rig.Shell.Resize(50, 20);
        rig.Shell.Board.Should().BeFalse();
        await rig.Press(KeyPress.Of('v'));
        rig.Shell.Board.Should().BeFalse();
        rig.Shell.Status.Message.Should().StartWith("The board needs at least 60 columns");
    }

    [TestMethod]
    public async Task Ctrl_with_a_letter_isnt_the_letter()
    {
        var rig = await Build();
        rig.Status.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));

        await rig.Press(KeyPress.CtrlOf('f'), KeyPress.CtrlOf('q'));
        rig.Status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"), "^f isn't f");
        rig.Quits.Should().Be(0, "^q isn't q");

        await rig.Press(KeyPress.Of('A'));
        rig.Shell.Overlay.Should().Be(Overlay.Confirm);
        await rig.Press(KeyPress.CtrlOf('y'));
        rig.Shell.Overlay.Should().Be(Overlay.Confirm, "^y doesn't answer the confirmation");
    }

    [TestMethod]
    public async Task Q_quits_but_asks_again_while_something_runs()
    {
        var rig = await Build();
        rig.Shell.Status.Find("git")!.IsBusy = true;

        await rig.Press(KeyPress.Of('q'));
        rig.Quits.Should().Be(0);
        rig.Shell.Status.Message.Should().StartWith("A check or fix is still running.");

        await rig.Press(KeyPress.Of('q'));
        rig.Quits.Should().Be(1);
    }

    [TestMethod]
    public async Task Help_opens_on_question_mark_and_any_key_closes_it()
    {
        var rig = await Build();

        await rig.Press(KeyPress.Of('?'));
        rig.Shell.Overlay.Should().Be(Overlay.Help);

        await rig.Press(KeyPress.Of('f'));
        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"), "the key that closes help does only that");
    }

    [TestMethod]
    public async Task Enter_in_the_compact_layout_opens_the_detail_full_screen()
    {
        var rig = await Build();
        rig.Shell.Resize(50, 20);

        await rig.Press(Enter);
        rig.Shell.Overlay.Should().Be(Overlay.Detail);

        await rig.Press(Escape);
        rig.Shell.Overlay.Should().Be(Overlay.None);
    }

    [TestMethod]
    public async Task L_shows_the_log_and_escape_comes_back()
    {
        var rig = await Build();

        await rig.Press(KeyPress.Of('L'));
        rig.Shell.View.Should().Be(ShellView.Log);
        await rig.Press(KeyPress.Of('j'));
        rig.Shell.Status.SelectedItem!.Id.Should().Be(".zshrc", "in the Log, j scrolls the log, not the list");

        await rig.Press(Escape);
        rig.Shell.View.Should().Be(ShellView.Status);
    }

    /// <summary>S hands the terminal over: the host leaves the TUI to apply everything where installers can ask for a
    /// password, so it waits for a check that's still running.</summary>
    [TestMethod]
    public async Task S_and_setup_hand_over_to_set_the_machine_up_but_not_while_a_check_runs()
    {
        var rig = await Build();
        var setUps = 0;
        rig.Shell.SetUpMachine = () => setUps++;

        await rig.Press(KeyPress.Of('S'));
        await rig.Shell.ExecuteAsync("setup");
        setUps.Should().Be(2);

        rig.Shell.Status.Find("git")!.IsBusy = true;
        await rig.Press(KeyPress.Of('S'));
        setUps.Should().Be(2);
        rig.Shell.Status.Message.Should().Be("Wait for the check or fix that's running, then set up.");
    }

    [TestMethod]
    public async Task Onepassword_after_onboarding_runs_on_its_own_and_waits_for_checks()
    {
        var rig = await Build();
        var runs = 0;
        var command = rig.Shell.Commands.Single(c => c.Id == "setup.1password");
        command.CanRun().Should().BeFalse();
        rig.Shell.SetUpOnePassword = () => runs++;
        command.CanRun().Should().BeTrue();
        await rig.Shell.ExecuteAsync("1password");
        runs.Should().Be(1);
        rig.Shell.Status.Find("git")!.IsBusy = true;
        command.CanRun().Should().BeFalse();
        await rig.Shell.ExecuteAsync("1password");
        runs.Should().Be(1);
    }

    [TestMethod]
    public async Task Without_a_host_that_can_set_up_S_does_nothing()
    {
        var rig = await Build();

        await rig.Press(KeyPress.Of('S'));

        rig.Shell.Commands.Single(c => c.Id == "setup.machine").CanRun().Should().BeFalse();
    }

    [TestMethod]
    public async Task X_asks_first_and_a_second_x_leaves_the_package_out()
    {
        var git = new HermitCrab.Engine.Catalog.CatalogItem(new HermitCrab.Engine.Spec.SpecItem("git", HermitCrab.Engine.Spec.ItemKind.Package) { Backend = HermitCrab.Engine.Spec.PackageBackend.Brew }, new HermitCrab.Engine.Catalog.NativeEntry("git"));
        var rig = StatusRig.Build(items: [git]);
        await rig.Status.CheckAsync();
        var left = new List<string>();
        var shell = new ShellViewModel(rig.Status, () => { }) { LeaveOut = i => { left.Add(i.Id); return Task.CompletedTask; } };
        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "git");

        await shell.HandleKeyAsync(KeyPress.Of('x'));
        left.Should().BeEmpty();
        rig.Status.Message.Should().Contain("Press x again").And.Contain("Brewfile");

        await shell.HandleKeyAsync(KeyPress.Of('x'));
        left.Should().Equal("git");
    }

    [TestMethod]
    public async Task X_on_a_mise_tool_names_the_repos_mise_config()
    {
        var node = new HermitCrab.Engine.Catalog.CatalogItem(new HermitCrab.Engine.Spec.SpecItem("node", HermitCrab.Engine.Spec.ItemKind.Package) { Backend = HermitCrab.Engine.Spec.PackageBackend.Mise }, new HermitCrab.Engine.Catalog.NativeEntry("node"));
        var rig = StatusRig.Build(items: [node]);
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { LeaveOut = _ => Task.CompletedTask };
        rig.Status.Selected = rig.Status.Items.Single();

        await shell.HandleKeyAsync(KeyPress.Of('x'));

        rig.Status.Message.Should().Be("Press x again to take node out of the repo's mise config, so other machines don't get it. It stays installed here.");
    }

    [TestMethod]
    public async Task X_isnt_offered_for_a_package_the_spec_names()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { LeaveOut = _ => Task.CompletedTask };
        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "ghostty");

        shell.Commands.Single(c => c.Id == "leave-out").CanRun().Should().BeFalse("ghostty is in the spec, with its note");
    }

    /// <summary>Every main-screen command has its own key: one key, one thing.</summary>
    [TestMethod]
    public async Task No_two_main_screen_commands_share_a_key()
    {
        var rig = await Build();

        rig.Shell.Commands.Where(c => c.Key.Length > 0).GroupBy(c => c.Key).Where(g => g.Count() > 1).Select(g => g.Key)
            .Should().BeEmpty();
        rig.Shell.Commands.Select(c => c.Key).Should().Contain(["x", "del", "g", "s"]);
    }

    [TestMethod]
    public async Task S_opens_the_guide_at_saving_and_g_at_its_start()
    {
        var rig = await Build();
        var opened = new List<string>();
        rig.Shell.OpenSave = () => opened.Add("save");
        rig.Shell.OpenGuide = () => opened.Add("guide");

        await rig.Press(KeyPress.Of('s'), KeyPress.Of('g'));

        opened.Should().Equal("save", "guide");
        rig.Shell.Hints(LayoutMode.Wide).Should().Contain(("s", "save"));
    }
}
