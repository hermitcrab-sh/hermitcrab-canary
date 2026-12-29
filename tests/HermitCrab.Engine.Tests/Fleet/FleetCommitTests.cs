using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;

namespace HermitCrab.Engine.Tests.Fleet;

[TestClass]
public sealed class FleetCommitTests
{
    private static Workspace Build(FakeTransport transport) =>
        new(new CheckContext(transport, transport.Target, "/repo", new FleetState("test-mac")), [], []);

    private const string File = "fleet/test-mac.yaml";

    [TestMethod]
    public async Task Adds_and_commits_only_the_fleet_file()
    {
        var transport = new FakeTransport()
            .Expect("git", ["-C", "/repo", "add"], Results.Ok())
            .Expect("git", ["-C", "/repo", "status"], Results.Ok($" M {File}\n"))
            .Expect("git", ["-C", "/repo", "commit"], Results.Ok());

        var commit = await Build(transport).CommitFleetAsync("Tick x on test-mac");

        commit.Should().Be(new FleetCommit(true, null));
        transport.Calls.Select(c => c.Arguments).Should().SatisfyRespectively(
            add => add.Should().Equal("-C", "/repo", "add", "--", File),
            status => status.Should().Equal("-C", "/repo", "status", "--porcelain", "--", File),
            commit => commit.Should().Equal("-C", "/repo", "commit", "-m", "Tick x on test-mac", "--only", "--", File));
    }

    [TestMethod]
    public async Task With_nothing_changed_it_doesnt_commit_and_isnt_a_problem()
    {
        var transport = new FakeTransport()
            .Expect("git", ["-C", "/repo", "add"], Results.Ok())
            .Expect("git", ["-C", "/repo", "status"], Results.Ok(""));

        var commit = await Build(transport).CommitFleetAsync("Tick x");

        commit.Should().Be(new FleetCommit(false, null));
        transport.Calls.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task A_repo_git_wont_work_in_is_reported_in_gits_words()
    {
        var transport = new FakeTransport()
            .Expect("git", ["-C", "/repo", "add"], Results.Fail("fatal: not a git repository\nmore detail"));

        var commit = await Build(transport).CommitFleetAsync("Tick x");

        commit.Should().Be(new FleetCommit(false, "fatal: not a git repository"));
    }

    [TestMethod]
    public async Task A_failed_commit_is_reported_rather_than_thrown()
    {
        var transport = new FakeTransport()
            .Expect("git", ["-C", "/repo", "add"], Results.Ok())
            .Expect("git", ["-C", "/repo", "status"], Results.Ok($" M {File}\n"))
            .Expect("git", ["-C", "/repo", "commit"], Results.Fail("Author identity unknown"));

        var commit = await Build(transport).CommitFleetAsync("Tick x");

        commit.Should().Be(new FleetCommit(false, "Author identity unknown"));
    }
}
