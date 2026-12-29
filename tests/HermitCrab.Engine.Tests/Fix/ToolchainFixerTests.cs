using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Tests;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fix;

[TestClass]
public sealed class ToolchainFixerTests
{
    private const string FnmScript = ".chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl";
    private const string NodePkgScript = ".chezmoiscripts/run_onchange_after_install-node-official.sh.tmpl";
    private const string MiseScript = ".chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl";

    private static bool Verb(CommandRequest c, string verb) => c.Arguments.Count > 3 && c.Arguments[3] == verb;

    /// <summary>A repo whose chezmoi lists <paramref name="scripts"/>, each having run once.</summary>
    private static FakeTransport Repo(params string[] scripts)
    {
        var transport = new FakeTransport()
            .Expect(c => Verb(c, "managed"), Results.Ok(string.Join("\n", scripts) + "\n"))
            .Expect(c => Verb(c, "state"), Results.Ok(
                $$"""{ "entryState": { {{string.Join(", ", scripts.Select(s => $"\"/Users/tester/{ChezmoiScript.FromSourcePath(s)!.TargetName}\": {{}}"))}} }, "scriptState": {} }"""));
        foreach (var script in scripts)
        {
            transport.WithFile("/repo/" + script, script == MiseScript ? "mise install\n" : "#!/bin/sh\n");
        }

        return transport;
    }

    private static ItemResult Result(ToolchainInstaller via, string runtime, ItemState state, ItemState installer, PackageBackend? backend = null) =>
        new(Item(new SpecItem(runtime, ItemKind.Toolchain) { Runtime = runtime, Via = via, Version = "24", Backend = backend }), state, "")
        {
            Toolchain = new ToolchainFindings(installer, installer == state ? [] : [new OtherInstall("Homebrew", "node 26.12.1", "brew uninstall node")]),
        };

