using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class FolderBackendTests
{
    private static SpecItem Folder(string folder, string path, string? id = null) =>
        new(id ?? folder, ItemKind.Folder) { Folder = folder, Path = path, Os = [TargetOs.Windows] };

    private static FakeTransport Windows(string answer)
    {
        var transport = new FakeTransport().Expect(c => c.Executable == "pwsh", Results.Ok(answer));
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        return transport;
    }

    // What the check script prints on a machine whose Documents and Downloads are on C:\Data.
    private const string Moved = """
        desktop=C:\Users\tester\Desktop
        documents=C:\Data\Documents
        downloads=c:\data\downloads\
        music=
        pictures=C:\Users\tester\OneDrive\Pictures
        videos=C:\Users\tester\Videos
        LOCALAPPDATA=C:\Users\tester\AppData\Local

        """;

    [TestMethod]
    public async Task Each_known_folder_is_compared_with_where_windows_records_it()
    {
        var transport = Windows(Moved.Replace("\n", "\r\n", StringComparison.Ordinal));

        var results = ById(await new FolderBackend().CheckAsync(
            [Item(Folder("documents", @"C:\Data\Documents")), Item(Folder("downloads", "C:/Data/Downloads")),
             Item(Folder("pictures", @"C:\Data\Pictures")), Item(Folder("music", @"C:\Data\Music"))],
            Context(transport)));

        results["documents"].Should().Be((ItemState.Ok, @"Documents is C:\Data\Documents."));
        results["downloads"].Should().Be((ItemState.Ok, "Downloads is C:/Data/Downloads."), "case, slashes and a trailing separator don't matter");
        results["pictures"].Should().Be((ItemState.Drifted, @"Pictures is C:\Users\tester\OneDrive\Pictures, not C:\Data\Pictures."));
        results["music"].Should().Be((ItemState.Drifted, @"Windows has no record of where Music is; the spec puts it at C:\Data\Music."));

        var call = transport.Calls.Should().ContainSingle("every folder is read in one PowerShell run").Which;
        call.Arguments[^1].Should().Be(WindowsFolders.CheckScript());
        call.Timeout.Should().Be(FolderBackend.CheckTimeout);
    }

    [TestMethod]
    public void The_check_reads_each_folders_registry_value_expanded()
    {
        var script = WindowsFolders.CheckScript();

        script.Should().StartWith(@"$k = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders'");
        script.Should().Contain("'documents=' + $(if ($k) { [Environment]::ExpandEnvironmentVariables([string]$k.'Personal') })")
            .And.Contain("'downloads=' + $(if ($k) { [Environment]::ExpandEnvironmentVariables([string]$k.'{374DE290-123F-4565-9164-39C4925E467B}') })")
            .And.EndWith("'LOCALAPPDATA=' + $env:LOCALAPPDATA");
    }

    [TestMethod]
    public async Task Without_powershell_7_the_check_runs_in_windows_powershell_and_a_failure_fails_every_folder()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Executable == "pwsh", Results.NotStarted())
            .Expect(c => c.Executable == "powershell.exe", Results.Ok(Moved));
        transport.Target = transport.Target with { Os = TargetOs.Windows };

        var result = (await new FolderBackend().CheckAsync([Item(Folder("documents", @"C:\Data\Documents"))], Context(transport))).Single();
        result.State.Should().Be(ItemState.Ok);
        transport.Calls.Select(c => c.Executable).Should().Equal("pwsh", "powershell.exe");

        var failing = new FakeTransport().Expect(c => c.Executable == "pwsh", Results.TimedOut());
        failing.Target = failing.Target with { Os = TargetOs.Windows };
        var failed = await new FolderBackend().CheckAsync([Item(Folder("documents", "D:\\")), Item(Folder("dropbox", "D:\\Dropbox"))], Context(failing));
        failed.Should().AllSatisfy(r => r.State.Should().Be(ItemState.CheckFailed));
        failed[0].Summary.Should().Be("Couldn't read where Windows' folders are: PowerShell didn't answer in time and was stopped.");
    }

    [TestMethod]
    public async Task Dropbox_is_checked_against_the_folder_its_info_json_names_for_either_account()
    {
        const string Info = @"C:\Users\tester\AppData\Local\Dropbox\info.json";
        var transport = Windows(Moved).WithFile(Info, """
            {"personal": {"path": "C:\\Data\\Dropbox", "host": 1, "is_team": false},
             "business": {"path": "C:\\Data\\Dropbox (Work)", "host": 2, "is_team": true}}
            """);

        var results = ById(await new FolderBackend().CheckAsync(
            [Item(Folder("dropbox", @"C:\Data\Dropbox")), Item(Folder("dropbox", @"C:\Data\Dropbox (Work)\", "work")), Item(Folder("dropbox", @"D:\Dropbox", "elsewhere"))],
            Context(transport)));

        results["dropbox"].Should().Be((ItemState.Ok, @"Dropbox's folder is C:\Data\Dropbox."));
        results["work"].State.Should().Be(ItemState.Ok);
        results["elsewhere"].Should().Be((ItemState.Drifted, @"Dropbox's folder is C:\Data\Dropbox and C:\Data\Dropbox (Work), not D:\Dropbox."));
    }

    [TestMethod]
    public async Task Dropbox_not_signed_in_is_missing_and_an_unreadable_info_json_is_a_failed_check()
    {
        var missing = (await new FolderBackend().CheckAsync([Item(Folder("dropbox", @"C:\Data\Dropbox"))], Context(Windows(Moved)))).Single();
        missing.State.Should().Be(ItemState.Missing);
        missing.Summary.Should().Be(@"Dropbox isn't signed in here: there's no C:\Users\tester\AppData\Local\Dropbox\info.json.");

        var broken = Windows(Moved).WithFile(@"C:\Users\tester\AppData\Local\Dropbox\info.json", "{not json");
        var failed = (await new FolderBackend().CheckAsync([Item(Folder("dropbox", @"C:\Data\Dropbox"))], Context(broken))).Single();
        failed.State.Should().Be(ItemState.CheckFailed);
        failed.Summary.Should().StartWith(@"Couldn't read C:\Users\tester\AppData\Local\Dropbox\info.json:");
    }

    [TestMethod]
    public async Task The_checker_sends_folders_here_and_reports_them_cant_check_on_a_mac()
    {
        var transport = new FakeTransport();
        var items = BuildCatalog("items:\n  - id: documents\n    kind: folder\n    folder: documents\n    path: C:\\Data\\Documents\n");

        var result = (await Checker.Default().CheckAllAsync(items, Context(transport))).Single();

        result.State.Should().Be(ItemState.CantCheckHere);
        result.Summary.Should().Be("Only for Windows; this machine runs macOS.");
        transport.Calls.Should().BeEmpty();
    }
}
