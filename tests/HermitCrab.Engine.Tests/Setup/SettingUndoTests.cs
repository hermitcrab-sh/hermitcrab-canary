using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>Undoing a setting from the library: the value its script saves before setting it, and what Undo runs with
/// that value, or without one.</summary>
[TestClass]
public sealed class SettingUndoTests
{
    private static readonly Tweak Desktop = TweakCatalog.For(TargetOs.MacOS).Single(t => t.Id == "desktop-createdesktop");
    private static readonly Tweak GameMode = TweakCatalog.For(TargetOs.Windows).First(t => t.Undo!.Slot == "windows-game-mode");

    private const string MacSaved = "/Users/tester/Library/Application Support/HermitCrab/undo/com.apple.finder.CreateDesktop";
    private const string WindowsSaved = "C:\\Users\\tester\\AppData\\Local\\HermitCrab\\undo\\windows-game-mode.json";

    private static CatalogItem Setting(Tweak tweak) =>
        new(new SpecItem(tweak.Id, ItemKind.Setting) { Check = tweak.Check, Tweak = tweak.Id, Apply = $".chezmoiscripts/run_onchange_{tweak.Id}.sh.tmpl" }, null) { InSpec = true };

    private static FakeTransport Windows() => new()
    {
        Target = new FakeTransport().Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\tester" },
    };

    private static Task<UndoPlan?> Plan(FakeTransport transport, Tweak tweak) => SettingUndo.PlanAsync(transport, transport.Target, Setting(tweak));

    private static IReadOnlyList<string> Shown(UndoPlan plan) => [.. plan.Shown.Select(c => c.Display)];

    [TestMethod]
    public void The_saved_values_live_in_hermitcrabs_own_folder_on_the_machine_not_in_the_spec_repo()
    {
        var mac = new FakeTransport().Target;

        SettingUndo.SavedFile(Desktop.Undo!, mac).Should().Be(MacSaved);
        SettingUndo.SavedFile(GameMode.Undo!, Windows().Target).Should().Be(WindowsSaved);
    }

    [TestMethod]
    public async Task Adding_a_library_setting_writes_a_script_that_saves_the_old_value_just_before_it_sets_it()
    {
        var (actions, transport) = Repo();

        await actions.AddItemAsync(ItemKind.Setting, Desktop.Id, null, Desktop.Check, Desktop.Set, tweak: Desktop.Id);

        transport.Files["/repo/hermitcrab.yaml"].Should().Contain("tweak: \"desktop-createdesktop@1\"", "where it came from, and which version, is recorded");
        var script = transport.Files["/repo/.chezmoiscripts/run_onchange_desktop-createdesktop.sh.tmpl"];
        var save = script.IndexOf("defaults read-type com.apple.finder \"CreateDesktop\"", StringComparison.Ordinal);
        save.Should().BePositive();
        script.IndexOf(Desktop.Set, StringComparison.Ordinal).Should().BeGreaterThan(save, "the value is saved before it's set");
        script.Should().Contain("saved=\"$HOME/Library/Application Support/HermitCrab/undo/com.apple.finder.CreateDesktop\"")
            .And.Contain("if [ ! -e \"$saved\" ]", "only the first set saves, so setting again keeps what was there before HermitCrab")
            .And.Contain("echo absent > \"$saved\"");
        transport.Files.Keys.Should().NotContain(k => k.Contains("undo", StringComparison.Ordinal) && k.StartsWith("/repo", StringComparison.Ordinal), "nothing saved goes in the spec repo");
    }

    [TestMethod]
    public async Task A_hand_written_setting_reusing_a_library_check_records_nothing_and_saves_nothing()
    {
        var (actions, transport) = Repo();

        await actions.AddItemAsync(ItemKind.Setting, "mine", null, Desktop.Check, "defaults write com.apple.finder CreateDesktop -bool false");

        transport.Files["/repo/hermitcrab.yaml"].Should().NotContain("tweak:");
        transport.Files["/repo/.chezmoiscripts/run_onchange_mine.sh.tmpl"].Should().NotContain("HermitCrab/undo");
    }

