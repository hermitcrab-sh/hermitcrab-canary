using HermitCrab.Engine.Exclusions;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Tests.Exclusions;

[TestClass]
public sealed class FolderExclusionsTests
{
    private const string Git = "/Users/tester/Git";

    [TestMethod]
    public async Task Time_machines_answer_is_the_word_it_prints_not_its_exit_code()
    {
        var mac = new Mac(Git, "/Users/tester/Docs") { BackedOut = { Git } };

        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Backup)).Should().Be(
            new ExclusionResult(Git, ExclusionKind.Backup, ExclusionState.Excluded, $"{Git} is excluded from Time Machine backups."));
        (await mac.Exclusions.CheckAsync("/Users/tester/Docs", ExclusionKind.Backup)).State.Should().Be(ExclusionState.Included);
    }

    [TestMethod]
    public async Task An_answer_tmutil_never_gave_is_unknown_not_included()
    {
        var mac = new Mac(Git) { Says = Results.Ok($"[UNKNOWN]   {Git}\n") };
        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Backup)).State.Should().Be(ExclusionState.Unknown);

        mac.Says = Results.TimedOut();
        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Backup)).State.Should().Be(ExclusionState.Unknown);
    }

    [TestMethod]
    public async Task A_folder_that_isnt_there_is_said_so_and_nothing_is_changed()
    {
        var mac = new Mac();

        foreach (var kind in Enum.GetValues<ExclusionKind>())
        {
            (await mac.Exclusions.SetAsync(Git, kind, excluded: true)).State.Should().Be(ExclusionState.NotThere);
        }

        mac.Changes.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Only_a_path_macos_says_is_missing_is_not_there_and_any_other_failure_is_unknown()
    {
        async Task<ExclusionState> When(CliResult lookup) =>
            (await new Mac(Git) { Lookups = { [Git] = lookup } }.Exclusions.CheckAsync(Git, ExclusionKind.Backup)).State;

        (await When(Results.Fail($"realpath: {Git}: No such file or directory"))).Should().Be(ExclusionState.NotThere);
        (await When(Results.Fail($"realpath: {Git}: Not a directory"))).Should().Be(ExclusionState.NotThere);
        (await When(Results.Fail($"realpath: {Git}: Permission denied"))).Should().Be(ExclusionState.Unknown);
        (await When(Results.TimedOut())).Should().Be(ExclusionState.Unknown);
    }

    [TestMethod]
    public async Task An_entry_on_spotlights_list_that_cant_be_read_is_passed_over_but_no_answer_about_it_is_unknown()
    {
        const string other = "/Users/other/Private";
        var mac = new Mac(Git) { Private = { other }, Lookups = { [other] = Results.Fail($"realpath: {other}: Permission denied") } };
        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Search)).State.Should().Be(ExclusionState.Included);

        mac.Lookups[other] = Results.TimedOut();
        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Search)).State.Should().Be(ExclusionState.Unknown);
    }

    [TestMethod]
    [DataRow(ExclusionKind.Backup)]
    [DataRow(ExclusionKind.Search)]
    public async Task Adding_and_removing_change_it_once_and_say_where_it_stands(ExclusionKind kind)
    {
        var mac = new Mac(Git);

        (await mac.Exclusions.SetAsync(Git, kind, excluded: true)).State.Should().Be(ExclusionState.Excluded);
        (await mac.Exclusions.SetAsync(Git, kind, excluded: true)).State.Should().Be(ExclusionState.Excluded);
        mac.Changes.Should().Equal($"add {Git}");

        (await mac.Exclusions.SetAsync(Git, kind, excluded: false)).State.Should().Be(ExclusionState.Included);
        (await mac.Exclusions.SetAsync(Git, kind, excluded: false)).State.Should().Be(ExclusionState.Included);
        mac.Changes.Should().Equal($"add {Git}", $"remove {Git}");
    }

    [TestMethod]
    public async Task A_folder_inside_an_excluded_one_is_excluded_but_one_with_a_longer_name_isnt()
    {
        var mac = new Mac($"{Git}/app", "/Users/tester/GitHub") { Private = { Git } };

        (await mac.Exclusions.CheckAsync($"{Git}/app", ExclusionKind.Search)).State.Should().Be(ExclusionState.Excluded);
        (await mac.Exclusions.CheckAsync("/Users/tester/GitHub", ExclusionKind.Search)).State.Should().Be(ExclusionState.Included);
    }

    [TestMethod]
    [DataRow(ExclusionKind.Backup)]
    [DataRow(ExclusionKind.Search)]
    public async Task Removing_a_folder_excluded_by_the_one_above_it_says_its_still_excluded(ExclusionKind kind)
    {
        var mac = new Mac(Git, $"{Git}/app") { Private = { Git }, BackedOut = { Git } };

        var result = await mac.Exclusions.SetAsync($"{Git}/app", kind, excluded: false);

        result.State.Should().Be(ExclusionState.Excluded);
        result.Summary.Should().Contain("a folder above it");
        mac.Private.Should().Equal(Git);
    }

    [TestMethod]
    public async Task A_path_through_a_link_or_in_another_case_is_the_folder_the_list_has()
    {
        const string real = "/Users/tester/Library/CloudStorage/Dropbox";
        var mac = new Mac(real) { Links = { ["/Users/tester/Dropbox"] = real, ["/users/tester/dropbox"] = real }, Private = { "/Users/tester/Dropbox" } };

        (await mac.Exclusions.CheckAsync("/users/tester/dropbox", ExclusionKind.Search)).State.Should().Be(ExclusionState.Excluded);

        // Taken off under the name the list has it by, not the one it resolves to.
        (await mac.Exclusions.SetAsync(real, ExclusionKind.Search, excluded: false)).State.Should().Be(ExclusionState.Included);
        mac.Changes.Should().Equal("remove /Users/tester/Dropbox");
    }

    [TestMethod]
    public async Task A_change_macos_accepts_but_doesnt_make_is_reported()
    {
        var mac = new Mac(Git) { Ignores = true };

        foreach (var kind in Enum.GetValues<ExclusionKind>())
        {
            var result = await mac.Exclusions.SetAsync(Git, kind, excluded: true);
            result.State.Should().Be(ExclusionState.Included);
            result.Summary.Should().Contain("said it was done, but it isn't");
        }
    }

    [TestMethod]
    public async Task What_macos_says_when_it_refuses_is_passed_on()
    {
        var mac = new Mac(Git) { Status = -71, Ignores = true };

        (await mac.Exclusions.SetAsync(Git, ExclusionKind.Search, excluded: true)).Summary.Should().Contain("status -71");
    }

    [TestMethod]
    public async Task Spotlight_that_cant_be_asked_or_never_answers_is_unknown()
    {
        var mac = new Mac(Git) { Fails = new SearchUnavailableException("No way in.") };
        var result = await mac.Exclusions.CheckAsync(Git, ExclusionKind.Search);
        result.State.Should().Be(ExclusionState.Unknown);
        result.Summary.Should().Contain("No way in.");

        using var never = new ManualResetEventSlim();
        mac = new Mac(Git) { Blocks = never };
        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Search)).Summary.Should().Contain("didn't answer in time");

        // It isn't asked again, so checking several folders waits once.
        (await mac.Exclusions.CheckAsync(Git, ExclusionKind.Search)).Summary.Should().Contain("didn't answer in time");
        never.Set();
        mac.Asked.Should().Be(1);
    }

    [TestMethod]
    public async Task The_backup_list_is_what_spotlight_finds_the_settings_paths_and_what_spotlight_cant_see()
    {
        var mac = new Mac(Git, "/Users/tester/Dropbox")
        {
            Private = { Git, "/Users/tester/Dropbox" },
            BackedOut = { Git },
            Finds = Results.Ok("/Users/tester/VMs\n/Users/tester/Library/Caches/x\n"),
            SkipPaths = Results.Ok("""["\/Volumes\/Big disk","\/Users\/tester\/VMs"]"""),
        };

        var list = await mac.Exclusions.ListBackupAsync();

        list.Paths.Should().Equal(Git, "/Users/tester/Library/Caches/x", "/Users/tester/VMs", "/Volumes/Big disk");
        list.Problem.Should().BeNull();
    }

    [TestMethod]
    public async Task A_backup_list_that_may_be_missing_some_says_so_and_keeps_the_rest()
    {
        var mac = new Mac(Git) { Private = { Git }, BackedOut = { Git }, Finds = Results.TimedOut() };
        var list = await mac.Exclusions.ListBackupAsync();
        list.Paths.Should().Equal(Git);
        list.Problem.Should().Contain("timed out");

        mac = new Mac(Git) { Fails = new SearchUnavailableException("No way in."), Finds = Results.Ok("/Users/tester/VMs\n") };
        list = await mac.Exclusions.ListBackupAsync();
        list.Paths.Should().Equal("/Users/tester/VMs");
        list.Problem.Should().Contain("No way in.");

        mac = new Mac(Git) { SkipPaths = Results.Fail("com.apple.TimeMachine.plist: (The file couldn’t be opened because you don’t have permission to view it.)") };
        (await mac.Exclusions.ListBackupAsync()).Problem.Should().Contain("permission");

        mac = new Mac(Git) { Private = { Git }, Says = Results.TimedOut() };
        (await mac.Exclusions.ListBackupAsync()).Problem.Should().Contain(Git);
    }

    [TestMethod]
    public async Task A_mac_with_no_time_machine_settings_has_no_fixed_paths_and_nothing_wrong()
    {
        var mac = new Mac { SkipPaths = Results.Fail("com.apple.TimeMachine.plist: (The file couldn’t be opened because there is no such file.)") };

        (await mac.Exclusions.ListBackupAsync()).Should().BeEquivalentTo(new BackupList([], null));
    }

    /// <summary>A Mac with these folders, whose tmutil and Spotlight behave as macOS 26 and 27 were seen to: tmutil exits
    /// 0 whether a folder is excluded or not, and for a removal that leaves it excluded.</summary>
    private sealed class Mac : ISpotlightPrivacy
    {
        private readonly HashSet<string> _folders;

        public Mac(params string[] folders)
        {
            _folders = [.. folders];
            var transport = new FakeTransport()
                .Expect("/bin/realpath", ["--"], c => Lookups.TryGetValue(c.Arguments[1], out var lookup) ? lookup
                    : Real(c.Arguments[1]) is { } real ? Results.Ok(real + "\n") : Results.Fail($"realpath: {c.Arguments[1]}: No such file or directory"))
                .Expect("/usr/bin/tmutil", ["isexcluded"], c => Says ?? Results.Ok(
                    $"[{(BackedOut.Any(b => c.Arguments[1] == b || c.Arguments[1].StartsWith(b + "/", StringComparison.Ordinal)) ? "Excluded" : "Included")}]  {c.Arguments[1]}\n"))
                .Expect("/usr/bin/mdfind", ["com_apple_backup_excludeItem == 'com.apple.backupd'"], _ => Finds)
                .Expect("/usr/bin/plutil", ["-extract", "SkipPaths", "json"], _ => SkipPaths)
                .Expect("/usr/bin/tmutil", ["addexclusion"], c => Change(BackedOut, c.Arguments[1], true))
                .Expect("/usr/bin/tmutil", ["removeexclusion"], c => Change(BackedOut, c.Arguments[1], false));
            Exclusions = new FolderExclusions(transport, this) { SpotlightTimeout = TimeSpan.FromMilliseconds(500) };
        }

        public FolderExclusions Exclusions { get; }

        public List<string> BackedOut { get; } = [];

        public List<string> Private { get; } = [];

        public List<string> Changes { get; } = [];

        public Dictionary<string, string> Links { get; } = [];

        public Dictionary<string, CliResult> Lookups { get; } = [];

        public CliResult? Says { get; set; }

        public CliResult Finds { get; init; } = Results.Ok();

        public CliResult SkipPaths { get; init; } = Results.Fail("No value at that key path or invalid key path: SkipPaths");

        public bool Ignores { get; init; }

        public int Status { get; init; }

        public int Asked { get; private set; }

        public Exception? Fails { get; init; }

        public ManualResetEventSlim? Blocks { get; init; }

        public IReadOnlyList<string> List()
        {
            Asked++;
            Blocks?.Wait();
            return Fails is null ? [.. Private] : throw Fails;
        }

        public int Set(string path, bool excluded)
        {
            Change(Private, path, excluded);
            return Status;
        }

        private string? Real(string path) => Links.GetValueOrDefault(path) ?? (_folders.Contains(path) ? path : null);

        private CliResult Change(List<string> list, string path, bool excluded)
        {
            Changes.Add($"{(excluded ? "add" : "remove")} {path}");
            if (!Ignores && excluded)
            {
                list.Add(path);
            }
            else if (!Ignores)
            {
                list.Remove(path);
            }

            return Results.Ok();
        }
    }
}
