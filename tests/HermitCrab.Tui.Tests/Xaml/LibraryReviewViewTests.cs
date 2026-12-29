using Avalonia.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The review of a newer recipe version, as Consolonia draws it at 80×24: where a person decides whether to run
/// new commands on every machine, so its title, its answers and every change, down to the last, must be on screen or
/// reachable with the keys. Writes what it drew to <c>HERMITCRAB_CAPTURE_DIR</c> when that's set.</summary>
[TestClass]
public sealed class LibraryReviewViewTests
{
    private const string Spec = "items:\n  - id: tailscale-app\n    kind: package\n    backend: brew\n    recipe: tailscale@1\n";
    private const string NewWindowsSteps = "Choose Log in from the Tailscale icon, then ask your admin to approve this PC.";

    private static readonly Recipe V1 = RecipeCatalog.Find(new LibraryRef("tailscale", 1))!;

    // Version 2 changes the check on macOS and Windows, and what to do to finish on Windows.
    private static readonly Recipe V2 = V1 with
    {
        Version = 2,
        Packages = [.. V1.Packages.Select(p => p with
        {
            Check = [.. p.Check.SkipLast(1), p.Os == "macos" ? "echo \"Open Tailscale and sign in.\"" : "Write-Output 'Sign in to Tailscale.'", "exit 1"],
            Instructions = p.Os == "windows" ? NewWindowsSteps : p.Instructions,
        })],
    };

    private static void Capture(Screen screen, string name)
    {
        if (Environment.GetEnvironmentVariable("HERMITCRAB_CAPTURE_DIR") is { Length: > 0 } dir)
        {
            File.WriteAllText(Path.Combine(dir, name + ".txt"), screen.Dump() + "\n");
        }
    }

    // Whether the screen shows the text whole, wrapped over rows or not: the rows' text inside the box and its
    // scrollbar, one after another.
    private static bool Shows(Screen screen, string text) =>
        string.Join(' ', screen.Rows.Select(r => r.Trim(' ', '│', '▴', '▾', '░', '█')).Where(r => r.Length > 0)).Contains(text, StringComparison.Ordinal);

    [TestMethod]
    public async Task At_80_by_24_the_review_shows_its_title_and_answers_and_scrolls_to_the_last_change()
    {
        var items = ItemCatalog.Build(SpecLoader.Parse(Spec).Spec!, [BrewfileParser.Parse("cask \"tailscale-app\"\n", "Brewfile")], null, TargetOs.MacOS).Items;
        var rig = StatusRig.Build(items: items);
        rig.Transport.WithFile("/repo/hermitcrab.yaml", Spec).WithFile("/repo/Brewfile", "cask \"tailscale-app\"\n");
        await rig.Status.CheckAsync();
        var actions = new RepoActions(rig.Workspace) { Library = LibraryLoader.BuiltIn with { Recipes = [.. LibraryLoader.BuiltIn.Recipes, V2] } };
        rig.Status.Detail.NewerFor = actions.Newer;
        var accepted = new List<LibraryRef>();
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            ReviewNewer = item => actions.ReviewNewerAsync(item),
            AcceptNewer = (_, to) =>
            {
                accepted.Add(to);
                return Task.CompletedTask;
            },
        };
        await using var window = await XamlHost.Open(shell, 80, 24);
        await XamlHost.Ui(() => shell.Status.Select(shell.Status.Find("tailscale-app")!));
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("Review tailscale@2…");
        await XamlHost.Ui(() => window.Console.Press(Key.V, 'v'));

        var screen = await window.WaitFor("Move to tailscale@2?");
        Capture(screen, "library-review-80x24");
        screen.Find("y move").Should().NotBeNull(screen.Dump());
        screen.Find("n no (default)").Should().NotBeNull(screen.Dump());
        screen.Find("Moves tailscale-app from version 1 to version 2.").Should().NotBeNull(screen.Dump());
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);
        Shows(screen, NewWindowsSteps).Should().BeFalse("the last change is below the fold at 24 rows");

        // The last change is reached with the keys, the answers staying in view.
        for (var i = 0; i < 6 && !Shows(screen, NewWindowsSteps); i++)
        {
            await XamlHost.Ui(() => window.Console.Press(Key.PageDown));
            screen = await window.WaitFor(_ => true, "a page down drawn");
        }

        Capture(screen, "library-review-80x24-end");
        Shows(screen, NewWindowsSteps).Should().BeTrue(screen.Dump());
        screen.Find("n no (default)").Should().NotBeNull("the answers stay while the changes scroll");
        screen.Rows.Should().OnlyContain(r => r.TrimEnd().Length <= 80);
        accepted.Should().BeEmpty("scrolling answers nothing");

        await XamlHost.Ui(() => window.Console.Press(Key.Y, 'y'));
        await window.WaitFor(_ => accepted.Count == 1, "y accepts");
        accepted.Should().Equal(V2.Ref);
    }
}