    [TestMethod]
    public async Task A_library_setting_whose_check_was_changed_before_adding_records_nothing()
    {
        var (actions, transport) = Repo();

        await actions.AddItemAsync(ItemKind.Setting, Desktop.Id, null, Desktop.Check + " && true", Desktop.Set, tweak: Desktop.Id);

        transport.Files["/repo/hermitcrab.yaml"].Should().NotContain("tweak:");
        transport.Files["/repo/.chezmoiscripts/run_onchange_desktop-createdesktop.sh.tmpl"].Should().NotContain("HermitCrab/undo");
    }

    [TestMethod]
    public async Task A_hand_written_setting_saves_nothing()
    {
        var (actions, transport) = Repo();

        await actions.AddItemAsync(ItemKind.Setting, "dock", null, "true", "defaults write x y");

        transport.Files["/repo/.chezmoiscripts/run_onchange_dock.sh.tmpl"].Should().NotContain("HermitCrab/undo");
    }

    [TestMethod]
    public void The_windows_save_records_each_registry_value_with_its_kind()
    {
        var script = SettingUndo.SaveScript(GameMode.Undo!, TargetOs.Windows);

        script.Should().Contain("Join-Path $env:LOCALAPPDATA 'HermitCrab\\undo\\windows-game-mode.json'")
            .And.Contain("if (-not (Test-Path -LiteralPath $saved))")
            .And.Contain("@{ p = 'HKCU:\\Software\\Microsoft\\GameBar'; n = 'AllowAutoGameMode' }")
            .And.Contain("GetValueKind");
    }

    [TestMethod]
    public async Task A_saved_value_is_written_back_exactly_then_finder_restarts()
    {
        var transport = new FakeTransport().WithFile(MacSaved, "boolean\n1\n");

        var plan = await Plan(transport, Desktop);

        Shown(plan!).Should().Equal("defaults write com.apple.finder CreateDesktop -bool true", "killall Finder");
        plan!.SavedFile.Should().Be(MacSaved);
        plan.What.Should().Be("CreateDesktop back to 1, as before");
    }

    [TestMethod]
    [DataRow("integer\n36\n", "defaults write com.apple.dock tilesize -int 36")]
    [DataRow("float\n0.5\n", "defaults write com.apple.dock tilesize -float 0.5")]
    [DataRow("string\nleft side\n", "defaults write com.apple.dock tilesize -string 'left side'")]
    [DataRow("string\nends in a newline\n\n", "defaults write com.apple.dock tilesize -string 'ends in a newline\n'")]
    public async Task Each_kind_of_saved_value_is_written_back_with_its_own_type(string saved, string command)
    {
        var tweak = TweakCatalog.For(TargetOs.MacOS).First(t => t.Undo!.Domain == "com.apple.dock" && t.Undo.Key == "tilesize");
        var transport = new FakeTransport().WithFile(SettingUndo.SavedFile(tweak.Undo!, new FakeTransport().Target), saved);

        var plan = await Plan(transport, tweak);

        plan!.Commands.Single().Display.Should().Be(command);
    }

    /// <summary>Never lose a saved value: one HermitCrab can't write back exactly refuses the undo and stays saved.</summary>
    [TestMethod]
    [DataRow("dictionary\n{\n    a = 1;\n}\n")]
    [DataRow("array\n(\n    a\n)\n")]
    [DataRow("data\n{length = 2, bytes = 0x0102}\n")]
    [DataRow("date\n2026-12-04 10:00:00 +0000\n")]
    public async Task A_saved_value_that_cant_be_written_back_exactly_refuses_the_undo_and_stays_saved(string saved)
    {
        var transport = new FakeTransport().WithFile(MacSaved, saved).Expect(_ => true, Results.Ok());

        var plan = (await Plan(transport, Desktop))!;
        var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);

