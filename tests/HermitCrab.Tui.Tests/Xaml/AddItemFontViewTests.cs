using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>A font on the Add item screen: all seven kinds show, on two lines, and it asks only for the path and a note.</summary>
[TestClass]
public sealed class AddItemFontViewTests
{
    [TestMethod]
    public async Task A_font_asks_for_a_path_and_a_note_and_every_kind_still_shows()
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { });
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Font);
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        var screen = await window.WaitFor("(•) Font");
        screen = await window.Settled();

        var package = screen.Find("( ) Package")!.Value;
        foreach (var kind in new[] { "( ) Toolchain", "( ) Setting", "( ) Folder", "(•) Font", "( ) Manual", "( ) Wish" })
        {
            var at = screen.Find(kind);
            at.Should().NotBeNull($"{kind} fits in the box");
            at!.Value.Y.Should().BeInRange(package.Y, package.Y + 1);
        }

        screen.Find("Kind")!.Value.Y.Should().Be(package.Y, "beside the kinds, so the second line costs the form no height");
        screen.Find("Font: a font file, a folder of them, or a name ending in *").Should().NotBeNull();
        screen.Find("~/Library/Fonts/JetBrainsMono*").Should().NotBeNull("the example, while the path is empty");
        screen.Find("Note: optional").Should().NotBeNull();
        screen.Find("Id").Should().BeNull("a font is named by its path in the repo");
    }
}
