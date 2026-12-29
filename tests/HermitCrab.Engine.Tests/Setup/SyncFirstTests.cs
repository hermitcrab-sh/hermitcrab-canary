using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

[TestClass]
public sealed class SyncFirstTests
{
    [TestMethod]
    [DataRow("sync-first: [a]")]
    [DataRow("sync-root: ~/Cloud")]
    [DataRow("sync-root: ~/Cloud, sync-first: []")]
    [DataRow("sync-root: ~/Cloud, sync-first: '*.json'")]
    [DataRow("sync-root: ~/Cloud, sync-first: ['../other']")]
    [DataRow("sync-root: ~/Cloud, sync-first: ['a\\..\\other']")]
    [DataRow("sync-root: ~/Cloud, sync-first: ['C:\\other']")]
    [DataRow("sync-root: ~/Cloud, sync-first: ['/etc']")]
    [DataRow("sync-root: ~/Cloud, sync-first: ['.']")]
    [DataRow("sync-root: ~/Cloud, sync-first: [null]")]
    [DataRow("sync-root: ~/Cloud, sync-first: ['a/*']")]
    [DataRow("sync-root: relative, sync-first: [a]")]
    [DataRow("sync-root: ~/Cloud, sync-first: [a], setup-wait: false")]
    public void Invalid_or_unbounded_selections_are_rejected(string fields) =>
        SpecLoader.Parse($"items: [{{ id: cloud, kind: package, backend: brew, {fields} }}]").Ok.Should().BeFalse();

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Readers_stream_files_and_subtrees_without_emitting_the_contents(bool powershell)
    {
        if (!powershell && OperatingSystem.IsWindows())
        {
            return;
        }

        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var root = temp.CreateSubdirectory("Cloud [account]");
            var docs = root.CreateSubdirectory("Docs");
            var nested = docs.CreateSubdirectory("Nested ' $ [1]");
            var file = Path.Combine(nested.FullName, ".data");
            await File.WriteAllBytesAsync(file, new byte[256 * 1024]);
            root.CreateSubdirectory("Empty");
            var transport = new LocalTransport();
            async Task<CliResult> Read(string relative)
            {
                var request = powershell
                    ? CommandRequest.Of("pwsh", "-NoProfile", "-NonInteractive", "-Command", SyncFirst.Windows)
                    : CommandRequest.Of("/bin/sh", "-c", SyncFirst.Unix);
                var result = await transport.RunAsync(request with
                {
                    WorkingDirectory = temp.FullName,
                    Environment = new Dictionary<string, string>
                    {
                        ["HERMITCRAB_SYNC_ROOT"] = root.FullName,
                        ["HERMITCRAB_SYNC_PATH"] = relative,
                    },
                });
                if (result.Failure == CliFailure.NotStarted)
                {
                    Assert.Inconclusive("The requested shell isn't installed.");
                }

                result.Stdout.Should().BeEmpty();
                return result;
            }

            (await Read("Docs")).ExitCode.Should().Be(0);
            (await Read("Docs/Nested ' $ [1]/.data")).ExitCode.Should().Be(0);
            (await Read("Empty")).ExitCode.Should().Be(3);
            (await Read("Not here")).Ok.Should().BeFalse();
            if (!OperatingSystem.IsWindows())
            {
                var outside = temp.CreateSubdirectory("Other");
                await File.WriteAllTextAsync(Path.Combine(outside.FullName, "file"), "outside");
                Directory.CreateSymbolicLink(Path.Combine(docs.FullName, "link"), outside.FullName);
                (await Read("Docs/link/file")).Ok.Should().BeFalse();
                (await Read("Docs")).Ok.Should().BeFalse();
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task Windows_fallback_preserves_order_and_keeps_names_out_of_the_script()
    {
        var entry = BuildCatalog("""
            items:
              - id: cloud
                kind: package
                backend: winget
                sync-root: 'D:\My Cloud'
                sync-first: ['A\first.json', 'A/first.json', 'B/$data']
            """).Single();
        entry.Item.SetupWait.Should().BeTrue();
        var transport = new FakeTransport().Expect("pwsh", [], Results.NotStarted())
            .Expect("powershell.exe", [], Results.Ok());
        transport.Target = transport.Target with { Os = TargetOs.Windows };
        var package = new ItemResult(entry, ItemState.Ok, "");

        (await SyncFirst.ReadAsync(package, Context(transport), null, null, default)).State.Should().Be(ItemState.Ok);

        var calls = transport.Calls.Where(c => c.Executable == "powershell.exe").ToList();
        calls.Select(c => c.Environment!["HERMITCRAB_SYNC_PATH"]).Should().Equal("A/first.json", "B/$data");
        foreach (var call in calls)
        {
            call.Environment!["HERMITCRAB_SYNC_ROOT"].Should().Be(@"D:\My Cloud");
            call.Arguments.Last().Should().NotContain("first.json").And.NotContain("$data");
            call.Timeout.Should().Be(SyncFirst.Timeout);
        }
    }

    [TestMethod]
    public async Task No_download_during_check_and_timeout_blocks_apply_until_setup_is_resumed()
    {
        var items = BuildCatalog("""
            items:
              - id: cloud
                kind: setting
                stage: 20
                check: signed-in
                sync-root: ~/Cloud
                sync-first: [Settings, Projects]
            """);
        var transport = new FakeTransport();
        var reads = new List<string>();
        var ready = false;
        transport.Expect(c => c.Arguments.Contains("signed-in"), Results.Ok())
            .Expect(c => c.Environment != null && c.Environment.ContainsKey("HERMITCRAB_SYNC_PATH"), c =>
            {
                reads.Add(c.Environment!["HERMITCRAB_SYNC_PATH"]);
                return ready ? Results.Ok() : Results.TimedOut();
            }).Expect(c => c.Arguments.Contains("apply"), Results.Ok());
        var workspace = new Workspace(Context(transport), items, []);
        var plan = await MachineSetup.PlanAsync(workspace);
        reads.Should().BeEmpty();

        var stopped = await MachineSetup.ApplyAsync(workspace, plan, false);
        stopped.PausedFor!.Summary.Should().Contain("Settings").And.Contain("Timed out");
        stopped.Ok.Should().BeFalse();
        reads.Should().Equal("Settings");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("apply"));

        ready = true;
        var resumed = await MachineSetup.ApplyAsync(workspace, await MachineSetup.PlanAsync(workspace), false);
        resumed.Ok.Should().BeTrue();
        reads.Should().Equal("Settings", "Settings", "Projects");
        transport.Calls.Should().ContainSingle(c => c.Arguments.Contains("apply"));
    }
}