    [TestMethod]
    public async Task Fnm_has_its_toolchain_fixed_by_re_running_its_fnm_script()
    {
        var plan = await new Fixer().PlanAsync([Result(ToolchainInstaller.Fnm, "node", ItemState.Missing, ItemState.Missing)], Context(Repo(FnmScript)));

        plan.Refused.Should().BeEmpty();
        plan.Actions.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Description = "Re-run " + FnmScript,
            Target = "/Users/tester/.chezmoiscripts/install-node-fnm.sh",
            ClearState = new[] { ("entryState", "/Users/tester/.chezmoiscripts/install-node-fnm.sh") },
        });
    }

    /// <summary>A fix would re-run the installer, which leaves Homebrew's node where it is.</summary>
    [TestMethod]
    public async Task A_toolchain_drifted_only_by_another_install_is_left_for_a_person()
    {
        var plan = await new Fixer().PlanAsync([Result(ToolchainInstaller.Fnm, "node", ItemState.Drifted, ItemState.Ok)], Context(Repo(FnmScript)));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Should().ContainSingle().Which.Summary.Should().Be(
            "Can't fix: Its own installer has it as the spec says; what's drifted is the other installs, and HermitCrab never removes one. The detail says how to remove each.");
    }

    [TestMethod]
    public async Task An_installer_that_needs_a_password_isnt_run_and_the_terminal_command_that_runs_it_is_given()
    {
        var plan = await new Fixer().PlanAsync([Result(ToolchainInstaller.Official, "node", ItemState.Missing, ItemState.Missing)], Context(Repo(NodePkgScript)));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Should().ContainSingle().Which.Summary.Should().Be(
            "Can't fix: nodejs.org's .pkg installer needs an administrator password, which a fix from HermitCrab can't type, so it isn't run from here. " +
            "In a terminal, run: chezmoi --source '/repo' state delete --bucket=entryState --key='/Users/tester/.chezmoiscripts/install-node-official.sh'" +
            " && chezmoi --source '/repo' apply '/Users/tester/.chezmoiscripts/install-node-official.sh'");
    }

    /// <summary>Setting up the machine applies with the terminal handed over, where the installer's sudo can ask.</summary>
    [TestMethod]
    public async Task With_the_terminal_an_installer_that_needs_a_password_is_run()
    {
        var plan = await new Fixer { WithTerminal = true }.PlanAsync(
            [Result(ToolchainInstaller.Official, "node", ItemState.Missing, ItemState.Missing)], Context(Repo(NodePkgScript)));

        plan.Refused.Should().BeEmpty();
        plan.Actions.Should().ContainSingle().Which.ClearState.Should().Equal(("entryState", "/Users/tester/.chezmoiscripts/install-node-official.sh"));
    }

    /// <summary>.NET's default on a Mac is Microsoft's .pkg, which needs a password like the Node and Python ones.</summary>
    [TestMethod]
    public async Task Dotnets_pkg_is_refused_with_its_terminal_command_and_the_per_user_script_runs()
    {
        const string Pkg = ".chezmoiscripts/run_onchange_after_install-dotnet-pkg.sh.tmpl";
        const string User = ".chezmoiscripts/run_onchange_after_install-dotnet-official.sh.tmpl";
        var pkg = Result(ToolchainInstaller.Official, "dotnet", ItemState.Missing, ItemState.Missing);
        var user = pkg with { Item = pkg.Item with { Item = pkg.Item.Item with { Installer = "user" } } };

        var refused = await new Fixer().PlanAsync([pkg], Context(Repo(Pkg, User)));
        refused.Actions.Should().BeEmpty();
        refused.Refused.Single().Summary.Should().StartWith("Can't fix: Microsoft's .pkg installer needs an administrator password")
            .And.EndWith("chezmoi --source '/repo' apply '/Users/tester/.chezmoiscripts/install-dotnet-pkg.sh'");

        (await new Fixer().PlanAsync([user], Context(Repo(Pkg, User)))).Actions.Single().Target
            .Should().Be("/Users/tester/.chezmoiscripts/install-dotnet-official.sh");
    }

    /// <summary>The manager's MSI needs an administrator. A fix doesn't ask for one through UAC, which would leave it
    /// waiting on a prompt: it gives an administrator's commands and the user's own. Once the manager is there, or in
    /// an elevated session, the item waits on nobody and its script runs like any other.</summary>
    [TestMethod]
    public async Task Pythons_script_isnt_run_while_it_waits_on_an_administrator_who_gets_the_commands()
    {
        const string Script = ".chezmoiscripts/run_onchange_after_install-python-manager.ps1.tmpl";
        FakeTransport Windows()
        {
            var transport = Repo(Script);
            transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = "C:\\Users\\tester" };
            return transport;
        }

        var python = Result(ToolchainInstaller.Official, "python", ItemState.Missing, ItemState.Missing);
        var msi = RuntimeCatalog.Scripts["install-python-manager"].Msi!;

        var waiting = await new Fixer().PlanAsync([python with { NeedsPerson = PersonNeeded.Administrator }], Context(Windows()));
        waiting.Actions.Should().BeEmpty();
        waiting.Refused.Single().Summary.Should().Be(
            "Can't fix: the Python install manager comes from an MSI an administrator installs once, and this session isn't elevated, so it isn't run from here. " +
            $"As an administrator, run in PowerShell: {string.Join("; ", msi.AdminCommands)}. " +
            "Then, as you: chezmoi --source '/repo' state delete --bucket=entryState --key='/Users/tester/.chezmoiscripts/install-python-manager.ps1'; " +
            "chezmoi --source '/repo' apply 'C:\\Users\\tester\\.chezmoiscripts\\install-python-manager.ps1'");

        var ready = await new Fixer().PlanAsync([python], Context(Windows()));
        ready.Refused.Should().BeEmpty();
        ready.Actions.Single().Target.Should().Be("C:\\Users\\tester\\.chezmoiscripts\\install-python-manager.ps1");
    }

    [TestMethod]
    public async Task Through_mise_a_toolchain_is_fixed_as_mises_tools_are_by_its_config_and_mise_install()
    {
        var plan = await new Fixer().PlanAsync(
            [Result(ToolchainInstaller.Mise, "node", ItemState.Missing, ItemState.Missing, PackageBackend.Mise)], Context(Repo(MiseScript)));

        plan.Refused.Should().BeEmpty();
        plan.Actions.Select(a => a.Target).Should().Equal(
            "/Users/tester/.config/mise/config.toml",
            "/Users/tester/.chezmoiscripts/install-mise-tools.sh");
    }

    [TestMethod]
    public async Task Without_its_script_in_the_repo_a_toolchain_cant_be_fixed_and_the_missing_file_is_named()
    {
        var plan = await new Fixer().PlanAsync([Result(ToolchainInstaller.Fnm, "node", ItemState.Missing, ItemState.Missing)], Context(Repo(MiseScript)));

        plan.Refused.Should().ContainSingle().Which.Summary.Should().Be(
            "Can't fix: No chezmoi script in the source repo installs it: .chezmoiscripts/run_onchange_after_install-node-fnm.sh.tmpl isn't there. Adding the toolchain from Add packages, toolchains or settings (a) writes it.");
    }
}
