using HermitCrab.Engine.Exclusions;

namespace HermitCrab.Engine.Tests.Exclusions;

[TestClass]
public sealed class WindowsSearchExclusionsTests
{
    private const string Git = @"C:\Users\tester\Git";
    private const ExclusionKind Search = ExclusionKind.Search;

    [TestMethod]
    public async Task Adding_and_removing_change_it_once_and_say_where_it_stands()
    {
        var windows = new Windows(Git);

        (await windows.Exclusions.SetAsync(Git, Search, excluded: true)).Should().Be(
            new ExclusionResult(Git, Search, ExclusionState.Excluded, $"{Git} is excluded from Windows Search."));
        (await windows.Exclusions.SetAsync(Git, Search, excluded: true)).State.Should().Be(ExclusionState.Excluded);
        windows.Changes.Should().Equal($"add {Git}");

        var removed = await windows.Exclusions.SetAsync(Git, Search, excluded: false);
        removed.State.Should().Be(ExclusionState.Included);
        removed.Summary.Should().Contain("until Windows restarts");

        // Nothing was changed this time, so there's nothing to say about the files.
        (await windows.Exclusions.SetAsync(Git, Search, excluded: false)).Summary.Should().Be($"{Git} is included in Windows Search.");
        windows.Changes.Should().Equal($"add {Git}", $"remove {Git}");
    }

    [TestMethod]
    public async Task The_folder_is_the_one_the_disk_has_and_the_rule_is_found_in_any_case()
    {
        var windows = new Windows(Git) { Links = { [@"C:\work"] = Git }, Rules = { new(Git.ToUpperInvariant(), false) } };

        var result = await windows.Exclusions.SetAsync(@"C:\work", Search, excluded: false);

        result.State.Should().Be(ExclusionState.Included);
        result.Path.Should().Be(@"C:\work");
        windows.Changes.Should().Equal($"remove {Git}");
    }

    [TestMethod]
    public async Task Removing_a_folder_thats_out_for_another_reason_changes_nothing_and_says_so()
    {
        // Under an excluded one; by a rule of Windows' own; and somewhere Windows Search doesn't index.
        var windows = new Windows($@"{Git}\app", @"C:\Users\tester\AppData", @"D:\Code")
        {
            Rules = { new(Git, false), new(@"C:\Users\tester\AppData", true) },
            Elsewhere = { @"D:\Code" },
        };

        foreach (var folder in new[] { $@"{Git}\app", @"C:\Users\tester\AppData", @"D:\Code" })
        {
            var result = await windows.Exclusions.SetAsync(folder, Search, excluded: false);
            result.State.Should().Be(ExclusionState.Excluded);
            result.Summary.Should().Contain("still:");
        }

        windows.Changes.Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_change_windows_accepts_but_doesnt_make_is_reported()
    {
        var result = await new Windows(Git) { Ignores = true }.Exclusions.SetAsync(Git, Search, excluded: true);

        result.State.Should().Be(ExclusionState.Included);
        result.Summary.Should().Contain("said it was done, but it isn't");
    }

    [TestMethod]
    public async Task A_folder_that_isnt_there_is_said_so_and_nothing_is_changed()
    {
        var windows = new Windows();

        (await windows.Exclusions.SetAsync(Git, Search, excluded: true)).State.Should().Be(ExclusionState.NotThere);
        windows.Changes.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backups_are_unknown_not_included()
    {
        var windows = new Windows(Git);

        (await windows.Exclusions.CheckAsync(Git, ExclusionKind.Backup)).State.Should().Be(ExclusionState.Unknown);
        (await windows.Exclusions.SetAsync(Git, ExclusionKind.Backup, excluded: true)).State.Should().Be(ExclusionState.Unknown);
        windows.Changes.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Windows_search_that_cant_be_asked_or_never_answers_is_unknown()
    {
        var windows = new Windows(Git) { Fails = new SearchUnavailableException("It's off.") };
        var result = await windows.Exclusions.SetAsync(Git, Search, excluded: true);
        result.State.Should().Be(ExclusionState.Unknown);
        result.Summary.Should().Be($"{Git}: It's off.");

        using var never = new ManualResetEventSlim();
        windows = new Windows(Git) { Blocks = never };
        (await windows.Exclusions.CheckAsync(Git, Search)).Summary.Should().Contain("didn't answer in time");
        (await windows.Exclusions.CheckAsync(Git, Search)).Summary.Should().Contain("didn't answer in time");
        never.Set();
        windows.Asked.Should().Be(1);
    }

    [TestMethod]
    public void A_folder_and_its_rule_name_each_other_and_only_rules_about_files_name_one()
    {
        foreach (var folder in new[] { Git, @"C:\100% my #1 files", @"D:\" })
        {
            WindowsSearch.FolderIn(WindowsSearch.UrlOf(folder)).Should().Be(folder);
            WindowsSearch.FolderIn(WindowsSearch.UrlOf(folder) + "*").Should().Be(folder);
        }

        WindowsSearch.UrlOf(@"D:\").Should().Be(@"file:///D:\");
        WindowsSearch.FolderIn(@"file:///C:\Users\*\AppData\").Should().Be(@"C:\Users\*\AppData");
        WindowsSearch.FolderIn("iehistory://{S-1-5-21}/").Should().BeNull();
    }

    /// <summary>A Windows with these folders, whose rules cover what's below them.</summary>
    private sealed class Windows : IWindowsSearch
    {
        private readonly HashSet<string> _folders;

        public Windows(params string[] folders)
        {
            _folders = [.. folders];
            Exclusions = new WindowsSearchExclusions(this) { Timeout = TimeSpan.FromMilliseconds(500) };
        }

        public WindowsSearchExclusions Exclusions { get; }

        public List<WindowsSearchRule> Rules { get; } = [];

        public List<string> Elsewhere { get; } = [];

        public List<string> Changes { get; } = [];

        public Dictionary<string, string> Links { get; } = [];

        public bool Ignores { get; init; }

        public int Asked { get; private set; }

        public Exception? Fails { get; init; }

        public ManualResetEventSlim? Blocks { get; init; }

        public string? Find(string path) => Links.GetValueOrDefault(path) ?? (_folders.Contains(path) ? path : null);

        public bool Indexes(string folder)
        {
            Asked++;
            Blocks?.Wait();
            return Fails is not null ? throw Fails
                : !Elsewhere.Contains(folder) && !Rules.Any(r => (folder + "\\").StartsWith(r.Path + "\\", StringComparison.OrdinalIgnoreCase));
        }

        public IReadOnlyList<WindowsSearchRule> Excluded() => [.. Rules];

        public void Set(string folder, bool excluded)
        {
            Changes.Add($"{(excluded ? "add" : "remove")} {folder}");
            if (!Ignores && excluded)
            {
                Rules.Add(new(folder, false));
            }
            else if (!Ignores)
            {
                Rules.RemoveAll(r => r.Path.Equals(folder, StringComparison.OrdinalIgnoreCase));
            }
        }
    }
}
