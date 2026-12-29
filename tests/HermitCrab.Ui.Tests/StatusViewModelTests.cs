using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class StatusViewModelTests
{
    private static readonly DateTimeOffset Noon = StatusRig.Noon;
    private static readonly CatalogItem Dock = StatusRig.Dock;
    private static readonly CatalogItem Ghostty = StatusRig.Ghostty;

    private static StatusRig.Rig Build(FleetState? fleet = null, StatusOptions? options = null, SessionKind session = SessionKind.Desktop) =>
        StatusRig.Build(fleet, options, session);

    private static string[] Ids(GroupViewModel group) => [.. group.Items.Select(i => i.Id)];

    private static GroupViewModel Group(StatusViewModel status, DisplayGroup group) => status.Groups.Single(g => g.Group == group);

    [TestMethod]
    public async Task A_check_streams_items_into_the_designs_groups_with_ok_collapsed()
    {
        var rig = Build();

        await rig.Status.CheckAsync();

        rig.Status.Groups.Select(g => g.Group!.Value).Should().Equal(DisplayGroups.Order);
        Ids(Group(rig.Status, DisplayGroup.Drifted)).Should().Equal(".zshrc", "caps-to-escape");
        Ids(Group(rig.Status, DisplayGroup.Missing)).Should().Equal("ghostty");
        Ids(Group(rig.Status, DisplayGroup.CantCheck)).Should().Equal("dock-autohide");
        Ids(Group(rig.Status, DisplayGroup.Manual)).Should().Equal("1password-signin");
        Ids(Group(rig.Status, DisplayGroup.Ok)).Should().Equal("git");
        Group(rig.Status, DisplayGroup.Ok).IsExpanded.Should().BeFalse();
        Group(rig.Status, DisplayGroup.Drifted).Header.Should().Be("Drifted (2)");

        rig.Status.Rows.OfType<ItemViewModel>().Select(i => i.Id).Should().NotContain("git", "the Ok group is collapsed");
        rig.Status.Rows.OfType<GroupViewModel>().Select(g => g.Group).Should().Contain(DisplayGroup.Ok, "its header still shows");
        rig.Status.Items.Should().OnlyContain(i => !i.IsBusy);
    }

    [TestMethod]
    public async Task Exactly_the_selected_row_says_it_is_selected_as_the_selection_moves_and_rows_move()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        IEnumerable<IStatusRow> All() => [.. rig.Status.Groups, .. rig.Status.Items];

        All().Where(r => r.IsSelected).Should().Equal([rig.Status.Selected!]);

        rig.Status.MoveSelection(1);
        rig.Status.MoveSelection(1);
        rig.Status.Selected.Should().BeOfType<GroupViewModel>();
        All().Where(r => r.IsSelected).Should().Equal([rig.Status.Selected!]);

        // Fixed, the selected item moves to the closed Ok group, and the selection moves on with the flag.
        var zshrc = rig.Status.Items.Single(i => i.Id == ".zshrc");
        rig.Status.Select(zshrc);
        rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync([zshrc]);
        zshrc.IsSelected.Should().BeFalse();
        All().Where(r => r.IsSelected).Should().Equal([rig.Status.Selected!]);
    }

    [TestMethod]
    public async Task Check_failed_is_shown_as_cant_check_with_its_reason()
    {
        var rig = Build();

        await rig.Status.CheckAsync();

        var dock = rig.Status.Items.Single(i => i.Id == "dock-autohide");
        dock.Group.Should().Be(DisplayGroup.CantCheck);
        dock.Glyph.Should().Be("⊘");
        dock.Summary.Should().Be("defaults didn't answer in time and was stopped.");
        dock.Result!.State.Should().Be(ItemState.CheckFailed, "the engine's own state is kept underneath");
    }

    [TestMethod]
    public void Before_the_first_check_the_screen_shows_the_fleet_files_last_results()
    {
        var fleet = new FleetState("test-mac").WithResults([new ItemResult(Ghostty, ItemState.Missing, "")], Noon.AddMinutes(-5));

        var rig = Build(fleet);

        Ids(Group(rig.Status, DisplayGroup.Missing)).Should().Equal("ghostty");
        rig.Status.Items.Single(i => i.Id == "ghostty").Summary.Should().Be("Last checked 5m ago.");
        rig.Status.Items.Single(i => i.Id == "git").Group.Should().BeNull("it was never checked");
        rig.Status.CheckedAgo.Should().Be("checked 5m ago");
    }

    [TestMethod]
    public async Task Keys_move_the_selection_and_open_and_close_groups()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        var status = rig.Status;

        status.SelectedItem!.Id.Should().Be(".zshrc", "the screen opens on the first item, not its group's header");
        status.MoveSelection(-10);
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Drifted), "it stops at the top, on the header");
        status.MoveSelection(1);
        status.SelectedItem!.Id.Should().Be(".zshrc");

        status.MoveSelection(100);
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Ok), "the last row is the collapsed Ok header");
        status.Expand();
        status.MoveSelection(1);
        status.SelectedItem!.Id.Should().Be("git");

        status.Collapse();
        status.Selected.Should().BeSameAs(Group(status, DisplayGroup.Ok), "collapsing from an item selects its header");
        Group(status, DisplayGroup.Ok).IsExpanded.Should().BeFalse();
    }

    [TestMethod]
    public async Task On_a_first_run_the_selection_stays_on_the_top_row_until_the_user_moves_it()
    {
        var rig = Build();
        var status = rig.Status;
        status.Selected.Should().BeNull("a first run has nothing to show yet");

        // The first result in is a manual step, far down the finished list.
        await status.CheckAsync([status.Find("1password-signin")!]);
        status.SelectedItem!.Id.Should().Be("1password-signin", "it's the only row");

        await status.CheckAsync();
        status.SelectedItem!.Id.Should().Be(".zshrc", "the screen's own pick follows the top of the list as results arrive");

        status.MoveSelection(1);
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);   // the list reorders under the selection
        await status.CheckAsync();
        status.SelectedItem!.Id.Should().Be("caps-to-escape", "once the user has moved, a check leaves the selection alone");
    }

    [TestMethod]
    public async Task The_filter_hides_what_doesnt_match_and_negates_with_a_minus()
    {
        var rig = Build();
        var status = rig.Status;
        await status.CheckAsync();
        Group(status, DisplayGroup.Ok).IsExpanded = true;

        status.Filter = ItemFilter.Parse("-state:ok kind:package");
        status.Rows.OfType<ItemViewModel>().Select(i => i.Id).Should().Equal("ghostty");

        status.Filter = ItemFilter.Parse("state:cant");
        status.Rows.OfType<ItemViewModel>().Select(i => i.Id).Should().Equal("dock-autohide");
        status.SelectedItem!.Id.Should().Be("dock-autohide", "a selection the filter hid moves to what's left");

        status.Filter = ItemFilter.Parse("backend:brew -git");
        status.Rows.OfType<ItemViewModel>().Select(i => i.Id).Should().Equal("ghostty");

        status.Select(status.Find("git")!);
        status.Filter.IsEmpty.Should().BeTrue("selecting a hidden item clears the filter rather than hide the selection");
    }

    [TestMethod]
    public async Task A_settings_detail_shows_check_apply_expected_and_what_it_got()
    {
        var rig = Build();
        await rig.Status.CheckAsync();

        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "caps-to-escape");

        rig.Status.Detail.Facts.Should().Equal(
            ("state", "drifted"),
            ("kind", "setting · hidutil"),
            ("os", "all"),
            ("check", "hidutil property --get UserKeyMapping"),
            ("apply", ".chezmoiscripts/run_onchange_caps-to-escape.sh"),
            ("expected", "{ Src: 0x700000039 → Dst: 0x700000029 }"),
            ("got", "(null)"));
    }

    [TestMethod]
    public async Task A_package_with_an_update_stays_ok_and_shows_installed_newest_and_how_fresh_newest_is()
    {
        var rig = Build();
        rig.Backend.Versions["git"] = new PackageVersion("2.51.0", "2.52.0", true)
        {
            Index = "Homebrew",
            IndexUpdatedAt = new DateTimeOffset(2026, 10, 28, 21, 38, 0, TimeSpan.Zero),
        };
        await rig.Status.CheckAsync();
        var git = rig.Status.Items.Single(i => i.Id == "git");

        git.Group.Should().Be(DisplayGroup.Ok, "an update available is not drift");
        git.HasUpdate.Should().BeTrue();
        git.VersionText.Should().Be("2.51.0 → 2.52.0");
        rig.Status.Items.Where(i => i.Id != "git").Should().OnlyContain(i => !i.HasUpdate && i.VersionText == null);

        rig.Status.Select(git);

        rig.Status.Detail.Facts.Should().Equal(
            ("state", "ok"),
            ("kind", "package · brew"),
            ("os", "all"),
            ("source", "git"),
            ("installed", "2.51.0"),
            ("newest", "2.52.0 · update available"),
            ("as of", "Homebrew's index from Oct 28 21:38; brew update refreshes it"),
            ("page", "https://formulae.brew.sh/formula/git"));
    }

    [TestMethod]
    public async Task Versions_say_up_to_date_pinned_self_updating_and_unknown_in_words()
    {
        var rig = Build();
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "Installed.", null);
        rig.Backend.Versions["git"] = new PackageVersion("2.52.0", "2.52.0", false) { Index = "Homebrew" };
        rig.Backend.Versions["ghostty"] = new PackageVersion("1.2.0", "1.3.0", true) { Index = "Homebrew", Pinned = true };
        await rig.Status.CheckAsync();

        string Fact(string id, string key)
        {
            rig.Status.Select(rig.Status.Items.Single(i => i.Id == id));
            return rig.Status.Detail.Facts.Single(f => f.Key == key).Value;
        }

        Fact("git", "newest").Should().Be("2.52.0 · up to date");
        Fact("git", "as of").Should().Be("Homebrew's index as of its last brew update", "when the index's time is unknown");
        rig.Status.Items.Single(i => i.Id == "git").VersionText.Should().Be("2.52.0");
        Fact("ghostty", "newest").Should().Be("1.3.0 · update available, but it's pinned");

        rig.Backend.Versions["ghostty"] = new PackageVersion("1.2.0,4751", "1.5.3,6604", false) { Index = "Homebrew", UpdatesItself = true };
        rig.Backend.Versions["git"] = new PackageVersion("2.56.0.3", null, false) { Index = "winget" };
        await rig.Status.CheckAsync();

        Fact("ghostty", "installed").Should().Be("1.2.0,4751 (as Homebrew installed it; the app updates itself)");
        Fact("ghostty", "newest").Should().Be("1.5.3,6604");

        rig.Backend.Versions["ghostty"] = new PackageVersion("1.3.1", "1.4.0", true) { Index = "Homebrew", UpdatesItself = true, Recorded = "1.2.0" };
        await rig.Status.CheckAsync();

        Fact("ghostty", "installed").Should().Be("1.3.1 (the app updates itself; Homebrew installed 1.2.0)");
        Fact("ghostty", "newest").Should().Be("1.4.0 · update available");
        rig.Status.Items.Single(i => i.Id == "ghostty").VersionText.Should().Be("1.3.1 → 1.4.0", "the row shows the app's own version");

        rig.Backend.Versions["ghostty"] = new PackageVersion("1.4.0", "1.4.0", false) { Index = "Homebrew", UpdatesItself = true, Recorded = "1.4.0" };
        await rig.Status.CheckAsync();

        Fact("ghostty", "installed").Should().Be("1.4.0 (the app updates itself)");
        Fact("git", "newest").Should().Be("unknown: no winget source lists it");
        rig.Status.Items.Single(i => i.Id == "git").VersionText.Should().Be("2.56.0.3 · newest unknown",
            "the narrow detail shows this alone, so it has to say newest is unknown");
        Fact("git", "as of").Should().Be("winget's sources, last refresh unknown", "HermitCrab can't tell when winget last refreshed");
    }

    [TestMethod]
    public async Task A_drifted_dotfiles_diff_loads_on_demand()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok("-export EDITOR=nano\n+export EDITOR=vim\n"));
        await rig.Status.CheckAsync();
        var zshrc = rig.Status.Items.Single(i => i.Id == ".zshrc");

        await rig.Status.Detail.ShowAsync(zshrc);

        rig.Status.Detail.Diff.Should().Be("-export EDITOR=nano\n+export EDITOR=vim\n");
        rig.Status.Detail.IsLoadingDiff.Should().BeFalse();

        await rig.Status.Detail.ShowAsync(rig.Status.Items.Single(i => i.Id == "ghostty"));
        rig.Status.Detail.Diff.Should().BeNull("a package has no diff, and the last item's diff is cleared");
    }

    [TestMethod]
    public async Task A_cant_check_item_shows_its_last_local_result()
    {
        var desktop = new DateTimeOffset(2026, 9, 30, 9, 14, 0, TimeSpan.Zero);
        var fleet = new FleetState("test-mac").WithResults([new ItemResult(Dock, ItemState.Ok, "")], desktop);
        var rig = Build(fleet, session: SessionKind.Ssh);
        rig.Backend.Answers["dock-autohide"] = (ItemState.CantCheckHere, "Needs a logged-in desktop session.", null);
        await rig.Status.CheckAsync();

        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "dock-autohide");

        rig.Status.Detail.Facts.Should().Contain(("last local result", "✓ ok · Sep 30 09:14"));
        rig.Status.Mode.Should().Be("SSH");
    }

    [TestMethod]
    public async Task Space_ticks_a_manual_step_into_ok_and_back()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        var signin = rig.Status.Items.Single(i => i.Id == "1password-signin");
        rig.Status.Selected = signin;

        await rig.Status.ToggleTickAsync();

        signin.Group.Should().Be(DisplayGroup.Ok);
        signin.Glyph.Should().Be("☑");
        rig.Workspace.Context.Fleet.Manual["1password-signin"].On.Should().Be(new DateOnly(2026, 10, 29));
        rig.Status.Selected.Should().BeSameAs(Group(rig.Status, DisplayGroup.Ok),
            "Ok is closed, so the selection stays where the item was rather than vanishing with it");

        rig.Status.Select(signin);
        Group(rig.Status, DisplayGroup.Ok).IsExpanded.Should().BeTrue("selecting an item opens its group");
        await rig.Status.ToggleTickAsync();
        signin.Group.Should().Be(DisplayGroup.Manual);
        signin.Glyph.Should().Be("☐");
        rig.Status.Selected.Should().BeSameAs(signin, "into an open group, the selection follows the item");
    }

    [TestMethod]
    public async Task F_fixes_the_selected_item_streams_chezmoi_into_the_log_and_rechecks_it()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), _ =>
        {
            rig.Backend.Answers[".zshrc"] = (ItemState.Ok, "Matches the source.", null);   // the fix worked
            return Results.Ok("wrote ~/.zshrc\n");
        });
        await rig.Status.CheckAsync();
        var zshrc = rig.Status.Items.Single(i => i.Id == ".zshrc");
        rig.Status.Selected = zshrc;

        await rig.Status.FixSelectedAsync();

        rig.Status.Log.Lines.Should().Equal("── chezmoi apply: .zshrc ──", "wrote ~/.zshrc");
        rig.Status.Message.Should().Be("Fixed .zshrc.");
        zshrc.Group.Should().Be(DisplayGroup.Ok);
        zshrc.IsBusy.Should().BeFalse();
        rig.Transport.Calls.Single(c => c.Arguments.Contains("apply")).Arguments.Should().Contain("/Users/tester/.zshrc");
    }

    [TestMethod]
    public async Task Fix_all_waits_for_a_yes_and_a_no_applies_nothing()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), Results.Ok(""));
        await rig.Status.CheckAsync();
        // Only the dotfile is fixable without scripts; keep the others out of the plan.
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "fine", null);
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        await rig.Status.CheckAsync();

        await rig.Status.FixAllAsync();

        rig.Status.PendingFix.Should().NotBeNull();
        rig.Status.PendingFix!.Preview.Should().Contain("+export EDITOR=vim");
        rig.Status.PendingFix.Items.Select(i => i.Id).Should().Equal(".zshrc");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"),
            "nothing is applied before the yes");

        rig.Status.CancelFix();
        rig.Status.PendingFix.Should().BeNull();
        await rig.Status.ConfirmFixAsync();
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"),
            "a no means nothing to confirm later");

        await rig.Status.FixAllAsync();
        await rig.Status.ConfirmFixAsync();
        rig.Transport.Calls.Should().Contain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task F_asks_first_when_the_group_has_a_drifted_dotfile_even_with_confirm_off()
    {
        var rig = Build(options: new StatusOptions(ConfirmFixAll: false));
        rig.Transport.Expect(c => c.Arguments.Contains("--dry-run"), Results.Ok("+export EDITOR=vim\n"));
        rig.Transport.Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        await rig.Status.CheckAsync();
        rig.Status.Selected = rig.Status.Find(".zshrc");

        await rig.Status.FixGroupAsync();

        rig.Status.PendingFix.Should().NotBeNull("the fix would overwrite edits on disk");
        rig.Status.PendingFix!.Title.Should().Be("Fix drifted");
        rig.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task F_is_instant_when_nothing_on_disk_would_be_overwritten()
    {
        var rig = Build();
        rig.Backend.Answers[".zshrc"] = (ItemState.Missing, "Not on disk.", null);
        rig.Backend.Answers["caps-to-escape"] = (ItemState.Ok, "fine", null);
        rig.Backend.Answers["ghostty"] = (ItemState.Ok, "fine", null);
        rig.Transport.Expect(c => c.Arguments.Contains("apply"), Results.Ok("created ~/.zshrc\n"));
        await rig.Status.CheckAsync();
        rig.Status.Selected = rig.Status.Find(".zshrc");

        await rig.Status.FixGroupAsync();

        rig.Status.PendingFix.Should().BeNull("creating a missing file loses nothing");
        rig.Status.Log.Lines.Should().Contain("created ~/.zshrc");
    }

    [TestMethod]
    public async Task An_item_that_cant_be_fixed_says_why()
    {
        var rig = Build();
        rig.Transport.Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        await rig.Status.CheckAsync();
        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "caps-to-escape");

        await rig.Status.FixSelectedAsync();

        rig.Status.Message.Should().StartWith("Can't fix: Its `apply` names .chezmoiscripts/run_onchange_caps-to-escape.sh");
        rig.Status.Log.Lines.Should().ContainSingle().Which.Should().StartWith("caps-to-escape: Can't fix:");
    }

    [TestMethod]
    public async Task A_partial_recheck_still_records_every_item_in_the_fleet_file()
    {
        var rig = Build();
        await rig.Status.CheckAsync();
        rig.Status.Selected = rig.Status.Items.Single(i => i.Id == "ghostty");

        await rig.Status.RecheckSelectedAsync();

        var saved = rig.Transport.Files["/repo/fleet/test-mac.yaml"];
        foreach (var id in new[] { ".zshrc", "caps-to-escape", "ghostty", "dock-autohide", "1password-signin", "git" })
        {
            saved.Should().Contain($"  {id}: ");
        }
    }

    [TestMethod]
    public async Task The_status_bar_says_where_and_when()
    {
        var rig = Build();

        await rig.Status.CheckAsync();
        rig.Clock.Now = Noon.AddSeconds(12);
        rig.Status.RefreshClock();

        rig.Status.CheckedAgo.Should().Be("checked 12s ago");
        rig.Status.Mode.Should().Be("LOCAL");
        rig.Status.Revision.Should().Be("main@4f2a1c");
        rig.Status.Host.Should().Be("test-mac");
    }

    [TestMethod]
    public void The_status_bar_names_the_machines_profile_only_when_the_repo_has_profiles()
    {
        StatusRig.Build(profile: "minimal-dev", repoProfiles: ["standard", "minimal-dev"]).Status.ProfileLabel.Should().Be("minimal-dev profile");
        StatusRig.Build(repoProfiles: ["standard"]).Status.ProfileLabel.Should().Be("no profile");
        StatusRig.Build().Status.ProfileLabel.Should().BeNull("a repo without profiles looks as it always has");
        StatusRig.Build(profile: "work\u001b[2J", repoProfiles: ["work"]).Status.ProfileLabel.Should().Be("work?[2J profile", "chezmoi's config can hold anything");
    }

    /// <summary>An exception logged with its stack trace is one entry with line breaks in it, which the Log draws as
    /// several rows while it counted and scrolled by entries (cubic's review of #4). It becomes a line per row.</summary>
    [TestMethod]
    public void A_multi_line_log_entry_becomes_a_line_per_row()
    {
        var log = new LogViewModel();

        log.Append("error: System.IO.IOException: boom\n   at A.B()\r\n   at C.D()");
        log.Append("one line");

        log.Lines.Should().Equal("error: System.IO.IOException: boom", "   at A.B()", "   at C.D()", "one line");
    }

    [TestMethod]
    public async Task A_mise_tools_newest_says_where_it_comes_from_and_when_mise_couldnt_say()
    {
        var node = StatusRig.Catalog(new SpecItem("node", ItemKind.Package) { Backend = PackageBackend.Mise }, "node");
        var rig = StatusRig.Build(items: [node]);
        rig.Backend.Versions["node"] = new PackageVersion("22.11.0", "22.12.0", true) { Index = "mise" };
        await rig.Status.CheckAsync();

        string Fact(string key) => rig.Status.Detail.Facts.Single(f => f.Key == key).Value;

        rig.Status.Select(rig.Status.Items.Single());
        Fact("kind").Should().Be("package · mise");
        Fact("newest").Should().Be("22.12.0 · update available");
        Fact("as of").Should().Be("mise outdated, within the version the config asks for");

        rig.Backend.Versions["node"] = new PackageVersion("22.11.0", null, false) { Index = "mise" };
        await rig.Status.CheckAsync();
        rig.Status.Select(rig.Status.Items.Single());
        Fact("newest").Should().Be("unknown: mise outdated didn't answer");
    }
}
