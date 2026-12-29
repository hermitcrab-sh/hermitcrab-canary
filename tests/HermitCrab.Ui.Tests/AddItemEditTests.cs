using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>The Add form editing an item already in the repo (<see cref="AddItemViewModel.ForEdit"/>): filled in with what
/// it has, only its own fields to move through, what saving changes shown before ↵, and ↵ saving. The repo is files on a
/// fake transport, read as the app reads them; nothing is installed.</summary>
[TestClass]
public sealed class AddItemEditTests
{
    internal const string WingetHead = "properties:\n  configurationVersion: 0.2.0\n  resources:\n";
    internal const string AwsCli = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";

    internal sealed record Edit(AddItemViewModel Form, StatusRig.Rig Rig, List<ItemEdited?> Edited)
    {
        public string File(string name) => Rig.Transport.Files["/repo/" + name];
    }

    /// <summary>The repo's files, the items the app would read from them, and the form editing <paramref name="id"/>.</summary>
    internal static async Task<Edit> Open(string id, string spec, (string File, string Text)[] files, IReadOnlyList<string>? profiles = null,
        string? miseConfig = null, TargetOs os = TargetOs.MacOS)
    {
        var sources = new List<NativeSource>();
        foreach (var (file, text) in files)
        {
            var profile = file.Split('.') is [_, var p, ..] && p is not ("dsc" or "yaml") && profiles?.Contains(p) == true ? p : null;
            var source = file.StartsWith("Brewfile", StringComparison.Ordinal) ? BrewfileParser.Parse(text, file)
                : file.EndsWith(".dsc.yaml", StringComparison.Ordinal) ? WingetConfigurationParser.Parse(text).ToNativeSource(file)
                : file.StartsWith("fonts/", StringComparison.Ordinal) ? new NativeSource(NativeSourceKind.Fonts, "fonts/", [new NativeEntry(file) { Files = [file] }])
                : null;
            if (source is not null)
            {
                sources.Add(profile is null ? source : source.ForProfile(profile));
            }
        }

        if (miseConfig is not null)
        {
            sources.Add(MiseConfigParser.Parse(miseConfig));
        }

        var items = ItemCatalog.Build(SpecLoader.Parse(spec).Spec!, sources, null, os).Items;
        var rig = StatusRig.Build(items: items, repoProfiles: profiles, os: os);
        rig.Transport.WithFile("/repo/hermitcrab.yaml", spec)
            .Expect(c => c.Arguments.Contains("source-path"), miseConfig is null ? Results.Fail("not managed") : Results.Ok("/repo/dot_config/mise/config.toml\n"));
        foreach (var (file, text) in files)
        {
            rig.Transport.WithFile("/repo/" + file, text);
        }

        var actions = new RepoActions(rig.Workspace);
        var editor = await actions.BeginEditAsync(items.Single(i => i.Id == id));
        editor.Refusal.Should().BeNull();
        var edited = new List<ItemEdited?>();
        var form = AddItemViewModel.ForEdit(actions, editor, edited.Add);
        form.PlanDelay = TimeSpan.Zero;
        await form.Planning;
        return new Edit(form, rig, edited);
    }

    private static List<AddItemField> Fields(AddItemViewModel form)
    {
        var start = form.Focus;
        var seen = new List<AddItemField> { start };
        for (form.Move(1); form.Focus != start; form.Move(1))
        {
            seen.Add(form.Focus);
        }

        return seen;
    }

    [TestMethod]
    public async Task A_font_offers_only_its_note_and_a_first_one_makes_its_entry()
    {
        var edit = await Open("fonts/Hack.ttf", "items: []\n", [("fonts/Hack.ttf", "hack")]);

        edit.Form.Title.Should().Be("Edit fonts/Hack.ttf");
        edit.Form.EditWhat.Should().Be("Font · fonts/Hack.ttf · in hermitcrab.yaml");
        (edit.Form.ShowsFontPath, edit.Form.ShowsId).Should().Be((false, false));
        Fields(edit.Form).Should().Equal(AddItemField.Note);

        edit.Form.Note = "For code";
        await edit.Form.Planning;
        edit.Form.EditBlocked.Should().BeNull();
        await edit.Form.AddAsync();

        edit.Form.Problem.Should().BeNull();
        edit.Edited.Should().ContainSingle().Which!.Id.Should().Be("hack-ttf-font");
        edit.File("hermitcrab.yaml").Should().Contain("path: \"fonts/Hack.ttf\"").And.Contain("note: \"For code\"");
    }

