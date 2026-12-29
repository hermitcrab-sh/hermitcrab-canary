using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>
/// Uninstalling, and undoing a setting, are only ever a person's choice for one item in the TUI. None of the automatic
/// paths (fix, the whole apply, setting up, saving, taking an item out of the spec) runs an uninstall, for an item that's
/// installed but no longer in the spec or one that's drifted, or an undo, for a drifted setting from the library with a
/// value saved: every command they start is recorded, none of them says <c>uninstall</c> or is one of the undo's, and the
/// saved value is still there.
/// </summary>
[TestClass]
public sealed class NeverUninstallsTests
{
    private const string PackagesScript = ".chezmoiscripts/run_onchange_before_install-packages.sh";

    // Installed, and only the Brewfile still lists it: taken out of hermitcrab.yaml.
    private static readonly CatalogItem Ripgrep = new(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ripgrep") { Subtype = "brew" });

    private static readonly CatalogItem Ghostty = Item(new SpecItem("ghostty", ItemKind.Package) { Backend = PackageBackend.Brew }, new NativeEntry("ghostty") { Subtype = "cask" });

    private static readonly CatalogItem Node = Item(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "22" });

    private const string DesktopScript = ".chezmoiscripts/run_onchange_desktop-createdesktop.sh.tmpl";

    // A setting from the library, drifted since it was set, with the value from before HermitCrab set it saved.
    private static readonly Tweak DesktopTweak = TweakCatalog.For(TargetOs.MacOS).Single(t => t.Id == "desktop-createdesktop");

    private static readonly CatalogItem Desktop = Item(new SpecItem("desktop-createdesktop", ItemKind.Setting) { Check = DesktopTweak.Check, Tweak = DesktopTweak.Id, Apply = DesktopScript });

    private const string Saved = "/Users/tester/Library/Application Support/HermitCrab/undo/com.apple.finder.CreateDesktop";

    /// <summary>ripgrep is installed but out of the spec, ghostty is drifted, and node is drifted by Homebrew's copy.</summary>
    private static IReadOnlyList<ItemResult> Checked() =>
    [
        new ItemResult(Ripgrep, ItemState.Ok, "Installed.") { Version = new PackageVersion("14.1.1", null, false) },
        new ItemResult(Ghostty, ItemState.Drifted, "Not as the Brewfile says."),
        new ItemResult(Node, ItemState.Drifted, "Also installed by Homebrew.")
        {
            Toolchain = new ToolchainFindings(ItemState.Ok, [new OtherInstall("Homebrew", "node 26.1.0", "brew uninstall node")]),
        },
        new ItemResult(Desktop, ItemState.Drifted, "Not set."),
    ];

