using Avalonia.Input;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

[TestClass]
public sealed class AddItemSettingsViewTests
{
    [TestMethod]
    public async Task Windows_shows_current_default_and_advice_above_the_commands_at_80_columns()
    {
        var rig = StatusRig.Build();
        var target = rig.Transport;
        target.Target = target.Target with { Os = TargetOs.Windows };
        target.Expect("pwsh", [], Results.Ok("windows-task-view-off\r\nwindows-clipboard-sync\r\n"));
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Target = target.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        await XamlHost.Ui(() =>
        {
            form.Browse();
            form.Query = "task view shown";
        });

        var screen = await window.WaitFor("Current Hidden");
        screen.Find("Task View button · Shown").Should().NotBeNull();
        screen.Find("Windows 11 default Shown").Should().NotBeNull();
        screen.Find("Win+Tab").Should().NotBeNull();
        screen.Find("Test-Path").Should().NotBeNull();
        screen.Find("Get-ItemProperty").Should().NotBeNull();

        await XamlHost.Ui(() => { form.Query = "clipboard sync blocked"; });
        screen = await window.WaitFor("Current Not configured");
        screen.Find("Cross-device clipboard sync · Blocked").Should().NotBeNull();
        screen.Find("Windows 11 default Allowed").Should().NotBeNull();
        screen.Find("on this PC.").Should().NotBeNull();
        screen.Find("Administrator approval").Should().NotBeNull();
    }

    /// <summary>Widgets' description says Group Policy can set it when Windows won't let apps, and still fits its two lines.</summary>
    [TestMethod]
    public async Task Widgets_advice_names_group_policy_within_its_two_lines_at_80_columns()
    {
        var rig = StatusRig.Build();
        var target = rig.Transport;
        target.Target = target.Target with { Os = TargetOs.Windows };
        target.Expect("pwsh", [], Results.Ok("windows-widgets\r\n"));
        var workspace = new HermitCrab.Engine.Workspace(rig.Workspace.Context with { Target = target.Target }, [], []);
        var form = new AddItemViewModel(new RepoActions(workspace), _ => { });
        await using var window = await XamlHost.OpenContent(() =>
        {
            var view = new AddItemView();
            view.Show(form);
            return view;
        }, form, 80, 24);

        await XamlHost.Ui(() =>
        {
            form.Browse();
            form.Query = "widgets blocked";
        });

        var screen = await window.WaitFor("Widgets · Blocked");
        await window.WaitFor("Group Policy can.");
        screen.Find("Windows 11 Pro or higher.").Should().NotBeNull();
    }

    [TestMethod]
    public async Task Category_sidebar_and_compact_navigation_keep_the_same_selection_and_checklist()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, items: []);
        rig.Transport.Expect("pwsh", [], Results.Ok("windows-file-extensions-hidden\n"));
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { });
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 132, 36);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Kind = form.Kinds.Single(k => k.Kind == ItemKind.Setting);
        });
        var screen = await window.WaitFor("Browse ");
        var library = screen.Find("Browse ")!.Value;
        await XamlHost.Ui(() => window.Console.Click(library.X, library.Y));
        screen = await window.WaitFor("Input & accessibility");
        screen.Find("Needs attention").Should().NotBeNull();
        screen.Find("Win11Debloat Recommended").Should().NotBeNull();
        var explorer = screen.Find("File Explorer")!.Value;
        await XamlHost.Ui(() => window.Console.Click(explorer.X, explorer.Y));
        await window.WaitFor("Known file extensions");
        form.WindowsPicker!.Section.Should().Be("File Explorer");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await XamlHost.Ui(() => window.Console.Type('/'));
        await window.WaitFor("Tab results");
        await XamlHost.Ui(() => window.Console.Paste("file extensions shown"));
        screen = await window.WaitFor("Known file extensions · Shown");
        var check = screen.Find("[ ]")!.Value;
        await XamlHost.Ui(() => window.Console.Click(check.X + 1, check.Y));
        await window.WaitFor("Review (1)");
        await window.Resize(80, 24);
        screen = await window.WaitFor("Current Hidden");
        screen.Find("Input & accessibility").Should().BeNull();
        screen.Find("File Explorer").Should().NotBeNull();
        screen.Find("[x]").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("Review (0)");
        await XamlHost.Ui(() => window.Console.Press(Key.Left));
        await window.WaitFor("Known file extensions · Hidden");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("↑↓ category");
        await XamlHost.Ui(() => window.Console.Press(Key.Down));
        await window.WaitFor("Privacy & tracking");
        await window.Resize(56, 20);
        screen = await window.WaitFor("No matching settings");
        screen.Find("Privacy & tracking").Should().NotBeNull();
        rig.Transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Preview_customize_and_confirm_by_keyboard_only_writes_reviewed_choices()
    {
        var rig = StatusRig.Build(os: TargetOs.Windows, items: []);
        rig.Transport.Expect("pwsh", [], Results.Ok("windows-widgets\n"));
        string? finished = null;
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), message => finished = message)
        {
            Preset = new WindowsPreset(["windows-widgets-blocked", "windows-task-view-off"], WindowsRecommendations.Notes, WindowsRecommendations.Revision),
        };
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 110, 36);
        await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            form.Browse();
        });
        await window.WaitFor("Win11Debloat Recommended");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("Space select");
        await XamlHost.Ui(() => window.Console.Type('p'));
        var screen = await window.WaitFor("Raphire/Win11Debloat");
        screen.Find("snapshot capture unchanged").Should().NotBeNull();
        screen.Find("one-time restore point").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.WaitFor("Review (2)");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("Review (1)");
        await XamlHost.Ui(() => window.Console.Type('r'));
        screen = await window.WaitFor("Y Save to profile");
        screen.Find("Widgets · Blocked").Should().NotBeNull();
        screen.Find("Administrator approval").Should().NotBeNull();
        await XamlHost.Ui(() => window.Console.Press(Key.Enter));
        await window.Settled();
        rig.Transport.Files.Should().BeEmpty();
        await XamlHost.Ui(() => window.Console.Type('y'));
        await window.Settled();
        finished.Should().Contain("Nothing applied");
        var item = SpecLoader.Parse(rig.Transport.Files.Values.Single()).Spec!.Items.Single();
        item.Tweak.Should().Be("windows-widgets-blocked");
        item.Apply.Should().BeNull();
    }
}
