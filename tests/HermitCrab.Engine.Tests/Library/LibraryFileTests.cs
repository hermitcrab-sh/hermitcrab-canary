using System.Text;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

[TestClass]
public sealed class LibraryFileTests
{
    internal const string Setting = """
        {"id": "dock-x", "version": 1, "os": "macos", "category": "Dock", "title": "X", "description": "d", "tested": null,
         "check": "defaults read com.apple.dock x 2>/dev/null | grep -qxF 1", "set": "defaults write com.apple.dock x -int 1"}
        """;

    internal const string Recipe = """
        {"id": "app", "version": 1, "title": "App", "description": "Signed in.",
         "packages": [{"os": "macos", "backend": "brew", "id": "app", "check": ["exit 0"]}]}
        """;

    internal static LibraryFile Parse(string json) =>
        LibraryFile.Parse(Encoding.UTF8.GetBytes(json)) is { Library: { } library } ? library : throw new AssertFailedException("refused");

    internal static string File(long serial, string settings = "", string recipes = "", string extra = "") =>
        $$"""{"format": 1, "serial": {{serial}}, "settings": [{{settings}}], "recipes": [{{recipes}}]{{extra}}}""";

    [TestMethod]
    public void The_built_in_library_reads_whole_with_its_settings_and_the_tailscale_recipe()
    {
        var library = LibraryLoader.BuiltIn;

        library.Format.Should().Be(LibraryFile.SupportedFormat);
        library.Skipped.Should().BeEmpty("everything that ships must be readable by the HermitCrab it ships in");
        library.Settings.Should().HaveCountGreaterThan(150);
        library.Recipes.Select(r => r.Ref.ToString()).Should().Contain("tailscale@1");
        LibraryLoader.Current.Should().BeSameAs(library, "no newer library is set up in tests");
    }

    [TestMethod]
    [DataRow("""{"format": 2, "serial": 9, "settings": []}""", "format 2")]
    [DataRow("""{"serial": 9, "settings": []}""", "no format")]
    [DataRow("""{"format": "1", "serial": 9}""", "no format")]
    [DataRow("""{"format": 1, "settings": []}""", "no serial")]
    [DataRow("""{"format": 1, "serial": 1, "recipes": {}}""", "recipes aren't a list")]
    [DataRow("""[1, 2]""", "no format")]
    [DataRow("""{"format": 1,""", "valid JSON")]
    public void A_file_it_cant_read_or_a_format_it_doesnt_know_is_refused_as_a_whole(string json, string why)
    {
        var parsed = LibraryFile.Parse(Encoding.UTF8.GetBytes(json));

        parsed.Library.Should().BeNull();
        parsed.Refused.Should().Contain(why);
    }

    [TestMethod]
    public void An_entry_or_a_kind_it_doesnt_know_is_skipped_and_the_rest_is_used()
    {
        var withField = Setting.Replace("\"version\": 1", "\"version\": 2, \"requires\": \"something new\"", StringComparison.Ordinal);
        var packageField = Recipe.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal)
            .Replace("\"check\": [\"exit 0\"]", "\"check\": [\"exit 0\"], \"arch\": \"arm64\"", StringComparison.Ordinal);
        var undoField = Setting.Replace("\"version\": 1", "\"version\": 3, \"undo\": {\"slot\": \"x\", \"plist\": true}", StringComparison.Ordinal);

        var library = Parse(File(4, $"{Setting},{withField},{undoField}", $"{Recipe},{packageField}", """, "fonts": [{"id": "fira"}]"""));