    [TestMethod]
    public async Task A_linked_package_opens_filled_in_titled_for_editing_with_only_its_own_fields()
    {
        var edit = await Open("awscli", "items:\n  - id: awscli\n    kind: package\n    backend: brew\n    note: \"AWS\"\n    stage: 5\n",
            [("Brewfile", "brew \"awscli\" # winget: Amazon.AWSCLI\n"), ("configuration.dsc.yaml", WingetHead + AwsCli.Replace("        source: winget\n", "        version: \"2.22.0\"\n        source: winget\n"))],
            profiles: ["work"]);
        var form = edit.Form;

        form.IsEditing.Should().BeTrue();
        form.Title.Should().Be("Edit awscli");
        form.EditWhat.Should().Be("Package · brew \"awscli\", linked to Amazon.AWSCLI · in hermitcrab.yaml, Brewfile and configuration.dsc.yaml");
        form.Note.Should().Be("AWS");
        form.Stage.Should().Be("5");
        form.Link.Should().Be("Amazon.AWSCLI");
        form.Version.Should().Be("2.22.0", "a linked formula's version is its WinGet package's pin");
        form.VersionLabel.Should().Be("Windows version (Amazon.AWSCLI): one to pin, or empty for the latest");
        form.Destinations.Select(d => d.Label).Should().Equal("every machine (Brewfile)", "work machines (Brewfile.work)");
        form.Destination!.Label.Should().Be("every machine (Brewfile)");
        form.OsOptions.Select(o => o.Label).Should().Equal("macOS and Linux", "macOS only", "Linux only");
        form.ShowsKinds.Should().BeFalse("what it is doesn't change");
        form.ShowsId.Should().BeFalse();
        form.Hint.Should().Be("←→ choose · tab move · ↵ save · esc cancel");
        form.EditChanges.Should().Be("Nothing changed yet.");
        Fields(form).Should().Equal(AddItemField.Destination, AddItemField.Os, AddItemField.Link, AddItemField.Version, AddItemField.Note, AddItemField.Stage);

        form.MoveKind(1);
        form.Kind.Kind.Should().Be(ItemKind.Package);
    }

    /// <summary>What saving changes shows as the form changes; ↵ writes it and hands back the summary and the id.</summary>
    [TestMethod]
    public async Task A_change_shows_what_saving_writes_and_enter_saves_it()
    {
        var edit = await Open("jq", "items: []\n", [("Brewfile", "brew \"git\"\nbrew \"jq\"\n"), ("Brewfile.work", "cask \"slack\"\n")], profiles: ["work"]);
        var form = edit.Form;

        form.Note = "JSON";
        await form.Planning;
        form.EditChanges.Should().Be("↵ saves hermitcrab.yaml: note.");

        form.Focus = AddItemField.Destination;
        form.MoveChoice(1);
        await form.Planning;
        form.EditChanges.Should().Be("↵ saves hermitcrab.yaml: note; Brewfile: takes out brew \"jq\"; Brewfile.work: adds brew \"jq\".");
        edit.File("Brewfile").Should().Be("brew \"git\"\nbrew \"jq\"\n", "nothing is written before ↵");

        await form.AddAsync();

        form.Problem.Should().BeNull();
        edit.Edited.Should().ContainSingle().Which.Should().Be(new ItemEdited(
            "Saved jq: hermitcrab.yaml: note; Brewfile: takes out brew \"jq\"; Brewfile.work: adds brew \"jq\". Nothing was installed or upgraded; it's checked again.", "jq", Wrote: true));
        edit.File("Brewfile").Should().Be("brew \"git\"\n");
        edit.File("Brewfile.work").Should().Be("cask \"slack\"\nbrew \"jq\"\n");
    }

    /// <summary>After a save the shell reloads the repo into a new status (ShellWindow.LoadAsync): read back from the files
    /// the edit wrote, the stage column widens for the new stage and grouping by stage puts the item under it.</summary>
    [TestMethod]
    public async Task A_new_stage_is_in_the_reloaded_lists_stage_column_and_its_stage_group()
    {
        const string spec = "items:\n  - id: git\n    kind: package\n    backend: brew\n    stage: 2\n";
        var edit = await Open("jq", spec, [("Brewfile", "brew \"git\"\nbrew \"jq\"\n")]);
        edit.Rig.Status.StageColumnWidth.Should().Be("stage 2".Length);

        edit.Form.Stage = "120";
        await edit.Form.Planning;
        await edit.Form.AddAsync();
        edit.Edited.Should().ContainSingle().Which!.Wrote.Should().BeTrue();

        var items = ItemCatalog.Build(SpecLoader.Parse(edit.File("hermitcrab.yaml")).Spec!, [BrewfileParser.Parse(edit.File("Brewfile"), "Brewfile")], null, TargetOs.MacOS).Items;
        var reloaded = StatusRig.Build(options: new StatusOptions(GroupBy: GroupBy.Stage), items: items);
        await reloaded.Status.CheckAsync();

        reloaded.Status.StageColumnWidth.Should().Be("stage 120".Length);
        reloaded.Status.ShortStageColumnWidth.Should().Be("s120".Length);
        reloaded.Status.Items.Single(i => i.Id == "jq").StageLabel.Should().Be("stage 120");
        reloaded.Status.Rows.Select(r => r is GroupViewModel g ? g.Header : ((ItemViewModel)r).Id)
            .Should().ContainInOrder("Stage 2 (1)", "git", "Stage 120 (1)", "jq");
    }

