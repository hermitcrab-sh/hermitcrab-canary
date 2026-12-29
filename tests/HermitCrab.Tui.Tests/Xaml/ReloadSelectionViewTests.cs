using Avalonia.Input;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;

using static HermitCrab.Tui.Tests.Xaml.StartupViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The repo is loaded again after anything that changes its items (a mark, an add, a leave-out): the
/// selection stays on the item it was on, rather than going back to the first.</summary>
[TestClass]
public sealed class ReloadSelectionViewTests
{
    private const string Config = "properties:\n  configurationVersion: 0.2.0\n  resources:\n"
        + "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Microsoft.PowerToys\n      settings:\n        id: Microsoft.PowerToys\n        source: winget\n"
        + "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Mozilla.Firefox\n      settings:\n        id: Mozilla.Firefox\n        source: winget\n";

    [TestMethod]
    public async Task Marking_a_package_loads_the_repo_again_with_the_same_item_selected()
    {
        var fake = new FakeTransport()
            .WithFile("/repo/hermitcrab.yaml", "items: []\n")
            .WithFile("/repo/Brewfile", "brew \"git\"\n")
            .WithFile("/repo/configuration.dsc.yaml", Config);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 120, rows: 36);
        // Checks don't run on launch here: R lists the items.
        await window.WaitFor("Press R to check");
        await XamlHost.Ui(() => window.Console.Type('R'));
        await window.WaitFor("Mozilla.Firefox");
        var before = await XamlHost.Ui(() =>
        {
            var status = ((ShellWindow)window.Window).Shell!.Status;
            var first = status.SelectedItem?.Id;
            status.Select(status.Find("Mozilla.Firefox")!);
            return first;
        });
        before.Should().NotBe("Mozilla.Firefox", "otherwise staying there proves nothing");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("No macOS version…");
        await XamlHost.Ui(() => window.Console.Type('n'));
        await window.WaitFor("Mark Mozilla.Firefox as having no macOS version?");
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.WaitFor("Marked Mozilla.Firefox as having no macOS version");
        await XamlHost.Ui(() => window.Console.Type('R'));
        await window.WaitFor("Mozilla.Firefox");

        fake.Files["/repo/hermitcrab.yaml"].Should().Contain("os: [windows]");
        var after = await XamlHost.Ui(() => ((ShellWindow)window.Window).Shell!.Status.SelectedItem?.Id);
        after.Should().Be("Mozilla.Firefox");
    }
}
