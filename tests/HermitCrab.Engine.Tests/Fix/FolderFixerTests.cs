using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Fix;

/// <summary>Fixing a <c>folder</c> item: Windows' folders through the one folders script, Dropbox's by a person.</summary>
[TestClass]
public sealed class FolderFixerTests
{
    private static readonly string Written = Repo + @"\.chezmoiscripts\run_onchange_after_windows-folders.ps1.tmpl";

    private static bool Chezmoi(CommandRequest c, params string[] verb) =>
        c.Arguments.Count >= 3 + verb.Length && c.Arguments.Skip(3).Take(verb.Length).SequenceEqual(verb);

    private static FakeTransport Windows(string managed, string state = """{"entryState": {}, "scriptState": {}}""")
    {
        var transport = new FakeTransport()
            .Expect(c => Chezmoi(c, "managed"), Results.Ok(managed))
            .Expect(c => Chezmoi(c, "state", "dump"), Results.Ok(state));
        transport.Target = transport.Target with { Os = TargetOs.Windows, HomeDirectory = @"C:\Users\tester" };
        return transport;
    }

    private static ItemResult Drifted(string folder, string path) =>
        new(Item(new SpecItem(folder, ItemKind.Folder) { Folder = folder, Path = path, Os = [TargetOs.Windows] }), ItemState.Drifted, "");

    [TestMethod]
    public async Task A_repo_without_the_folders_script_gets_it_written_then_run_for_every_folder()
    {
        var transport = Windows(".chezmoiscripts/run_onchange_install-packages.ps1\n")
            .Expect(c => Chezmoi(c, "apply"), Results.Ok("Documents is now C:\\Data\\Documents\n"));
        var fixer = new Fixer();

        var plan = await fixer.PlanAsync([Drifted("documents", @"C:\Data\Documents"), Drifted("downloads", @"C:\Data\Downloads")], Context(transport));

        plan.Refused.Should().BeEmpty();
        var action = plan.Actions.Should().ContainSingle("one script moves every folder").Which;
        action.Description.Should().Be(
            @"Add .chezmoiscripts/run_onchange_after_windows-folders.ps1.tmpl to the repo (uncommitted) and run it: it moves Documents to C:\Data\Documents, Downloads to C:\Data\Downloads. "
            + "Files in the old folders stay where they are; sign out and back in afterwards.");
        action.Target.Should().Be(@"C:\Users\tester\.chezmoiscripts\windows-folders.ps1");
        action.ClearState.Should().BeEmpty("a script chezmoi has never seen has nothing to clear");
        action.Items.Select(i => i.Id).Should().Equal("documents", "downloads");
        action.Writes.Should().Equal([(Written, WindowsFolders.Script())]);
        transport.Files.Should().BeEmpty("planning writes nothing");
        Fixer.Commands(action, Context(transport)).Should().BeEmpty("without the script it writes first, a typed chezmoi apply would do nothing");

        var outcome = await fixer.ApplyAsync(plan, Context(transport));

        outcome.Ok.Should().BeTrue();
        transport.Files[Written].Should().Be(WindowsFolders.Script());
        transport.Calls.Single(c => Chezmoi(c, "apply")).Arguments.Skip(3).Should().Equal("apply", "--force", @"C:\Users\tester\.chezmoiscripts\windows-folders.ps1");
    }

    [TestMethod]
    public async Task A_repo_with_the_script_reruns_it_after_clearing_its_state()
    {
        var transport = Windows(
            $"{WindowsFolders.SourcePath}\n",
            """{"entryState": {"C:/Users/tester/.chezmoiscripts/windows-folders.ps1": {"contentsSHA256": "x"}}, "scriptState": {}}""");

        var plan = await new Fixer().PlanAsync([Drifted("pictures", @"D:\Pictures")], Context(transport));

        var action = plan.Actions.Should().ContainSingle().Which;
        action.Description.Should().Be(@"Re-run .chezmoiscripts/run_onchange_after_windows-folders.ps1.tmpl, which moves Pictures to D:\Pictures. "
            + "Files in the old folders stay where they are; sign out and back in afterwards.");
        action.ClearState.Should().Equal(("entryState", "C:/Users/tester/.chezmoiscripts/windows-folders.ps1"));
        action.Writes.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_folders_script_in_the_repo_that_chezmoi_doesnt_run_is_never_written_over()
    {
        var transport = Windows(".chezmoiscripts/run_onchange_install-packages.ps1\n").WithFile(Written, "# the person's own\n");

        var plan = await new Fixer().PlanAsync([Drifted("documents", @"C:\Data\Documents")], Context(transport));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Single().Summary.Should().Be(
            "Can't fix: .chezmoiscripts/run_onchange_after_windows-folders.ps1.tmpl is in the repo, but chezmoi doesn't run it; is it in .chezmoiignore? HermitCrab doesn't write over it.");
        transport.Files[Written].Should().Be("# the person's own\n");
    }

    [TestMethod]
    public async Task Dropbox_is_refused_with_the_steps_since_only_dropbox_moves_its_folder()
    {
        var transport = Windows("");

        var plan = await new Fixer().PlanAsync([Drifted("dropbox", @"C:\Data\Dropbox")], Context(transport));

        plan.Actions.Should().BeEmpty();
        plan.Refused.Single().Summary.Should().Be(
            @"Can't fix: Only Dropbox moves its folder. In Dropbox, open Settings › Sync › Dropbox folder location › Move, and choose C:\Data: "
            + @"Dropbox puts its folder inside it, as C:\Data\Dropbox. If Dropbox isn't signed in here yet, sign in first.");
        transport.Calls.Should().BeEmpty("nothing about Dropbox needs chezmoi");
        Fixer.DropboxSteps(@"D:\Dropbox\").Should().Contain(@"choose D:\: Dropbox puts its folder inside it, as D:\Dropbox.");
    }

    [TestMethod]
    public async Task Applying_everything_with_the_terminal_writes_the_script_first_too()
    {
        var transport = Windows("").Expect(c => c.Interactive, Results.Ok());
        var fixer = new Fixer { WithTerminal = true };
        var plan = await fixer.PlanAsync([Drifted("documents", @"C:\Data\Documents")], Context(transport));

        var outcome = await fixer.ApplyAllAsync(plan, Context(transport), terminal: true);

        outcome.Ok.Should().BeTrue();
        transport.Files.Should().ContainKey(Written);
    }
}
