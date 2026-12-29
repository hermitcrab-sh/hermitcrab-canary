using HermitCrab.Tui.Views.Pty;
using Avalonia.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The yes-or-no before an uninstall or an undo, as Consolonia draws it at 80 columns and below 60: a short fixed shape
/// that reads at a glance. Each writes what it drew to <c>HERMITCRAB_CAPTURE_DIR</c> when that's set, for a person to read.
/// </summary>
[TestClass]
public sealed class QuestionViewTests
{
    private static readonly CatalogItem Node = StatusRig.Catalog(new SpecItem("node-22", ItemKind.Toolchain)
    {
        Runtime = "node",
        Via = ToolchainInstaller.Fnm,
        Version = "22",
    });

    private static readonly Tweak DesktopTweak = TweakCatalog.For(TargetOs.MacOS).Single(t => t.Id == "desktop-createdesktop");

    private static readonly CatalogItem Desktop = StatusRig.Catalog(new SpecItem("desktop-createdesktop", ItemKind.Setting)
    {
        Check = DesktopTweak.Check,
        Tweak = DesktopTweak.Id,
        Apply = ".chezmoiscripts/run_onchange_desktop-createdesktop.sh.tmpl",
    });

    private static void Capture(Screen screen, string name)
    {
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, name + ".txt"), screen.Dump() + "\n");
        }
    }

    // git installed by Homebrew; Node 22 by fnm, with Homebrew's node beside it; a Finder setting from the library, with
    // the value from before HermitCrab set it saved.
    private static async Task<ShellViewModel> Build()
    {
        var rig = StatusRig.Build(items: [StatusRig.Git, Node, Desktop]);
        rig.Backend.Versions["git"] = new PackageVersion("2.47.0", null, false);
        rig.Backend.Answers["node-22"] = (ItemState.Drifted, "Also installed by Homebrew.", null);
        rig.Backend.Toolchains["node-22"] = new ToolchainFindings(ItemState.Ok,
            [new OtherInstall("Homebrew", "node 26.1.0 (/opt/homebrew/Cellar/node/26.1.0/bin/node)", "brew uninstall node")]);
        rig.Transport.Expect(c => c.Arguments.Contains("managed"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("{}"));
        rig.Transport.WithFile("/Users/tester/Library/Application Support/HermitCrab/undo/com.apple.finder.CreateDesktop", "boolean\n1\n");
        await rig.Status.CheckAsync();
        return new ShellViewModel(rig.Status, () => { })
        {
            RemoveItem = _ => Task.CompletedTask,
            Uninstall = _ => { },
            PlanUndo = item => SettingUndo.PlanAsync(rig.Transport, rig.Transport.Target, item),
            Undo = _ => { },
        };
    }

    // Where the window runs an uninstall or undo: the pane, unless HERMITCRAB_NO_PANE=1 turns it off in this process.
    private static string AskFooter => TerminalRoute.PaneTurnedOff ? "Runs in the terminal; it may ask for a password." : "Runs in a pane here; it may ask for a password.";

    private static string UndoFooter => TerminalRoute.PaneTurnedOff ? "Runs in the terminal, then comes back here." : "Runs in a pane here; it may ask for a password.";

    private static async Task<Screen> Ask(ShellViewModel shell, XamlHost.OpenWindow window, string id, string title)
    {
        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find(id)!));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => shell.Overlay == Overlay.Menu, "the menu");
        await XamlHost.Ui(() => window.Console.Press(Key.U, 'u'));
        return await window.WaitFor(title);
    }

    // The short shape, drawn whole: the box no wider than its content needs (and never past 76), each line found intact
    // on a row of its own (so nothing wrapped), the commands as given or with their middle cut out, the answers, and none
    // of the details until i.
    private static void ShortShape(Screen screen, int columns, string title, string what, string footer, params string[] commands)
    {
        var (x, top) = screen.Find($"┌─ {title} ─")!.Value;
        var right = screen.FindIn(top, "┐", x)!.Value;
        (right - x + 1).Should().BeLessThanOrEqualTo(Math.Min(76, columns - 4), "the box is sized to its content, never across the screen");
        var bottom = Enumerable.Range(top + 1, screen.Height - top - 1).First(y => screen.FindIn(y, "└", x) == x);

        screen.Find(what)!.Value.Y.Should().Be(top + 1);
        var rows = new List<int>();
        foreach (var command in commands)
        {
            rows.Add(screen.Find(command)!.Value.Y);
        }

        rows.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems("each command has a line of its own");
        screen.Find(footer).Should().NotBeNull();
        screen.Find("n no (default)")!.Value.Y.Should().Be(bottom - 1);
        screen.Find("i more").Should().NotBeNull();
        screen.Find("Runs exactly:").Should().BeNull("the details are behind i");
        // The what, a blank, the commands, a blank, the footer, the answers: nothing else, so nothing wrapped.
        (bottom - top - 1).Should().Be(1 + 1 + commands.Length + 2 + 1);
    }

    [TestMethod]
    [DataRow((ushort)80, (ushort)30, "80")]
    [DataRow((ushort)56, (ushort)24, "56")]
    public async Task The_uninstall_and_undo_questions_are_a_short_shape_with_the_details_behind_i(ushort columns, ushort rows, string name)
    {
        var shell = await Build();
        await using var window = await XamlHost.Open(shell, columns, rows);
        await window.WaitFor("Drifted (1)");
        var wide = columns >= 80;

        var screen = await Ask(shell, window, "node-22", "Uninstall node-22?");
        ShortShape(screen, columns, "Uninstall node-22?", "Node.js 22, installed by fnm", AskFooter, "fnm uninstall 22");
        screen.Find("Homebrew's node").Should().BeNull("the other install is a detail");
        Capture(screen, $"question-uninstall-node-{name}");

        await XamlHost.Ui(() => window.Console.Press(Key.I, 'i'));
        screen = await window.WaitFor("Runs exactly:");
        screen.Find("i less").Should().NotBeNull();
        screen.Find("brew uninstall node").Should().NotBeNull("how to remove the other install is one key away");
        shell.Overlay.Should().Be(Overlay.Question, "i answers nothing");
        Capture(screen, $"question-uninstall-node-{name}-more");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "esc");

        screen = await Ask(shell, window, "git", "Uninstall git?");
        ShortShape(screen, columns, "Uninstall git?", "Homebrew formula git 2.47.0", AskFooter, "brew uninstall git");
        Capture(screen, $"question-uninstall-git-{name}");
        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.Overlay == Overlay.None, "esc");

        screen = await Ask(shell, window, "desktop-createdesktop", "Undo desktop-createdesktop?");
        ShortShape(screen, columns, "Undo desktop-createdesktop?", "CreateDesktop back to 1, as before", UndoFooter,
            wide ? "defaults write com.apple.finder CreateDesktop -bool true" : "defaults write com.appl…eateDesktop -bool true", "killall Finder");
        Capture(screen, $"question-undo-desktop-{name}");

        await XamlHost.Ui(() => window.Console.Press(Key.I, 'i'));
        screen = await window.WaitFor("Runs exactly:");
        screen.Find("It's still in the spec").Should().NotBeNull("the details wrap, so look for where the line starts");
        Capture(screen, $"question-undo-desktop-{name}-more");
    }
}
