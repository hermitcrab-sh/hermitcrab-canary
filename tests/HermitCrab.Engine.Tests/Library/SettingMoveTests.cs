using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>A newer version of a library setting the repo pins (<c>tweak: id@N</c>): reviewed with its check and its
/// script, and moved only on a yes, when its script can be replaced cleanly and Undo still puts back what was there.</summary>
[TestClass]
public sealed class SettingMoveTests
{
    private const string Spec = "/repo/hermitcrab.yaml";

    private static readonly Tweak First = LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef("desktop-createdesktop", 1));

    // Version 2 checks and sets it another way, and saves the same value first.
    private static readonly Tweak Second = First with
    {
        Version = 2,
        Check = First.Check.Replace("grep -qxF", "grep -qx", StringComparison.Ordinal),
        Set = First.Set.Replace("-bool \"false\"", "-bool false", StringComparison.Ordinal),
    };

    private static LibraryFile With(Tweak tweak) => LibraryLoader.BuiltIn with { Settings = [.. LibraryLoader.BuiltIn.Settings, tweak] };

    private static FakeTransport Transport() => new FakeTransport().WithFile(Spec, "items: []\n");

    private static RepoActions Actions(FakeTransport transport, LibraryFile? library = null) =>
        new(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), [], [])) { Library = library };

    // The setting as Add writes it from the library, at version 1.
    private static async Task<CatalogItem> AddedAsync(FakeTransport transport)
    {
        (await Actions(transport).AddItemAsync(ItemKind.Setting, First.Id, null, First.Check, First.Set, tweak: First.Id)).Problem.Should().BeNull();
        return Read(transport);
    }

    private static CatalogItem Read(FakeTransport transport) => new(SpecLoader.Parse(transport.Files[Spec]).Spec!.Items.Single(), null) { InSpec = true };

    private static string ScriptOf(FakeTransport transport, CatalogItem item) => transport.Files["/repo/" + item.Item.Apply];

    [TestMethod]
    public async Task The_review_shows_the_check_and_the_script_and_writes_nothing()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        var before = new Dictionary<string, string>(transport.Files);

        var review = await Actions(transport, With(Second)).ReviewNewerAsync(item);

        review!.Title.Should().Be("Move desktop-createdesktop to desktop-createdesktop@2?");
        review.Refusal.Should().BeNull();
        review.Details.Should().Contain("Undo still puts back what was there before HermitCrab set it: the new version saves the same value first.")
            .And.Contain("  check:").And.Contain("  set:");
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task Accepting_moves_the_check_the_pin_and_the_script_together()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        var script = ScriptOf(transport, item);
        var library = With(Second);

        var result = await Actions(transport, library).AcceptNewerAsync(item, Second.Ref);

        result.Problem.Should().BeNull();
        var moved = Read(transport);
        (moved.Item.Tweak, moved.Item.TweakVersion, moved.Item.Check).Should().Be((First.Id, 2, Second.Check));
        TweakCatalog.ForSetting(moved.Item, TargetOs.MacOS, library).Should().BeSameAs(Second, "its check is version 2's");
        ScriptOf(transport, moved).Should().Be(script.Replace(First.Set, Second.Set, StringComparison.Ordinal));
        script.Should().Contain(First.Set, "the test's replace has to have had something to replace");
    }

    [TestMethod]
    public async Task A_version_that_saves_a_different_value_first_is_refused_since_undo_couldnt_put_it_back()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        var before = new Dictionary<string, string>(transport.Files);
        var elsewhere = Second with { Undo = First.Undo! with { Key = "ShowDesktop" } };

        var review = await Actions(transport, With(elsewhere)).ReviewNewerAsync(item);
        var result = await Actions(transport, With(elsewhere)).AcceptNewerAsync(item, elsewhere.Ref);

        review!.Refusal.Should().Be("Version 2 saves a different value before it sets one, so Undo couldn't put back what was there before. To use it, remove desktop-createdesktop and add it again from the library.");
        result.Problem.Should().Be(review.Refusal);
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task A_script_changed_by_hand_is_kept_and_nothing_is_written()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);
        transport.WithFile("/repo/" + item.Item.Apply, ScriptOf(transport, item) + "echo mine\n");
        var before = new Dictionary<string, string>(transport.Files);

        var result = await Actions(transport, With(Second)).AcceptNewerAsync(item, Second.Ref);

        result.Problem.Should().Be($"{item.Item.Apply} isn't the script HermitCrab wrote for desktop-createdesktop@1 (it's missing or was changed), so it's kept and nothing was written.");
        transport.Files.Should().Equal(before);
    }

    [TestMethod]
    public async Task Accepting_refuses_a_version_that_isnt_higher()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);

        var result = await Actions(transport, With(Second)).AcceptNewerAsync(item, First.Ref);

        result.Problem.Should().Be("desktop-createdesktop@1 isn't a newer version of desktop-createdesktop, so nothing was written.");
        Read(transport).Item.TweakVersion.Should().Be(1);
    }

    [TestMethod]
    public void A_setting_on_the_newest_version_is_offered_no_lower_one()
    {
        var item = new CatalogItem(SpecLoader.Parse($"items:\n  - id: desktop\n    kind: setting\n    os: macos\n    check: '{Second.Check}'\n    apply: a.sh\n    tweak: {Second.Ref}\n").Spec!.Items.Single(), null) { InSpec = true };

        TweakCatalog.ForSetting(item.Item, TargetOs.MacOS, With(Second)).Should().BeSameAs(Second, "the test has to pin version 2");
        RepoActions.NewerFor(item, With(Second)).Should().BeNull("version 1 is lower, and a pin never moves down");
    }

    [TestMethod]
    public async Task No_newer_version_is_offered_with_only_the_one_it_pins()
    {
        var transport = Transport();
        var item = await AddedAsync(transport);

        RepoActions.NewerFor(item, LibraryLoader.BuiltIn).Should().BeNull();
        RepoActions.NewerFor(item, With(Second)).Should().Be(Second.Ref);
    }

    /// <summary>A repo that added a key repeat or trackpad choice before its newest version, as a HermitCrab then wrote it:
    /// the newest is offered and taking it replaces the script with one that activates the value (by macOS's own stat and
    /// id). The script's content changes, so chezmoi's next apply runs it again, which activates it on a Mac whose saved
    /// value already matches.</summary>
    [TestMethod]
    [DataRow("keyboard-key-repeat-rate-fast", 1, 3)]
    [DataRow("keyboard-key-repeat-rate-fast", 2, 3)]
    [DataRow("keyboard-repeat-delay-short", 2, 3)]
    [DataRow("trackpad-firstclickthreshold-2", 1, 2)]
    [DataRow("trackpad-dragging", 1, 2)]
    [DataRow("trackpad-draglock", 1, 2)]
    [DataRow("trackpad-trackpadthreefingerdrag", 1, 2)]
    public async Task A_choice_pinned_at_an_earlier_version_moves_to_the_version_that_activates_it(string id, int from, int to)
    {
        var (first, newest) = (Version(id, from), Version(id, to));
        var (transport, item, before) = Pinned(first, first.Title);

        RepoActions.NewerFor(item, LibraryLoader.BuiltIn).Should().Be(newest.Ref);
        var review = await Actions(transport, LibraryLoader.BuiltIn).ReviewNewerAsync(item);
        review!.Refusal.Should().BeNull();
        var result = await Actions(transport, LibraryLoader.BuiltIn).AcceptNewerAsync(item, newest.Ref);

        result.Problem.Should().BeNull();
        var moved = Read(transport);
        (moved.Item.TweakVersion, moved.Item.Check, moved.Item.Note).Should().Be((to, first.Check, newest.Title));
        var script = ScriptOf(transport, moved);
        script.Should().Be(before.Replace(first.Set, newest.Set, StringComparison.Ordinal)).And.NotBe(before);
        script.Should().Contain(SettingUndo.ActivateScript).And.Contain(SettingUndo.SaveScript(newest.Undo!, TargetOs.MacOS))
            .And.Contain("$(/usr/bin/stat -f %Su /dev/console)").And.Contain("$(/usr/bin/id -un)");
    }

    /// <summary>Add writes the picker's title as the item's note. Version 1 of a key repeat choice gave the wrong time, so
    /// a note that still reads that title becomes the new one, which the review says; a note the person wrote stays, and
    /// the review doesn't mention it.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Moving_rewrites_the_note_only_while_it_is_the_old_title(bool asAdded)
    {
        var (first, newest) = (Version("keyboard-key-repeat-rate-fast", 1), Version("keyboard-key-repeat-rate-fast", 3));
        (first.Title, newest.Title).Should().Be(("Key repeat rate · Fast (30 ms)", "Key repeat rate · Fast (33 ms)"));
        var note = asAdded ? first.Title : "Key repeat rate · Fast (30 ms), as on my old Mac";
        var (transport, item, _) = Pinned(first, note);

        var review = await Actions(transport, LibraryLoader.BuiltIn).ReviewNewerAsync(item);
        var result = await Actions(transport, LibraryLoader.BuiltIn).AcceptNewerAsync(item, newest.Ref);

        const string says = "Its note, the old title, becomes the new one: Key repeat rate · Fast (33 ms).";
        if (asAdded)
        {
            review!.Details.Should().Contain(says);
        }
        else
        {
            review!.Details.Should().NotContain(d => d.StartsWith("Its note", StringComparison.Ordinal));
        }

        result.Problem.Should().BeNull();
        Read(transport).Item.Note.Should().Be(asAdded ? newest.Title : note);
    }

    private static Tweak Version(string id, int version) => LibraryLoader.BuiltIn.Settings.Single(t => t.Ref == new LibraryRef(id, version));

    // The setting at `tweak`'s version, with `note`, and the script a HermitCrab wrote for it then.
    private static (FakeTransport Transport, CatalogItem Item, string Script) Pinned(Tweak tweak, string note)
    {
        var apply = $".chezmoiscripts/run_onchange_{tweak.Id}.sh.tmpl";
        var transport = Transport();
        transport.WithFile(Spec, RepoActions.WithItem("items: []\n", ItemKind.Setting, tweak.Id, note, tweak.Check, TargetOs.MacOS, apply, tweak.Ref.ToString()));
        var script = RepoActions.SetScript(SettingUndo.SaveScript(tweak.Undo!, TargetOs.MacOS) + "\n" + tweak.Set, TargetOs.MacOS);
        transport.WithFile("/repo/" + apply, script);
        var item = Read(transport);
        (item.Item.TweakVersion, item.Item.Note).Should().Be((tweak.Version, note));
        return (transport, item, script);
    }
}
