using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>Enter on another OS's package (a WinGet package on this Mac): e finds this OS's package, n marks it as having
/// none after a yes, and once it's marked n looks again. The detail pane points at e, or says it's marked. The host's
/// hooks are fakes: nothing is opened or written here.</summary>
[TestClass]
public sealed class CounterpartMenuTests
{
    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);

    private static CatalogItem PowerToys(params TargetOs[] os) =>
        new(new SpecItem("Microsoft.PowerToys", ItemKind.Package) { Backend = PackageBackend.Winget, Os = os }, new NativeEntry("Microsoft.PowerToys") { Subtype = "WinGetPackage" })
        {
            InSpec = os.Length > 0,
        };

    private sealed record Rig(ShellViewModel Shell, StatusRig.Rig Status, List<ForeignPackage> Found, List<(string Id, bool Mark)> Marked)
    {
        public async Task Press(params KeyPress[] keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }
    }

    private static CatalogItem Firefox(params TargetOs[] os) =>
        new(new SpecItem("Mozilla.Firefox", ItemKind.Package) { Backend = PackageBackend.Winget, Os = os }, new NativeEntry("Mozilla.Firefox") { Subtype = "WinGetPackage" })
        {
            InSpec = os.Length > 0,
        };

    private static async Task<Rig> Build(CatalogItem item, bool hooks = true, params CatalogItem[] more)
    {
        var status = StatusRig.Build(items: [item, StatusRig.Git, .. more]);
        await status.Status.CheckAsync();
        var shell = new ShellViewModel(status.Status, () => { });
        List<ForeignPackage> found = [];
        List<(string, bool)> marked = [];
        if (hooks)
        {
            shell.FindCounterpart = found.Add;
            shell.MarkNoCounterpart = (f, mark) =>
            {
                marked.Add((f.Item.Id, mark));
                return Task.CompletedTask;
            };
        }

        status.Status.Select(status.Status.Find(item.Id)!);
        return new Rig(shell, status, found, marked);
    }

    [TestMethod]
    public async Task Enter_on_a_winget_package_on_a_mac_offers_finding_its_macos_package_and_marking_it_as_having_none()
    {
        var rig = await Build(PowerToys());

        await rig.Press(Enter);

        rig.Shell.Menu!.Actions.Select(a => (a.Key, a.Label)).Should().StartWith([("e", "Find its macOS package…"), ("n", "No macOS version…")]);
        await rig.Press(KeyPress.Of('e'));

        rig.Found.Single().Package.Should().Be(new PackageRef(PackageSourceKind.Winget, "Microsoft.PowerToys") { Channel = "winget" });
        rig.Found.Single().Where.File.Should().Be("configuration.dsc.yaml");
    }

    [TestMethod]
    public async Task N_asks_first_says_what_changes_and_marks_only_on_a_yes()
    {
        var rig = await Build(PowerToys());

        await rig.Press(Enter, KeyPress.Of('n'));

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        rig.Shell.Question!.Title.Should().Be("Mark Microsoft.PowerToys as having no macOS version?");
        rig.Shell.Question.What.Should().Be("HermitCrab stops looking for one, here and on every macOS machine.");
        rig.Shell.Question.Footer.Should().Be("Only hermitcrab.yaml changes, uncommitted until you save it.");
        rig.Shell.Question.Details.Should().Equal(
            "It gets os: [windows]. On Windows it's checked and installed as before.",
            "n in this menu looks again; e still finds a macOS package by hand.");
        rig.Marked.Should().BeEmpty("nothing happens before the answer");

        await rig.Press(Enter);
        rig.Marked.Should().BeEmpty("↵ answers no");

        await rig.Press(Enter, KeyPress.Of('n'), KeyPress.Of('y'));
        rig.Marked.Should().Equal(("Microsoft.PowerToys", true));
    }

    [TestMethod]
    public async Task Once_marked_n_looks_again_and_e_still_finds_one_by_hand()
    {
        var rig = await Build(PowerToys(TargetOs.Windows));

        await rig.Press(Enter);

        rig.Shell.Menu!.Actions.Select(a => (a.Key, a.Label)).Should().StartWith([("e", "Find its macOS package…"), ("n", "Look for a macOS version again")]);
        await rig.Press(KeyPress.Of('n'));
        rig.Marked.Should().Equal(("Microsoft.PowerToys", false));
    }

    [TestMethod]
    public async Task E_finds_them_all_from_the_menu_and_the_status_screen_counting_only_the_unmarked()
    {
        var rig = await Build(PowerToys(), true, Firefox());
        var opened = 0;
        rig.Shell.FindAllCounterparts = () => opened++;

        await rig.Press(Enter);

        rig.Shell.Menu!.Actions.Select(a => (a.Key, a.Label)).Should().Contain(("E", "Find macOS packages for all 2…"));
        await rig.Press(KeyPress.Of('E'));
        opened.Should().Be(1);
        await rig.Press(KeyPress.Of('E'));
        opened.Should().Be(2, "E on the status screen too");

        // With one left, e does it: the menu doesn't offer all of one. The status screen's E still finds it.
        var one = await Build(PowerToys(), true, Firefox(TargetOs.Windows));
        one.Shell.FindAllCounterparts = () => opened++;
        one.Shell.CounterpartsToFind.Should().Be(1);
        await one.Press(Enter);
        one.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain("E");

        // Once the host has read what's left (the repo lists both counterparts already), neither offers it.
        var done = await Build(PowerToys(), true, Firefox());
        done.Shell.FindAllCounterparts = () => opened++;
        done.Shell.CounterpartsLeft = 0;
        await done.Press(Enter);
        done.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain("E");
        await done.Press(KeyPress.Named(KeyName.Escape), KeyPress.Of('E'));
        opened.Should().Be(2, "E on the status screen does nothing with none left");
    }

    [TestMethod]
    public async Task This_oses_own_package_has_neither_and_neither_does_a_host_without_the_hooks()
    {
        var own = await Build(StatusRig.Ghostty);
        await own.Press(Enter);
        own.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain(["e", "n", "E"]);

        var bare = await Build(PowerToys(), hooks: false);
        await bare.Press(Enter);
        bare.Shell.Menu!.Actions.Select(a => a.Key).Should().NotContain(["e", "n"]);
    }

    [TestMethod]
    public async Task The_detail_panes_fix_line_points_at_e_and_for_a_marked_one_says_only_that_its_marked()
    {
        var rig = await Build(PowerToys());
        rig.Status.Status.Detail.Plan.Single(p => p.Key == "fix").Value
            .Should().Be("nothing to do here: WinGet packages are checked on Windows; this machine runs macOS · ↵ e finds its macOS package");

        var marked = await Build(PowerToys(TargetOs.Windows));
        marked.Status.Status.Detail.Plan.Single(p => p.Key == "fix").Value
            .Should().Be("nothing to do here: marked as having no macOS version, so it isn't looked for · ↵ n looks again");
    }
}
