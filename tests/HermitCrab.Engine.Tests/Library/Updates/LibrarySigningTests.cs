using System.Text;
using System.Text.Json.Nodes;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Library.Updates;
using static HermitCrab.Engine.Tests.Library.Updates.SignedLibraryTests;

namespace HermitCrab.Engine.Tests.Library.Updates;

/// <summary>What tools/library-signing.cs decides: where a key may go, what signing over the published file means,
/// and replacing a key. Keys are made here and thrown away; folders are in a temp folder.</summary>
[TestClass]
public sealed class LibrarySigningTests
{
    private string _folder = null!;

    private static readonly LibraryFile NoBuiltIn = LibraryFileTests.Parse(LibraryFileTests.File(1));

    // A library as HermitCrab reads it, with these recipes.
    private static byte[] Lib(long serial, string recipes = "") => Encoding.UTF8.GetBytes(LibraryFileTests.File(serial, recipes: recipes));

    private const string AppV1 = LibraryFileTests.Recipe;

    private static readonly string AppV1Changed = AppV1.Replace("\"Signed in.\"", "\"Signed in, and more.\"", StringComparison.Ordinal);

    private static readonly string AppV2 = AppV1.Replace("\"version\": 1", "\"version\": 2", StringComparison.Ordinal);

    [TestInitialize]
    public void Before() => _folder = Directory.CreateTempSubdirectory("hermitcrab-signing-").FullName;

    [TestCleanup]
    public void After() => Directory.Delete(_folder, recursive: true);

