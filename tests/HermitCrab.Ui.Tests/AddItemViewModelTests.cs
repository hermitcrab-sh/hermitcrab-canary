using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class AddItemViewModelTests
{
    private sealed class Rig
    {
        public Rig(params CatalogItem[] items)
        {
            Status = StatusRig.Build(items: items.Length == 0 ? null : items);
            Status.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
            Form = new AddItemViewModel(new RepoActions(Status.Workspace), Finished.Add);
        }

        public StatusRig.Rig Status { get; }

        public AddItemViewModel Form { get; }

        public List<string?> Finished { get; } = [];

        public string Yaml => Status.Transport.Files["/repo/hermitcrab.yaml"];

        public void Choose(ItemKind kind) => Form.Kind = Form.Kinds.Single(k => k.Kind == kind);

        public void ChooseRuntime(string id) => Form.Runtime = Form.Runtimes.Single(r => (string)r.Value == id);
    }

    [TestMethod]
    public async Task An_item_is_written_with_what_was_typed_and_finishes_with_what_happened()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Manual);

        rig.Form.Id = "signin";
        rig.Form.Note = "Sign in";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("id: \"signin\"").And.Contain("kind: manual").And.Contain("note: \"Sign in\"");
        rig.Finished.Should().Equal("Added signin to hermitcrab.yaml.");
    }

    [TestMethod]
    public async Task Choosing_setting_writes_a_setting_with_its_check()
    {
        var rig = new Rig();

        rig.Form.MoveKind(2);
        rig.Form.Id = "dock";
        rig.Form.Check = "true";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("kind: setting").And.Contain("check: \"true\"");
    }

    [TestMethod]
    public async Task A_set_command_reaches_the_script_and_the_spec_points_at_it()
    {
        var rig = new Rig();

        rig.Form.MoveKind(2);
        rig.Form.Id = "dock";
        rig.Form.Check = "true";
        rig.Form.Set = "defaults write x y";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"");
        rig.Status.Transport.Files["/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl"].Should().Contain("defaults write x y");
    }

    [TestMethod]
    public void Browsing_lists_this_os_and_searching_narrows_it()
    {
        var rig = new Rig();

        rig.Form.Browse();

        rig.Form.IsBrowsing.Should().BeTrue();
        rig.Form.Matches.Should().HaveCountGreaterThan(50).And.OnlyContain(t => t.Os == "macos");
        rig.Form.SelectedTweak.Should().Be(rig.Form.Matches[0]);

        rig.Form.Query = "autohide dock";

        rig.Form.Matches.Should().NotBeEmpty().And.OnlyContain(t => t.Category == "Dock");
        rig.Form.SelectedTweak.Should().Be(rig.Form.Matches[0], "the highlight stays on something that's listed");
    }

    private static AddItemViewModel WindowsLibrary(FakeTransport transport)
    {
        var rig = StatusRig.Build();
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Transport = transport, Target = transport.Target }, [], []);
        return new AddItemViewModel(new RepoActions(workspace), _ => { });
    }

    [TestMethod]
    public void Windows_reads_only_built_in_checks_once_and_search_keeps_the_current_choice_in_view()
    {
        var target = new FakeTransport().Expect("pwsh", [], Results.Ok("windows-task-view-off\r\nwindows-game-mode-on\r\n"));
        var form = WindowsLibrary(target);
        var tweaks = TweakCatalog.LibraryFor(TargetOs.Windows);
        form.LibraryText.Should().Contain($"{tweaks.DistinctBy(t => t.Slot).Count()} Windows settings ({tweaks.Count} choices)");
        form.Browse();
        foreach (var row in form.Matches)
        {
            form.SelectedTweak = row;
            form.SelectionFacts.Should().Contain("Windows 11 default");
            form.SelectionAdvice.Should().NotBeNullOrWhiteSpace();
        }

        var probes = target.Calls.Count;
        form.Query = "task view shown";
        form.Matches.Should().ContainSingle();
        form.SelectionFacts.Should().Be("Current Hidden  ·  Windows 11 default Shown");
        form.SelectionAdvice.Should().Contain("Win+Tab");
        form.UseSelected();
        target.Calls.Should().HaveCount(probes);
        var choice = tweaks.Single(t => t.Id == "windows-task-view-on");
        (form.Id, form.Check, form.Set).Should().Be((choice.Id, choice.Check, choice.Set));
        target.Files.Should().BeEmpty();
        var script = string.Join("\n", target.Calls.Select(c => c.Arguments.Last()));
        script.Should().NotContain("Set-ItemProperty").And.NotContain("New-Item").And.NotContain("exit ");
        foreach (var tweak in tweaks)
        {
            script.Should().Contain(tweak.Check["exit ".Length..]).And.Contain($"'{tweak.Id}'");
        }
    }

    [TestMethod]
    public void Device_permissions_distinguish_missing_overrides_from_explicit_policy_and_personal_preferences()
    {
        var target = new FakeTransport().Expect("pwsh", [], Results.Ok(
            "windows-widgets\nwindows-clipboard-history-blocked\nwindows-clipboard-sync-allowed\n"));
        var form = WindowsLibrary(target);
        form.Browse();
        form.Query = "widgets allowed";
        form.Matches.Should().ContainSingle();
        form.SelectionFacts.Should().Be("Current Not configured  ·  Windows 11 default Allowed");
        form.SelectionAdvice.Should().Contain("Windows 11 Pro");
        form.SelectionSet.Should().Contain("All users");
        form.Query = "clipboard history allowed";
        form.SelectionFacts.Should().Be("Current Blocked  ·  Windows 11 default Allowed");
        form.SelectionAdvice.Should().Contain("Win+V");
        form.Query = "clipboard sync blocked";
        form.SelectionFacts.Should().Be("Current Allowed  ·  Windows 11 default Allowed");
        form.SelectionAdvice.Should().Contain("opt into");
        var script = string.Join("\n", target.Calls.Select(c => c.Arguments.Last()));
        script.Should().Contain("'windows-widgets'").And.Contain("'windows-clipboard-history'").And.Contain("'windows-clipboard-sync'");
    }

    [TestMethod]
    public async Task Administrator_choices_record_only_the_check_and_never_write_an_apply_script()
    {
        var target = new FakeTransport().Expect("pwsh", [], Results.Ok("windows-long-paths-off\nwindows-login-blur-on\n"));
        var form = WindowsLibrary(target);
        form.Browse();
        var probes = target.Calls.Count;
        form.Query = "long paths";
        form.SelectedTweak = form.Matches.Single(t => t.Choice == "On");
        form.SelectionFacts.Should().Contain("Current Off");
        form.SelectionSet.Should().Contain("Administrator approval");
        form.UseSelected();
        form.ShowsMachineSetting.Should().BeTrue();
        form.ShowsSet.Should().BeFalse();
        form.ShowsStage.Should().BeFalse();
        form.Move(1);
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Kind);
        form.Set = "not a built-in";
        await form.AddAsync();
        form.Problem.Should().Contain("Administrator settings");
        target.Files.Should().BeEmpty();
        form.Set = "";
        await form.AddAsync();
        form.Problem.Should().BeNull();
        var yaml = target.Files.Values.Single();
        var parsed = SpecLoader.Parse(yaml);
        parsed.Diagnostics.Should().BeEmpty();
        var item = parsed.Spec!.Items.Single();
        item.Apply.Should().BeNull();
        MachineSetting.Matches(item, TargetOs.Windows).Should().BeTrue();
        target.Calls.Should().HaveCount(probes, "saving runs no commands");
    }

    [TestMethod]
    public void Explorer_choices_show_the_actual_value_even_when_the_default_is_inverted()
    {
        var form = WindowsLibrary(new FakeTransport().Expect("pwsh", [], Results.Ok("windows-file-extensions-shown\n")));
        form.Browse();
        form.Query = "file extensions hidden";

        form.Matches.Should().ContainSingle();
        form.SelectionFacts.Should().Be("Current Shown  ·  Windows 11 default Hidden");
        form.SelectionAdvice.Should().Contain("report.pdf");
        form.UseSelected();
        form.Set.Should().Contain("-Name 'HideFileExt' -Value 1");
        form.Note.Should().Contain("Known file extensions · Hidden");
    }

    [TestMethod]
    public void Unknown_and_unavailable_are_distinct_and_reopening_refreshes_the_target()
    {
        var answer = Results.Ok();
        var target = new FakeTransport().Expect("pwsh", [], _ => answer);
        var form = WindowsLibrary(target);
        form.Browse();
        form.Query = "game mode";
        form.SelectionFacts.Should().Be("Current Unknown  ·  Windows 11 default On");
        form.CloseBrowser();

        answer = Results.TimedOut();
        form.Browse();
        form.Query = "game mode";
        form.SelectionFacts.Should().Contain("Current Unavailable");
        form.CloseBrowser();

        answer = Results.Ok("windows-game-mode-off\n");
        form.Browse();
        form.Query = "game mode";
        form.SelectionFacts.Should().Contain("Current Off");
        target.Calls.Count.Should().BeGreaterThanOrEqualTo(3);
    }

    /// <summary>On a Mac the choices read as on Windows: the one that matches, the macOS default when the key isn't set
    /// (a fresh Mac), Unknown for a slider position no choice names, and Unavailable when the read fails.</summary>
    [TestMethod]
    public void Mac_choices_show_the_current_one_and_read_a_key_thats_not_set_as_the_macos_default()
    {
        var answer = Results.Ok("keyboard-key-repeat-rate-fast\nNSGlobalDomain.InitialKeyRepeat\n");
        var rig = new Rig();
        rig.Status.Transport.Expect("/bin/sh", ["-c"], _ => answer);
        var form = rig.Form;

        form.Browse();
        form.Query = "repeat rate";
        form.Matches.Where(t => t.Choice is not null).Select(t => t.Choice).Should().Equal("Slow", "Medium", "Standard", "Fast", "Faster than Settings");
        form.SelectedTweak = form.Matches.Single(t => t.Choice == "Standard");
        form.SelectionFacts.Should().Be("Current Fast  ·  macOS default 83 ms");
        form.SelectionAdvice.Should().Contain("see Key held down behavior");
        form.Query = "repeat delay short";
        form.SelectedTweak = form.Matches.Single(t => t.Choice == "Short");
        form.SelectionFacts.Should().Be("Current 500 ms (not set)  ·  macOS default 500 ms", "what macOS acts on while the key isn't set, which no choice gives");

        var script = rig.Status.Transport.Calls.Single().Arguments.Last();
        foreach (var choice in TweakCatalog.For(TargetOs.MacOS).Where(t => t.DefaultChoice is not null))
        {
            script.Should().Contain($"if {choice.Check}; then echo '{choice.Id}'; fi");
        }

        script.Should().Contain("defaults read-type NSGlobalDomain \"KeyRepeat\" >/dev/null 2>&1 || echo 'NSGlobalDomain.KeyRepeat'")
            .And.Contain("defaults read-type NSGlobalDomain \"InitialKeyRepeat\" >/dev/null 2>&1 || echo 'NSGlobalDomain.InitialKeyRepeat'")
            .And.NotContain("defaults write").And.NotContain("defaults delete");

        form.UseSelected();
        var picked = TweakCatalog.For(TargetOs.MacOS).Single(t => t.Id == "keyboard-repeat-delay-short");
        (form.Id, form.Note, form.Check, form.Set).Should().Be((picked.Id, "Delay until repeat · Short (250 ms)", picked.Check, picked.Set));

        answer = Results.Ok("keyboard-repeat-delay-short\n");
        form.Browse();
        form.Query = "repeat rate fast";
        form.SelectedTweak = form.Matches.First(t => t.Choice == "Fast");
        form.SelectionFacts.Should().Be("Current Unknown  ·  macOS default 83 ms", "a value no choice names isn't one of them");

        answer = Results.TimedOut();
        form.Browse();
        form.Query = "repeat rate fast";
        form.SelectionFacts.Should().Be("Current Unavailable  ·  macOS default 83 ms");
        rig.Status.Transport.Calls.Should().HaveCount(3, "each visit reads once");
        rig.Yaml.Should().Be("items: []\n");
    }

    [TestMethod]
    public void A_search_with_no_matches_leaves_nothing_to_use()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "no such tweak anywhere";

        rig.Form.UseSelected();

        rig.Form.IsBrowsing.Should().BeTrue();
        rig.Form.Id.Should().BeEmpty();
    }

    [TestMethod]
    public void Using_a_tweak_fills_in_the_form_and_writes_nothing_yet()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "autohide";
        var tweak = rig.Form.SelectedTweak!;

        rig.Form.UseSelected();

        rig.Form.IsBrowsing.Should().BeFalse();
        rig.Form.Kind.Kind.Should().Be(ItemKind.Setting);
        (rig.Form.Id, rig.Form.Note, rig.Form.Check, rig.Form.Set).Should().Be((tweak.Id, tweak.Description, tweak.Check, tweak.Set));
        rig.Form.Focus.Should().Be(AddItemField.Id);
        rig.Yaml.Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_used_tweak_is_added_like_anything_typed()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "autohide";
        var tweak = rig.Form.SelectedTweak!;
        rig.Form.UseSelected();

        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain($"id: \"{tweak.Id}\"").And.Contain("apply:").And.Contain($"tweak: \"{tweak.Ref}\"", "the add screen records where it came from");
        rig.Status.Transport.Files[$"/repo/.chezmoiscripts/run_onchange_{tweak.Id}.sh.tmpl"].Should().Contain(tweak.Set).And.Contain("HermitCrab/undo");
    }

    [TestMethod]
    public async Task A_used_tweak_whose_check_was_edited_isnt_recorded_as_from_the_library()
    {
        var rig = new Rig();
        rig.Form.Browse();
        rig.Form.Query = "autohide";
        rig.Form.UseSelected();
        rig.Form.Check += " && true";

        await rig.Form.AddAsync();

        rig.Yaml.Should().NotContain("tweak:");
    }

    [TestMethod]
    public void Esc_on_the_picker_goes_back_with_the_form_as_it_was()
    {
        var rig = new Rig();
        rig.Form.Id = "mine";
        rig.Form.Browse();

        rig.Form.CloseBrowser();

        rig.Form.IsBrowsing.Should().BeFalse();
        rig.Form.Id.Should().Be("mine");
    }

    [TestMethod]
    public void Linux_has_no_catalog_so_browsing_does_nothing_and_isnt_offered()
    {
        var status = StatusRig.Build();
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = HermitCrab.Engine.Transport.TargetOs.Linux };
        var workspace = new HermitCrab.Engine.Workspace(status.Workspace.Context with { Transport = transport, Target = transport.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });

        form.Browse();

        form.IsBrowsing.Should().BeFalse();
        form.Hint.Should().NotContain("browse");

        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        form.ShowsLibrary.Should().BeFalse("only Write your own, with nothing to pick from");
        form.Hint.Should().NotContain("library");
        form.Move(1);
        form.Focus.Should().Be(AddItemField.Id);
    }

    /// <summary>John: the library hid behind /, and called its settings tweaks. Setting's first path is the library,
    /// counted for this OS; ↵ there opens it and writes nothing.</summary>
    [TestMethod]
    public async Task Setting_offers_the_library_first_and_enter_there_opens_it()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);

        rig.Form.ShowsLibrary.Should().BeTrue();
        rig.Form.LibraryText.Should().Be($"Browse {TweakCatalog.For(HermitCrab.Engine.Transport.TargetOs.MacOS).Count} ready-made macOS settings…");
        rig.Form.Hint.Should().StartWith("/ settings library");
        var visited = new List<AddItemField>();
        for (var i = 0; i < 7; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        visited.Should().Equal(AddItemField.Library, AddItemField.Id, AddItemField.Note, AddItemField.Stage, AddItemField.Check, AddItemField.Set, AddItemField.Kind);
        rig.Form.Focus = AddItemField.Library;
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.Hint.Should().StartWith("↵ or / open the settings library");

        await rig.Form.AddAsync();

        rig.Form.IsBrowsing.Should().BeTrue();
        rig.Form.Title.Should().Be("Settings library");
        rig.Yaml.Should().Be("items: []\n", "nothing is written until a setting is picked and added");
    }

    [TestMethod]
    public async Task A_setting_with_a_stage_is_a_checkpoint_with_something_to_open_instead_of_a_set()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        rig.Form.ShowsSet.Should().BeTrue();
        rig.Form.Id = "icloud";
        rig.Form.Check = "test -d x";

        rig.Form.Stage = "60";

        (rig.Form.ShowsSet, rig.Form.ShowsLaunch).Should().Be((false, true));
        rig.Form.CheckLabel.Should().EndWith("exits 0 when it's done, 1 until then");
        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Launch, "it takes Set's place in the tab order too");
        rig.Form.Launch = "open -a \"System Settings\"";
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        var item = SpecLoader.Parse(rig.Yaml).Spec!.Items.Single();
        (item.Stage, item.SetupWait, item.Check, item.SetupLaunch, item.Apply).Should().Be((60, true, "test -d x", "open -a \"System Settings\"", null));
        rig.Finished.Should().Equal("Added icloud to hermitcrab.yaml. Setup waits at stage 60 until its check passes.");
    }

    [TestMethod]
    public void The_stage_picker_lists_the_suggested_stages_and_the_repos_own_in_the_order_setup_runs_them()
    {
        static CatalogItem Staged(string id, int stage) => StatusRig.Catalog(new SpecItem(id, ItemKind.Package) { Backend = PackageBackend.Brew, Stage = stage });
        var rig = new Rig(Staged("work-vpn", 35), Staged("dropbox", 30), Staged("box-drive", 30));

        rig.Form.Stages.Select(s => s.Number).Should().Equal("10", "20", "30", "35", "40", "50", "60", "70", "Final");
        (rig.Form.Stages[2].Purpose, rig.Form.Stages[2].InUse).Should().Be(("Install cloud sync", "dropbox, box-drive"));
        (rig.Form.Stages[3].Purpose, rig.Form.Stages[3].InUse).Should().Be(("", "work-vpn"), "only the repo gives it a meaning");
    }

    [TestMethod]
    public void Picking_a_stage_fills_the_box_final_empties_it_and_going_back_changes_nothing()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        rig.Form.Focus = AddItemField.Stage;

        rig.Form.PickStage();
        (rig.Form.ShowsForm, rig.Form.Title, rig.Form.SelectedStage!.Number).Should().Be((false, "Setup stages", "10"));
        rig.Form.MoveStage(2);
        rig.Form.UseStage();
        (rig.Form.ShowsForm, rig.Form.Stage, rig.Form.ShowsLaunch, rig.Form.Focus).Should().Be((true, "30", true, AddItemField.Stage));

        rig.Form.PickStage();
        rig.Form.SelectedStage!.Number.Should().Be("30", "it opens on the stage in the box");
        rig.Form.MoveStage(100);
        rig.Form.CloseStages();
        rig.Form.Stage.Should().Be("30");

        rig.Form.PickStage();
        rig.Form.MoveStage(100);
        rig.Form.UseStage();
        (rig.Form.Stage, rig.Form.ShowsLaunch).Should().Be(("", false));
    }

    [TestMethod]
    public async Task A_stage_leaves_a_set_command_showing_until_its_cleared_and_refuses_both()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        (rig.Form.Id, rig.Form.Check, rig.Form.Set, rig.Form.Stage) = ("dock", "true", "defaults write x y", "10");

        rig.Form.ShowsSet.Should().BeTrue("it's what stops the add");
        rig.Form.SetLabel.Should().StartWith("Set: clear this");
        await rig.Form.AddAsync();
        rig.Form.Problem.Should().StartWith("Setup only waits for a setting with a stage");
        rig.Yaml.Should().Be("items: []\n");

        rig.Form.Focus = AddItemField.Set;
        rig.Form.Set = "";
        rig.Form.Focus.Should().Be(AddItemField.Launch, "the box the keys were in gave way to it");
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("1.5")]
    [DataRow("ten")]
    [DataRow("99999999999")]
    public async Task A_stage_that_isnt_a_positive_whole_number_is_refused(string stage)
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        (rig.Form.Id, rig.Form.Check, rig.Form.Stage) = ("dock", "true", stage);

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().StartWith("Stage is a whole number from 1 up");
        rig.Yaml.Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_stage_typed_for_a_setting_isnt_another_kinds()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        rig.Form.Stage = "ten";
        rig.Form.Focus = AddItemField.Stage;

        rig.Choose(ItemKind.Manual);
        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.ShowsStage.Should().BeFalse();
        rig.Form.Id = "signin";
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Yaml.Should().NotContain("stage");
    }

    [TestMethod]
    public void Leaving_setting_takes_the_focus_off_the_library()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Setting);
        rig.Form.Focus = AddItemField.Library;

        rig.Choose(ItemKind.Manual);

        rig.Form.Focus.Should().Be(AddItemField.Note);
    }

    [TestMethod]
    [DataRow("defaults read x y", "defaults")]
    [DataRow("exit [int](1 -eq 2)", "shell")]
    [DataRow("[ -f /x ]", "shell")]
    public void The_backend_column_names_the_tool_or_says_shell(string check, string label)
    {
        var item = StatusRig.Catalog(new SpecItem("x", ItemKind.Setting) { Check = check });

        new HermitCrab.Ui.Status.ItemViewModel(item).BackendLabel.Should().Be(label);
    }

    [TestMethod]
    public async Task Whats_wrong_stays_on_the_form()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Manual);

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().Be("Give it an id first.");
        rig.Form.ShowsHint.Should().BeFalse();
        rig.Finished.Should().BeEmpty();
    }

    [TestMethod]
    public void Cancelling_writes_nothing_and_says_nothing()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Manual);

        rig.Form.Id = "signin";
        rig.Form.Cancel();

        rig.Finished.Should().Equal((string?)null);
        rig.Yaml.Should().Be("items: []\n");
    }

    [TestMethod]
    public void Moving_skips_the_check_field_unless_its_a_setting()
    {
        var rig = new Rig();

        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Note, "wrapping round from the kinds");

        rig.Form.Focus = AddItemField.Kind;
        rig.Form.MoveKind(2);
        rig.Form.Move(-1);
        rig.Form.Focus.Should().Be(AddItemField.Set);
    }

    [TestMethod]
    public void Leaving_setting_takes_the_focus_off_the_hidden_check_field()
    {
        var rig = new Rig();
        rig.Form.MoveKind(2);
        rig.Form.Focus = AddItemField.Check;

        rig.Form.MoveKind(3);

        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.Kind.Kind.Should().Be(ItemKind.Manual);
    }

    [TestMethod]
    public void Exactly_one_kind_is_selected_at_a_time()
    {
        var rig = new Rig();

        rig.Form.Kinds[1].IsSelected = true;

        rig.Form.Kinds.Select(k => k.IsSelected).Should().Equal(false, true, false, false, false, false, false);
    }

    [TestMethod]
    public void A_toolchain_offers_this_oss_runtimes_and_who_can_install_each_with_a_version_and_id_to_start_from()
    {
        var rig = new Rig();

        rig.Form.MoveKind(1);

        rig.Form.IsToolchain.Should().BeTrue();
        rig.Form.Title.Should().Be("Add a toolchain");
        rig.Form.Runtimes.Select(r => r.Label).Should().Equal("Node.js", "Python", ".NET SDK", "Rust", "Go");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("fnm", "mise", "official");
        (rig.Form.Version, rig.Form.Id).Should().Be(("24", "node-24"));
        rig.Form.InstallerHelp.Should().StartWith("Built for Node");
    }

    /// <summary>John: packages, toolchain, setting, manual, wish; what a new user comes for first is chosen. A
    /// Windows folder goes with the things HermitCrab does itself, before what only a person does.</summary>
    [TestMethod]
    public void The_kinds_start_with_package_and_end_with_wish()
    {
        var rig = new Rig();

        rig.Form.Kinds.Select(k => k.Kind).Should().Equal(ItemKind.Package, ItemKind.Toolchain, ItemKind.Setting, ItemKind.Folder, ItemKind.Font, ItemKind.Manual, ItemKind.Wish);
        rig.Form.Kind.Kind.Should().Be(ItemKind.Package);
        rig.Form.Title.Should().Be("Add a package");
        rig.Form.Kinds.Select(k => k.Label).Should().Equal("Package", "Toolchain", "Setting", "Folder", "Font", "Manual", "Wish");
    }

    /// <summary>John: which is the preferred setup wasn't clear. The catalog's recommendation is first, chosen and
    /// marked, and its facts show beside it; .NET's is Microsoft's own, where IDEs and workloads look.</summary>
    [TestMethod]
    public void Each_runtimes_recommended_installer_is_first_chosen_and_marked()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Toolchain);

        foreach (var (runtime, recommended) in new[] { ("node", "fnm"), ("python", "mise"), ("dotnet", "official"), ("rust", "official"), ("go", "mise") })
        {
            rig.ChooseRuntime(runtime);

            rig.Form.Installer.Should().BeSameAs(rig.Form.Installers[0], runtime);
            rig.Form.Installer!.Label.Should().Be(recommended, runtime);
            rig.Form.Installers.Select(i => i.IsRecommended).Should().Equal(rig.Form.Installers.Select((_, n) => n == 0), runtime);
            rig.Form.InstallerFacts.Select(f => f.Label).Should().Equal("Where", "Versions", "Updates", "Password", "Found by", "Shell");
            rig.Form.InstallerFacts.Should().OnlyContain(f => f.Value.Length > 0, runtime);
        }

        rig.ChooseRuntime("go");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("mise", "official");
        rig.Form.Installer = rig.Form.Installers[1];
        (rig.Form.Version, rig.Form.Id).Should().Be(("1.27", "go-1.27"));

        rig.ChooseRuntime("dotnet");
        rig.Form.InstallerFacts[0].Value.Should().StartWith("/usr/local/share/dotnet");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("official", "official · user", "mise");
        rig.Form.Installer = rig.Form.Installers[2];
        rig.Form.InstallerHelp.Should().Contain("per project");
        rig.Form.InstallerFacts.Single(f => f.Label == "Found by").Value.Should().Contain("DOTNET_ROOT");
    }

    /// <summary>John: a toolchain's id carries its major when a version is pinned (dotnet-10, python-3.13), and is the
    /// bare runtime without one; it's only a suggestion, so one typed stays.</summary>
    [TestMethod]
    public void The_suggested_id_follows_the_runtime_and_the_versions_major_until_one_is_typed()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Toolchain);
        rig.ChooseRuntime("dotnet");
        rig.Form.Id.Should().Be("dotnet-10");

        rig.Form.Version = "10.0.100";
        rig.Form.Id.Should().Be("dotnet-10");
        rig.Form.Version = "latest";
        rig.Form.Id.Should().Be("dotnet");
        rig.ChooseRuntime("python");
        rig.Form.Version = "3.13.1";
        rig.Form.Id.Should().Be("python-3.13");

        rig.Form.Id = "py";
        rig.Form.Version = "3.14";
        rig.ChooseRuntime("node");
        rig.Form.Id.Should().Be("py", "the user's own id stays");
    }

    /// <summary>Arrowing past Toolchain on the way to Manual left node-24 in a manual step's Id.</summary>
    [TestMethod]
    public void Leaving_toolchain_takes_its_suggested_id_but_not_a_typed_one()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Toolchain);
        rig.Form.Id.Should().Be("node-24");

        rig.Choose(ItemKind.Manual);
        rig.Form.Id.Should().BeEmpty();

        rig.Choose(ItemKind.Toolchain);
        rig.Form.Id = "node";
        rig.Choose(ItemKind.Manual);
        rig.Form.Id.Should().Be("node");
    }

    [TestMethod]
    public void A_suggested_id_the_spec_has_already_gets_a_number()
    {
        var rig = new Rig(
            StatusRig.Catalog(new SpecItem("dotnet-10", ItemKind.Toolchain) { Runtime = "dotnet", Via = ToolchainInstaller.Official, Version = "10" }),
            StatusRig.Catalog(new SpecItem("dotnet-10-2", ItemKind.Manual)),
            StatusRig.Catalog(new SpecItem("node-24", ItemKind.Manual)));
        rig.Choose(ItemKind.Toolchain);
        rig.Form.Id.Should().Be("node-24-2", "the first number is 2");

        rig.ChooseRuntime("dotnet");

        rig.Form.Id.Should().Be("dotnet-10-3");
        rig.Form.Version = "9";
        rig.Form.Id.Should().Be("dotnet-9");
    }

    [TestMethod]
    public void Another_runtime_offers_only_its_installers_and_brings_its_own_version_and_id()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(2);
        rig.Form.Installer!.Label.Should().Be("official");
        rig.Form.InstallerFacts.Single(f => f.Label == "Versions").Value.Should().Be("one version only");

        rig.Form.Focus = AddItemField.Runtime;
        rig.Form.MoveChoice(1);

        rig.Form.Runtime.Label.Should().Be("Python");
        rig.Form.Installers.Select(i => i.Label).Should().Equal("mise", "official");
        rig.Form.Installer!.Label.Should().Be("mise", "a new runtime starts from its recommended installer");
        (rig.Form.Version, rig.Form.Id).Should().Be(("3.14", "python-3.14"));
        rig.Form.Installers.Count(i => i.IsSelected).Should().Be(1);
    }

    [TestMethod]
    public void A_toolchain_moves_through_its_own_fields_and_its_choices_arent_typing()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        var visited = new List<AddItemField>();
        for (var i = 0; i < 7; i++)
        {
            rig.Form.Move(1);
            visited.Add(rig.Form.Focus);
        }

        visited.Should().Equal(AddItemField.Runtime, AddItemField.Installer, AddItemField.FnmDefault, AddItemField.Version, AddItemField.Id,
            AddItemField.Note, AddItemField.Kind);
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.Hint.Should().StartWith("←→ choose");
        rig.Form.Focus = AddItemField.Version;
        rig.Form.IsTyping.Should().BeTrue();
    }

    [TestMethod]
    public async Task Adding_a_toolchain_writes_it_and_what_its_installer_needs()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);

        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("id: \"node-24\"").And.Contain("kind: toolchain").And.Contain("runtime: node").And.Contain("via: fnm").And.Contain("version: \"24\"");
        rig.Status.Transport.Files["/repo/Brewfile"].Should().Be("brew \"fnm\"\n");
        rig.Finished.Should().ContainSingle().Which.Should().StartWith("Added node-24 to hermitcrab.yaml: Node.js 24 through fnm.");
    }

    [TestMethod]
    public async Task Dotnet_on_a_mac_offers_both_official_installers_the_pkg_first_and_per_user_by_name()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.Focus = AddItemField.Runtime;
        rig.Form.MoveChoice(2);

        rig.Form.Installers.Select(i => i.Label).Should().Equal("official", "official · user", "mise");
        rig.Form.Focus = AddItemField.Installer;
        rig.Form.MoveChoice(1);
        rig.Form.InstallerFacts[0].Value.Should().StartWith("~/.dotnet, per user");
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("runtime: dotnet").And.Contain("via: official").And.Contain("installer: user");
    }

    [TestMethod]
    public async Task Through_fnm_the_form_asks_whether_it_is_fnms_default_and_writes_it_when_ticked()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.IsFnm.Should().BeTrue("fnm is recommended for Node");
        rig.Form.Focus = AddItemField.Installer;

        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.FnmDefault);
        rig.Form.IsTyping.Should().BeFalse();
        rig.Form.MoveChoice(1);
        rig.Form.FnmDefault.Should().BeTrue();
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("via: fnm").And.Contain("default: true");
    }

    [TestMethod]
    public void Leaving_fnm_takes_the_focus_off_its_default_box()
    {
        var rig = new Rig();
        rig.Form.MoveKind(1);
        rig.Form.Focus = AddItemField.FnmDefault;

        rig.Form.Installer = rig.Form.Installers[1];

        rig.Form.Focus.Should().Be(AddItemField.Installer);
    }

    [TestMethod]
    public void A_toolchains_backend_column_is_who_installs_it()
    {
        var item = StatusRig.Catalog(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" });

        new HermitCrab.Ui.Status.ItemViewModel(item).BackendLabel.Should().Be("fnm");
    }

    [TestMethod]
    public async Task A_font_is_copied_from_the_path_given_and_has_no_id_to_type()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Font);

        rig.Form.Title.Should().Be("Add a font");
        rig.Form.ShowsId.Should().BeFalse();
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.FontPath);
        rig.Form.IsTyping.Should().BeTrue();
        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Note);

        await rig.Form.AddAsync();
        rig.Form.Problem.Should().Be("Give it the path of a font file, or of a folder of them.");

        rig.Status.Transport.WithFile("/fonts/Hack.ttf", "hack");
        rig.Form.FontPath = "/fonts/Hack.ttf";
        await rig.Form.AddAsync();

        rig.Form.Problem.Should().BeNull();
        rig.Finished.Should().ContainSingle().Which.Should().StartWith("Added fonts/Hack.ttf to the repo.");
        rig.Status.Transport.Files["/repo/fonts/Hack.ttf"].Should().Be("hack");
    }

    private static CatalogItem Folder(string id, string folder, string path) =>
        StatusRig.Catalog(new SpecItem(id, ItemKind.Folder) { Folder = folder, Path = path, Os = [TargetOs.Windows] });

    [TestMethod]
    public async Task A_folder_is_picked_from_the_row_given_a_path_and_written()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Folder);

        rig.Form.Title.Should().Be("Add a folder");
        rig.Form.Folders.Select(f => f.Label).Should().Equal("Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos", "Dropbox");
        rig.Form.Folders.Single(f => f.IsSelected).Label.Should().Be("Documents");
        (rig.Form.Id, rig.Form.FolderPath, rig.Form.FolderPathPlaceholder).Should().Be(("documents-folder", "", @"C:\Data\Documents"),
            "with no folder in the spec there's no path to go by, only an example");

        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.Folder);
        rig.Form.IsTyping.Should().BeFalse("←→ choose a folder");
        rig.Form.MoveChoice(1);
        rig.Form.Folders.Single(f => f.IsSelected).Label.Should().Be("Downloads");
        rig.Form.Id.Should().Be("downloads-folder", "the suggestion follows the folder");
        rig.Form.FolderPathLabel.Should().Be("Path: where Downloads goes on Windows");

        rig.Form.Move(1);
        rig.Form.Focus.Should().Be(AddItemField.FolderPath);
        rig.Form.IsTyping.Should().BeTrue();
        rig.Form.FolderPath = @"D:\Downloads";
        rig.Form.Note = "Off the system drive";
        await rig.Form.AddAsync();

        rig.Yaml.Should().Contain("id: \"downloads-folder\"").And.Contain("kind: folder").And.Contain("folder: downloads")
            .And.Contain(@"path: 'D:\Downloads'").And.Contain("note: \"Off the system drive\"");
        rig.Finished.Should().Equal(@"Added downloads-folder to hermitcrab.yaml. On Windows, f moves Downloads to D:\Downloads.");
    }

    [TestMethod]
    public void Moving_through_a_folder_goes_kind_folder_path_id_note()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Folder);
        var seen = new List<AddItemField>();

        for (var i = 0; i < 5; i++)
        {
            seen.Add(rig.Form.Focus);
            rig.Form.Move(1);
        }

        seen.Should().Equal(AddItemField.Kind, AddItemField.Folder, AddItemField.FolderPath, AddItemField.Id, AddItemField.Note);
        rig.Form.Focus.Should().Be(AddItemField.Kind, "wrapping round");
    }

    /// <summary>John keeps his folders together, in C:\Data: after the first, each is suggested beside it, starting with
    /// one the spec doesn't move yet.</summary>
    [TestMethod]
    public void With_a_folder_in_the_spec_the_next_one_is_suggested_beside_it()
    {
        var rig = new Rig(Folder("docs", "documents", @"C:\Data\Documents"));
        rig.Choose(ItemKind.Folder);

        rig.Form.Folders.Single(f => f.IsSelected).Label.Should().Be("Desktop", "Documents is moved already");
        rig.Form.FolderPath.Should().Be(@"C:\Data\Desktop");

        rig.Form.Folder = rig.Form.Folders.Single(f => f.Label == "Dropbox");

        (rig.Form.FolderPath, rig.Form.Id).Should().Be((@"C:\Data\Dropbox", "dropbox-folder"));
        rig.Form.FolderHelp.Should().Be("Only Dropbox moves its folder: f says how, in the Dropbox app.");
        rig.Form.FolderPathLabel.Should().Be("Path: where Dropbox keeps it, ending in Dropbox");
    }

    [TestMethod]
    public void A_path_the_spec_gives_another_folder_is_never_suggested()
    {
        var rig = new Rig(Folder("docs", "documents", @"C:\Data\Desktop"));
        rig.Choose(ItemKind.Folder);

        rig.Form.Folders.Single(f => f.IsSelected).Label.Should().Be("Desktop");
        rig.Form.FolderPath.Should().BeEmpty("Documents is at C:\\Data\\Desktop already");

        rig.Form.Folder = rig.Form.Folders.Single(f => f.Label == "Music");

        rig.Form.FolderPath.Should().Be(@"C:\Data\Music");
    }

    [TestMethod]
    public void A_path_or_id_of_the_users_own_stays_when_the_folder_changes()
    {
        var rig = new Rig(Folder("docs", "documents", @"C:\Data\Documents"));
        rig.Choose(ItemKind.Folder);
        rig.Form.FolderPath = @"E:\Desk";
        rig.Form.Id = "desk";

        rig.Form.Folder = rig.Form.Folders.Single(f => f.Label == "Music");

        (rig.Form.FolderPath, rig.Form.Id).Should().Be((@"E:\Desk", "desk"));
    }

    [TestMethod]
    public void Leaving_folder_takes_the_focus_off_its_path_and_its_suggested_id()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Folder);
        rig.Form.Focus = AddItemField.FolderPath;

        rig.Choose(ItemKind.Manual);

        rig.Form.Focus.Should().Be(AddItemField.Note);
        rig.Form.Id.Should().BeEmpty("documents-folder was the folder's suggestion");
    }

    [TestMethod]
    public async Task A_folder_without_a_path_stays_on_the_form_saying_what_to_type()
    {
        var rig = new Rig();
        rig.Choose(ItemKind.Folder);

        await rig.Form.AddAsync();

        rig.Form.Problem.Should().Be(@"Give it a path, such as C:\Data\Documents.");
        rig.Finished.Should().BeEmpty();
        rig.Yaml.Should().Be("items: []\n");
    }
}
