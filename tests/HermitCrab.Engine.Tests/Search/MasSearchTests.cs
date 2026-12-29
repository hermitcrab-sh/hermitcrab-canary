using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Search;

/// <summary><c>mas search</c> and <c>mas list</c> as the App Store's source in the Add screen's search. Their output is
/// built from mas's source: mas 6 pads its columns itself (<c>%{width}lu  %@  (%@)</c>, the name padded to the longest),
/// mas 7's wrapper script lines up the same three with <c>column -t</c>.</summary>
[TestClass]
public sealed class MasSearchTests
{
    // mas 6: the store numbers right-aligned to the longest, then the names padded to the longest.
    private const string Mas6Search = " 497799835  Xcode                     (26.2)\n1295203466  Microsoft Remote Desktop  (10.9.10)\n";

    // mas 7: jq pads the numbers the same way, and column -t puts two spaces between columns.
    private const string Mas7Search = " 497799835  Xcode                     (26.2)\n1295203466  Microsoft Remote Desktop  (10.9.10)\n 640199958  Developer                 (10.8.1)\n";

    private static FakeTransport Mac(string list = " 497799835  Xcode  (26.2)\n") =>
        new FakeTransport().Expect(c => c.Arguments is ["list"], Results.Ok(list));

    [TestMethod]
    [DataRow(Mas6Search, DisplayName = "mas 6")]
    [DataRow(Mas7Search, DisplayName = "mas 7")]
    public void Each_line_is_an_app_store_app_with_its_number_name_and_version(string output)
    {
        var hits = MasOutput.Parse(output);

        hits[0].Should().BeEquivalentTo(new
        {
            Id = "Xcode",
            Name = "Xcode",
            Version = "26.2",
            Homepage = "https://apps.apple.com/app/id497799835",
            Ref = new { Kind = PackageSourceKind.MasApp, AppStoreId = 497799835L },
        });
        hits[1].Should().BeEquivalentTo(new { Id = "Microsoft Remote Desktop", Version = "10.9.10", Ref = new { AppStoreId = 1295203466L } });
    }

    [TestMethod]
    public void The_version_is_the_last_bracketed_part_so_a_name_can_have_brackets_and_other_lines_are_left_out()
    {
        var hits = MasOutput.Parse("Warning: something mas says\n123  Foo (Beta)  (1.0)\n456  No Version Here\n0  Zero  (1)\n");

        hits.Select(h => (h.Id, h.Version, h.Ref.AppStoreId)).Should().Equal(("Foo (Beta)", "1.0", 123L));
    }

    [TestMethod]
    public void An_invisible_formatting_character_in_a_name_is_dropped_rather_than_shown()
    {
        var hit = MasOutput.Parse("310633997  \u200EWhatsApp\u200B Messenger  (26.1)\n").Single();

        (hit.Id, hit.Name).Should().Be(("WhatsApp Messenger", "WhatsApp Messenger"));
        RepoActions.PackageEntry(hit.Ref).Should().Be("mas \"WhatsApp Messenger\", id: 310633997");
    }

    [TestMethod]
    [DataRow("mas \"Xcode\", id: 497799835\n", 497799835L)]
    [DataRow("mas 'Xcode', id:497799835 # the IDE\n", 497799835L)]
    [DataRow("mas \"Xcode\" # id: 497799835\n", null, DisplayName = "an id in the comment isn't the line's")]
    [DataRow("mas \"Xcode\"\n", null)]
    public void A_mas_lines_store_number_is_read_from_its_options(string line, long? id) =>
        BrewfileParser.Parse(line).Entries.Single().AppStoreId.Should().Be(id);

    [TestMethod]
    public void An_app_store_app_is_never_linked_to_a_winget_package_since_its_line_carries_no_link()
    {
        var xcode = new PackageRef(PackageSourceKind.MasApp, "Xcode") { AppStoreId = 497799835 };
        var winget = new PackageRef(PackageSourceKind.Winget, "Microsoft.VisualStudio");

        (RepoActions.CanLink(xcode, winget), RepoActions.CanLink(winget, xcode), RepoActions.LinkEntry(xcode, winget)).Should().Be((false, false, (string?)null));
        RepoActions.CanLink(new PackageRef(PackageSourceKind.BrewCask, "visual-studio-code"), winget).Should().BeTrue();
    }

    [TestMethod]
    public async Task A_search_passes_the_query_as_its_value_keeps_mas_order_and_marks_what_mas_list_says_is_installed()
    {
        var transport = Mac().Expect(c => c.Arguments is ["search", ..], Results.Ok(Mas7Search));

        var result = await new MasSearchSource(transport).SearchAsync("--xcode");

        transport.Calls.Single(c => c.Arguments[0] == "search").Arguments.Should().Equal("search", "xcode");
        result.Outcome.Should().Be(SearchOutcome.Answered);
        result.Hits.Select(h => (h.Id, h.Installed)).Should().Equal(("Xcode", true), ("Microsoft Remote Desktop", false), ("Developer", false));
    }