        plan.CanRun.Should().BeFalse();
        plan.Shown.Should().BeEmpty("nothing runs, the restart included");
        plan.Notes.Single().Should().Contain(MacSaved);
        outcome.Ok.Should().BeFalse();
        transport.Calls.Should().BeEmpty();
        transport.Files[MacSaved].Should().Be(saved);
    }

    [TestMethod]
    public async Task A_key_that_wasnt_set_before_is_taken_out_again()
    {
        var transport = new FakeTransport().WithFile(MacSaved, "absent\n");

        var plan = await Plan(transport, Desktop);

        Shown(plan!).Should().Equal("defaults delete com.apple.finder CreateDesktop", "killall Finder");
        plan!.SavedFile.Should().Be(MacSaved);
    }

    [TestMethod]
    public async Task With_nothing_saved_it_goes_back_to_the_macos_default_and_says_why()
    {
        var plan = await Plan(new FakeTransport(), Desktop);

        Shown(plan!).Should().Equal("defaults delete com.apple.finder CreateDesktop", "killall Finder");
        plan!.SavedFile.Should().BeNull();
        plan.Notes.Should().Contain(n => n.Contains("didn't save what it was before", StringComparison.Ordinal))
            .And.Contain(n => n.Contains("next apply sets it again", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task A_hand_written_setting_has_no_undo_even_with_a_library_check()
    {
        var item = new CatalogItem(new SpecItem("mine", ItemKind.Setting) { Check = Desktop.Check }, null);
        var transport = new FakeTransport();

        (await SettingUndo.PlanAsync(transport, transport.Target, item)).Should().BeNull();
    }

    [TestMethod]
    public async Task On_windows_saved_values_go_back_as_they_were_and_one_that_wasnt_there_is_removed()
    {
        var transport = Windows().WithFile(WindowsSaved,
            "\uFEFF[{\"path\":\"HKCU:\\\\Software\\\\Microsoft\\\\GameBar\",\"name\":\"AllowAutoGameMode\",\"kind\":\"DWord\",\"value\":\"1\"},"
            + "{\"path\":\"HKCU:\\\\Software\\\\Microsoft\\\\GameBar\",\"name\":\"AutoGameModeEnabled\",\"kind\":\"absent\",\"value\":null}]");

        var plan = await Plan(transport, GameMode);

        var command = plan!.Commands.Single();
        command.Program.Should().Be("pwsh");
        command.Arguments[^1].Should().Be(
            "$ErrorActionPreference = 'Stop'; "
            + "if (-not (Test-Path -LiteralPath 'HKCU:\\Software\\Microsoft\\GameBar')) { New-Item -Path 'HKCU:\\Software\\Microsoft\\GameBar' -Force | Out-Null }; "
            + "Set-ItemProperty -LiteralPath 'HKCU:\\Software\\Microsoft\\GameBar' -Name 'AllowAutoGameMode' -Value 1 -Type DWord -Force; "
            + "if ($null -ne (Get-ItemProperty -LiteralPath 'HKCU:\\Software\\Microsoft\\GameBar' -Name 'AutoGameModeEnabled' -ErrorAction SilentlyContinue)) "
            + "{ Remove-ItemProperty -LiteralPath 'HKCU:\\Software\\Microsoft\\GameBar' -Name 'AutoGameModeEnabled' }",
            "a failure stops it, and only a value that's really there is removed");
        plan.SavedFile.Should().Be(WindowsSaved);
    }

    [TestMethod]
    [DataRow("Binary", "AQI=")]
    [DataRow("MultiString", "a b")]
    [DataRow("Unknown", "x")]
    public async Task On_windows_a_kind_that_cant_be_written_back_refuses_the_undo_and_stays_saved(string kind, string value)
    {
        var saved = $"[{{\"path\":\"HKCU:\\\\Software\\\\Microsoft\\\\GameBar\",\"name\":\"AllowAutoGameMode\",\"kind\":\"{kind}\",\"value\":\"{value}\"}}]";
        var transport = Windows().WithFile(WindowsSaved, saved);

        var plan = (await Plan(transport, GameMode))!;

        plan.CanRun.Should().BeFalse();
        plan.SavedFile.Should().Be(WindowsSaved);
        (await Undoer.RunAsync(transport, plan, confirmedByPerson: true)).Ok.Should().BeFalse();
        transport.Calls.Should().BeEmpty("nothing is removed or written");
        transport.Files[WindowsSaved].Should().Be(saved);
    }

    [TestMethod]
    public async Task On_windows_a_saved_file_that_cant_be_read_refuses_the_undo_and_stays_saved()
    {
        var transport = Windows().WithFile(WindowsSaved, "not json");

        var plan = (await Plan(transport, GameMode))!;

        plan.CanRun.Should().BeFalse();
        (await Undoer.RunAsync(transport, plan, confirmedByPerson: true)).Ok.Should().BeFalse();
        transport.Files[WindowsSaved].Should().Be("not json");
    }

    [TestMethod]
    public async Task A_restore_that_fails_keeps_the_windows_snapshot_for_a_retry()
    {
        var transport = Windows().WithFile(WindowsSaved,
            "[{\"path\":\"HKCU:\\\\Software\\\\Microsoft\\\\GameBar\",\"name\":\"AllowAutoGameMode\",\"kind\":\"DWord\",\"value\":\"1\"}]")
            .Expect(_ => true, Results.Fail("Set-ItemProperty: Requested registry access is not allowed."));

        var outcome = await Undoer.RunAsync(transport, (await Plan(transport, GameMode))!, confirmedByPerson: true);

        outcome.Ok.Should().BeFalse();
        transport.Files.Should().ContainKey(WindowsSaved);
    }

    [TestMethod]
    public async Task On_windows_with_nothing_saved_it_puts_back_winutils_original_values()
    {
        var plan = await Plan(Windows(), GameMode);

        var script = plan!.Commands.Single().Arguments[^1];
        foreach (var value in GameMode.Undo!.Registry!)
        {
            script.Should().Contain($"-Name '{value.Name}' -Value {value.Original} -Type {value.Type}");
        }

        plan.SavedFile.Should().BeNull();
        plan.What.Should().Be("AllowAutoGameMode, AutoGameModeEnabled back to Windows' defaults");
    }

    [TestMethod]
    public async Task Undo_runs_nothing_and_keeps_the_saved_value_unless_a_person_said_yes()
    {
        var transport = new FakeTransport().WithFile(MacSaved, "boolean\n1\n").Expect(_ => true, Results.Ok());
        var plan = (await Plan(transport, Desktop))!;

        var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: false);

        outcome.Ok.Should().BeFalse();
        transport.Calls.Should().BeEmpty();
        transport.Files.Should().ContainKey(MacSaved);
    }

    [TestMethod]
    public async Task A_confirmed_undo_writes_the_value_back_restarts_finder_and_forgets_the_saved_value()
    {
        var transport = new FakeTransport().WithFile(MacSaved, "boolean\n1\n").Expect(_ => true, Results.Ok());
        var plan = (await Plan(transport, Desktop))!;

        var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);

        outcome.Should().Be(new UndoOutcome(true, "Undid desktop-createdesktop."));
        transport.Calls.Select(c => $"{c.Executable} {string.Join(' ', c.Arguments)}")
            .Should().Equal("defaults write com.apple.finder CreateDesktop -bool true", "killall Finder");
        transport.Calls.Should().OnlyContain(c => c.Interactive, "it runs in the terminal the TUI handed over");
        transport.Files.Should().NotContainKey(MacSaved, "the next set saves afresh");
    }

    [TestMethod]
    public async Task An_app_that_isnt_running_doesnt_fail_the_undo()
    {
        var transport = new FakeTransport().WithFile(MacSaved, "absent\n")
            .Expect("killall", [], Results.Fail("No matching processes belonging to you were found"))
            .Expect(_ => true, Results.Ok());
        var plan = (await Plan(transport, Desktop))!;

        var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);

        outcome.Ok.Should().BeTrue();
        outcome.Summary.Should().Contain("Finder wasn't running");
    }

    [TestMethod]
    public async Task A_failed_restore_keeps_the_saved_value_and_restarts_nothing()
    {
        var transport = new FakeTransport().WithFile(MacSaved, "boolean\n1\n").Expect("defaults", [], Results.Fail("nope"));
        var plan = (await Plan(transport, Desktop))!;

        var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().StartWith("desktop-createdesktop wasn't undone: defaults write");
        transport.Calls.Should().ContainSingle();
        transport.Files.Should().ContainKey(MacSaved);
    }

    private static (RepoActions Actions, FakeTransport Transport) Repo()
    {
        var transport = new FakeTransport().WithFile("/repo/hermitcrab.yaml", "items: []\n");
        return (new RepoActions(new Workspace(new HermitCrab.Engine.Backends.CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], [])), transport);
    }
}
