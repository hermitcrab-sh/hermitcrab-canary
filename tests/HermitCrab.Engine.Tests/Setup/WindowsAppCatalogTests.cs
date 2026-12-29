using System.Text;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Tests.Library;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class WindowsAppCatalogTests
{
    private const string Weather = "Microsoft.BingWeather_8wekyb3d8bbwe";
    private const string Added = "Example.App_other12345678";
    private const string Entry = """{"category":"Tools","title":"Example","names":["Example.App"]}""";

    private static byte[] Update(string entries, int offset = 1) =>
        Encoding.UTF8.GetBytes(LibraryFileTests.File(LibraryLoader.BuiltIn.Serial + offset, extra: $",\"windowsApps\":[{entries}]"));

    [TestMethod]
    public void A_new_serial_replaces_the_snapshot_and_an_older_or_missing_section_keeps_offline_defaults()
    {
        var offline = LibraryLoader.BuiltIn;
        var first = LibraryLoader.Load(offline, Update(Entry));
        first.Skipped.Should().BeEmpty();
        WindowsAppCatalog.Find(Added, offline).Should().BeNull();
        var app = WindowsAppCatalog.Find(Added.ToUpperInvariant(), first)!;
        app.Title.Should().Be("Example");
        app.Manual.Should().BeTrue();
        app.Warning.Should().NotBeNullOrWhiteSpace();
        WindowsAppCatalog.Find("Example.AppX_other12345678", first).Should().BeNull();
        WindowsAppCatalog.Find("Example.App_other1234567*", first).Should().BeNull();
        WindowsAppCatalog.Find("Example.App_short", first).Should().BeNull();

        var next = LibraryLoader.Advanced(offline, first, Update(Entry.Replace("Example\"", "Renamed\""), 2))!;
        WindowsAppCatalog.Find(Added, next)!.Title.Should().Be("Renamed");
        WindowsAppCatalog.Find(Added, first)!.Title.Should().Be("Example");
        LibraryLoader.Advanced(offline, next, Update(Entry)).Should().BeNull();
        LibraryLoader.Load(offline, Update(Entry, 0)).Should().BeSameAs(offline);

        var legacy = LibraryFileTests.Parse(LibraryFileTests.File(next.Serial + 1));
        legacy.Skipped.Should().BeEmpty();
        offline.With(legacy).WindowsApps.Should().BeSameAs(offline.WindowsApps);
        WindowsAppCatalog.Find(Weather, legacy)!.Title.Should().Be("Weather");
    }

    [TestMethod]
    public void Updated_labels_do_not_remove_manual_protections_or_erase_impact_for_any_edition()
    {
        const string store = "Microsoft.WindowsStore_8wekyb3d8bbwe";
        const string notes = "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe";
        var library = LibraryLoader.Load(LibraryLoader.BuiltIn, Update("""
            {"category":"Tools","title":"Updated","names":["microsoft.windowsstore","Microsoft.BingWeather","Example.App"]},
            {"category":"Tools","title":"Notes","names":["Microsoft.MicrosoftStickyNotes"],"warning":"Additional impact."},
            {"category":"Tools","title":"News","names":["Microsoft.BingNews"],"manual":true,"warning":"Review first."}
            """));
        library.Skipped.Should().BeEmpty();
        var protectedApp = WindowsAppCatalog.Find(store, library)!;
        protectedApp.Manual.Should().BeTrue();
        protectedApp.Warning.Should().Be(WindowsAppCatalog.Find(store)!.Warning);
        var weather = WindowsAppCatalog.Find(Weather, library)!;
        weather.Manual.Should().BeFalse();
        weather.Title.Should().Be("Updated");
        weather.Category.Should().Be("Tools");
        WindowsAppCatalog.Find(Added, library)!.Manual.Should().BeTrue();
        WindowsAppCatalog.Find(notes, library)!.Warning.Should().Contain("Back up unsynced notes").And.Contain("Additional impact.");
        WindowsAppCatalog.Find("Microsoft.BingNews_8wekyb3d8bbwe", library)!.Manual.Should().BeTrue();
    }

    [TestMethod]
    [DataRow("Microsoft.Example", "8wekyb3d8bbwe")]
    [DataRow("MicrosoftWindows.Example", "cw5n1h2txyewy")]
    [DataRow("MSTeams", "8wekyb3d8bbwe")]
    [DataRow("Clipchamp.Clipchamp", "yxz26nhyzhsrt")]
    public void New_data_cannot_override_publisher_checks(string name, string publisher)
    {
        var library = LibraryLoader.Load(LibraryLoader.BuiltIn, Update(Entry.Replace("Example.App", name)));
        WindowsAppCatalog.Find($"{name}_{publisher}".ToUpperInvariant(), library)!.Title.Should().Be("Example");
        WindowsAppCatalog.Find($"{name}_other12345678", library).Should().BeNull();
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("[null]")]
    [DataRow("[" + Entry + "],\"windowsApps\":[" + Entry + "]")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"manual":true}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"warning":null}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"manual":null}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"manual":true,"warning":" "}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"warning":"line\nbreak"}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"command":"remove"}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"allAccounts":true}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"],"manual":true,"manual":false}]""")]
    [DataRow("""[{"category":"T","title":"X","title":"Y","names":["App"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App","app"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App"]},{"category":"B","title":"Y","names":["APP"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["Microsoft.*"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["App';exit"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["office:onenote"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["Example.App_other12345678"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":["a\u0000b"]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":[null]}]""")]
    [DataRow("""[{"category":"T","title":"X","names":null}]""")]
    [DataRow("""[{"category":"T","title":"X","names":[]}]""")]
    [DataRow("""[{"category":"T","title":"X"}]""")]
    [DataRow("""[{"category":"T","title":null,"names":["App"]}]""")]
    [DataRow("""[{"category":"T","title":"X\u001b","names":["App"]}]""")]
    [DataRow("""[{"category":"T\u202e","title":"X","names":["App"]}]""")]
    [DataRow("""[{"category":" ","title":"X","names":["App"]}]""")]
    [DataRow("[" + Entry + ",null]")]
    public void A_bad_section_is_skipped_as_a_unit_and_other_sections_still_load(string section)
    {
        var offline = LibraryLoader.BuiltIn;
        var file = LibraryFileTests.File(offline.Serial + 1, LibraryFileTests.Setting, extra: ",\"windowsApps\":" + section);
        var parsed = LibraryFileTests.Parse(file);
        parsed.Skipped.Should().ContainSingle().Which.Should().StartWith("windowsApps");
        parsed.WindowsApps.Should().BeNull();
        parsed.Settings.Should().ContainSingle();
        var loaded = offline.With(parsed);
        loaded.WindowsApps.Should().BeSameAs(offline.WindowsApps);
        WindowsAppCatalog.Find(Added, loaded).Should().BeNull();
        WindowsAppCatalog.Find(Weather, loaded)!.Title.Should().Be("Weather");
    }
}