    [TestMethod]
    public async Task Nothing_found_is_an_answer_with_no_results()
    {
        var transport = Mac().Expect(c => c.Arguments is ["search", ..],
            Results.Fail("Error: No apps found in the App Store for search term: hermitcrab-no-such-app"));

        var result = await new MasSearchSource(transport).SearchAsync("hermitcrab-no-such-app");

        result.Should().BeEquivalentTo(new { Outcome = SearchOutcome.Answered, Hits = Array.Empty<PackageHit>() });
    }

    [TestMethod]
    public async Task No_mas_is_unavailable_and_says_how_to_get_it_and_another_failure_says_why()
    {
        var missing = await new MasSearchSource(new FakeTransport().Expect(_ => true, Results.NotStarted())).SearchAsync("xcode");
        var failing = await new MasSearchSource(Mac().Expect(c => c.Arguments is ["search", ..], Results.Fail("Error: The network connection was lost."))).SearchAsync("xcode");

        missing.Should().BeEquivalentTo(new { Outcome = SearchOutcome.Unavailable, Message = "mas isn't installed here, so the App Store wasn't searched. brew install mas installs it." });
        failing.Outcome.Should().Be(SearchOutcome.Failed);
        failing.Message.Should().StartWith("mas search failed:").And.Contain("The network connection was lost.");
    }

    [TestMethod]
    public async Task Mas_is_found_in_homebrews_prefix_when_it_isnt_on_path()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Executable == "mas", Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/mas" && c.Arguments is ["search", ..], Results.Ok(Mas6Search))
            .Expect(c => c.Executable == "/opt/homebrew/bin/mas" && c.Arguments is ["list"], Results.Ok(""));

        var result = await new MasSearchSource(transport).SearchAsync("xcode");

        result.Hits.Select(h => (h.Id, h.Installed)).Should().Equal(("Xcode", false), ("Microsoft Remote Desktop", false));
    }

    [TestMethod]
    public async Task A_list_mas_cant_give_leaves_installed_unknown()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments is ["list"], Results.Fail("Error: no Spotlight index"))
            .Expect(c => c.Arguments is ["search", ..], Results.Ok(Mas6Search));

        var result = await new MasSearchSource(transport).SearchAsync("xcode");

        result.Hits.Should().AllSatisfy(h => h.Installed.Should().BeNull());
    }

    [TestMethod]
    [DataRow(TargetOs.MacOS, "", new[] { "Homebrew", "App Store", "mise" })]
    [DataRow(TargetOs.MacOS, "brew", new[] { "mise" })]
    [DataRow(TargetOs.Linux, "", new[] { "Homebrew", "mise" })]
    [DataRow(TargetOs.Windows, "", new[] { "WinGet", "mise" })]
    public void The_app_store_is_searched_on_a_mac_after_homebrew_whose_brewfile_lists_its_apps(TargetOs os, string disabled, string[] sources)
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Os = os };
        var context = new CheckContext(transport, transport.Target, "/repo", new FleetState("t"))
        {
            DisabledBackends = new HashSet<string>(disabled.Length > 0 ? new[] { disabled } : Array.Empty<string>(), StringComparer.OrdinalIgnoreCase),
        };

        PackageSearch.For(new Workspace(context, [], []), new FakeDownloader()).Sources.Select(s => s.Name).Should().Equal(sources);
    }

    [TestMethod]
    [DataRow("Xcode", 497799835L, true)]
    [DataRow("Microsoft Remote Desktop", 1295203466L, true)]
    [DataRow("1Password 7 - Password Manager", 1333542190L, true)]
    [DataRow("Pixelmator Pro", 1289583905L, true)]
    [DataRow("Bad \"Quote\"", 1L, false)]
    [DataRow("Back\\slash", 1L, false)]
    [DataRow("Interpolate #{x}", 1L, false)]
    [DataRow(" Leading", 1L, false)]
    [DataRow("Line\nbreak", 1L, false)]
    [DataRow("Xcode", 0L, false)]
    public void An_app_is_written_as_its_name_in_a_ruby_string_with_its_store_number(string name, long id, bool writable)
    {
        var app = new PackageRef(PackageSourceKind.MasApp, name) { AppStoreId = id };

        app.IsWritable.Should().Be(writable);
        (app.Backend, app.BrewfileWord, app.KindLabel, app.SourceLabel).Should().Be((PackageBackend.Brew, "mas", "mas", "Mac App Store"));
        new PackageRef(PackageSourceKind.MasApp, "Xcode").IsWritable.Should().BeFalse("an app is installed by its number");
    }

    [TestMethod]
    public void Its_entry_is_the_brewfile_line_brew_bundle_reads()
    {
        var xcode = new PackageRef(PackageSourceKind.MasApp, "Xcode") { AppStoreId = 497799835 };

        RepoActions.PackageEntry(xcode).Should().Be("mas \"Xcode\", id: 497799835");
        BrewfileParser.Parse(RepoActions.PackageEntry(xcode) + "\n").Entries.Single().Should().BeEquivalentTo(new { Id = "Xcode", Subtype = "mas" });
    }
}
