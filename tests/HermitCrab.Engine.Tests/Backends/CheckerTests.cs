using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using static HermitCrab.Engine.Tests.Backends.BackendTestKit;

namespace HermitCrab.Engine.Tests.Backends;

[TestClass]
public sealed class CheckerTests
{
    /// <summary>A backend whose answers the test controls: it claims one kind and answers when told to.</summary>
    private sealed class ScriptedBackend(string name, ItemKind kind) : IBackend
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<IReadOnlyList<CatalogItem>, IReadOnlyList<ItemResult>> Answer { get; set; } =
            items => [.. items.Select(i => new ItemResult(i, ItemState.Ok, $"{name} says ok"))];

        public List<CatalogItem> Received { get; } = [];

        public CancellationToken Token { get; private set; }

        public string Name => name;

        public bool Handles(CatalogItem item) => item.Kind == kind;

        public async Task<IReadOnlyList<ItemResult>> CheckAsync(
            IReadOnlyList<CatalogItem> items, CheckContext context, CancellationToken ct = default)
        {
            Received.AddRange(items);
            Token = ct;
            await Release.Task.WaitAsync(ct);
            return Answer(items);
        }
    }

    // These tests wait on backends the test releases by hand. A checker that waits in the wrong place would hang
    // them forever; the timeout turns that into a failure.
    private const int TestTimeoutMs = 10_000;

    private static readonly CatalogItem Setting = Item(new SpecItem("setting", ItemKind.Setting) { Check = "true" });
    private static readonly CatalogItem Manual = Item(new SpecItem("manual", ItemKind.Manual));
    private static readonly CatalogItem WindowsOnly = Item(new SpecItem("windows-only", ItemKind.Setting) { Check = "true", Os = [TargetOs.Windows] });
    private static readonly CatalogItem Dotfile = Item(new SpecItem("zshrc", ItemKind.Dotfile) { Path = "~/.zshrc" });

    [TestMethod]
    public async Task Cant_check_here_and_unsupported_kinds_come_first_without_running_any_backend()
    {
        var settings = new ScriptedBackend("setting", ItemKind.Setting);
        settings.Release.SetResult();

        var results = await new Checker([settings]).CheckAsync([WindowsOnly, Dotfile, Setting], Context(new FakeTransport())).ToListAsync();

        results.Select(r => (r.Id, r.State)).Should().Equal(
            ("windows-only", ItemState.CantCheckHere),
            ("zshrc", ItemState.CheckFailed),
            ("setting", ItemState.Ok));
        results[1].Summary.Should().Be("HermitCrab can't check dotfile items yet.");
        settings.Received.Should().Equal(Setting);
    }

    [TestMethod]
    [Timeout(TestTimeoutMs)]
    public async Task A_fast_backend_streams_while_a_slow_one_is_still_running()
    {
        var slow = new ScriptedBackend("slow", ItemKind.Setting);
        var fast = new ScriptedBackend("fast", ItemKind.Manual);
        fast.Release.SetResult();

        await using var results = new Checker([slow, fast]).CheckAsync([Setting, Manual], Context(new FakeTransport()))
            .GetAsyncEnumerator();

        // Bounded: if the checker waited for every backend, this would never complete. Fail, don't hang.
        (await results.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        results.Current.Id.Should().Be("manual", "the fast backend answered while the slow one was still waiting");

        slow.Release.SetResult();
        (await results.MoveNextAsync()).Should().BeTrue();
        results.Current.Id.Should().Be("setting");
        (await results.MoveNextAsync()).Should().BeFalse();
    }

    [TestMethod]
    public async Task A_crashing_backend_becomes_check_failed_for_its_items_only()
    {
        var broken = new ScriptedBackend("brew", ItemKind.Setting) { Answer = _ => throw new InvalidOperationException("boom") };
        var fine = new ScriptedBackend("manual", ItemKind.Manual);
        broken.Release.SetResult();
        fine.Release.SetResult();

        var results = ById(await new Checker([broken, fine]).CheckAllAsync([Setting, Manual], Context(new FakeTransport())));

        results["setting"].Should().Be((ItemState.CheckFailed, "The brew check crashed: boom"));
        results["manual"].State.Should().Be(ItemState.Ok);
    }

    [TestMethod]
    public async Task Every_item_gets_exactly_one_result_whatever_the_backend_returns()
    {
        var other = Item(new SpecItem("other", ItemKind.Setting) { Check = "true" });
        var stranger = Item(new SpecItem("stranger", ItemKind.Setting) { Check = "true" });
        var sloppy = new ScriptedBackend("setting", ItemKind.Setting)
        {
            // Answers `setting` twice, forgets `other`, and makes up a result for an item it wasn't given.
            Answer = items =>
            [
                new ItemResult(items[0], ItemState.Ok, "first"),
                new ItemResult(items[0], ItemState.Drifted, "second"),
                new ItemResult(stranger, ItemState.Ok, "not asked"),
            ],
        };
        sloppy.Release.SetResult();

        var results = await new Checker([sloppy]).CheckAsync([Setting, other], Context(new FakeTransport())).ToListAsync();

        results.Select(r => (r.Id, r.State, r.Summary)).Should().BeEquivalentTo(new[]
        {
            ("setting", ItemState.Ok, "first"),
            ("other", ItemState.CheckFailed, "The setting check gave no answer for this item."),
        });
    }

    [TestMethod]
    [Timeout(TestTimeoutMs)]
    public async Task Ordinary_package_results_stream_before_account_checks()
    {
        var packages = new ScriptedBackend("brew", ItemKind.Package);
        packages.Release.SetResult();
        var cloud = Item(new SpecItem("cloud", ItemKind.Package) { Backend = PackageBackend.Brew, SetupCheck = "ready" });
        var editor = Item(new SpecItem("editor", ItemKind.Package) { Backend = PackageBackend.Brew });
        var fake = new FakeTransport().Expect(c => c.Arguments.Contains("ready"), Results.Fail("Sign in."));
        var transport = new HangingTransport(fake, c => c.Arguments.Contains("ready"));
        var context = Context(fake) with { Transport = transport };
        await using var results = new Checker([packages]).CheckAsync([cloud, editor], context).GetAsyncEnumerator();

        var first = results.MoveNextAsync().AsTask();
        try
        {
            await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            (await first.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
            results.Current.Item.Should().BeSameAs(editor);
            results.Current.State.Should().Be(ItemState.Ok);
        }
        finally
        {
            transport.Release.TrySetResult();
        }

        (await results.MoveNextAsync()).Should().BeTrue();
        results.Current.Item.Should().BeSameAs(cloud);
        results.Current.State.Should().Be(ItemState.Manual);
        (await results.MoveNextAsync()).Should().BeFalse();
    }

    [TestMethod]
    public async Task CheckAll_groups_results_the_way_a_status_list_shows_them()
    {
        var mixed = new ScriptedBackend("setting", ItemKind.Setting)
        {
            Answer = items => [.. items.Select(i => new ItemResult(i, i.Id == "b-setting" ? ItemState.Ok : ItemState.Drifted, ""))],
        };
        mixed.Release.SetResult();
        var items = new[] { Item(Setting.Item with { Id = "b-setting" }), WindowsOnly, Item(Setting.Item with { Id = "a-setting" }) };

        var results = await new Checker([mixed]).CheckAllAsync(items, Context(new FakeTransport()));

        results.Select(r => (r.Id, r.State)).Should().Equal(
            ("a-setting", ItemState.Drifted),
            ("windows-only", ItemState.CantCheckHere),
            ("b-setting", ItemState.Ok));
    }

    [TestMethod]
    [Timeout(TestTimeoutMs)]
    public async Task Cancelling_stops_the_backends_and_ends_the_stream()
    {
        var hung = new ScriptedBackend("setting", ItemKind.Setting);
        using var cancel = new CancellationTokenSource();

        var reading = new Checker([hung]).CheckAsync([Setting], Context(new FakeTransport()), cancel.Token).ToListAsync().AsTask();
        await cancel.CancelAsync();

        await FluentActions.Awaiting(() => reading).Should().ThrowAsync<OperationCanceledException>();
        hung.Token.IsCancellationRequested.Should().BeTrue();
    }

    [TestMethod]
    [Timeout(TestTimeoutMs)]
    public async Task Stopping_early_cancels_the_checks_still_running()
    {
        var fast = new ScriptedBackend("manual", ItemKind.Manual);
        var slow = new ScriptedBackend("setting", ItemKind.Setting);
        fast.Release.SetResult();

        await foreach (var _ in new Checker([fast, slow]).CheckAsync([Manual, Setting], Context(new FakeTransport())))
        {
            break; // the consumer has seen enough
        }

        slow.Token.IsCancellationRequested.Should().BeTrue("nobody is reading its results any more");
    }
}
