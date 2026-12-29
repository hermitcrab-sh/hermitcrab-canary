using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>Settings from the library have versions: <c>tweak: id@2</c> pins one, and a bare id, as specs written before
/// versions have it, is version 1. A setting keeps its link to the version it came from, and its Undo, when there's a newer one.</summary>
[TestClass]
public sealed class SettingVersionTests
{
    private static readonly Tweak First = LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef("desktop-createdesktop", 1));

    // The built-in library, with a second version of one setting whose check has changed.
    private static readonly Tweak Second = First with { Version = 2, Check = First.Check.Replace("grep -qxF", "grep -qx", StringComparison.Ordinal), Title = "All icons: hidden" };
    private static readonly LibraryFile WithSecond = LibraryLoader.BuiltIn with { Settings = [.. LibraryLoader.BuiltIn.Settings, Second] };

    private static SpecItem Load(string tweak, string check) =>
        SpecLoader.Parse($"items:\n  - id: desktop\n    kind: setting\n    os: macos\n    check: '{check}'\n    apply: a.sh\n    tweak: {tweak}\n").Spec!.Items.Single();

    [TestMethod]
    public void A_bare_tweak_is_version_1_and_a_version_pins_another()
    {
        Load("desktop-createdesktop", First.Check).Should().Match<SpecItem>(i => i.Tweak == "desktop-createdesktop" && i.TweakVersion == 1);
        Load("desktop-createdesktop@2", First.Check).Should().Match<SpecItem>(i => i.Tweak == "desktop-createdesktop" && i.TweakVersion == 2);
    }

    [TestMethod]
    [DataRow("desktop-createdesktop@")]
    [DataRow("desktop-createdesktop@two")]
    [DataRow("Desktop")]
    public void A_malformed_tweak_is_an_error_at_its_value(string tweak)
    {
        var loaded = SpecLoader.Parse($"items:\n  - id: desktop\n    kind: setting\n    check: 'true'\n    apply: a.sh\n    tweak: {tweak}\n");

        loaded.Diagnostics.Should().ContainSingle().Which.Should().Be(new SpecDiagnostic(DiagnosticSeverity.Error,
            "Item `desktop`: `tweak` is a settings-library id, optionally with its version, such as `dock-autohide@2`.", new SourceLocation(6, 12)));
    }

    [TestMethod]
    public void The_add_screen_offers_the_newest_version_and_every_version_keeps_its_link()
    {
        TweakCatalog.For(TargetOs.MacOS, WithSecond).Where(t => t.Id == First.Id).Should().ContainSingle().Which.Should().BeSameAs(Second);

        TweakCatalog.ForSetting(Load("desktop-createdesktop", First.Check), TargetOs.MacOS, WithSecond).Should().BeSameAs(First);
        TweakCatalog.ForSetting(Load("desktop-createdesktop@1", First.Check), TargetOs.MacOS, WithSecond).Should().BeSameAs(First);
        TweakCatalog.ForSetting(Load("desktop-createdesktop@2", Second.Check), TargetOs.MacOS, WithSecond).Should().BeSameAs(Second);
        TweakCatalog.ForSetting(Load("desktop-createdesktop@2", First.Check), TargetOs.MacOS, WithSecond).Should().BeNull("version 2's check isn't this one");
        TweakCatalog.ForSetting(Load("desktop-createdesktop", Second.Check), TargetOs.MacOS, WithSecond).Should().BeNull("version 1's check isn't this one");
        TweakCatalog.ForSetting(Load("desktop-createdesktop@3", First.Check), TargetOs.MacOS, WithSecond).Should().BeNull("there's no version 3");
    }

    [TestMethod]
    public async Task A_setting_added_before_versions_keeps_its_undo_once_there_is_a_newer_version()
    {
        var item = new CatalogItem(Load("desktop-createdesktop", First.Check), null) { InSpec = true };
        var transport = new FakeTransport();

        var before = await SettingUndo.PlanAsync(transport, transport.Target, item, LibraryLoader.BuiltIn);
        var after = await SettingUndo.PlanAsync(transport, transport.Target, item, WithSecond);

        before.Should().NotBeNull();
        after.Should().BeEquivalentTo(before);
        (await SettingUndo.PlanAsync(transport, transport.Target, item with { Item = item.Item with { TweakVersion = 2 } }, WithSecond))
            .Should().BeNull("it isn't version 2's setting");
    }

    [TestMethod]
    public async Task Adding_a_setting_from_the_library_records_the_version_it_came_from()
    {
        var transport = new FakeTransport().WithFile("/repo/hermitcrab.yaml", "items: []\n");
        var actions = new RepoActions(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], []));

        await actions.AddItemAsync(ItemKind.Setting, First.Id, null, First.Check, First.Set, tweak: First.Id);

        var added = SpecLoader.Parse(transport.Files["/repo/hermitcrab.yaml"]).Spec!.Items.Single();
        transport.Files["/repo/hermitcrab.yaml"].Should().Contain("tweak: \"desktop-createdesktop@1\"");
        (added.Tweak, added.TweakVersion).Should().Be((First.Id, 1));
        TweakCatalog.ForSetting(added, TargetOs.MacOS).Should().BeSameAs(First);
    }
}