        library.Settings.Select(s => s.Ref.ToString()).Should().Equal("dock-x@1");
        library.Recipes.Select(r => r.Ref.ToString()).Should().Equal("app@1");
        library.Skipped.Should().HaveCount(4);
        library.Skipped.Should().Contain(s => s.StartsWith("settings[1] dock-x@2:", StringComparison.Ordinal));
        library.Skipped.Should().Contain(s => s.StartsWith("settings[2] dock-x@3:", StringComparison.Ordinal));
        library.Skipped.Should().Contain(s => s.StartsWith("recipes[1] app@2:", StringComparison.Ordinal));
        library.Skipped.Should().Contain("fonts: a kind of entry this HermitCrab doesn't know.");
    }

    [TestMethod]
    [DataRow("\"version\": 1", "\"version\": 0", "no id and version")]
    [DataRow("\"version\": 1", "\"version\": \"1\"", "no id and version")]
    [DataRow("\"id\": \"dock-x\", ", "", "no id and version")]
    [DataRow("\"id\": \"dock-x\"", "\"id\": \"Dock X\"", "its id isn't one")]
    [DataRow("\"os\": \"macos\"", "\"os\": \"plan9\"", "isn't an OS")]
    [DataRow("\"set\": \"defaults write com.apple.dock x -int 1\"", "\"set\": \"\"", "either a set command")]
    [DataRow("\"title\": \"X\", ", "", "title")]
    [DataRow("\"title\": \"X\"", "\"title\": null", "title")]
    public void A_setting_that_isnt_valid_is_skipped(string find, string replace, string why)
    {
        var broken = Setting.Replace(find, replace, StringComparison.Ordinal);
        broken.Should().NotBe(Setting);

        var library = Parse(File(1, broken));

        library.Settings.Should().BeEmpty();
        library.Skipped.Should().ContainSingle().Which.Should().ContainEquivalentOf(why);
    }

    [TestMethod]
    [DataRow("\"backend\": \"brew\"", "\"backend\": \"apt\"", "needs an OS")]
    [DataRow("\"check\": [\"exit 0\"]", "\"check\": []", "needs a setup check")]
    [DataRow("[{\"os\"", "[{\"os\": \"macos\", \"backend\": \"brew\", \"id\": \"app\", \"check\": [\"exit 0\"]}, {\"os\"", "lists a package twice")]
    [DataRow("\"packages\": [{\"os\": \"macos\", \"backend\": \"brew\", \"id\": \"app\", \"check\": [\"exit 0\"]}]", "\"packages\": []", "for no package")]
    public void A_recipe_that_isnt_valid_is_skipped(string find, string replace, string why)
    {
        var broken = Recipe.Replace(find, replace, StringComparison.Ordinal);
        broken.Should().NotBe(Recipe);

        var library = Parse(File(1, recipes: broken));

        library.Recipes.Should().BeEmpty();
        library.Skipped.Should().ContainSingle().Which.Should().ContainEquivalentOf(why);
    }

    [TestMethod]
    public void A_version_listed_twice_keeps_the_first()
    {
        var second = Setting.Replace("\"title\": \"X\"", "\"title\": \"Y\"", StringComparison.Ordinal);

        var library = Parse(File(1, $"{Setting},{second}"));

        library.Settings.Should().ContainSingle().Which.Title.Should().Be("X");
        library.Skipped.Should().ContainSingle().Which.Should().Contain("listed twice");
    }

    [TestMethod]
    public void Administrator_actions_stay_built_in_and_a_library_file_cant_add_or_replace_one()
    {
        var builtIn = MachineSetting.Library.Single(t => t.Id == "windows-long-paths-on");
        var windows = """{"id": "windows-long-paths-on", "version": 1, "os": "windows", "category": "Administrator", "title": "Long paths · On", "description": "d", "tested": null, "check": "exit 0", "set": "reg add HKLM\\X"}""";
        var asSlot = windows.Replace("\"id\": \"windows-long-paths-on\"", "\"id\": \"windows-new-admin-on\", \"machineSlot\": \"windows-new-admin\"", StringComparison.Ordinal);
        var newer = windows.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);

        var library = Parse(File(1, $"{windows},{asSlot},{newer}"));

        library.Settings.Should().BeEmpty();
        library.Skipped.Should().HaveCount(3).And.OnlyContain(s => s.EndsWith("administrator actions are built into HermitCrab.", StringComparison.Ordinal));
        var offered = TweakCatalog.LibraryFor(TargetOs.Windows, library);
        offered.Should().OnlyContain(t => t.MachineSlot != null).And.HaveCount(MachineSetting.Library.Count());
        offered.Single(t => t.Id == builtIn.Id).Should().BeSameAs(builtIn);
        var setting = new SpecItem("long-paths", ItemKind.Setting) { Tweak = builtIn.Id, Check = builtIn.Check };
        TweakCatalog.ForSetting(setting, TargetOs.Windows, library).Should().BeSameAs(builtIn);
        MachineSetting.Matches(setting, TargetOs.Windows).Should().BeTrue();
        TweakCatalog.ForSetting(setting with { Check = "exit 0", TweakVersion = 2 }, TargetOs.Windows, library).Should().BeNull();
        MachineSetting.Matches(setting with { TweakVersion = 2 }, TargetOs.Windows).Should().BeFalse("administrator actions have one version");
    }

    [TestMethod]
    public void A_newer_library_adds_versions_but_never_changes_or_removes_one_already_here()
    {
        var builtIn = Parse(File(5, Setting, Recipe));
        var changed = Setting.Replace("\"title\": \"X\"", "\"title\": \"Changed\"", StringComparison.Ordinal);
        var next = Setting.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);
        var other = Recipe.Replace("\"id\": \"app\", ", "\"id\": \"other\", ", StringComparison.Ordinal);

        var loaded = LibraryLoader.Load(builtIn, Encoding.UTF8.GetBytes(File(6, $"{changed},{next}", other)));

        loaded.Serial.Should().Be(6);
        loaded.Settings.Select(s => (s.Ref.ToString(), s.Title)).Should().Equal(("dock-x@1", "X"), ("dock-x@2", "X"));
        loaded.Recipes.Select(r => r.Ref.ToString()).Should().Equal("app@1", "other@1");
        LibraryLoader.Load(builtIn, Encoding.UTF8.GetBytes(File(5, next))).Should().BeSameAs(builtIn, "the same serial isn't newer");
        LibraryLoader.Load(builtIn, Encoding.UTF8.GetBytes(File(4, next))).Should().BeSameAs(builtIn, "an older file is ignored");
        LibraryLoader.Load(builtIn, Encoding.UTF8.GetBytes("""{"format": 2, "serial": 99}""")).Should().BeSameAs(builtIn);
        LibraryLoader.Load(builtIn, null).Should().BeSameAs(builtIn);
    }

    [TestMethod]
    public void A_newer_library_set_after_the_library_is_in_use_is_refused()
    {
        _ = LibraryLoader.Current;

        var setting = () => LibraryLoader.Newer = () => null;

        setting.Should().Throw<InvalidOperationException>();
        LibraryLoader.Newer.Should().BeNull();
    }

    [TestMethod]
    [DataRow("tailscale@1", false, "tailscale", 1)]
    [DataRow("a.b-c9@12", false, "a.b-c9", 12)]
    [DataRow("desktop-createdesktop", true, "desktop-createdesktop", 1)]
    [DataRow("dock@2", true, "dock", 2)]
    public void A_reference_is_an_id_and_a_version(string text, bool bareIsFirst, string id, int version) =>
        LibraryRef.Parse(text, bareIsFirst).Should().Be(new LibraryRef(id, version));

    [TestMethod]
    [DataRow("tailscale")]
    [DataRow("Tailscale@1")]
    [DataRow("tailscale@")]
    [DataRow("tailscale@0")]
    [DataRow("tailscale@01")]
    [DataRow("tailscale@1.0")]
    [DataRow("tailscale@1@2")]
    [DataRow("@1")]
    [DataRow("tail scale@1")]
    [DataRow("")]
    public void Anything_else_isnt_a_reference(string text) => LibraryRef.Parse(text).Should().BeNull();
}
