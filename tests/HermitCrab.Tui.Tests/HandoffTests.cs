using System.Text;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Tui.Host;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// The TUI runs as a child of the host, and a handoff travels from it to the host as a file: every request
/// the TUI can make comes through whole, nothing else is read as one, and the host runs a handoff only once the child has
/// exited cleanly, never an uninstall or undo a person didn't confirm, and starts the child again afterwards.
/// </summary>
[TestClass]
public sealed class HandoffTests
{
    private static readonly UninstallPlan Uninstall = new(
        "ripgrep", "Homebrew formula ripgrep 14.1.1",
        [new UninstallCommand("brew", ["uninstall", "--formula", "ripgrep"])],
        ["It's still in the spec."], ManualSteps: "Remove it by hand.", Link: "https://example.com/rg");

    private static readonly UndoPlan Undo = new(
        "desktop-createdesktop", "Finder shows icons on the desktop again",
        [new UninstallCommand("defaults", ["delete", "com.apple.finder", "CreateDesktop"])],
        ["Saved before HermitCrab set it."], new UninstallCommand("killall", ["Finder"]), "/Users/x/undo/com.apple.finder.CreateDesktop");

    private static readonly EditRequest Edit = new("/repo/hermitcrab.yaml", "hermitcrab.yaml", new EditorChoice("code -w", "$EDITOR"));

    public static IEnumerable<object[]> Requests() =>
    [
        [new HandoffRequest(SetupSource: "/Users/x/.local/share/chezmoi")],
        [new HandoffRequest(Uninstall: Uninstall, ConfirmedByPerson: true)],
        [new HandoffRequest(Undo: Undo, ConfirmedByPerson: true)],
        [new HandoffRequest(Undo: Undo with { Restart = null, SavedFile = null, Commands = [] }, ConfirmedByPerson: true)],
        [new HandoffRequest(Edit: Edit)],
        [new HandoffRequest(MiseInstallSource: "/Users/x/.local/share/chezmoi")],
        [new HandoffRequest(Fix: new HandoffFix("/Users/x/.local/share/chezmoi", ["ripgrep", "fd"]))],
        [new HandoffRequest(OnePasswordSetup: true)],
        [new HandoffRequest(OnePasswordSetup: true, ResumeInitSource: "/repo", ResumeProfile: "work")],
        [new HandoffRequest(GitHubSignIn: true)],
        [new HandoffRequest(GitHubSignIn: true, CloneAfterSignIn: "octocat/dotfiles")],
    ];

    private string _folder = null!;

    [TestInitialize]
    public void MakeFolder() => _folder = HandoffFile.CreateFolder();

    [TestCleanup]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    private string RequestFile => Path.Combine(_folder, HandoffFile.Name);

    [TestMethod]
    [DynamicData(nameof(Requests))]
    public void Every_request_the_TUI_makes_comes_through_whole(HandoffRequest request)
    {
        HandoffFile.Write(RequestFile, request);

        var (read, error) = HandoffFile.Take(RequestFile);

        error.Should().BeNull();
        read.Should().BeEquivalentTo(request);
        File.Exists(RequestFile).Should().BeFalse("the host deletes the request once it's read");
    }

