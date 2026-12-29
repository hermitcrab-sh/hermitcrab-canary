using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>A folder on the Add item screen: its seven folders wrap onto a second line inside the box, and what f does
/// and where it goes follow the one chosen. Asserted on text and where it is, not on colour.</summary>
[TestClass]
public sealed class AddItemFolderViewTests
{
    [TestMethod]
    public async Task The_folders_wrap_inside_the_box_and_the_path_follows_the_one_chosen()
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { });
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Folder);
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 90, 30);

        var screen = await window.WaitFor("(•) Documents");
        screen = await window.Settled();

        var desktop = screen.Find("( ) Desktop")!.Value;
        screen.Find("(•) Documents")!.Value.Y.Should().Be(desktop.Y);
        var dropbox = screen.Find("( ) Dropbox")!.Value;
        dropbox.Y.Should().Be(desktop.Y + 1, "seven don't fit on one line, so they wrap");
        var secondLine = new[] { "Music", "Pictures", "Videos", "Dropbox" }
            .Select(n => screen.Find($"( ) {n}")!.Value).Where(p => p.Y == desktop.Y + 1).ToList();
        secondLine.Min(p => p.X).Should().Be(desktop.X, "the second line starts under the first folder, beside the label");
        screen.Find("f moves Documents there; what's in the old folder stays where it is.").Should().NotBeNull();
        screen.Find("Path: where Documents goes on Windows").Should().NotBeNull();
        screen.Find(@"C:\Data\Documents").Should().NotBeNull("the example, while the path is empty");
        screen.Find("documents-folder").Should().NotBeNull("the suggested id");
        screen.Find("Note: optional").Should().NotBeNull("the note still fits");

        await XamlHost.Ui(() => form.Folder = form.Folders.Single(f => f.Label == "Dropbox"));
        screen = await window.WaitFor("Path: where Dropbox keeps it, ending in Dropbox");
        screen.Find("Only Dropbox moves its folder: f says how, in the Dropbox app.").Should().NotBeNull();
        screen.Find("(•) Dropbox").Should().NotBeNull();
    }
}
