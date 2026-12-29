using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>A toolchain's installers on the Add item screen: the recommended one first and marked, and the facts that
/// tell them apart beside the list, or under it in a narrow box. Asserted on text and where it is, not on colour.</summary>
[TestClass]
public sealed class AddItemToolchainViewTests
{
    private static async Task<(XamlHost.OpenWindow Window, AddItemViewModel Form)> Show(ushort columns, ushort rows)
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n");
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { });
        form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Toolchain);
        form.Runtime = form.Runtimes.Single(r => (string)r.Value == "dotnet");
        var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, columns, rows);
        return (window, form);
    }

    [TestMethod]
    public async Task Dotnets_official_installer_is_first_marked_and_its_facts_sit_beside_the_list()
    {
        var (window, form) = await Show(90, 30);
        await using var _ = window;

        var screen = await window.WaitFor("(•) official (recommended)");
        screen = await window.WaitFor("/usr/local/share/dotnet, for every user");

        var official = screen.Find("(•) official (recommended)")!.Value;
        screen.Find("( ) official · user")!.Value.Y.Should().Be(official.Y + 1);
        screen.Find("( ) mise")!.Value.Y.Should().Be(official.Y + 2);
        var where = screen.Find("Where")!.Value;
        where.X.Should().BeGreaterThan(official.X + "(•) official (recommended)".Length, "beside the list");
        screen.Find("Password  yes").Should().NotBeNull();
        screen.Find("Where IDEs, dotnet workload and docs expect the SDK").Should().NotBeNull();
        screen.Find("dotnet-10").Should().NotBeNull("the id carries the major");

        await XamlHost.Ui(() => form.Installer = form.Installers.Single(i => i.Label == "mise"));
        screen = await window.WaitFor("mise's own directory, per user");
        screen.Find("IDEs and workloads need DOTNET_ROOT set").Should().NotBeNull();
        screen.Find("( ) official (recommended)").Should().NotBeNull("the mark stays on the recommended one");
    }

    [TestMethod]
    public async Task In_a_narrow_box_the_facts_go_under_the_list_and_the_note_still_fits()
    {
        var (window, _) = await Show(64, 36);
        await using var __ = window;

        var screen = await window.WaitFor("/usr/local/share/dotnet");
        screen = await window.Settled();

        var mise = screen.Find("( ) mise")!.Value;
        var where = screen.Find("Where ")!.Value;
        where.Y.Should().BeGreaterThan(mise.Y, "under the list");
        screen.Find("Note: optional")!.Value.Y.Should().BeLessThan(screen.Height - 4, "the box grows to keep the note's field");
    }
}
