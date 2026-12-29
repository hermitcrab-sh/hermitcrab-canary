using System.Text;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests.Library;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class WindowsSettingsDataTests
{
    private const string Section = """
        {
          "revision":"0123456789abcdef0123456789abcdef01234567",
          "categories":["Personal", "Device"],
          "notes":["Updated guidance."],
          "recommended":["windows-copilot-user-off"],
          "guidance":[],
          "administrator":[
            {"id":"windows-copilot-user-off","category":"Personal","description":"Account guidance."},
            {"id":"windows-widgets-blocked","category":"Device","description":"Device guidance."},
            {"id":"windows-widgets-allowed","category":"Device","description":"Allow widgets."}
          ]
        }
        """;

    private static byte[] Update(string section, string settings = "") =>
        Encoding.UTF8.GetBytes(LibraryFileTests.File(LibraryLoader.BuiltIn.Serial + 1, settings, extra: $",\"windowsSettings\":{section}"));

    [TestMethod]
    public void One_unreadable_Windows_catalog_does_not_block_a_valid_update_to_the_other()
    {
        var offline = LibraryLoader.BuiltIn;
        LibraryFile Load(string settings, string apps)
        {
            var extra = $$""","windowsSettings":{{settings}},"windowsApps":{{apps}}""";
            return LibraryLoader.Load(offline, Encoding.UTF8.GetBytes(LibraryFileTests.File(offline.Serial + 1, extra: extra)));
        }

        var onlySettings = Load(Section, "[]");
        onlySettings.Skipped.Should().ContainSingle().Which.Should().StartWith("windowsApps:");
        onlySettings.WindowsApps.Should().BeSameAs(offline.WindowsApps);
        onlySettings.WindowsSettings!.Recommended.Should().Equal("windows-copilot-user-off");

        var onlyApps = Load("null", """[{"category":"Tools","title":"New app","names":["Example.App"]}]""");
        onlyApps.Skipped.Should().ContainSingle().Which.Should().StartWith("windowsSettings:");
        onlyApps.WindowsSettings.Should().BeSameAs(offline.WindowsSettings);
        WindowsAppCatalog.Find("Example.App_other12345678", onlyApps)!.Manual.Should().BeTrue();
    }

    [TestMethod]
    public void Every_offered_administrator_choice_preserves_its_compiled_pin()
    {
        var library = LibraryLoader.BuiltIn;
        library.Skipped.Should().BeEmpty();
        var choices = TweakCatalog.LibraryFor(TargetOs.Windows, library).Where(t => t.MachineSlot != null).ToList();
        choices.Select(t => t.Id).Should().Equal(library.WindowsSettings!.Administrator.Select(a => a.Id));
        foreach (var choice in choices)
        {
            var compiled = MachineSetting.Library.Single(t => t.Id == choice.Id);
            choice.Should().Be(compiled with { Category = choice.Category, Description = choice.Description });
        }
    }

    [TestMethod]
    public void A_script_cannot_claim_a_hidden_administrator_slot()
    {
        const string script = """
            {"id":"windows-other","version":1,"os":"windows","category":"Device","title":"Other","description":"Other",
             "tested":null,"check":"exit 0","set":"custom","undo":{"slot":"windows-long-paths"}}
            """;
        var library = LibraryLoader.Load(LibraryLoader.BuiltIn, Update(Section, script));
        library.Skipped.Should().ContainSingle().Which.Should().Contain("administrator actions are built into HermitCrab");
        TweakCatalog.LibraryFor(TargetOs.Windows, library).Should().NotContain(t => t.Slot == "windows-long-paths");
    }

    [TestMethod]
    public void A_new_serial_changes_offers_and_advice_but_hidden_pins_still_require_the_compiled_check()
    {
        var builtIn = LibraryLoader.BuiltIn;
        var next = LibraryLoader.Advanced(builtIn, builtIn, Update(Section))!;
        next.Skipped.Should().BeEmpty();
        WindowsRecommendations.For(next).Recommended.Should().Equal("windows-copilot-user-off");
        var choices = TweakCatalog.LibraryFor(TargetOs.Windows, next);
        var action = MachineSetting.Library.Single(t => t.Id == "windows-copilot-user-off");
        choices.Single(t => t.Id == action.Id).Should().Be(action with { Category = "Personal", Description = "Account guidance." });
        choices.Where(t => t.MachineSlot != null).Should().HaveCount(3);
        WindowsSettingsData.AdministratorAdvice(choices.Single(t => t.Id == "windows-widgets-blocked"))
            .Should().Contain("Device guidance.").And.Contain("Windows 11 Pro");
        var hidden = MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on");
        choices.Should().NotContain(t => t.Id == hidden.Id);
        var pin = new SpecItem(hidden.Id, ItemKind.Setting) { Tweak = hidden.Id, Check = hidden.Check };
        TweakCatalog.ForSetting(pin, TargetOs.Windows, next).Should().BeSameAs(hidden);
        MachineSetting.Matches(pin, TargetOs.Windows).Should().BeTrue();
        MachineSetting.Matches(pin with { Check = "exit 0" }, TargetOs.Windows).Should().BeFalse();
        MachineSetting.Matches(pin with { Apply = "custom" }, TargetOs.Windows).Should().BeFalse();
        builtIn.With(next with { Serial = builtIn.Serial }).Should().BeSameAs(builtIn);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void Unknown_ids_are_skipped_individually_at_load_but_each_blocks_signing(bool admin, bool recommendation)
    {
        const string future = "windows-future-policy-on";
        var section = admin ? Section.Replace("windows-widgets-allowed", future, StringComparison.Ordinal) : Section;
        if (recommendation)
        {
            section = section.Replace("[\"windows-copilot-user-off\"]",
                $"[\"windows-widgets-blocked\",\"{future}\",\"windows-copilot-user-off\"]", StringComparison.Ordinal);
        }

        var bytes = Update(section);
        var offline = LibraryLoader.BuiltIn;
        var next = LibraryLoader.Advanced(offline, offline, bytes)!;
        next.Skipped.Should().HaveCount(admin && recommendation ? 2 : 1).And.OnlyContain(s => s.Contains(future));
        var data = next.WindowsSettings!;
        data.Categories.Should().Equal("Personal", "Device");
        data.Notes.Should().Equal("Updated guidance.");
        data.Administrator.Should().HaveCount(admin ? 2 : 3).And.NotContain(a => a.Id == future);
        var choices = TweakCatalog.LibraryFor(TargetOs.Windows, next);
        choices.Should().NotContain(t => t.Id == future);
        choices.Single(t => t.Id == "windows-widgets-blocked").Description.Should().Be("Device guidance.");
        if (recommendation)
        {
            data.Recommended.Should().Equal("windows-widgets-blocked", "windows-copilot-user-off");
        }
        else
        {
            data.Recommended.Should().Equal("windows-copilot-user-off");
        }

        LibrarySigning.Plan(bytes, null, [], false, offline).Refusal.Should().Contain("windowsSettings:").And.Contain(future);
    }

    [TestMethod]
    public void A_preset_with_only_future_choices_keeps_the_other_picker_updates()
    {
        var bytes = Update(Section.Replace("windows-copilot-user-off", "windows-future-policy-on", StringComparison.Ordinal));
        var next = LibraryLoader.Load(LibraryLoader.BuiltIn, bytes);
        next.WindowsSettings!.Recommended.Should().BeEmpty();
        next.WindowsSettings.Administrator.Select(a => a.Id).Should().Equal("windows-widgets-blocked", "windows-widgets-allowed");
        next.WindowsSettings.Notes.Should().Equal("Updated guidance.");
        next.Skipped.Should().HaveCount(2);
    }

    [TestMethod]
    public void A_known_script_cannot_be_listed_as_an_administrator_choice()
    {
        const string script = """
            {"id":"windows-task-view-on","version":1,"os":"windows","category":"Taskbar","title":"On","description":"On",
             "tested":null,"check":"exit 0","set":"custom","undo":{"slot":"windows-task-view"}}
            """;
        var bytes = Update(Section.Replace("windows-widgets-allowed", "windows-task-view-on", StringComparison.Ordinal), script);
        var builtIn = LibraryLoader.BuiltIn;
        var loaded = LibraryLoader.Load(builtIn, bytes);
        loaded.WindowsSettings.Should().BeSameAs(builtIn.WindowsSettings);
        loaded.Skipped.Should().ContainSingle().Which.Should().Contain("administrator choice");
        LibrarySigning.Plan(bytes, null, [], false, builtIn).Refusal.Should().Contain("windowsSettings:");
    }

    [TestMethod]
    [DataRow("\"revision\":", "\"revision\":\"bad\",\"revision\":")]
    [DataRow("\"id\":", "\"id\":\"other\",\"id\":")]
    [DataRow("\"notes\":", "\"extra\":false,\"notes\":")]
    [DataRow("0123456789abcdef0123456789abcdef01234567", "HEAD")]
    [DataRow("\"Updated guidance.\"", "null")]
    [DataRow("\"Updated guidance.\"", "\"unsafe\\u001b[1m\"")]
    [DataRow("\"Updated guidance.\"", "\"unsafe\\u202e\"")]
    [DataRow("\"Personal\", \"Device\"", "\"Personal\", \"personal\"")]
    [DataRow("\"Personal\", \"Device\"", "\"Configured\", \"Device\"")]
    [DataRow("\"guidance\":[]", "\"guidance\":[null]")]
    [DataRow("\"guidance\":[]", "\"guidance\":[{\"slot\":\"bogus\",\"category\":\"Device\",\"description\":\"x\"}]")]
    [DataRow("\"administrator\":[", "\"administrator\":[null,")]
    [DataRow("\"Account guidance.\"", "null")]
    [DataRow("\"category\":\"Personal\"", "\"category\":\"Unknown\"")]
    [DataRow("\"Account guidance.\"", "\"x\",\"check\":\"exit 0\"")]
    [DataRow("\"Account guidance.\"", "\"x\",\"path\":\"HKLM\"")]
    [DataRow("\"Account guidance.\"", "\"x\",\"command\":\"reg.exe\"")]
    [DataRow("\"Account guidance.\"", "\"x\",\"value\":1")]
    [DataRow("\"Account guidance.\"", "\"x\",\"scope\":\"user\"")]
    [DataRow("\"Account guidance.\"", "\"x\",\"action\":\"windows-widgets-allowed\"")]
    [DataRow("windows-widgets-allowed", "windows-widgets-blocked")]
    [DataRow("windows-widgets-allowed", "windows-unknown-on@1")]
    [DataRow("[\"windows-copilot-user-off\"]", "[]")]
    [DataRow("[\"windows-copilot-user-off\"]", "[null]")]
    [DataRow("[\"windows-copilot-user-off\"]", "[\"windows-copilot-user-off@1\"]")]
    [DataRow("[\"windows-copilot-user-off\"]", "[\"windows-long-paths-on\"]")]
    [DataRow("[\"windows-copilot-user-off\"]", "[\"windows-widgets-blocked\",\"windows-widgets-allowed\"]")]
    [DataRow("[\"windows-copilot-user-off\"]", "[\"windows-widgets-blocked\",\"windows-widgets-blocked\"]")]
    public void Rejects_the_whole_snapshot_and_signing_plan_without_affecting_offline_choices(string find, string replace)
    {
        var builtIn = LibraryLoader.BuiltIn;
        var bytes = Update(Section.Replace(find, replace, StringComparison.Ordinal));
        var loaded = LibraryLoader.Load(builtIn, bytes);
        loaded.Skipped.Should().ContainSingle().Which.Should().StartWith("windowsSettings:");
        loaded.WindowsSettings.Should().BeSameAs(builtIn.WindowsSettings);
        LibrarySigning.Plan(bytes, null, [], false, builtIn).Refusal.Should().Contain("windowsSettings:");
    }

    [TestMethod]
    public void Missing_section_keeps_the_defaults_and_null_or_duplicate_sections_are_skipped()
    {
        var builtIn = LibraryLoader.BuiltIn;
        var old = LibraryLoader.Load(builtIn, Encoding.UTF8.GetBytes(LibraryFileTests.File(builtIn.Serial + 1)));
        old.WindowsSettings.Should().BeSameAs(builtIn.WindowsSettings);
        old.Skipped.Should().BeEmpty();
        foreach (var section in new[] { "null", "[]", Section + ",\"windowsSettings\":" + Section })
        {
            var loaded = LibraryLoader.Load(builtIn, Update(section));
            loaded.WindowsSettings.Should().BeSameAs(builtIn.WindowsSettings);
            loaded.Skipped.Should().ContainSingle().Which.Should().StartWith("windowsSettings:");
        }
    }

    [TestMethod]
    public void Existing_versions_win_the_merge_so_previously_distinct_recommendations_can_conflict()
    {
        const string settings = """
            {"id":"windows-task-view-on","version":1,"os":"windows","category":"Taskbar","title":"On","description":"On",
             "tested":null,"check":"exit 0","set":"custom","undo":{"slot":"other"}},
            {"id":"windows-task-view-off","version":1,"os":"windows","category":"Taskbar","title":"Off","description":"Off",
             "tested":null,"check":"exit 1","set":"custom","undo":{"slot":"windows-task-view"}}
            """;
        var section = Section.Replace("[\"windows-copilot-user-off\"]", "[\"windows-task-view-on\",\"windows-task-view-off\"]", StringComparison.Ordinal);
        var bytes = Update(section, settings);
        LibraryFile.Parse(bytes).Library!.Skipped.Should().BeEmpty();
        var loaded = LibraryLoader.Load(LibraryLoader.BuiltIn, bytes);
        loaded.WindowsSettings.Should().BeSameAs(LibraryLoader.BuiltIn.WindowsSettings);
        loaded.Skipped.Should().ContainSingle().Which.Should().Contain("conflicting recommendation");
    }
}