    private string Repo()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_folder, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(Path.Combine(repo, "docs"));
        return repo;
    }

    // --- Where a key may be written ---

    /// <summary>Where the key would go, or why not, on a Mac or Linux: inconclusive on Windows, where the tool makes no
    /// key and there's no <c>/bin/pwd</c>.</summary>
    private static (string? Path, string? Problem) KeyPath(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Keys are made on a Mac or Linux.");
        }

        return LibrarySigning.KeyPath(path, onWindows: false);
    }

    /// <summary>A link to <paramref name="target"/> at <paramref name="link"/>; inconclusive where this account can't make
    /// one (Windows without Developer Mode), as in LocalTransportTests.</summary>
    private static void Link(string link, string target, bool file = false)
    {
        try
        {
            if (file)
            {
                File.CreateSymbolicLink(link, target);
            }
            else
            {
                Directory.CreateSymbolicLink(link, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Inconclusive($"Can't make a link here: {ex.Message}");
        }
    }

    // The folder as the system sees it: a temp folder is behind a link on a Mac.
    private string Real => KeyPath(Path.Combine(_folder, "probe.pem")).Path is { } probe ? Path.GetDirectoryName(probe)! : _folder;

    [TestMethod]
    public void A_new_path_outside_any_repository_is_fine_and_the_key_goes_where_it_was_checked()
    {
        var (path, problem) = KeyPath(Path.Combine(_folder, "key.pem"));

        problem.Should().BeNull();
        path.Should().Be(Path.Combine(Real, "key.pem"));
    }

    [TestMethod]
    public void A_path_inside_a_repository_is_refused()
    {
        var repo = Repo();

        KeyPath(Path.Combine(repo, "docs", "key.pem")).Problem.Should().Contain($"inside the git repository at {Path.Combine(Real, "repo")}");
    }

    /// <summary>A folder outside the repo that's a link into it: following the link, the key would be in the repo.</summary>
    [TestMethod]
    public void A_link_into_a_repository_is_followed_and_refused()
    {
        var repo = Repo();
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        Link(Path.Combine(outside, "keys"), Path.Combine(repo, "docs"));

        var problem = KeyPath(Path.Combine(outside, "keys", "key.pem")).Problem;

        problem.Should().Contain("inside the git repository").And.Contain("once links are followed");
    }

    [TestMethod]
    public void A_relative_link_into_a_repository_is_followed_too()
    {
        Repo();
        Link(Path.Combine(_folder, "keys"), Path.Combine("repo", "docs"));

        KeyPath(Path.Combine(_folder, "keys", "key.pem")).Problem.Should().Contain("inside the git repository");
    }

    /// <summary><c>keys/..</c> where keys is a link into the repo: the system goes to the folder the link leads to and
    /// then up, into the repo, though the path read as text would end up outside it.</summary>
    [TestMethod]
    public void A_link_followed_by_dot_dot_is_resolved_as_the_system_does()
    {
        var repo = Repo();
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        Link(Path.Combine(outside, "keys"), Path.Combine(repo, "docs"));

        KeyPath(Path.Combine(outside, "keys", "..", "key.pem")).Problem.Should().Contain("inside the git repository");

        var away = Directory.CreateDirectory(Path.Combine(_folder, "away", "deep")).FullName;
        Link(Path.Combine(outside, "safe"), away);
        KeyPath(Path.Combine(outside, "safe", "..", "key.pem")).Path.Should().Be(Path.Combine(Real, "away", "key.pem"));
    }

    [TestMethod]
    public void An_existing_file_or_a_dangling_link_is_never_written_over()
    {
        File.WriteAllText(Path.Combine(_folder, "there.pem"), "");
        Link(Path.Combine(_folder, "dangling.pem"), Path.Combine(_folder, "nowhere"), file: true);

        KeyPath(Path.Combine(_folder, "there.pem")).Problem.Should().Contain("already exists");
        KeyPath(Path.Combine(_folder, "dangling.pem")).Problem.Should().Contain("already exists");
    }

    [TestMethod]
    public void A_missing_folder_is_refused()
    {
        KeyPath(Path.Combine(_folder, "none", "key.pem")).Problem.Should().Contain("doesn't exist");
    }

    [TestMethod]
    public void On_Windows_it_says_to_make_the_key_on_the_Mac()
    {
        LibrarySigning.KeyPath(Path.Combine(_folder, "key.pem"), onWindows: true).Problem.Should().StartWith("Make the key on the Mac");
    }

    // --- Signing over the published file ---

    [TestMethod]
    public void With_nothing_published_all_of_the_library_is_shown()
    {
        var plan = LibrarySigning.Plan(Lib(11), published: null, [], replaceUntrusted: false, NoBuiltIn);

        plan.Refusal.Should().BeNull();
        plan.Previous.Should().BeEmpty();
        plan.Serial.Should().Be(11);
    }

    [TestMethod]
    public void Signing_over_a_trusted_file_needs_a_higher_serial_and_shows_what_changed_since_it()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var published = SignedLibrary.Sign(key, Lib(11));

        var plan = LibrarySigning.Plan(Lib(12), published, keys, replaceUntrusted: false, NoBuiltIn);
        var same = LibrarySigning.Plan(Lib(11), published, keys, replaceUntrusted: false, NoBuiltIn);

        plan.Refusal.Should().BeNull();
        plan.Heading.Should().Be("What changed since the published library (serial 11 → 12, format 1):");
        plan.Previous.Should().Equal(Lib(11));
        same.Refusal.Should().StartWith("The library has serial 11, and the published library has 11. Raise the serial");
    }

    [TestMethod]
    public void Windows_catalog_updates_can_refresh_guidance_but_cannot_supply_registry_paths_or_removal_commands()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var original = PublishedLibraryTests.BuiltInBytes();
        var published = SignedLibrary.Sign(key, original);
        var next = JsonNode.Parse(original)!;
        next["serial"] = LibraryLoader.BuiltIn.Serial + 1;
        var settings = next["windowsSettings"]!;
        settings["notes"]!.AsArray().Add("Review the settings for your Windows edition.");
        var app = next["windowsApps"]![0]!;
        app["title"] = "Updated display name";

        SigningPlan Plan() => LibrarySigning.Plan(Encoding.UTF8.GetBytes(next.ToJsonString()), published, keys,
            replaceUntrusted: false, LibraryLoader.BuiltIn);

        Plan().Refusal.Should().BeNull();

        var action = settings["administrator"]![0]!.AsObject();
        action["path"] = @"HKLM\Software\Other";
        Plan().Refusal.Should().Contain("windowsSettings");
        action.Remove("path");
        app["command"] = "custom removal";
        Plan().Refusal.Should().Contain("windowsApps");
    }

    [TestMethod]
    public void A_library_without_a_readable_serial_is_refused()
    {
        LibrarySigning.Plan("{\"format\":1}"u8.ToArray(), null, [], replaceUntrusted: false, NoBuiltIn).Refusal.Should().StartWith("The library isn't a JSON object");
    }

    /// <summary>The whole path of replacing a key: sign with key 1, take key 1 out of the list, sign with key 2.</summary>
    [TestMethod]
    public void Replacing_a_key_goes_over_the_old_file_only_with_the_flag_and_shows_it_as_unverified()
    {
        using var first = NewKey();
        using var second = NewKey();
        string[] before = [SignedLibrary.PublicKey(first)];
        string[] after = [SignedLibrary.PublicKey(second)];

        // Key 1, trusted: the first library.
        LibrarySigning.Plan(Lib(11), null, before, replaceUntrusted: false, NoBuiltIn).Refusal.Should().BeNull();
        LibrarySigning.KeyProblem(first, before).Should().BeNull();
        var (published, signed) = LibrarySigning.Sign(first, Lib(11), before);
        signed.Library!.Serial.Should().Be(11);

        // Key 1 taken out, key 2 in: without the flag, the old file stops it, and the refusal names the flag.
        var blocked = LibrarySigning.Plan(Lib(12), published, after, replaceUntrusted: false, NoBuiltIn);
        blocked.Refusal.Should().Contain("doesn't verify").And.Contain(LibrarySigning.ReplaceUntrusted);

        // With it: the old file is shown as unverified, with the serial it claims, and still diffed.
        var plan = LibrarySigning.Plan(Lib(12), published, after, replaceUntrusted: true, NoBuiltIn);
        plan.Refusal.Should().BeNull();
        plan.Heading.Should().Contain("isn't signed by a key this checkout trusts").And.Contain("It claims serial 11, UNVERIFIED");
        plan.Previous.Should().Equal(Lib(11), "the diff is against the library inside the old file");

        LibrarySigning.KeyProblem(first, after).Should().Contain("isn't in src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs");
        LibrarySigning.KeyProblem(second, after).Should().BeNull();
        var (replacement, check) = LibrarySigning.Sign(second, Lib(12), after);
        check.Library!.KeyId.Should().Be(SignedLibrary.KeyId(SignedLibrary.PublicKey(second)));

        // The workflow's check: refused against the old file unless told to go over it.
        LibrarySigning.Verify(replacement!, published, after, replaceUntrusted: false).Problem.Should().Contain("the published library doesn't verify")
            .And.Contain(LibrarySigning.ReplaceUntrusted);
        var over = LibrarySigning.Verify(replacement!, published, after, replaceUntrusted: true);
        over.Library!.Serial.Should().Be(12);
        over.Note.Should().Contain("replaced without comparing serials");
        SignedLibrary.Open(published!, after).Library.Should().BeNull("installed copies with key 2 only refuse the old file");
    }

    /// <summary>The flag lets go of the serial comparison only, never of the file's own signature.</summary>
    [TestMethod]
    public void Verify_refuses_a_file_that_does_not_verify_even_with_the_flag()
    {
        using var key = NewKey();
        using var other = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];

        LibrarySigning.Verify(SignedLibrary.Sign(other, Lib(12)), null, keys, replaceUntrusted: true).Problem
            .Should().Be("it doesn't verify: its signature doesn't match any key this HermitCrab trusts");
    }

    [TestMethod]
    public void Verify_newer_than_needs_a_higher_serial_than_the_published_file()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var published = SignedLibrary.Sign(key, Lib(12));

        LibrarySigning.Verify(SignedLibrary.Sign(key, Lib(12)), published, keys, replaceUntrusted: true).Problem
            .Should().Be("its serial, 12, is no higher than the published library's 12; HermitCrab would refuse it");
        LibrarySigning.Verify(SignedLibrary.Sign(key, Lib(13)), published, keys, replaceUntrusted: false).Library!.Serial.Should().Be(13);
    }

    [TestMethod]
    public void An_unsigned_published_file_is_shown_whole_with_the_flag()
    {
        var plan = LibrarySigning.Plan(Lib(12), Encoding.UTF8.GetBytes("not a signed file"), [], replaceUntrusted: true, NoBuiltIn);

        plan.Previous.Should().Equal(Encoding.UTF8.GetBytes("not a signed file"));
        plan.Heading.Should().Contain("It claims no serial that can be read, UNVERIFIED");
    }

    // --- What the library itself must be ---

    [TestMethod]
    [DataRow("""{"format": 2, "serial": 11, "recipes": []}""", "It's library format 2")]
    [DataRow("""{"format": 1, "serial": 11, "recipes": {}}""", "Its recipes aren't a list.")]
    public void A_library_HermitCrab_would_refuse_is_never_signed(string json, string why)
    {
        LibrarySigning.Plan(Encoding.UTF8.GetBytes(json), null, [], replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().StartWith("HermitCrab would refuse this library.").And.Contain(why).And.EndWith("Nothing was signed.");
    }

    [TestMethod]
    [DataRow(""", "extra": []""", "", "extra: a kind of entry this HermitCrab doesn't know.")]
    [DataRow("", """{"id": "Not An Id", "version": 1, "title": "T", "description": "d", "packages": [{"os": "macos", "backend": "brew", "id": "a", "check": ["exit 0"]}]}""", "its id isn't one.")]
    [DataRow("", """{"id": "app", "version": 1, "surprise": true, "title": "T", "description": "d", "packages": [{"os": "macos", "backend": "brew", "id": "a", "check": ["exit 0"]}]}""", "recipes[0]")]
    public void A_library_HermitCrab_would_read_only_part_of_is_never_signed(string extra, string recipes, string why)
    {
        var library = Encoding.UTF8.GetBytes(LibraryFileTests.File(11, recipes: recipes, extra: extra));

        LibrarySigning.Plan(library, null, [], replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().StartWith("HermitCrab would leave part of this library out:").And.Contain(why);
    }

    [TestMethod]
    public void A_published_version_can_be_kept_and_added_to_but_never_changed_or_left_out()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var published = SignedLibrary.Sign(key, Lib(11, AppV1));

        LibrarySigning.Plan(Lib(12, $"{AppV1}, {AppV2}"), published, keys, replaceUntrusted: false, NoBuiltIn).Refusal.Should().BeNull();
        LibrarySigning.Plan(Lib(12, AppV1Changed), published, keys, replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().Be("The library changes recipe app@1 that the published library has. A version never changes or goes once it's out: give the change a new version. Nothing was signed.");
        LibrarySigning.Plan(Lib(12, AppV2), published, keys, replaceUntrusted: false, NoBuiltIn).Refusal
            .Should().StartWith("The library leaves out recipe app@1 that the published library has.");
    }

    [TestMethod]
    public void A_built_in_version_can_never_be_changed_or_left_out_even_with_nothing_published()
    {
        var builtIn = LibraryFileTests.Parse(LibraryFileTests.File(1, settings: LibraryFileTests.Setting, recipes: AppV1));
        var setting = LibraryFileTests.Setting;
        var settingChanged = setting.Replace("\"title\": \"X\"", "\"title\": \"Y\"", StringComparison.Ordinal);

        Plan(setting, AppV1).Refusal.Should().BeNull();
        Plan(setting, AppV1Changed).Refusal.Should().StartWith("The library changes recipe app@1 that the library built into HermitCrab has.");
        Plan(settingChanged, AppV1).Refusal.Should().StartWith("The library changes setting dock-x@1 that the library built into HermitCrab has.");
        Plan("", AppV1).Refusal.Should().StartWith("The library leaves out setting dock-x@1 that the library built into HermitCrab has.");

        SigningPlan Plan(string settings, string recipes) => LibrarySigning.Plan(
            Encoding.UTF8.GetBytes(LibraryFileTests.File(11, settings, recipes)), null, [], replaceUntrusted: false, builtIn);
    }

    /// <summary>After a key is lost or leaked, its file isn't trusted: what it says it published can't hold the
    /// replacement to anything, and a leaked key's own versions may have to go.</summary>
    [TestMethod]
    public void An_untrusted_published_file_holds_the_replacement_to_none_of_its_versions()
    {
        using var first = NewKey();
        using var second = NewKey();
        var published = SignedLibrary.Sign(first, Lib(11, AppV1));

        LibrarySigning.Plan(Lib(12, AppV1Changed), published, [SignedLibrary.PublicKey(second)], replaceUntrusted: true, NoBuiltIn).Refusal
            .Should().BeNull();
    }
}
