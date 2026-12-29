using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class MiseBackendTests
{
    private static readonly IReadOnlyList<CatalogItem> Items = BuildCatalog("items: []", MiseConfigParser.Parse(Fixture.Read("mise/config.toml")));

    private static bool IsList(CommandRequest c) => c.Arguments is ["ls", ..];

    private static bool IsOutdated(CommandRequest c) => c.Arguments is ["outdated", ..];

    private static FakeTransport Machine(CliResult? outdated = null) => new FakeTransport()
        .Expect(IsList, Results.Ok(Fixture.Read("mise/ls-global.json")))
        .Expect(IsOutdated, outdated ?? Results.Ok(Fixture.Read("mise/outdated.json")));

    [TestMethod]
    public async Task Each_tool_is_judged_by_what_the_repos_config_asks_for_against_what_mise_has()
    {
        var results = ById(await new MiseBackend().CheckAsync(Items, Context(Machine())));

        results.Should().BeEquivalentTo(new Dictionary<string, (ItemState, string)>
        {
            ["node"] = (ItemState.Ok, "Installed."),
            ["python"] = (ItemState.Missing, "Not installed (python \"3.13\" in mise's config)."),
            ["go"] = (ItemState.Drifted, "mise's config here asks for \"1.24\"; the repo's asks for \"1.25\"."),
            ["ripgrep"] = (ItemState.Ok, "Installed."),
            ["npm:prettier"] = (ItemState.Ok, "Installed."),
            ["usage"] = (ItemState.Missing,
                "Not in mise's config on this machine (~/.config/mise/config.toml); a fix writes the repo's config and runs mise install."),
            ["cargo:eza"] = (ItemState.Missing, "Not installed (cargo:eza \"0.23\" in mise's config)."),
        });
    }

    [TestMethod]
    public async Task Asks_mise_only_from_home_and_never_installs_or_upgrades()
    {
        var transport = Machine();

        await new MiseBackend().CheckAsync(Items, Context(transport));

        var list = transport.Calls.Should().ContainSingle(c => IsList(c)).Which;
        list.Executable.Should().Be("mise");
        list.Arguments.Should().Equal("ls", "--global", "--json");
        list.WorkingDirectory.Should().Be("/Users/tester", "a project's mise.toml where HermitCrab started mustn't count");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("install") || c.Arguments.Contains("upgrade") || c.Arguments.Contains("use"));
    }

    [TestMethod]
    public async Task An_installed_tool_gets_mises_newest_within_its_request_and_the_update_mark()
    {
        var results = (await new MiseBackend().CheckAsync(Items, Context(Machine()))).ToDictionary(r => r.Id);

        results["node"].Version.Should().BeEquivalentTo(new PackageVersion("22.11.0", "22.12.0", true) { Index = "mise" });
        results["ripgrep"].Version.Should().BeEquivalentTo(
            new PackageVersion("15.1.0", "15.1.0", false) { Index = "mise" }, "mise outdated leaves out what's up to date");
        results["python"].Version.Should().BeNull("only an installed tool has versions");
    }

    [TestMethod]
    public async Task Without_an_answer_from_mise_outdated_the_newest_is_unknown_and_the_verdict_stands()
    {
        var results = (await new MiseBackend().CheckAsync(Items, Context(Machine(Results.Fail("network unreachable"))))).ToDictionary(r => r.Id);

        results["node"].State.Should().Be(ItemState.Ok);
        results["node"].Version.Should().BeEquivalentTo(new PackageVersion("22.11.0", null, false) { Index = "mise" });
    }

    [TestMethod]
    public async Task A_hung_mise_outdated_doesnt_hold_up_the_verdict_and_is_stopped()
    {
        var transport = new HangingTransport(Machine(), IsOutdated);
        var backend = new MiseBackend { VersionsGrace = TimeSpan.FromMilliseconds(50) };

        var results = await backend.CheckAsync(Items, Context(Machine()) with { Transport = transport });

        results.Single(r => r.Id == "node").Version!.Newest.Should().BeNull();
        transport.HungCommandCancelled.Should().BeTrue();
    }

    [TestMethod]
    public async Task Finds_mise_outside_path_and_says_so_when_it_is_nowhere()
    {
        var found = new FakeTransport()
            .Expect(c => c.Executable == "mise", Results.NotStarted())
            .Expect(c => c.Executable == "/Users/tester/.local/bin/mise" && IsList(c), Results.Ok(Fixture.Read("mise/ls-global.json")));

        (await new MiseBackend().CheckAsync(Items, Context(found))).Should().Contain(r => r.Id == "node" && r.State == ItemState.Ok);

        var nowhere = new FakeTransport().Expect(_ => true, Results.NotStarted());
        var results = await new MiseBackend().CheckAsync(Items, Context(nowhere));

        results.Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "mise isn't installed here (couldn't start it).");
        nowhere.Calls.Where(IsList).Select(c => c.Executable).Should().Equal(
            "mise", "/Users/tester/.local/bin/mise", "/opt/homebrew/bin/mise", "/usr/local/bin/mise",
            "/home/linuxbrew/.linuxbrew/bin/mise", "/Users/tester/.cargo/bin/mise");
    }

    [TestMethod]
    public async Task A_timeout_an_error_or_unreadable_output_is_check_failed_never_missing()
    {
        async Task<IReadOnlyList<ItemResult>> Check(CliResult list) =>
            await new MiseBackend().CheckAsync(Items, Context(new FakeTransport().Expect(IsList, list)));

        (await Check(Results.TimedOut())).Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "mise didn't answer in time and was stopped.");
        (await Check(Results.Fail("mise ERROR error parsing config file: ~/.config/mise/config.toml\nmore")))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "mise ERROR error parsing config file: ~/.config/mise/config.toml");
        (await Check(Results.Ok("Tool  Version\nnode  22.11.0\n")))
            .Should().OnlyContain(r => r.State == ItemState.CheckFailed && r.Summary == "mise ls didn't print the JSON HermitCrab reads.");
    }

    [TestMethod]
    public async Task A_spec_package_not_in_mises_config_is_check_failed_without_running_mise()
    {
        var items = BuildCatalog("items:\n  - id: zig\n    kind: package\n    backend: mise\n", MiseConfigParser.Parse("[tools]\n"));
        var transport = new FakeTransport();

        var result = (await new MiseBackend().CheckAsync(items, Context(transport))).Should().ContainSingle().Which;

        result.State.Should().Be(ItemState.CheckFailed);
        result.Summary.Should().Be("Not in mise's config (~/.config/mise/config.toml), so mise doesn't check it. Add it under [tools].");
        transport.Calls.Should().BeEmpty();
    }

    [TestMethod]
    public void A_tool_is_found_by_its_full_or_short_name_but_not_by_a_longer_one()
    {
        var list = MiseList.Parse(Results.Ok("""
            { "aqua:jqlang/jq": [ { "version": "1.8.1", "requested_version": "1.8", "installed": true } ],
              "golang": [ { "version": "1.25.0", "requested_version": "1.25", "installed": true } ] }
            """));

        list.Find("jq").Should().ContainSingle().Which.Version.Should().Be("1.8.1");
        list.Find("aqua:jqlang/jq").Should().ContainSingle();
        list.Find("go").Should().BeEmpty("golang isn't go");
    }

    [TestMethod]
    public void A_config_without_a_version_is_ok_when_mise_has_what_its_config_asks_for()
    {
        var item = Item(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise }, new NativeEntry("ripgrep"));
        var list = MiseList.Parse(Results.Ok("""{ "ripgrep": [ { "version": "15.1.0", "requested_version": "15", "installed": true } ] }"""));

        MiseBackend.Judge(item, list, null).State.Should().Be(ItemState.Ok);
    }
}