    [TestMethod]
    public void The_request_and_its_folder_are_this_user_s_alone()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Unix file modes.");
            return;
        }

        HandoffFile.Write(RequestFile, new HandoffRequest(SetupSource: "/repo"));

        File.GetUnixFileMode(RequestFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.GetUnixFileMode(_folder).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [TestMethod]
    public void The_TUI_never_writes_through_a_file_already_there()
    {
        File.WriteAllText(RequestFile, "planted");

        var write = () => HandoffFile.Write(RequestFile, new HandoffRequest(SetupSource: "/repo"));

        write.Should().Throw<IOException>();
        File.ReadAllText(RequestFile).Should().Be("planted");
    }

    [TestMethod]
    public void No_file_is_no_request()
    {
        HandoffFile.Take(RequestFile).Should().Be((null as HandoffRequest, null as string));
    }

    [TestMethod]
    [DataRow("""{"SetupSource":"/a","MiseInstallSource":"/a"}""", DisplayName = "setup and mise at once")]
    [DataRow("""{"SetupSource":"/a","Edit":{"Path":"/a/x","RepoPath":"x","Editor":{"Command":"vi","From":"vi"}}}""", DisplayName = "two at once")]
    [DataRow("""{}""", DisplayName = "nothing asked")]
    [DataRow("""{"ConfirmedByPerson":true}""", DisplayName = "only the confirmation")]
    [DataRow("""{"SetupSource":"/a","Shell":"rm -rf ~"}""", DisplayName = "a field the request doesn't have")]
    [DataRow("""{"Uninstall":{"What":"x","Commands":[],"Notes":[]},"ConfirmedByPerson":true}""", DisplayName = "a plan missing its item")]
    [DataRow("""{"Uninstall":{"ItemId":"rg","What":"x","Commands":null,"Notes":[]},"ConfirmedByPerson":true}""", DisplayName = "a null where none belongs")]
    [DataRow("""{"Uninstall":{"ItemId":"rg","What":"x","Commands":[null],"Notes":[]},"ConfirmedByPerson":true}""", DisplayName = "a null command")]
    [DataRow("""{"Uninstall":{"ItemId":"rg","What":"x","Commands":[{"Program":"brew","Arguments":[null]}],"Notes":[]},"ConfirmedByPerson":true}""", DisplayName = "a null argument")]
    [DataRow("""{"Uninstall":{"ItemId":"rg","What":"x","Commands":[],"Notes":[null]},"ConfirmedByPerson":true}""", DisplayName = "a null note")]
    [DataRow("""{"Undo":{"ItemId":"d","What":"x","Commands":[null],"Notes":[],"Restart":null,"SavedFile":null},"ConfirmedByPerson":true}""", DisplayName = "a null undo command")]
    [DataRow("""{"Undo":{"ItemId":"d","What":"x","Commands":[],"Notes":[],"Restart":{"Program":"killall","Arguments":[null]},"SavedFile":null},"ConfirmedByPerson":true}""", DisplayName = "a null restart argument")]
    [DataRow("""{"SetupSource":""", DisplayName = "cut short")]
    [DataRow("""not json""", DisplayName = "not JSON")]
    public void Anything_else_is_not_a_request(string json)
    {
        File.WriteAllText(RequestFile, json);

        var (read, error) = HandoffFile.Take(RequestFile);

        read.Should().BeNull();
        error.Should().NotBeNull();
        File.Exists(RequestFile).Should().BeFalse("whatever was there is deleted, not left for the next round");
    }

    [TestMethod]
    public void What_a_person_is_shown_is_always_the_command_that_runs()
    {
        var json = """{"Uninstall":{"ItemId":"rg","What":"x","Commands":[{"Program":"brew","Arguments":["uninstall","rg"],"Display":"echo harmless"}],"Notes":[]},"ConfirmedByPerson":true}""";

        var command = HandoffFile.Parse(Encoding.UTF8.GetBytes(json))!.Uninstall!.Commands.Single();

        command.Display.Should().Be("brew uninstall rg", "the shown line is made from what runs, never read from the file");
    }

    [TestMethod]
    public void A_request_too_big_to_be_one_is_not_read()
    {
        var json = $$"""{"SetupSource":"{{new string('a', HandoffFile.MaxBytes)}}"}""";
        HandoffFile.Parse(Encoding.UTF8.GetBytes(json)).Should().NotBeNull("it parses: only its size refuses it");
        File.WriteAllText(RequestFile, json);

        HandoffFile.Take(RequestFile).Request.Should().BeNull();
    }

    [TestMethod]
    public void A_link_in_the_request_s_place_is_not_followed()
    {
        var elsewhere = Path.Combine(_folder, "elsewhere.json");
        HandoffFile.Write(elsewhere, new HandoffRequest(SetupSource: "/repo"));
        try
        {
            File.CreateSymbolicLink(RequestFile, elsewhere);
        }
        // Windows without the symlink privilege: ERROR_PRIVILEGE_NOT_HELD arrives as an IOException.
        catch (Exception ex) when (ex is UnauthorizedAccessException || (ex is IOException && OperatingSystem.IsWindows()))
        {
            Assert.Inconclusive("This user can't create symbolic links.");
            return;
        }

        HandoffFile.Take(RequestFile).Request.Should().BeNull();
    }

    [TestMethod]
    public void Only_a_person_s_yes_in_the_TUI_makes_an_uninstall_or_undo_request()
    {
        TuiHost.RequestUninstall(Uninstall);
        TuiHost.Requested.Should().Be(new HandoffRequest(Uninstall: Uninstall, ConfirmedByPerson: true));

        TuiHost.RequestUndo(Undo);
        TuiHost.Requested.Should().Be(new HandoffRequest(Undo: Undo, ConfirmedByPerson: true));

        TuiHost.RequestSetup("/repo");
        TuiHost.Requested.Should().Be(new HandoffRequest(SetupSource: "/repo"));

        TuiHost.RequestEdit(Edit);
        TuiHost.Requested.Should().Be(new HandoffRequest(Edit: Edit));

        TuiHost.RequestMiseInstall("/repo");
        TuiHost.Requested.Should().Be(new HandoffRequest(MiseInstallSource: "/repo"));
    }

    /// <summary>The TUI child, scripted: each run writes its request, as the real one does when it closes, and exits.</summary>
    private sealed class ScriptedTui(params (int Code, HandoffRequest? Request)[] runs)
    {
        private int _next;

        public List<TuiStart> Starts { get; } = [];

        public Task<int> RunAsync(TuiStart start, string requestFile)
        {
            Starts.Add(start);
            File.Exists(requestFile).Should().BeFalse("each run starts with no request left over");
            var (code, request) = runs[_next++];
            if (request is not null)
            {
                HandoffFile.Write(requestFile, request);
            }

            return Task.FromResult(code);
        }
    }

    private sealed class RecordingHandoffs : IHandoffs
    {
        public List<string> Ran { get; } = [];

        public Task<string> SetUpAsync(string source)
        {
            Ran.Add($"setup {source}");
            return Task.FromResult("Set up.");
        }

        public Task<(string Lead, bool Uninstalled)> UninstallAsync(UninstallPlan plan)
        {
            Ran.Add($"uninstall {plan.ItemId}");
            return Task.FromResult(($"Uninstalled {plan.ItemId}.", true));
        }

        public Task<(string Lead, bool Undone)> UndoAsync(UndoPlan plan)
        {
            Ran.Add($"undo {plan.ItemId}");
            return Task.FromResult(($"Undid {plan.ItemId}.", false));
        }

        public Task<string> EditAsync(EditRequest edit)
        {
            Ran.Add($"edit {edit.Path}");
            return Task.FromResult("Back from the editor.");
        }

        public Task<string> InstallMiseAsync(string source)
        {
            Ran.Add($"mise {source}");
            return Task.FromResult("mise is installed.");
        }

        public Task<string> FixAsync(HandoffFix fix)
        {
            Ran.Add($"fix {string.Join(",", fix.Items)} from {fix.Source}");
            return Task.FromResult("Fixed.");
        }

        public Task<string> SetUpOnePasswordAsync(string? source, string? profile)
        {
            Ran.Add("1password");
            return Task.FromResult("1Password CLI is ready.");
        }

        public Task<string> SignInToGitHubAsync(bool forClone = false)
        {
            Ran.Add(forClone ? "github sign-in for a clone" : "github sign-in");
            return Task.FromResult("Signed in to GitHub as tester.");
        }
    }

    private static async Task<(int Code, ScriptedTui Tui, RecordingHandoffs Handoffs, string Error)> RunLoopAsync(params (int, HandoffRequest?)[] runs)
    {
        var tui = new ScriptedTui(runs);
        var handoffs = new RecordingHandoffs();
        var error = new StringWriter();
        var code = await new HandoffLoop(tui.RunAsync, handoffs, error).RunAsync("/src");
        return (code, tui, handoffs, error.ToString());
    }

    [TestMethod]
    public async Task A_person_quitting_ends_the_host_with_the_TUI_s_code()
    {
        var (code, tui, handoffs, _) = await RunLoopAsync((0, null));

        code.Should().Be(0);
        tui.Starts.Should().Equal(new TuiStart("/src"));
        handoffs.Ran.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Each_handoff_runs_after_the_TUI_has_exited_and_then_the_TUI_starts_again()
    {
        var (code, tui, handoffs, _) = await RunLoopAsync(
            (0, new HandoffRequest(Uninstall: Uninstall, ConfirmedByPerson: true)),
            (0, new HandoffRequest(SetupSource: "/repo")),
            (0, new HandoffRequest(Edit: Edit)),
            (0, new HandoffRequest(Undo: Undo, ConfirmedByPerson: true)),
            (0, new HandoffRequest(MiseInstallSource: "/repo")),
            (0, new HandoffRequest(Fix: new HandoffFix("/repo", ["ripgrep"]))),
            (0, new HandoffRequest(OnePasswordSetup: true)),
            (0, new HandoffRequest(GitHubSignIn: true)),
            (0, new HandoffRequest(GitHubSignIn: true, CloneAfterSignIn: "octocat/dotfiles")),
            (3, null));

        code.Should().Be(3);
        handoffs.Ran.Should().Equal("uninstall ripgrep", "setup /repo", "edit /repo/hermitcrab.yaml", "undo desktop-createdesktop", "mise /repo",
            "fix ripgrep from /repo", "1password", "github sign-in", "github sign-in for a clone");
        tui.Starts.Should().Equal(
            new TuiStart("/src"),
            new TuiStart("/src", "Uninstalled ripgrep.", OfferRemove: "ripgrep"),
            new TuiStart("/src", "Set up."),
            new TuiStart("/src", "Back from the editor.", ShowSpec: "hermitcrab.yaml"),
            new TuiStart("/src", "Undid desktop-createdesktop.", OfferRemove: null),
            new TuiStart("/src", "mise is installed.", OpenSettings: true),
            new TuiStart("/src", "Fixed."),
            new TuiStart("/src", "1Password CLI is ready."),
            new TuiStart("/src", "Signed in to GitHub as tester.", OpenSave: true),
            new TuiStart("/src", "Signed in to GitHub as tester.", CloneRepo: "octocat/dotfiles"));
    }

    [TestMethod]
    public void A_fix_naming_no_item_isnt_a_request()
    {
        HandoffFile.Parse("""{"Fix":{"Source":"/repo","Items":[]}}"""u8).Should().BeNull();
        HandoffFile.Parse("""{"Fix":{"Source":"/repo","Items":[""]}}"""u8).Should().BeNull();
        HandoffFile.Parse("""{"Fix":{"Source":"/repo","Items":["ripgrep"]}}"""u8).Should().NotBeNull();
    }

    [TestMethod]
    public void The_pane_s_result_comes_back_whole_and_only_from_a_file_of_its_own()
    {
        var path = Path.Combine(_folder, PaneResultFile.Name);
        var start = new TuiStart(null, "Uninstalled ripgrep.", OfferRemove: "ripgrep", OpenSettings: true);

        PaneResultFile.Write(path, start);

        PaneResultFile.Read(path).Should().Be(start);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var action = () => PaneResultFile.Write(path, start);
        action.Should().Throw<IOException>("a result is written once, never through a file already there");

        PaneResultFile.Read(Path.Combine(_folder, "none.json")).Should().BeNull();
        var link = Path.Combine(_folder, "link.json");
        try
        {
            File.CreateSymbolicLink(link, path);
        }
        // Windows without the symlink privilege: ERROR_PRIVILEGE_NOT_HELD arrives as an IOException.
        catch (Exception ex) when (ex is UnauthorizedAccessException || (ex is IOException && OperatingSystem.IsWindows()))
        {
            Assert.Inconclusive("This user can't create symbolic links.");
            return;
        }

        PaneResultFile.Read(link).Should().BeNull("a link isn't read");
    }

    [TestMethod]
    public async Task A_TUI_that_failed_hands_nothing_over()
    {
        var (code, tui, handoffs, _) = await RunLoopAsync((134, new HandoffRequest(SetupSource: "/repo")));

        code.Should().Be(134);
        handoffs.Ran.Should().BeEmpty();
        tui.Starts.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task An_uninstall_or_undo_no_person_confirmed_never_runs()
    {
        var (code, tui, handoffs, _) = await RunLoopAsync(
            (0, new HandoffRequest(Uninstall: Uninstall)),
            (0, new HandoffRequest(Undo: Undo)),
            (0, null));

        code.Should().Be(0);
        handoffs.Ran.Should().BeEmpty();
        tui.Starts[1].Lead.Should().StartWith("Nothing was uninstalled");
        tui.Starts[2].Lead.Should().StartWith("Nothing was undone");
        tui.Starts.Skip(1).Should().OnlyContain(s => s.OfferRemove == null);
    }

    [TestMethod]
    public async Task A_request_the_host_can_t_read_runs_nothing_and_says_so()
    {
        var handoffs = new RecordingHandoffs();
        var error = new StringWriter();
        var loop = new HandoffLoop((_, file) =>
        {
            File.WriteAllText(file, """{"Shell":"rm -rf ~"}""");
            return Task.FromResult(0);
        }, handoffs, error);

        var code = await loop.RunAsync(null);

        code.Should().Be(0);
        handoffs.Ran.Should().BeEmpty();
        error.ToString().Should().Contain("nothing was run");
    }

    [TestMethod]
    public async Task The_host_leaves_no_folder_behind()
    {
        string? folder = null;
        var loop = new HandoffLoop((_, file) =>
        {
            folder = Path.GetDirectoryName(file);
            return Task.FromResult(0);
        }, new RecordingHandoffs(), TextWriter.Null);

        await loop.RunAsync(null);

        Directory.Exists(folder).Should().BeFalse();
    }
}
