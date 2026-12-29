using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>"Set up this machine": one chezmoi apply with the terminal, then every item checked again.</summary>
[TestClass]
public sealed class MachineSetupTests
{
    private const string CapsScript = ".chezmoiscripts/run_onchange_caps.sh";

    private static readonly CatalogItem Caps = Item(new SpecItem("caps", ItemKind.Setting) { Check = "true", Apply = CapsScript });
    private static readonly CatalogItem Signin = Item(new SpecItem("signin", ItemKind.Manual));
    private static readonly CatalogItem WindowsOnly = Item(new SpecItem("winonly", ItemKind.Setting) { Check = "true", Os = [Engine.Transport.TargetOs.Windows] });

    /// <summary>Answers from <paramref name="answer"/>, asked each time, so a test can change the machine between checks.</summary>
    private sealed class Answering(Func<CatalogItem, ItemState> answer) : IBackend
    {
        public string Name => "scripted";

        public bool Handles(CatalogItem item) => true;

        public Task<IReadOnlyList<ItemResult>> CheckAsync(IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ItemResult>>([.. items.Select(i => new ItemResult(i, answer(i), $"{i.Id} is {answer(i)}"))]);
    }

    private sealed record Rig(FakeTransport Transport, Workspace Workspace, Func<bool> Applied);

    /// <summary>caps is missing until chezmoi applies; signin is a manual step nobody has ticked.</summary>
    private static Rig Machine(bool applyFails = false, ItemState capsAfter = ItemState.Ok, string status = "")
    {
        var applied = false;
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(status))
            .Expect(c => c.Arguments.Contains("managed"), Results.Ok(CapsScript + "\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": { "/Users/tester/.chezmoiscripts/caps.sh": {} }, "scriptState": {} }"""))
            .Expect(c => c.Arguments.Contains("delete"), Results.Ok())
            .Expect(c => c.Arguments.Contains("apply"), _ => { applied = true; return applyFails ? Results.Fail("", 1) : Results.Ok(); });
        var checker = new Checker([new Answering(i => i.Kind == ItemKind.Manual ? ItemState.Manual : applied ? capsAfter : ItemState.Missing)]);
        var workspace = new Workspace(Context(transport), [Caps, Signin, WindowsOnly], [], checker: checker);
        return new Rig(transport, workspace, () => applied);
    }

    [TestMethod]
    public async Task It_clears_the_drifted_scripts_state_then_runs_one_whole_apply_with_the_terminal()
    {
        var rig = Machine();

        var plan = await MachineSetup.PlanAsync(rig.Workspace);
        rig.Applied().Should().BeFalse("planning changes nothing");
        var outcome = await MachineSetup.ApplyAsync(rig.Workspace, plan, terminal: true);

        var calls = rig.Transport.Calls.ToList();
        calls.Should().ContainSingle(c => c.Arguments.Contains("delete")).Which.Arguments.Should().Contain("--key=/Users/tester/.chezmoiscripts/caps.sh");
        var apply = calls.Single(c => c.Arguments.Contains("apply"));
        apply.Arguments.Should().Equal(["--source", "/repo", "apply"],
            "the whole source, so every script chezmoi hasn't run yet runs too; no --force, and the terminal for chezmoi to ask about a file changed here");
        apply.Interactive.Should().BeTrue("Homebrew's casks and the .pkg installers ask for a password");
        calls.IndexOf(apply).Should().BeGreaterThan(calls.IndexOf(calls.Single(c => c.Arguments.Contains("delete"))));
        outcome.Ok.Should().BeTrue();
    }

    [TestMethod]
    public async Task Manual_steps_and_what_doesnt_apply_here_arent_left_undone()
    {
        var rig = Machine();

        var outcome = await MachineSetup.ApplyAsync(rig.Workspace, await MachineSetup.PlanAsync(rig.Workspace), terminal: true);

        outcome.Left.Should().BeEmpty();
        outcome.Manual.Select(r => r.Id).Should().Equal("signin");
        outcome.Summary.Should().Be("Set up. 1 manual, 1 can't check here, 1 ok.");
    }

    [TestMethod]
    public async Task An_item_still_not_right_after_the_apply_is_left_and_setup_isnt_ok()
    {
        var rig = Machine(capsAfter: ItemState.CheckFailed);

        var outcome = await MachineSetup.ApplyAsync(rig.Workspace, await MachineSetup.PlanAsync(rig.Workspace), terminal: true);

        outcome.Apply.Ok.Should().BeTrue();
        outcome.Left.Select(r => r.Id).Should().Equal("caps");
        outcome.Ok.Should().BeFalse();
    }

    [TestMethod]
    public async Task A_failed_apply_is_said_and_everything_is_still_checked_and_recorded()
    {
        var rig = Machine(applyFails: true);

        var outcome = await MachineSetup.ApplyAsync(rig.Workspace, await MachineSetup.PlanAsync(rig.Workspace), terminal: true);

        outcome.Ok.Should().BeFalse();
        outcome.Summary.Should().StartWith("chezmoi apply failed (exit code 1)");
        outcome.Summary.Should().NotContain("..", "the failure's own sentence already ends in one");
        outcome.After.Should().HaveCount(3);
        rig.Workspace.Context.Fleet.LastResult("caps").Should().NotBeNull("the fleet file says where the machine stands");
    }

    /// <summary>Without a terminal, --no-tty makes a file changed since chezmoi wrote it fail the apply rather than be
    /// replaced; only overwrite adds --force.</summary>
    [TestMethod]
    public async Task Without_a_terminal_the_apply_is_no_tty_and_only_overwrite_forces()
    {
        var rig = Machine();
        var plan = await MachineSetup.PlanAsync(rig.Workspace);

        await MachineSetup.ApplyAsync(rig.Workspace, plan, terminal: false);
        await MachineSetup.ApplyAsync(rig.Workspace, plan, terminal: false, overwrite: true);

        rig.Transport.Calls.Where(c => c.Arguments.Contains("apply")).Select(c => string.Join(' ', c.Arguments)).Should().Equal(
            "--source /repo --no-tty apply",
            "--source /repo --no-tty apply --force");
    }

    /// <summary>Recorded with chezmoi 2.73.3: MM is a file chezmoi wrote and someone changed since, which it asks about; a
    /// file it never wrote shows as " M" too, but with no entryState, and a plain apply replaces it without asking.</summary>
    [TestMethod]
    public async Task Local_changes_are_files_changed_since_chezmoi_wrote_them_and_files_it_never_wrote()
    {
        var transport = new FakeTransport()
            .Expect(c => c.Arguments.Contains("status"), Results.Ok("MM .zshrc\n M .gitconfig\n M .vimrc\n A .new\n R .chezmoiscripts/caps.sh\n"))
            .Expect(c => c.Arguments.Contains("dump"), Results.Ok("""{ "entryState": { "/Users/tester/.zshrc": {}, "/Users/tester/.vimrc": {} }, "scriptState": {} }"""));

        var (changes, problem) = await MachineSetup.LocalChangesAsync(Context(transport));

        problem.Should().BeNull();
        changes.Should().Equal(new LocalChange(".zshrc", WrittenByChezmoi: true), new LocalChange(".gitconfig", WrittenByChezmoi: false));
    }

    [TestMethod]
    public async Task When_chezmoi_cant_say_what_changed_that_is_said()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("status"), Results.Fail("chezmoi: template: dot_zshrc.tmpl:3: bad"));

        var (changes, problem) = await MachineSetup.LocalChangesAsync(Context(transport));

        changes.Should().BeNull();
        problem.Should().Be("chezmoi: template: dot_zshrc.tmpl:3: bad");
    }
}
