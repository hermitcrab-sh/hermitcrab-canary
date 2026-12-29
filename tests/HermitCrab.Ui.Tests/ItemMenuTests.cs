using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>
/// Enter on a package, toolchain or setting opens a menu of what can be done with it in its state; on a dotfile it still
/// goes to the diff. Delete (or Backspace) removes any item from the spec and u (from the menu) uninstalls a package or
/// undoes a setting from the library, each only after a yes, with No the default. The host's hooks are fakes: nothing is
/// removed, uninstalled or undone here.
/// </summary>
[TestClass]
public sealed class ItemMenuTests
{
    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);
    private static readonly KeyPress Escape = KeyPress.Named(KeyName.Escape);
    private static readonly KeyPress Delete = KeyPress.Named(KeyName.Delete);
    private static readonly KeyPress Backspace = KeyPress.Named(KeyName.Backspace);

    private sealed record Rig(ShellViewModel Shell, StatusRig.Rig Status, List<string> Removed, List<UninstallPlan> Uninstalled)
    {
        public async Task Press(params KeyPress[] keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }

        public ItemViewModel Select(string id)
        {
            var item = Status.Status.Find(id)!;
            Status.Status.Select(item);
            return item;
        }

        public IReadOnlyList<string> MenuKeys => [.. Shell.Menu!.Actions.Select(a => a.Key)];
    }

    // ghostty is missing; git is installed (brew, 2.47.0, with an update) and fine. With brewIndex, HermitCrab's cached
    // copy of Homebrew's index gives git its homepage.
    private static async Task<Rig> Build(bool hooks = true, bool brewIndex = false)
    {
        var status = StatusRig.Build();
        if (brewIndex)
        {
            status.Transport.WithFile("/Users/tester/Library/Caches/hermitcrab/brew-index.json",
                """{"fetched":"1970-01-01T00:00:00+00:00","formulae":[{"name":"git","homepage":"https://git-scm.com","others":[],"deprecated":false}],"casks":[]}""");
        }

        status.Backend.Versions["git"] = new PackageVersion("2.47.0", "2.48.1", true) { Index = "Homebrew" };
        status.Transport
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(".chezmoiscripts/run_onchange_install-packages.sh.tmpl\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{\"entryState\":{\"/Users/tester/.chezmoiscripts/install-packages.sh\":{}}}"))
            .WithFile("/repo/.chezmoiscripts/run_onchange_install-packages.sh.tmpl", "brew bundle --file=Brewfile --no-upgrade\n");
        await status.Status.CheckAsync();
        List<string> removed = [];
        List<UninstallPlan> uninstalled = [];
        var shell = new ShellViewModel(status.Status, () => { });
        if (hooks)
        {
            shell.RemoveItem = i =>
            {
                removed.Add(i.Id);
                return Task.CompletedTask;
            };
            shell.Uninstall = uninstalled.Add;
        }

        return new Rig(shell, status, removed, uninstalled);
    }

    [TestMethod]
    public async Task Enter_on_a_missing_package_offers_fix_install_dry_run_check_and_remove_but_not_uninstall()
    {
        var rig = await Build();
        var ghostty = rig.Select("ghostty");
        await rig.Status.Status.Detail.ShowAsync(ghostty);

        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.Menu);
        rig.Shell.Focus.Should().Be(Pane.Items, "Enter on a package no longer jumps to the empty diff pane");
        rig.MenuKeys.Should().Equal(["f", "d", "r", "i", "del"], "it isn't installed, so there's nothing to uninstall");
        rig.Shell.Menu!.Actions[0].Label.Should().Be("Fix (install) · Re-run .chezmoiscripts/run_onchange_install-packages.sh.tmpl",
            "f fixes it, and for a missing item the fix is an install");
    }

    [TestMethod]
    public async Task Enter_on_a_drifted_package_offers_fix_and_says_only_fix()
    {
        var rig = await Build();
        rig.Status.Backend.Answers["git"] = (ItemState.Drifted, "Not the version the spec wants.", null);
        var git = rig.Status.Status.Find("git")!;
        await rig.Status.Status.CheckAsync([git]);
        rig.Select("git");
        await rig.Status.Status.Detail.ShowAsync(git);

        await rig.Press(Enter);

        rig.Shell.Menu!.Actions[0].Should().Match<MenuAction>(a => a.Key == "f"
            && a.Label == "Fix · Re-run .chezmoiscripts/run_onchange_install-packages.sh.tmpl");
    }

    [TestMethod]
    public async Task A_fix_the_plan_refuses_isnt_offered()
    {
        var status = StatusRig.Build();   // chezmoi lists no scripts, so nothing can install ghostty
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { }) { RemoveItem = _ => Task.CompletedTask };
        var ghostty = status.Status.Find("ghostty")!;
        status.Status.Select(ghostty);
        await status.Status.Detail.ShowAsync(ghostty);
        status.Status.Detail.FixPath.Should().StartWith("Can't fix:");

        await shell.HandleKeyAsync(Enter);

        shell.Menu!.Actions.Select(a => a.Key).Should().Equal("r", "i", "del");
    }

    [TestMethod]
    public async Task Enter_on_an_installed_package_offers_uninstall_and_never_an_update()
    {
        var rig = await Build();
        rig.Select("git");

        await rig.Press(Enter);

        rig.MenuKeys.Should().Equal(["r", "i", "u", "del"], "git is fine: nothing to install or fix, and HermitCrab has no way to update it");
        rig.Shell.Menu!.Actions.Should().NotContain(a => a.Label.Contains("pdate", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task The_menu_offers_only_what_the_host_can_do_and_no_check_while_one_runs()
    {
        var rig = await Build(hooks: false);
        rig.Select("ghostty");
        rig.Status.Status.IsChecking = true;

        await rig.Press(Enter);

        rig.MenuKeys.Should().Equal(["f", "d", "i"]);
    }

    [TestMethod]
    public async Task O_opens_the_homepage_and_i_the_package_page_from_the_list_and_the_menu()
    {
        var rig = await Build(brewIndex: true);
        rig.Status.Transport.Expect(c => c.Executable == "open", Results.Ok());
        rig.Select("git");

        await rig.Press(Enter);
        rig.MenuKeys.Should().Equal(["r", "o", "i", "u", "del"]);
        rig.Shell.Menu!.Actions.Single(a => a.Key == "o").Label.Should().Be("Open its homepage · https://git-scm.com");
        rig.Shell.Menu!.Actions.Single(a => a.Key == "i").Label.Should().Be("Open its package page · https://formulae.brew.sh/formula/git");
        await rig.Press(KeyPress.Of('o'));
        await rig.Press(Enter, KeyPress.Of('i'));
        await rig.Press(KeyPress.Of('o'), KeyPress.Of('i'));

        Opened(rig).Should().Equal("https://git-scm.com/", "https://formulae.brew.sh/formula/git", "https://git-scm.com/", "https://formulae.brew.sh/formula/git");
        rig.Shell.Commands.Single(c => c.Id == "open.page").Label().Should().Be("Open its homepage · https://git-scm.com");
        rig.Shell.Commands.Single(c => c.Id == "open.package-page").Label().Should().Be("Open its package page · https://formulae.brew.sh/formula/git");
    }

    /// <summary>A Homebrew package's homepage comes from HermitCrab's cached index; until it's known, o isn't offered
    /// rather than opening formulae.brew.sh under the homepage's name, and the list's o says i has the package page.</summary>
    [TestMethod]
    public async Task Without_a_known_homepage_a_homebrew_package_offers_only_its_package_page()
    {
        var rig = await Build();
        rig.Status.Transport.Expect(c => c.Executable == "open", Results.Ok());
        rig.Select("git");

        await rig.Press(Enter);
        rig.MenuKeys.Should().NotContain("o");
        await rig.Press(KeyPress.Of('o'));
        rig.Shell.Overlay.Should().Be(Overlay.Menu, "o is no row of this menu, so it does nothing");
        await rig.Press(Escape, KeyPress.Of('o'));

        Opened(rig).Should().BeEmpty();
        rig.Status.Status.Message.Should().Be("HermitCrab doesn't know its homepage yet; i opens its package page.");
        await rig.Press(KeyPress.Of('i'));
        Opened(rig).Should().Equal("https://formulae.brew.sh/formula/git");
        rig.Status.Status.Message.Should().Be("Opened https://formulae.brew.sh/formula/git");
    }

    /// <summary>WinGet has no site of its own: the page <c>winget show</c> names is the project's homepage, so o opens it
    /// and there's no package page for i.</summary>
    [TestMethod]
    public async Task O_falls_back_to_the_page_when_that_is_the_projects_own_and_then_there_is_no_i()
    {
        var git = StatusRig.Catalog(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget }, "Git.Git");
        var status = StatusRig.Build(items: [git]);
        status.Transport
            .Expect(c => c.Executable == "winget", Results.Ok("Found Git [Git.Git]\nHomepage: https://gitforwindows.org/\n"))
            .Expect(c => c.Executable == "open", Results.Ok());
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { });
        status.Status.Select(status.Status.Items.Single());
        await status.Status.Detail.ShowAsync(status.Status.Items.Single());

        await shell.HandleKeyAsync(Enter);
        shell.Menu!.Actions.Select(a => a.Key).Should().Equal("r", "o");
        shell.Menu!.Actions[1].Label.Should().Be("Open its homepage · https://gitforwindows.org/");
        await shell.HandleKeyAsync(KeyPress.Of('o'));
        await shell.HandleKeyAsync(KeyPress.Of('i'));

        status.Transport.Calls.Where(c => c.Executable == "open").Select(c => string.Join(' ', c.Arguments)).Should().Equal("https://gitforwindows.org/");
        status.Status.Message.Should().Be("It has no package page; o opens its homepage.");
    }

    private static IEnumerable<string> Opened(Rig rig) =>
        rig.Status.Transport.Calls.Where(c => c.Executable == "open").Select(c => string.Join(' ', c.Arguments));

    [TestMethod]
    public async Task O_is_off_for_an_item_with_no_page()
    {
        var rig = await Build();
        rig.Select("caps-to-escape");
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Press(KeyPress.Of('i'));
        await rig.Press(KeyPress.Of('o'));

        rig.Shell.Commands.Single(c => c.Id == "open.page").CanRun().Should().BeFalse();
        rig.Shell.Commands.Single(c => c.Id == "open.package-page").CanRun().Should().BeFalse();
        rig.Status.Transport.Calls.Count.Should().Be(calls);
        rig.Status.Status.Message.Should().Be("HermitCrab doesn't know a page for that.");
    }

    [TestMethod]
    public async Task Without_the_hosts_hooks_an_installed_package_offers_neither_uninstall_nor_remove()
    {
        var rig = await Build(hooks: false);
        rig.Select("git");

        await rig.Press(Enter);

        rig.MenuKeys.Should().Equal(["r", "i"]);
    }

    [TestMethod]
    public async Task A_package_with_no_known_page_has_no_open_in_its_menu()
    {
        var powertoys = StatusRig.Catalog(new SpecItem("Microsoft.PowerToys", ItemKind.Package) { Backend = PackageBackend.Winget }, "Microsoft.PowerToys");
        var status = StatusRig.Build(items: [powertoys]);
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { });
        status.Status.Select(status.Status.Items.Single());
        await status.Status.Detail.ShowAsync(status.Status.Items.Single());

        await shell.HandleKeyAsync(Enter);

        shell.Menu!.Actions.Select(a => a.Key).Should().Equal("r");
    }

    [TestMethod]
    public async Task Under_60_columns_enter_on_a_package_still_opens_its_menu_and_a_dotfile_its_detail()
    {
        var rig = await Build();
        rig.Shell.Resize(50, 20);
        rig.Select("git");

        await rig.Press(Enter);
        rig.Shell.Overlay.Should().Be(Overlay.Menu, "uninstall and remove are reachable in the compact layout too");
        rig.MenuKeys.Should().Contain(["u", "del"]);

        await rig.Press(Escape);
        rig.Select(".zshrc");
        await rig.Press(Enter);
        rig.Shell.Overlay.Should().Be(Overlay.Detail);
    }

    [TestMethod]
    public async Task Over_ssh_i_shows_the_page_instead_of_opening_a_browser_on_the_far_machine()
    {
        var status = StatusRig.Build(session: HermitCrab.Engine.Transport.SessionKind.Ssh);
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { });
        status.Status.Select(status.Status.Find("git")!);

        await shell.HandleKeyAsync(KeyPress.Of('i'));

        status.Transport.Calls.Select(c => c.Executable).Should().NotContain(["open", "xdg-open", "cmd"]);
        status.Status.Message.Should().Be("Over SSH there's no browser here to open it; its page is https://formulae.brew.sh/formula/git");
    }

    [TestMethod]
    public async Task A_questions_scroll_keys_go_to_its_scroll_viewer_and_its_answers_to_the_shell()
    {
        var rig = await Build();
        rig.Select("git");
        await rig.Press(Delete);

        rig.Shell.OwnerOf(KeyPress.Of('j')).Should().Be(KeyOwner.Control);
        rig.Shell.OwnerOf(KeyPress.Named(KeyName.PageDown)).Should().Be(KeyOwner.Control);
        rig.Shell.OwnerOf(KeyPress.Of('y')).Should().Be(KeyOwner.Shell);
        rig.Shell.OwnerOf(Enter).Should().Be(KeyOwner.Shell);
    }

    [TestMethod]
    public async Task Enter_on_a_dotfile_still_goes_to_the_diff()
    {
        var rig = await Build();
        rig.Select(".zshrc");

        await rig.Press(Enter);

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Focus.Should().Be(Pane.Diff);
    }

    [TestMethod]
    public async Task Escape_closes_the_menu_and_runs_nothing()
    {
        var rig = await Build();
        rig.Select("ghostty");
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Press(Enter, KeyPress.Of('j'), Escape);

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Menu.Should().BeNull();
        rig.Status.Transport.Calls.Count.Should().Be(calls, "esc runs nothing, and j only moved the menu's selection");
        rig.Removed.Should().BeEmpty();
    }

    [TestMethod]
    public async Task F_from_the_menu_installs_through_chezmoi_apply()
    {
        var rig = await Build();
        rig.Status.Transport
            .Expect(c => c.Arguments.Contains("delete"), Results.Ok())
            .Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        rig.Select("ghostty");

        await rig.Press(Enter, KeyPress.Of('f'));

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Status.Transport.Calls.Should().Contain(c => c.Arguments.SequenceEqual(new[]
        {
            "--source", "/repo", "--no-tty", "apply", "--force", "/Users/tester/.chezmoiscripts/install-packages.sh",
        }));
    }

    [TestMethod]
    public async Task Enter_on_a_menu_row_runs_it_and_j_k_choose_the_row()
    {
        var rig = await Build();
        rig.Select("ghostty");

        await rig.Press(Enter, KeyPress.Of('j'), KeyPress.Of('j'), KeyPress.Of('k'));
        rig.Shell.Menu!.Selected!.Key.Should().Be("d");
        await rig.Press(Enter);

        rig.Status.Status.Message.Should().StartWith("Dry run:", "d is the dry run, which writes to the Log and changes nothing");
        rig.Status.Transport.Calls.Should().NotContain(c => c.Arguments.Contains("--force") && !c.Arguments.Contains("--dry-run"));
    }

    [TestMethod]
    public async Task R_from_the_menu_checks_the_item_again()
    {
        var rig = await Build();
        var ghostty = rig.Select("ghostty");
        rig.Status.Backend.Answers["ghostty"] = (ItemState.Ok, "Installed.", null);

        await rig.Press(Enter, KeyPress.Of('r'));

        ghostty.Group.Should().Be(DisplayGroup.Ok);
    }

    [TestMethod]
    public async Task Remove_from_the_menu_asks_first_says_it_stays_installed_and_no_is_the_default()
    {
        var rig = await Build();
        rig.Select("ghostty");

        await rig.Press(Enter, Delete);

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        rig.Shell.Question!.Title.Should().Be("Remove ghostty from your spec?");
        rig.Shell.Question.What.Should().Be("It stays installed on this Mac.");
        rig.Shell.Question.Footer.Should().Be("Only the spec changes, uncommitted until you save it.");
        rig.Removed.Should().BeEmpty("nothing happens before the answer");

        await rig.Press(Enter);
        rig.Removed.Should().BeEmpty("↵ answers no");
        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Status.Status.Message.Should().Be("Nothing changed.");

        await rig.Press(Enter, Delete, KeyPress.Of('y'));
        rig.Removed.Should().Equal("ghostty");
    }

    [TestMethod]
    [DataRow(".zshrc", "~/.zshrc stays on this Mac as it is.")]
    [DataRow("caps-to-escape", "The setting stays as it is on this Mac.")]
    [DataRow("1password-signin", "Nothing on this Mac changes.")]
    [DataRow("git", "It stays installed on this Mac.")]
    public async Task Delete_or_backspace_on_the_list_removes_any_kind_of_item_after_a_yes(string id, string stays)
    {
        var rig = await Build();
        rig.Select(id);

        await rig.Press(Delete);
        rig.Shell.Question!.What.Should().Be(stays);
        await rig.Press(KeyPress.Of('n'));
        rig.Removed.Should().BeEmpty();

        await rig.Press(Backspace, KeyPress.Of('y'));
        rig.Removed.Should().Equal(id);
    }

    [TestMethod]
    [DataRow("fonts/Hack.ttf", "It stays installed on this Mac.", "Its files are deleted from the repo: fonts/Hack.ttf.")]
    [DataRow(null, "Nothing on this Mac changes.", "Only its entry goes: the repo has no fonts/Hack.ttf.")]
    public void Removing_a_font_says_its_files_go_only_when_the_repo_has_them(string? native, string what, string more)
    {
        var status = StatusRig.Build(items: [StatusRig.Catalog(new SpecItem("hack", ItemKind.Font) { Path = "fonts/Hack.ttf" }, native)]);
        var shell = new ShellViewModel(status.Status, () => { }) { RemoveItem = _ => Task.CompletedTask };

        shell.AskRemove(status.Status.Find("hack")!);

        shell.Question!.What.Should().Be(what);
        shell.Question.Details.Should().Equal(more);
    }

    /// <summary>With a host that runs it with a terminal (the TUI's terminal pane), the menu's install goes there, where an
    /// installer that needs a password can ask, and nothing is applied here.</summary>
    [TestMethod]
    public async Task F_from_the_menu_goes_to_the_terminal_when_the_host_has_one()
    {
        var rig = await Build();
        List<string> withTerminal = [];
        rig.Shell.FixWithTerminal = items =>
        {
            withTerminal.AddRange(items.Select(i => i.Id));
            return Task.CompletedTask;
        };
        rig.Select("ghostty");
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Press(Enter, KeyPress.Of('f'));

        withTerminal.Should().Equal("ghostty");
        rig.Status.Transport.Calls.Skip(calls).Should().NotContain(c => c.Arguments.Contains("apply"), "nothing is applied in the TUI itself");
    }

    [TestMethod]
    public async Task In_the_pane_an_uninstall_still_asks_first_says_where_it_runs_and_runs_only_on_a_yes()
    {
        var rig = await Build();
        rig.Shell.RunsInPane = true;
        rig.Select("git");

        await rig.Press(Enter, KeyPress.Of('u'));

        rig.Shell.Question!.Footer.Should().Be("Runs in a pane here; it may ask for a password.");
        await rig.Press(KeyPress.Of('n'));
        rig.Uninstalled.Should().BeEmpty("n answers no");
        await rig.Press(Enter, KeyPress.Of('u'), Enter);
        rig.Uninstalled.Should().BeEmpty("↵ answers no");
        await rig.Press(Enter, KeyPress.Of('u'), KeyPress.Of('y'));
        rig.Uninstalled.Should().ContainSingle().Which.ItemId.Should().Be("git");
    }

    [TestMethod]
    public async Task Uninstall_shows_the_exact_command_first_and_only_a_yes_hands_it_over()
    {
        var rig = await Build();
        rig.Select("git");

        await rig.Press(Enter, KeyPress.Of('u'));

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        rig.Shell.Question!.Title.Should().Be("Uninstall git?");
        rig.Shell.Question.Commands.Should().Equal("brew uninstall git");
        rig.Uninstalled.Should().BeEmpty("nothing runs before the answer");

        await rig.Press(Enter);
        rig.Uninstalled.Should().BeEmpty("↵ answers no");
        await rig.Press(Enter, KeyPress.Of('u'), Escape);
        rig.Uninstalled.Should().BeEmpty("esc answers no");

        await rig.Press(Enter, KeyPress.Of('u'), KeyPress.Of('y'));
        rig.Uninstalled.Should().ContainSingle().Which.ItemId.Should().Be("git");
        rig.Removed.Should().BeEmpty("uninstalling never takes it out of the spec by itself");
    }

    [TestMethod]
    public async Task After_an_uninstall_removing_from_the_spec_is_offered_as_its_own_question()
    {
        var rig = await Build();
        var git = rig.Select("git");

        rig.Shell.AskRemove(git, afterUninstall: true);

        rig.Shell.Question!.Title.Should().Be("Also remove git from the spec?");
        rig.Shell.Question.What.Should().Be("Kept in the spec, the next apply installs it again.");
        await rig.Press(Enter);
        rig.Removed.Should().BeEmpty("no is the default here too");
    }

    [TestMethod]
    public async Task Machine_changes_and_undo_each_require_an_explicit_yes()
    {
        var choice = TweakCatalog.LibraryFor(TargetOs.Windows).Single(t => t.Id == "windows-login-blur-off");
        var item = StatusRig.Catalog(new SpecItem("blur", ItemKind.Setting) { Tweak = choice.Id, Check = choice.Check });
        var rig = StatusRig.Build(items: [item]);
        var context = rig.Workspace.Context with { Target = rig.Transport.Target with { Os = TargetOs.Windows } };
        var workspace = new HermitCrab.Engine.Workspace(context, [item], []);
        var status = new StatusViewModel(workspace, ImmediateDispatcher.Instance, rig.Clock);
        status.Select(status.Find("blur")!);
        var executed = new List<bool>();
        var shell = new ShellViewModel(status, () => { })
        {
            PlanMachineSetting = (_, undo) => Task.FromResult(new MachineSettingPlan(choice.Title, "reg.exe preview", () =>
            {
                executed.Add(undo);
                return Task.FromResult(new SetupResult("Administrator approval cancelled."));
            })),
        };

        foreach (var key in new[] { 'a', 'u' })
        {
            await shell.HandleKeyAsync(Enter);
            await shell.HandleKeyAsync(KeyPress.Of(key));
            shell.Question!.Title.Should().Contain("all users");
            shell.Question.Commands.Should().Equal("reg.exe preview");
            await shell.HandleKeyAsync(Enter);
            executed.Should().BeEmpty();

            await shell.HandleKeyAsync(Enter);
            await shell.HandleKeyAsync(KeyPress.Of(key));
            await shell.HandleKeyAsync(KeyPress.Of('y'));
            executed.Should().Equal(key == 'u');
            status.Message.Should().Contain("cancelled");
            executed.Clear();
        }
    }

    private static readonly Tweak DesktopTweak = TweakCatalog.For(HermitCrab.Engine.Transport.TargetOs.MacOS).Single(t => t.Id == "desktop-createdesktop");

    private static readonly CatalogItem Desktop = StatusRig.Catalog(new SpecItem("desktop-createdesktop", ItemKind.Setting)
    {
        Check = DesktopTweak.Check,
        Tweak = DesktopTweak.Id,
        Apply = ".chezmoiscripts/run_onchange_desktop-createdesktop.sh.tmpl",
    });

    // Written by hand with the library tweak's check, so nothing records it as from the library.
    private static readonly CatalogItem Copied = StatusRig.Catalog(new SpecItem("my-desktop", ItemKind.Setting) { Check = DesktopTweak.Check });

    private sealed record UndoRig(ShellViewModel Shell, StatusRig.Rig Status, List<string> Removed, List<UndoPlan> Undone);

    // A setting from the library beside one written by hand, with the value from before HermitCrab set it saved.
    private static async Task<UndoRig> BuildUndo(bool hooks = true)
    {
        var status = StatusRig.Build(items: [Desktop, Copied, StatusRig.Caps]);
        status.Transport.WithFile("/Users/tester/Library/Application Support/HermitCrab/undo/com.apple.finder.CreateDesktop", "boolean\n1\n");
        await status.Status.CheckAsync();
        List<string> removed = [];
        List<UndoPlan> undone = [];
        var shell = new ShellViewModel(status.Status, () => { })
        {
            RemoveItem = i =>
            {
                removed.Add(i.Id);
                return Task.CompletedTask;
            },
        };
        if (hooks)
        {
            shell.PlanUndo = item => SettingUndo.PlanAsync(status.Transport, status.Transport.Target, item);
            shell.Undo = undone.Add;
        }

        return new UndoRig(shell, status, removed, undone);
    }

    [TestMethod]
    public async Task Enter_on_a_setting_from_the_library_offers_undo_and_on_a_hand_written_one_doesnt()
    {
        var rig = await BuildUndo();

        rig.Status.Status.Select(rig.Status.Status.Find("desktop-createdesktop")!);
        await rig.Shell.HandleKeyAsync(Enter);
        rig.Shell.Overlay.Should().Be(Overlay.Menu);
        rig.Shell.Menu!.Actions.Should().Contain(a => a.Key == "u" && a.Label == "Undo…");

        await rig.Shell.HandleKeyAsync(Escape);
        rig.Status.Status.Select(rig.Status.Status.Find("caps-to-escape")!);
        await rig.Shell.HandleKeyAsync(Enter);
        rig.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain("u", "HermitCrab can't know how to undo a setting written by hand");

        await rig.Shell.HandleKeyAsync(Escape);
        rig.Status.Status.Select(rig.Status.Status.Find("my-desktop")!);
        await rig.Shell.HandleKeyAsync(Enter);
        rig.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain("u", "reusing a library check doesn't make a setting one from the library");
    }

    [TestMethod]
    public async Task Under_60_columns_a_settings_menu_has_its_details_as_a_row()
    {
        var rig = await BuildUndo();
        rig.Shell.Resize(50, 20);
        rig.Status.Status.Select(rig.Status.Status.Find("caps-to-escape")!);

        await rig.Shell.HandleKeyAsync(Enter);
        rig.Shell.Menu!.Actions.Should().Contain(a => a.Key == "l" && a.Label == "Details…", "i is a package's package page");
        await rig.Shell.HandleKeyAsync(KeyPress.Of('l'));

        rig.Shell.Overlay.Should().Be(Overlay.Detail, "the check, apply and what it got are still one key away");
    }

    [TestMethod]
    public async Task A_wide_menu_has_no_details_row_since_the_detail_pane_is_beside_it()
    {
        var rig = await BuildUndo();
        rig.Status.Status.Select(rig.Status.Status.Find("caps-to-escape")!);

        await rig.Shell.HandleKeyAsync(Enter);

        rig.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain("l");
    }

    [TestMethod]
    public async Task Without_the_hosts_hooks_a_setting_offers_no_undo()
    {
        var rig = await BuildUndo(hooks: false);
        rig.Status.Status.Select(rig.Status.Status.Find("desktop-createdesktop")!);

        await rig.Shell.HandleKeyAsync(Enter);

        rig.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain("u");
    }

    [TestMethod]
    public async Task Undo_shows_the_exact_commands_first_and_only_a_yes_hands_it_over()
    {
        var rig = await BuildUndo();
        rig.Status.Status.Select(rig.Status.Status.Find("desktop-createdesktop")!);
        var calls = rig.Status.Transport.Calls.Count;

        await rig.Shell.HandleKeyAsync(Enter);
        await rig.Shell.HandleKeyAsync(KeyPress.Of('u'));

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        rig.Shell.Question!.Title.Should().Be("Undo desktop-createdesktop?");
        rig.Shell.Question.Yes.Should().Be("undo");
        rig.Shell.Question.Commands.Should().Equal("defaults write com.apple.finder CreateDesktop -bool true", "killall Finder");
        rig.Shell.Question.What.Should().Be("CreateDesktop back to 1, as before");
        rig.Shell.Question.Footer.Should().Be("Runs in the terminal, then comes back here.");
        rig.Shell.Question.ShowsDetails.Should().BeFalse("the details are behind i, never shown by default");
        rig.Shell.Question.Details.Should().Contain(l => l.Contains("next apply sets it again", StringComparison.Ordinal));

        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));
        rig.Shell.Overlay.Should().Be(Overlay.Question, "i answers nothing");
        rig.Shell.Question!.ShowsDetails.Should().BeTrue();
        rig.Shell.Question.More.Should().ContainInOrder("Runs exactly:", "  defaults write com.apple.finder CreateDesktop -bool true", "  killall Finder");
        rig.Undone.Should().BeEmpty();
        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));
        rig.Shell.Question!.ShowsDetails.Should().BeFalse("i again hides them");

        await rig.Shell.HandleKeyAsync(Enter);
        rig.Undone.Should().BeEmpty("↵ answers no");
        rig.Status.Status.Message.Should().Be("Nothing changed.");
        foreach (var key in new[] { Escape, KeyPress.Of('n') })
        {
            await rig.Shell.HandleKeyAsync(Enter);
            await rig.Shell.HandleKeyAsync(KeyPress.Of('u'));
            await rig.Shell.HandleKeyAsync(key);
            rig.Undone.Should().BeEmpty($"{key} answers no");
        }

        rig.Status.Transport.Calls.Count.Should().Be(calls, "the TUI itself never runs an undo");

        await rig.Shell.HandleKeyAsync(Enter);
        await rig.Shell.HandleKeyAsync(KeyPress.Of('u'));
        await rig.Shell.HandleKeyAsync(KeyPress.Of('y'));
        rig.Undone.Should().ContainSingle().Which.ItemId.Should().Be("desktop-createdesktop");
        rig.Removed.Should().BeEmpty("undoing never takes it out of the spec by itself");
        rig.Status.Transport.Calls.Count.Should().Be(calls, "a yes hands the plan to the host's terminal; nothing runs under the TUI");
    }

    [TestMethod]
    public async Task After_an_undo_removing_from_the_spec_is_offered_saying_the_next_apply_would_set_it_again()
    {
        var rig = await BuildUndo();
        var desktop = rig.Status.Status.Find("desktop-createdesktop")!;

        rig.Shell.AskRemove(desktop, afterUninstall: true);

        rig.Shell.Question!.Title.Should().Be("Also remove desktop-createdesktop from the spec?");
        rig.Shell.Question.What.Should().Be("Kept in the spec, the next apply sets it again.");
        await rig.Shell.HandleKeyAsync(Enter);
        rig.Removed.Should().BeEmpty("no is the default here too");
    }

    /// <summary>The Copilot key: Windows refuses apps' writes, so the menu opens Settings instead of offering a fix.</summary>
    [TestMethod]
    public async Task A_setting_only_a_person_can_change_offers_its_settings_page_and_no_fix_or_undo()
    {
        var tweak = TweakCatalog.For(TargetOs.Windows).Single(t => t.Id == "windows-copilot-key-right-control");
        var item = StatusRig.Catalog(new SpecItem("copilot-key", ItemKind.Setting) { Os = [TargetOs.Windows], Check = tweak.Check, Tweak = tweak.Id }) with { ByHand = tweak.ByHand };
        var rig = StatusRig.Build(items: [item], os: TargetOs.Windows);
        rig.Backend.Answers["copilot-key"] = (ItemState.Manual, tweak.ByHand!.Instructions, null);
        rig.Transport.Expect("cmd", [], HermitCrab.Engine.Tests.Results.Ok());
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { Undo = _ => { }, PlanUndo = _ => Task.FromResult<UndoPlan?>(null) };
        rig.Status.Select(rig.Status.Find("copilot-key")!);

        await shell.HandleKeyAsync(Enter);
        shell.Menu!.Actions.Select(a => a.Key).Should().Contain("o").And.NotContain("f").And.NotContain("u");
        await shell.HandleKeyAsync(KeyPress.Of('o'));

        rig.Transport.Calls.Should().Contain(c => c.Executable == "cmd" && c.Arguments.Last() == tweak.ByHand.Page);
        rig.Status.Message.Should().StartWith("Opened Windows Settings.");
    }
}
