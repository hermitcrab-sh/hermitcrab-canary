using System.Text;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class WindowsSettingsLibraryTests
{
    [TestMethod]
    public void Reopening_reads_the_new_snapshot_and_keeps_the_review_and_scope_warnings()
    {
        var rig = StatusRig.Build(items: [], os: TargetOs.Windows);
        rig.Transport.Expect("pwsh", [], Results.Ok(""));
        var active = LibraryLoader.BuiltIn;
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { }) { ReadLibrary = () => active };
        form.Browse();
        var original = form.WindowsPicker!;
        var json = $$$"""
            {
              "format":1,"serial":{{{active.Serial + 1}}},
              "windowsSettings":{
                "revision":"aaaaaaaa0123456789abcdef0123456789abcdef",
                "categories":["Updated", "Devices"],
                "notes":["New guidance."],
                "recommended":["windows-task-view-on","windows-future-on","windows-copilot-user-off"],
                "guidance":[{"slot":"windows-task-view","category":"Updated","description":"For newer builds."}],
                "administrator":[{"id":"windows-copilot-user-off","category":"Devices","description":"Updated policy guidance."},
                  {"id":"windows-future-on","category":"Devices","description":"Requires a newer HC."}]
              },
              "settings":[{"id":"windows-task-view-on","version":2,"os":"windows","category":"Taskbar","title":"Task view",
                "description":"Updated","tested":null,"check":"exit 0","set":"custom","undo":{"slot":"windows-task-view"}}]
            }
            """;
        active = LibraryLoader.Load(active, Encoding.UTF8.GetBytes(json));
        active.Skipped.Should().HaveCount(2).And.OnlyContain(s => s.Contains("windows-future-on"));
        original.Sections.Should().NotContain("Updated");
        form.CloseBrowser();
        form.Browse();
        var picker = form.WindowsPicker!;
        picker.Sections.Skip(3).Should().Equal("Updated", "Devices");
        picker.Rows.Should().NotContain(r => r.Candidate.Id == "windows-widgets-blocked");
        picker.Attribution.Should().Contain("Raphire/Win11Debloat").And.Contain("aaaaaaaa");
        picker.Preview();
        picker.Notes.Should().Contain("New guidance.").And.Contain("Snapshot policies are skipped").And.Contain("administrator approval");
        picker.Customize();
        picker.Count.Should().Be(2);
        picker.Section = "Updated";
        var ordinary = picker.Rows.Single();
        ordinary.Candidate.Version.Should().Be(2);
        ordinary.Advice.Should().Be("For newer builds.");
        picker.Section = "Devices";
        var policy = picker.Rows.Single();
        policy.Advice.Should().Be("Updated policy guidance.");
        policy.Requirement.Should().Be("Administrator approval · your account");
        form.SelectionSet.Should().Contain("Your account").And.Contain("Administrator approval");
        picker.Review();
        picker.Rows.Should().HaveCount(2);
        rig.Transport.Files.Should().BeEmpty();
    }
}
