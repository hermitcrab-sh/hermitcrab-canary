using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Library.Updates;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests.Search;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Library.Updates.SignedLibraryTests;

namespace HermitCrab.Engine.Tests.Library.Updates;

/// <summary>Library updates in one run of HermitCrab, end to end: a spec that names a recipe the library hasn't got, the
/// updater, a fake server and a throwaway key, and the catalog built from the library the run ends up with. A loader of
/// its own stands in for <see cref="LibraryLoader"/>, which stays the built-in library in every test.</summary>
[TestClass]
public sealed class LibraryUpdaterTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    private const string AppSpec = "items:\n  - {id: app, kind: package, backend: brew, os: macos, recipe: app@1}\n";

    private static readonly LibraryFile BuiltInLibrary = LibraryFileTests.Parse(LibraryFileTests.File(BuiltIn.Serial));

    private ECDsa _key = null!;
    private string _folder = null!;
    private FixedClock _clock = null!;
    private LibraryUpdatesTests.Server _server = null!;

    [TestInitialize]
    public void Before()
    {
        _key = NewKey();
        _folder = Directory.CreateTempSubdirectory("hermitcrab-updater-").FullName;
        _clock = new FixedClock(Start);
        _server = new LibraryUpdatesTests.Server();
    }

    [TestCleanup]
    public void After()
    {
        _key.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>One run of HermitCrab: its loader, its updater, and what they said for the Log.</summary>
    private sealed class Run
    {
        private readonly LibraryFile _builtIn;
        private LibraryFile? _current;

        public Run(LibraryUpdates updates, bool enabled, LibraryFile builtIn, TimeSpan? wait = null)
        {
            _builtIn = builtIn;
            Updater = new LibraryUpdater(updates, enabled, () => Current, Advance) { Wait = wait ?? LibraryUpdater.MissingWait };
            Updater.Report(Notes.Add);
        }

        public LibraryUpdater Updater { get; }

        public List<string> Notes { get; } = [];

        // As LibraryLoader does it.
        public LibraryFile Current => _current ??= LibraryLoader.Load(_builtIn, Updater.LoadNewer());

        private bool Advance(ReadOnlyMemory<byte> verified)
        {
            if (LibraryLoader.Advanced(_builtIn, Current, verified) is not { } next)
            {
                return false;
            }

            _current = next;
            return true;
        }

        /// <summary>The spec loaded, as Workspace does: missing recipes looked for, then the catalog built.</summary>
        public async Task<CatalogItem> LoadAsync(string yaml)
        {
            var spec = SpecLoader.Parse(yaml).Spec ?? throw new AssertFailedException("spec didn't parse");
            await Updater.FindMissingAsync(spec.Items);
            return ItemCatalog.Build(spec, [], null, TargetOs.MacOS, Current).Items.Single();
        }

        /// <summary>The background check this run started, finished.</summary>
        public async Task<LibraryUpdate> BackgroundAsync() => await (Updater.Background ?? throw new AssertFailedException("no background check"));
    }

    private Run NewRun(bool enabled = true, TimeSpan? wait = null, IIndexDownloader? downloader = null) =>
        new(new LibraryUpdates(_folder, downloader ?? _server, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn), enabled, BuiltInLibrary, wait);

    private byte[] Signed(long serial, string recipes = "") =>
        SignedLibrary.Sign(_key, Encoding.UTF8.GetBytes(LibraryFileTests.File(serial, recipes: recipes)));

    [TestMethod]
    public async Task On_a_new_machine_a_missing_recipe_is_downloaded_and_used_in_the_same_run()
    {
        _server.File = Signed(11, LibraryFileTests.Recipe);
        var run = NewRun();

        var item = await run.LoadAsync(AppSpec);

        item.RecipeProblem.Should().BeNull();
        item.Recipe!.Recipe.Should().Be(new LibraryRef("app", 1));
        item.SetupCheck.Should().Be("exit 0");
        run.Current.Serial.Should().Be(11);
        _server.Requests.Should().Be(1, "the background check brought it; a second download would only repeat it");
        var id = SignedLibrary.KeyId(SignedLibrary.PublicKey(_key));
        run.Notes.Should().Equal(
            $"Downloaded library 11, signed by key {id}; HermitCrab uses it from the next time it starts.",
            $"Library 11, signed by key {id}, is in use from now on, not only from the next start, because the spec names app@1.");
    }

    [TestMethod]
    public async Task Checked_today_already_a_missing_recipe_checks_again_at_once()
    {
        _server.File = Signed(11);
        var first = NewRun();
        (await first.LoadAsync(AppSpec)).RecipeProblem.Should().NotBeNull("library 11 hasn't got it");
        (await first.BackgroundAsync()).Outcome.Should().Be(LibraryUpdateOutcome.Saved);

        _clock.Now += TimeSpan.FromMinutes(5);
        _server.File = Signed(12, LibraryFileTests.Recipe);
        var second = NewRun();
        var item = await second.LoadAsync(AppSpec);

        (await second.BackgroundAsync()).Outcome.Should().Be(LibraryUpdateOutcome.NotDue);
        item.RecipeProblem.Should().BeNull();
        second.Current.Serial.Should().Be(12);
        _server.Requests.Should().Be(2);
    }

    [TestMethod]
    public async Task The_same_missing_recipes_are_checked_for_at_most_once_an_hour()
    {
        _server.File = Signed(11);
        await NewRun().LoadAsync(AppSpec);
        _server.Requests.Should().Be(1, "the first run's background check");

        _clock.Now += TimeSpan.FromMinutes(1);
        await NewRun().LoadAsync(AppSpec);
        _server.Requests.Should().Be(2, "checked today, so this one asks about app@1");

        _clock.Now += TimeSpan.FromMinutes(30);
        await NewRun().LoadAsync(AppSpec);
        _server.Requests.Should().Be(2, "app@1 was asked about within the hour");

        await NewRun().LoadAsync(AppSpec.Replace("app@1", "app@2", StringComparison.Ordinal));
        _server.Requests.Should().Be(3, "app@2 is another set of missing recipes");

        _clock.Now += TimeSpan.FromMinutes(1);
        await NewRun().LoadAsync(AppSpec.Replace("app@1", "app@2", StringComparison.Ordinal));
        _server.Requests.Should().Be(3, "app@2 was asked about within the hour");

        _clock.Now += TimeSpan.FromMinutes(60);
        await NewRun().LoadAsync(AppSpec.Replace("app@1", "app@2", StringComparison.Ordinal));
        _server.Requests.Should().Be(4, "an hour has passed since app@2 was asked about");
    }

    /// <summary>A TUI reload loads the spec again in the same run: the background check that ran at the start doesn't
    /// stand in for a check then; the hourly limit does.</summary>
    [TestMethod]
    public async Task Only_the_first_look_in_a_run_counts_the_background_check()
    {
        _server.File = Signed(11);
        var run = NewRun();
        (await run.LoadAsync(AppSpec)).RecipeProblem.Should().NotBeNull("library 11 hasn't got it");
        _server.Requests.Should().Be(1, "the background check ran, so the first look didn't repeat it");

        _server.File = Signed(12, LibraryFileTests.Recipe);
        var item = await run.LoadAsync(AppSpec);

        item.RecipeProblem.Should().BeNull();
        run.Current.Serial.Should().Be(12);
        _server.Requests.Should().Be(2);
    }

    /// <summary>Another HermitCrab is checking, its download held up: this run doesn't download too, but uses the copy
    /// that one saves.</summary>
    [TestMethod]
    public async Task While_another_HermitCrab_checks_this_run_uses_the_copy_that_one_saves()
    {
        _server.File = Signed(11, LibraryFileTests.Recipe);
        var release = new TaskCompletionSource();
        var gate = new LibraryUpdatesTests.GatedServer(_server, release.Task);
        var other = NewRun(downloader: gate);
        _ = other.Current;   // its background check, holding the lock while its download waits
        await gate.Started.WaitAsync(TimeSpan.FromSeconds(10));

        var run = NewRun();
        var loading = run.LoadAsync(AppSpec);
        release.SetResult();
        var item = await loading.WaitAsync(TimeSpan.FromSeconds(10));

        (await other.BackgroundAsync()).Outcome.Should().Be(LibraryUpdateOutcome.Saved);
        item.RecipeProblem.Should().BeNull();
        run.Current.Serial.Should().Be(11);
        _server.Requests.Should().Be(1, "only the other HermitCrab downloaded");
    }

    /// <summary>The same folder <c>hermitcrab reset</c> deletes: from the home the local target gets, which follows
    /// <c>HOME</c> (<c>USERPROFILE</c> on Windows) over what the OS says.</summary>
    [TestMethod]
    public void The_cache_folder_follows_the_home_the_local_target_gets()
    {
        var home = Path.Combine(_folder, "home");
        var osProfile = Path.Combine(_folder, "os-profile");

        var folder = LibraryUpdater.CacheFolder(name => name is "HOME" or "USERPROFILE" ? home : null, osProfile);

        folder.Should().StartWith(home);
        LibraryUpdater.CacheFolder(_ => null, osProfile).Should().StartWith(osProfile);
    }

    [TestMethod]
    public async Task Only_a_recipe_checks_at_once_never_a_setting_s_tweak()
    {
        _server.File = Signed(11);
        await NewRun().LoadAsync(AppSpec);
        _clock.Now += TimeSpan.FromMinutes(1);
        _server.Requests = 0;

        var run = NewRun();
        SpecItem[] items = [new("x", ItemKind.Setting) { Tweak = "not-in-any-library", TweakVersion = 1 }];
        (await run.Updater.FindMissingAsync(items)).Should().BeEmpty();
        await run.BackgroundAsync();

        _server.Requests.Should().Be(0, "checked today, and a tweak never asks");
    }

    [TestMethod]
    public async Task Turned_off_it_fetches_nothing_and_the_recipe_problem_says_how_to_turn_it_on()
    {
        _server.File = Signed(11, LibraryFileTests.Recipe);
        var run = NewRun(enabled: false);

        var item = await run.LoadAsync(AppSpec);

        _server.Requests.Should().Be(0);
        item.Recipe.Should().BeNull();
        RecipeCatalog.Resolve(item.Item, TargetOs.MacOS, run.Current, run.Updater.Advice).Problem
            .Should().EndWith("Check the name after recipe: in hermitcrab.yaml, or turn on Download library updates in Settings.");
    }

    /// <summary>As HermitCrab ships until a key is made: turning updates on would fetch nothing, so it isn't offered.</summary>
    [TestMethod]
    public void With_no_trusted_key_the_recipe_problem_never_says_to_turn_updates_on()
    {
        var updater = new LibraryUpdater(new LibraryUpdates(_folder, _server, _clock, [], BuiltIn), enabled: false,
            () => BuiltInLibrary, _ => false);

        updater.Advice.Should().BeNull();
    }

    [TestMethod]
    public async Task When_the_download_failed_the_recipe_problem_says_so()
    {
        _server.Offline = true;
        var run = NewRun();

        var item = await run.LoadAsync(AppSpec.Replace("app@1", "app@3", StringComparison.Ordinal));

        run.Notes.Should().Contain("Couldn't check for a library update: couldn't find github.com: offline");
        RecipeCatalog.Resolve(item.Item, TargetOs.MacOS, run.Current, run.Updater.Advice).Problem
            .Should().EndWith("or update HermitCrab, which couldn't download a newer library just now.");

        // A version of a recipe it has: the other sentence.
        var versions = LibraryFileTests.Parse(LibraryFileTests.File(11, recipes: LibraryFileTests.Recipe));
        RecipeCatalog.Resolve(item.Item, TargetOs.MacOS, versions, run.Updater.Advice).Problem
            .Should().EndWith("Update HermitCrab, which couldn't download a newer library just now, or pin a version it has.");
    }

    [TestMethod]
    public async Task With_updates_on_and_working_the_recipe_problem_is_as_before()
    {
        _server.File = Signed(11);
        var run = NewRun();

        var item = await run.LoadAsync(AppSpec);

        run.Updater.Advice.Should().BeNull();
        item.RecipeProblem.Should().EndWith("or update HermitCrab.");
    }

    [TestMethod]
    public async Task It_waits_for_a_stalled_check_no_longer_than_the_wait()
    {
        _server.File = Signed(11, LibraryFileTests.Recipe);
        var release = new TaskCompletionSource();
        var run = NewRun(wait: TimeSpan.FromMilliseconds(200), downloader: new LibraryUpdatesTests.GatedServer(_server, release.Task));

        var item = await run.LoadAsync(AppSpec).WaitAsync(TimeSpan.FromSeconds(10));

        item.RecipeProblem.Should().NotBeNull();
        run.Notes.Should().Contain("Couldn't check for a library update with the recipes the spec names: it didn't finish within 0.2 seconds.");
        run.Updater.Advice.Should().Contain("couldn't download");
        release.SetResult();
        (await run.BackgroundAsync()).Outcome.Should().Be(LibraryUpdateOutcome.Saved, "it goes on in the background, for next time");
    }

    [TestMethod]
    public void Notes_said_before_the_Log_is_there_reach_it_and_every_new_Log_and_each_is_said_once()
    {
        File.WriteAllText(Path.Combine(_folder, LibraryUpdates.CopyName), "not a signed file");
        _server.Offline = true;
        var updater = new LibraryUpdater(new LibraryUpdates(_folder, _server, _clock, [SignedLibrary.PublicKey(_key)], BuiltIn), true,
            () => BuiltInLibrary, _ => false);

        updater.LoadNewer().Should().BeNull();
        updater.LoadNewer();
        updater.Background!.Wait(TimeSpan.FromSeconds(10)).Should().BeTrue();
        var notes = new List<string>();
        updater.Report(notes.Add);

        notes.Should().HaveCount(2);
        notes[0].Should().StartWith("The library update downloaded earlier was set aside");
        notes[1].Should().StartWith("Couldn't check for a library update");

        // A TUI reload makes a new Log: it gets everything said in this run.
        var reloaded = new List<string>();
        updater.Report(reloaded.Add);
        reloaded.Should().Equal(notes);
        updater.Report(null);
        updater.LoadNewer();
        reloaded.Should().HaveCount(2, "no sink, nothing passed on");
    }
}