    [TestMethod]
    public async Task Enter_with_nothing_changed_writes_nothing_and_says_so()
    {
        var edit = await Open("jq", "items: []\n", [("Brewfile", "brew \"jq\"\n")]);

        await edit.Form.AddAsync();

        edit.Edited.Should().ContainSingle().Which.Should().Be(new ItemEdited("Nothing changed in jq, so nothing was written.", "jq", Wrote: false));
        edit.Rig.Transport.Files["/repo/hermitcrab.yaml"].Should().Be("items: []\n");
    }

    [TestMethod]
    public async Task A_refused_edit_says_why_on_the_form_and_writes_nothing()
    {
        var edit = await Open("jq", "items: []\n", [("Brewfile", "brew \"jq\"\n")]);
        edit.Form.Stage = "x";
        await edit.Form.Planning;
        edit.Form.EditBlocked.Should().Be("Stage is a whole number from 1 up, such as 10, or empty for none.");

        await edit.Form.AddAsync();

        edit.Form.Problem.Should().Be("Stage is a whole number from 1 up, such as 10, or empty for none.");
        edit.Edited.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_cask_says_a_brewfile_has_no_versions_and_offers_no_version_box()
    {
        var edit = await Open("ghostty", "items: []\n", [("Brewfile", "cask \"ghostty\"\n")]);

        edit.Form.ShowsVersion.Should().BeFalse();
        edit.Form.ShowsOsChoice.Should().BeFalse("a cask is for macOS alone");
        edit.Form.EditNote.Should().Be("Homebrew installs its current version: a Brewfile has no versions to pin.");
        Fields(edit.Form).Should().Equal(AddItemField.Link, AddItemField.Note, AddItemField.Stage);
    }

    [TestMethod]
    public async Task Another_oses_package_can_be_marked_as_having_none_here_with_space()
    {
        var edit = await Open("Amazon.AWSCLI", "items: []\n", [("configuration.dsc.yaml", WingetHead + AwsCli)]);
        var form = edit.Form;
        form.ShowsNoneHere.Should().BeTrue();
        form.NoneHereLabel.Should().Be("No macOS version: stop looking for one here");
        form.LinkLabel.Should().Be("Linked to: the other OS's package, its Homebrew name; empty for none");

        form.Focus = AddItemField.NoneHere;
        form.MoveChoice(1);
        await form.Planning;

        form.NoneHere.Should().BeTrue();
        form.Hint.Should().Be("space or ←→ tick · tab move · ↵ save · esc cancel");
        form.EditChanges.Should().StartWith("↵ saves hermitcrab.yaml: os [windows]");
    }

    /// <summary>.NET 10 to 11: the id follows the version it was suggested for, and 11, which the catalog doesn't list
    /// yet, stays when the installer is chosen again.</summary>
    [TestMethod]
    public async Task A_toolchains_id_follows_its_new_version_and_saving_hands_back_the_new_id()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: mise\n    version: \"10\"\n";
        const string config = "[tools]\ndotnet = \"10\"\n";
        var edit = await Open("dotnet-10", spec, [("dot_config/mise/config.toml", config)], miseConfig: config);
        var form = edit.Form;
        form.Title.Should().Be("Edit dotnet-10");
        form.Installer!.Label.Should().StartWith("mise");
        Fields(form).Should().Equal(AddItemField.Installer, AddItemField.Version, AddItemField.Id, AddItemField.Note);

        form.Version = "11";
        form.Id.Should().Be("dotnet-11");
        form.Version = "10";
        form.Id.Should().Be("dotnet-10", "its own id isn't taken by itself");
        form.Version = "11";
        await form.Planning;
        form.EditChanges.Should().Be("↵ saves hermitcrab.yaml: id dotnet-11, version 11; mise's config: dotnet = \"11\".");

        await form.AddAsync();

        edit.Edited.Single()!.Id.Should().Be("dotnet-11");
        edit.File("dot_config/mise/config.toml").Should().Be("[tools]\ndotnet = \"11\"\n");
    }

