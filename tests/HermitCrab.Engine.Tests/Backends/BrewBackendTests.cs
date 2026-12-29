using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class BrewBackendTests
{
    private static readonly IReadOnlyList<CatalogItem> Items = BuildCatalog("items: []", BrewfileParser.Parse(Fixture.Read("brew/Brewfile")));

    private static bool IsBundleCheck(CommandRequest c) => c.Arguments is ["bundle", "check", ..];

    [TestMethod]
    public async Task Recorded_check_marks_exactly_the_arrowed_packages_missing()
    {
        var transport = new FakeTransport().Expect(IsBundleCheck, Results.Fail(Fixture.Read("brew/check-missing.stderr.txt")));

        var results = ById(await new BrewBackend().CheckAsync(Items, Context(transport)));

        results.Should().BeEquivalentTo(new Dictionary<string, (ItemState, string)>
        {
            ["asciiquarium"] = (ItemState.Ok, "Installed."),
            ["cowsay"] = (ItemState.Missing, "Not installed (brew \"cowsay\" in the Brewfile)."),
            ["claude-code"] = (ItemState.Ok, "Installed."),
            ["hermitcrab-no-such-cask"] = (ItemState.Missing, "Not installed (cask \"hermitcrab-no-such-cask\" in the Brewfile)."),
        });
    }

    [TestMethod]
    public async Task Asks_only_whether_installed_never_updates_and_reads_the_repos_brewfile()
    {
        var transport = new FakeTransport().Expect(IsBundleCheck, Results.Ok(Fixture.Read("brew/check-ok.stdout.txt")));

        var results = await new BrewBackend().CheckAsync(Items, Context(transport));

        results.Should().OnlyContain(r => r.State == ItemState.Ok);
        var call = transport.Calls.Should().ContainSingle(c => IsBundleCheck(c)).Which;
        call.Executable.Should().Be("brew");
        call.Arguments.Should().Equal("bundle", "check", "--verbose", "--no-upgrade", "--file=/repo/Brewfile");
        transport.Calls.Should().OnlyContain(c => c.Environment!["HOMEBREW_NO_AUTO_UPDATE"] == "1")
            .And.NotContain(c => c.Arguments.Contains("update") || c.Arguments.Contains("upgrade"));
    }

    /// <summary>A Brewfile from <c>brew bundle dump</c> has <c>restart_service: :changed</c> on each started service,
    /// and for those the check asks <c>brew services</c>, which won't run under tmux when the clipboard doesn't work.</summary>
    [TestMethod]
    public async Task The_check_runs_homebrew_as_if_outside_tmux()
    {
        var transport = new FakeTransport().Expect(IsBundleCheck, Results.Ok(Fixture.Read("brew/check-ok.stdout.txt")));

        await new BrewBackend().CheckAsync(Items, Context(transport));

        transport.Calls.Single(IsBundleCheck).RemovedEnvironment.Should().BeEquivalentTo("TMUX", "HOMEBREW_TMUX");
    }

    [TestMethod]
    public async Task An_invalid_brewfile_is_check_failed_with_brews_error_not_ok()
    {
        var transport = new FakeTransport().Expect(IsBundleCheck, Results.Fail(Fixture.Read("brew/check-invalid.stderr.txt")));

        var results = await new BrewBackend().CheckAsync(Items, Context(transport));

        results.Should().HaveCount(4).And.OnlyContain(r => r.State == ItemState.CheckFailed);
        results[0].Summary.Should().Be("Error: Invalid Brewfile: /repo/Bad.Brewfile:2: syntax error found");
        results[0].Detail.Should().Contain("expected a matching `)`");
    }

    [TestMethod]
    public async Task Finds_brew_outside_path_and_says_so_when_it_is_nowhere()
    {
        var found = new FakeTransport()
            .Expect(c => c.Executable == "brew", Results.NotStarted())
            .Expect(c => c.Executable == "/opt/homebrew/bin/brew", Results.Ok(Fixture.Read("brew/check-ok.stdout.txt")));

        (await new BrewBackend().CheckAsync(Items, Context(found))).Should().OnlyContain(r => r.State == ItemState.Ok);

        var nowhere = new FakeTransport().Expect(_ => true, Results.NotStarted());
        var results = await new BrewBackend().CheckAsync(Items, Context(nowhere));

        results.Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "brew isn't installed here (couldn't start it).");
        nowhere.Calls.Where(IsBundleCheck).Select(c => c.Executable).Should().Equal(
            "brew", "/opt/homebrew/bin/brew", "/usr/local/bin/brew", "/home/linuxbrew/.linuxbrew/bin/brew");
    }

    [TestMethod]
    public async Task A_timeout_is_check_failed_not_missing()
    {
        var transport = new FakeTransport().Expect(IsBundleCheck, Results.TimedOut());

        (await new BrewBackend().CheckAsync(Items, Context(transport)))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "brew didn't answer in time and was stopped.");
    }

    [TestMethod]
    public async Task A_spec_package_not_in_the_brewfile_is_check_failed_without_running_brew()
    {
        var items = BuildCatalog("items:\n  - id: wezterm\n    kind: package\n    backend: brew\n", BrewfileParser.Parse(""));
        var transport = new FakeTransport();

        var result = (await new BrewBackend().CheckAsync(items, Context(transport))).Should().ContainSingle().Which;

        result.State.Should().Be(ItemState.CheckFailed);
        result.Summary.Should().Be("Not in the Brewfile, so brew bundle doesn't check it. Add it to the Brewfile.");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void Matching_uses_the_whole_trailing_name_so_go_is_not_mongo()
    {
        var check = BrewBundleCheck.Parse(Results.Fail("→ Formula mongo needs to be installed.\n→ App Bob's Tool needs to be installed.\n"));

        check.IsMissing(new NativeEntry("go")).Should().BeFalse();
        check.IsMissing(new NativeEntry("mongo")).Should().BeTrue();
        check.IsMissing(new NativeEntry("Bob's Tool")).Should().BeTrue("mas app names contain spaces");
        check.IsMissing(new NativeEntry("some/tap/mongo")).Should().BeTrue("brew may print a tap's package by its short name");
    }

    /// <summary>A machine's profile has its own Brewfile; each file gets its own brew bundle check, and versions, which
    /// are the machine's, are read once for both.</summary>
    [TestMethod]
    public async Task The_shared_brewfile_and_the_profiles_are_checked_each_against_its_own_file()
    {
        var items = BuildCatalog("items: []",
            BrewfileParser.Parse("brew \"asciiquarium\"\n", "Brewfile"),
            BrewfileParser.Parse("brew \"gh\"\nbrew \"jq\"\n", "Brewfile.standard").ForProfile("standard"));
        var transport = new FakeTransport()
            .Expect(c => IsBundleCheck(c) && c.Arguments.Contains("--file=/repo/Brewfile"), Results.Ok())
            .Expect(c => IsBundleCheck(c) && c.Arguments.Contains("--file=/repo/Brewfile.standard"),
                Results.Fail("→ Formula jq needs to be installed or updated.\nSatisfy missing dependencies with `brew bundle install`.\n"))
            .Expect(c => c.Arguments is ["info", "--json=v2", "--installed"], Results.Ok(Fixture.Read("brew/info-installed.json")))
            .Expect(c => c.Executable == "/bin/sh", Results.Ok("1794191885\n"));

        var results = (await new BrewBackend().CheckAsync(items, Context(transport))).ToDictionary(r => r.Id);

        results["asciiquarium"].State.Should().Be(ItemState.Ok);
        results["jq"].Summary.Should().Be("Not installed (brew \"jq\" in the Brewfile.standard).");
        results["gh"].State.Should().Be(ItemState.Ok);
        results["gh"].Version.Should().NotBeNull("a profile's package has its version, as a shared one does");
        results["asciiquarium"].Version.Should().NotBeNull();
        transport.Calls.Count(IsBundleCheck).Should().Be(2);
        transport.Calls.Count(c => c.Arguments.Contains("info")).Should().Be(1, "versions are the machine's, read once");
    }
}