/// <summary><see cref="LibraryLoader.Advance"/>'s rule, on libraries of the test's own.</summary>
[TestClass]
public sealed class LibraryAdvanceTests
{
    private static readonly LibraryFile BuiltIn = LibraryFileTests.Parse(LibraryFileTests.File(10, recipes: LibraryFileTests.Recipe));

    private static byte[] File(long serial, string recipes) => Encoding.UTF8.GetBytes(LibraryFileTests.File(serial, recipes: recipes));

    [TestMethod]
    public void Only_a_higher_serial_moves_and_a_built_in_version_always_wins()
    {
        var changed = LibraryFileTests.Recipe.Replace("\"Signed in.\"", "\"Changed.\"", StringComparison.Ordinal);
        var v2 = LibraryFileTests.Recipe.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);
        var at11 = LibraryLoader.Advanced(BuiltIn, BuiltIn, File(11, $"{changed}, {v2}"))!;

        at11.Serial.Should().Be(11);
        at11.Recipes.Single(r => r.Version == 1).Description.Should().Be("Signed in.");
        at11.Recipes.Should().Contain(r => r.Version == 2);
        LibraryLoader.Advanced(BuiltIn, at11, File(11, v2)).Should().BeNull("no higher than the library in use");
        LibraryLoader.Advanced(BuiltIn, at11, File(10, v2)).Should().BeNull();
        LibraryLoader.Advanced(BuiltIn, at11, "not json"u8.ToArray()).Should().BeNull();
        LibraryLoader.Advanced(BuiltIn, at11, File(12, ""))!.Recipes.Should().ContainSingle("library 12 replaces 11's additions; the built-in ones stay");
    }
}