    [TestMethod]
    public async Task A_settings_check_and_note_are_its_fields_and_the_rest_of_adds_are_hidden()
    {
        var edit = await Open("dock", "items:\n  - id: dock\n    kind: setting\n    check: \"defaults read com.apple.dock autohide\"\n    apply: \".chezmoiscripts/run_onchange_dock.sh.tmpl\"\n", []);
        var form = edit.Form;

        form.Check.Should().Be("defaults read com.apple.dock autohide");
        form.ShowsCheck.Should().BeTrue();
        form.ShowsSet.Should().BeFalse();
        form.ShowsLaunch.Should().BeFalse();
        form.ShowsLibrary.Should().BeFalse();
        form.ShowsStage.Should().BeFalse();
        form.ShowsWriteYourOwn.Should().BeFalse();
        Fields(form).Should().Equal(AddItemField.Note, AddItemField.Check);
    }

    [TestMethod]
    public async Task Esc_closes_it_with_nothing_saved()
    {
        var edit = await Open("jq", "items: []\n", [("Brewfile", "brew \"jq\"\n")]);
        edit.Form.Note = "changed";

        edit.Form.Cancel();

        edit.Edited.Should().Equal([null]);
        edit.Rig.Transport.Files["/repo/hermitcrab.yaml"].Should().Be("items: []\n");
    }

    // ---- The shell: c, the Enter menu and the palette ----

    [TestMethod]
    public async Task C_the_enter_menu_and_the_palette_all_edit_the_selected_item()
    {
        var rig = StatusRig.Build();
        var shell = new ShellViewModel(rig.Status, () => { });
        var opened = new List<string>();
        shell.EditItem = item =>
        {
            opened.Add(item.Id);
            return Task.CompletedTask;
        };
        rig.Status.Select(rig.Status.Find("git")!);

        await shell.HandleKeyAsync(KeyPress.Of('c'));
        shell.ActionsFor(rig.Status.Find("git")!).Should().Contain(a => a.Key == "c" && a.Label == "Edit…");
        var command = shell.Commands.Single(c => c.Id == "edit");
        command.Key.Should().Be(ShellViewModel.EditKey);
        command.Label().Should().Be("Edit · git: its note, file, version and more");
        await command.Run();

        opened.Should().Equal("git", "git");
        shell.Hints(LayoutMode.Wide).Should().Contain(("c", "edit"));
        shell.Hints(LayoutMode.Compact).Should().Contain(("c", "edit"));
    }

    [TestMethod]
    public async Task Edit_is_offered_near_the_top_of_the_enter_menu()
    {
        var rig = StatusRig.Build();
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { }) { EditItem = _ => Task.CompletedTask, RemoveItem = _ => Task.CompletedTask };

        shell.ActionsFor(rig.Status.Find("git")!).Select(a => a.Key).Should().StartWith(["c"], "git has no fix, so Edit… is first");
    }

    [TestMethod]
    public async Task A_row_that_isnt_an_item_in_the_repo_is_never_edited()
    {
        var rig = StatusRig.Build(options: new StatusOptions(GroupBy: GroupBy.Kind));
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { });
        var opened = new List<string>();
        shell.EditItem = item =>
        {
            opened.Add(item.Id);
            return Task.CompletedTask;
        };
        rig.Status.Select(rig.Status.Find("git")!);
        rig.Status.Collapse();
        rig.Status.Selected.Should().BeOfType<GroupViewModel>("a group's header, like any row that isn't an ItemViewModel, has nothing to edit");

        await shell.HandleKeyAsync(KeyPress.Of('c'));

        opened.Should().BeEmpty();
        rig.Status.Message.Should().Be("Select an item in the repo to edit first.");
        shell.Commands.Single(c => c.Id == "edit").CanRun().Should().BeFalse("the palette lists it only where it can run");
    }

    [TestMethod]
    public void A_refusal_with_a_file_asks_to_open_it_and_one_without_says_why()
    {
        var rig = StatusRig.Build();
        var shell = new ShellViewModel(rig.Status, () => { });

        shell.EditRefused("A dotfile is its own file, so it isn't edited here.", "dot_zshrc");
        shell.Question!.Title.Should().Be("Open dot_zshrc instead?");
        shell.Question.What.Should().Be("A dotfile is its own file, so it isn't edited here.");
        shell.Question.Yes.Should().Be("open");

        shell.EditRefused("jq isn't in the spec repo.", null);
        rig.Status.Message.Should().Be("jq isn't in the spec repo.");
    }
}
