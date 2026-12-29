using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class SettingAndManualBackendTests
{
    private static readonly SpecItem Caps = new("caps-to-escape", ItemKind.Setting)
    {
        Check = "hidutil property --get UserKeyMapping | grep -q 0x700000029",
    };

    [TestMethod]
    public async Task A_setting_check_runs_through_sh_from_the_repo_and_exit_codes_decide()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments[^1].StartsWith("pass", StringComparison.Ordinal), Results.Ok())
            .Expect(c => c.Arguments[^1].StartsWith("drift", StringComparison.Ordinal), Results.Fail("", exitCode: 1, stdout: "Caps Lock is not mapped\n"))
            .Expect(c => c.Arguments[^1].StartsWith("hang", StringComparison.Ordinal), Results.TimedOut());

        var results = ById(await new SettingBackend().CheckAsync(
            [Item(Caps with { Id = "a", Check = "pass" }), Item(Caps with { Id = "b", Check = "drift" }), Item(Caps with { Id = "c", Check = "hang" })],
            Context(transport)));

        results["a"].Should().Be((ItemState.Ok, "The check passed."));
        results["b"].Should().Be((ItemState.Drifted, "The check exited 1: Caps Lock is not mapped"));
        results["c"].Should().Be((ItemState.CheckFailed, "The check didn't answer in time and was stopped."));

        var call = transport.Calls[0];
        call.Executable.Should().Be("/bin/sh");
        call.Arguments.Should().Equal("-c", "pass");
        call.WorkingDirectory.Should().Be(Repo);
        call.Timeout.Should().Be(SettingBackend.CheckTimeout);
    }

    [TestMethod]
    public async Task On_windows_a_check_runs_in_powershell_7_or_falls_back_to_windows_powershell()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Executable == "pwsh", Results.NotStarted())
            .Expect(c => c.Executable == "powershell.exe", Results.Ok());
        transport.Target = transport.Target with { Os = TargetOs.Windows };

        var result = (await new SettingBackend().CheckAsync([Item(Caps with { Check = "Test-Path HKCU:\\X" })], Context(transport))).Single();

        result.State.Should().Be(ItemState.Ok);
        transport.Calls.Select(c => c.Executable).Should().Equal("pwsh", "powershell.exe");
        transport.Calls[1].Arguments.Should().Equal(
            "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-Command", "Test-Path HKCU:\\X");
        transport.Calls[1].WorkingDirectory.Should().Be(Repo);
    }

    [TestMethod]
    public async Task A_real_shell_answers_pass_and_drift()
    {
        // The one setting test that runs a real process, on whichever OS runs the suite (pwsh on Windows).
        var local = new LocalTransport();
        var target = await local.DescribeAsync();
        var context = new CheckContext(local, target, Path.GetTempPath(), new FleetState("local"));

        var results = ById(await new SettingBackend().CheckAsync(
            [Item(Caps with { Id = "pass", Check = "exit 0" }), Item(Caps with { Id = "drift", Check = "echo 'not set'; exit 3" })],  // quoted: PowerShell prints bare words one per line
            context));

        results["pass"].State.Should().Be(ItemState.Ok);
        results["drift"].Should().Be((ItemState.Drifted, "The check exited 3: not set"));
    }

    [TestMethod]
    public async Task Manual_steps_and_wishes_read_their_ticks_from_the_fleet_file()
    {
        var fleet = FleetFile.Parse("manual:\n  signin: 2026-10-01\n  folder: done\n", "test-mac").State!;
        var items = new[]
        {
            Item(new SpecItem("signin", ItemKind.Manual)),
            Item(new SpecItem("folder", ItemKind.Wish)),
            Item(new SpecItem("backup", ItemKind.Manual)),
            Item(new SpecItem("dock", ItemKind.Wish)),
        };

        var results = ById(await new ManualBackend().CheckAsync(items, Context(new FakeTransport(), fleet)));

        results["signin"].Should().Be((ItemState.Ok, "Done on 2026-10-01."));
        results["folder"].Should().Be((ItemState.Ok, "Done."));
        results["backup"].Should().Be((ItemState.Manual, "Not done on this machine yet."));
        results["dock"].Should().Be((ItemState.Manual, "Not automated yet; tick it once it's done by hand."));
    }

    [TestMethod]
    public void Each_backend_claims_only_its_own_kind()
    {
        var setting = Item(Caps);
        var manual = Item(new SpecItem("m", ItemKind.Manual));
        var brew = Item(new SpecItem("git", ItemKind.Package) { Backend = PackageBackend.Brew });
        var winget = Item(new SpecItem("Git.Git", ItemKind.Package) { Backend = PackageBackend.Winget });
        var dotfile = Item(new SpecItem(".zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" });
        var wish = Item(new SpecItem("w", ItemKind.Wish));
        IBackend[] backends = [new ChezmoiBackend(), new SettingBackend(), new ManualBackend(), new BrewBackend(), new WingetBackend()];

        foreach (var item in new[] { setting, manual, brew, winget, dotfile, wish })
        {
            backends.Count(b => b.Handles(item)).Should().Be(1, $"{item.Id} must have exactly one backend");
        }
    }
}