    /// <summary>A machine that says yes to everything, records every command, and remembers a tool that has since left the
    /// spec altogether.</summary>
    private static FakeTransport Machine(bool changed = false) => new FakeTransport()
        .Expect(c => changed && c.Executable == "git" && c.Arguments.Contains("status"), Results.Ok(" M hermitcrab.yaml\n"))
        .Expect(c => c.Arguments.Contains("managed"), Results.Ok(PackagesScript + "\n" + DesktopScript + "\n"))
        .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": {}, "scriptState": {} }"""))
        .Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"))
        .Expect(_ => true, Results.Ok())
        .WithFile("/repo/" + PackagesScript, "brew bundle\n")
        .WithFile("/repo/" + DesktopScript, DesktopTweak.Set + "\n")
        .WithFile("/repo/hermitcrab.yaml", "items:\n  - id: desktop-createdesktop\n    kind: setting\n    check: \"x\"\n")
        .WithFile(Saved, "boolean\n1\n");

    private static FleetState Remembered(FakeTransport transport) =>
        new FleetState(transport.Target.Hostname).WithResults(
            [new ItemResult(new CatalogItem(new SpecItem("fd", ItemKind.Package) { Backend = PackageBackend.Brew }, null), ItemState.Ok, "")],
            DateTimeOffset.UtcNow);

    private static void NothingUninstalled(FakeTransport transport)
    {
        // Each path must get as far as chezmoi apply, where an uninstall would have run if it ever did: a path that
        // stopped at planning would pass for the wrong reason.
        transport.Calls.Should().Contain(c => c.Arguments.Contains("apply") && !c.Arguments.Contains("--dry-run"), "the path under test got as far as applying");
        transport.Calls.Should().NotContain(c => Mentions(c, "uninstall"), "only a person uninstalls, one item at a time");
        NothingUndone(transport);
    }

    private static void NothingUndone(FakeTransport transport)
    {
        var undo = SettingUndo.PlanAsync(transport, transport.Target, Desktop).GetAwaiter().GetResult()!;
        undo.Commands.Should().NotBeEmpty("the setting has an undo to not run");
        transport.Calls.Should().NotContain(c => undo.Shown.Any(u => c.Executable == u.Program && c.Arguments.SequenceEqual(u.Arguments)),
            "only a person undoes a setting, one at a time");
        transport.Calls.Should().NotContain(c => c.Executable == "defaults" || c.Executable == "killall", "nothing automatic touches a setting except through its script");
        transport.Files.Should().ContainKey(Saved, "the value from before HermitCrab is kept until a person undoes it");
    }

    private static bool Mentions(CommandRequest c, string word) =>
        c.Executable.Contains(word, StringComparison.OrdinalIgnoreCase) || c.Arguments.Any(a => a.Contains(word, StringComparison.OrdinalIgnoreCase));

    private sealed class Answering(IReadOnlyList<ItemResult> results) : IBackend
    {
        public string Name => "scripted";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => results.First(r => r.Id == i.Id))]);
    }

    private static Workspace Workspace(FakeTransport transport) =>
        new(Context(transport, Remembered(transport)), [Ripgrep, Ghostty, Node, Desktop], [], checker: new Checker([new Answering(Checked())]));

    [TestMethod]
    public async Task A_fix_plans_and_applies_no_uninstall()
    {
        var transport = Machine();
        var context = Context(transport, Remembered(transport));

        var plan = await new Fixer().PlanAsync(Checked(), context);
        await new Fixer().ApplyAsync(plan, context);

        plan.Actions.SelectMany(a => a.Items).Should().NotContain(Ripgrep, "an installed item is left as it is");
        plan.Refused.Should().Contain(r => r.Id == "node", "another install is a person's to remove");
        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task Applying_everything_runs_no_uninstall()
    {
        var transport = Machine();
        var context = Context(transport, Remembered(transport));

        var plan = await new Fixer { WithTerminal = true }.PlanAsync(Checked(), context);
        await new Fixer { WithTerminal = true }.ApplyAllAsync(plan, context, terminal: true, overwrite: true);

        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task Setting_up_the_machine_runs_no_uninstall()
    {
        var transport = Machine();
        var workspace = Workspace(transport);

        var plan = await MachineSetup.PlanAsync(workspace);
        await MachineSetup.ApplyAsync(workspace, plan, terminal: true, overwrite: true);

        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task Hermitcrab_setup_with_yes_runs_no_uninstall()
    {
        var transport = Machine();

        await new SetupRun(transport, new YesHost()).MachineAsync(Workspace(transport), new SetupOptions(Yes: true, OverwriteLocalChanges: true));

        transport.Calls.Should().Contain(c => c.Interactive && c.Arguments.Contains("apply"), "setup got as far as applying");
        NothingUninstalled(transport);
    }

    [TestMethod]
    public async Task A_fix_reruns_a_drifted_settings_script_and_never_undoes_it()
    {
        var transport = Machine();
        var context = Context(transport, Remembered(transport));

        var plan = await new Fixer().PlanAsync(Checked(), context);
        await new Fixer().ApplyAsync(plan, context);

        plan.Actions.Should().Contain(a => a.Items.Contains(Desktop), "a fix puts the setting back the way the spec says");
        NothingUndone(transport);
    }

    [TestMethod]
    public async Task Saving_the_spec_and_taking_the_setting_out_of_it_run_no_undo()
    {
        var transport = Machine(changed: true);
        var actions = new RepoActions(Workspace(transport));

        (await actions.RemoveAsync(Desktop)).Problem.Should().BeNull("the setting really left the spec");
        await actions.CommitAsync("Take the desktop setting out");
        await actions.PushAsync(null);

        transport.Calls.Should().Contain(c => c.Executable == "git" && c.Arguments.Contains("commit"), "saving got as far as committing");
        NothingUndone(transport);
    }

    private sealed class YesHost : ISetupHost
    {
        public void Say(string text)
        {
        }

        public bool Confirm(string question) => true;

        public string? Choose(string question, IReadOnlyList<string> choices) => choices.FirstOrDefault();

        public string? Path { get; set; } = "/usr/bin:/bin";

        public bool HasTerminal => true;
    }
}
