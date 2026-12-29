using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Tests.Search;

[TestClass]
public sealed class PackageSearchTests
{
    /// <summary>A source that answers when told to, or throws, or never answers.</summary>
    private sealed class Scripted(string name, Func<string, CancellationToken, Task<SourceResult>> search, TimeSpan? timeout = null) : IPackageSource
    {
        public string Name => name;

        public TimeSpan Timeout => timeout ?? TimeSpan.FromSeconds(10);

        public Task WarmAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SourceResult> SearchAsync(string query, CancellationToken ct = default) => search(query, ct);
    }

    private static PackageHit Formula(string id) => new(new PackageRef(PackageSourceKind.BrewFormula, id), id);

    private static SourceResult Found(string source, params PackageHit[] hits) => new(source, SearchOutcome.Answered, hits);

    [TestMethod]
    public async Task Each_source_is_handed_back_as_it_answers_so_a_slow_one_doesnt_hold_up_the_rest()
    {
        var slow = new TaskCompletionSource<SourceResult>();
        var search = new PackageSearch([new Scripted("Homebrew", (_, _) => slow.Task), new Scripted("mise", (_, _) => Task.FromResult(Found("mise")))], []);

        await using var results = search.SearchAsync("ripgrep").GetAsyncEnumerator();

        (await results.MoveNextAsync()).Should().BeTrue();
        results.Current.Source.Should().Be("mise");
        slow.SetResult(Found("Homebrew", Formula("ripgrep")));
        (await results.MoveNextAsync()).Should().BeTrue();
        results.Current.Source.Should().Be("Homebrew");
        (await results.MoveNextAsync()).Should().BeFalse();
    }

    [TestMethod]
    public async Task A_source_past_its_timeout_or_throwing_is_an_answer_too()
    {
        var search = new PackageSearch(
        [
            new Scripted("WinGet", async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return Found("WinGet"); }, TimeSpan.FromMilliseconds(50)),
            new Scripted("mise", (_, _) => throw new InvalidOperationException("boom")),
        ], []);

        var results = await search.SearchAsync("git").ToListAsync();

        results.Should().ContainSingle(r => r.Source == "mise").Which.Should().BeEquivalentTo(new { Outcome = SearchOutcome.Failed, Message = "mise's search failed: boom" });
        results.Should().ContainSingle(r => r.Source == "WinGet").Which.Outcome.Should().Be(SearchOutcome.TimedOut);
    }

    [TestMethod]
    public async Task A_query_too_short_to_mean_anything_searches_nothing()
    {
        var asked = 0;
        var search = new PackageSearch([new Scripted("mise", (_, _) => { asked++; return Task.FromResult(Found("mise")); })], []);

        (await search.SearchAsync(" r ").ToListAsync()).Should().BeEmpty();
        asked.Should().Be(0);
    }

    [TestMethod]
    public async Task What_the_repo_lists_is_marked_with_its_file_by_kind_and_by_any_of_its_names()
    {
        CatalogItem Listed(string id, PackageBackend backend, string? subtype = null, string? file = null) =>
            new(new SpecItem(id, ItemKind.Package) { Backend = backend }, new NativeEntry(id) { Subtype = subtype, File = file });
        var repo = new[]
        {
            Listed("docker", PackageBackend.Brew, "cask", "Brewfile.work"),
            Listed("homebrew/core/git", PackageBackend.Brew, "brew"),
            Listed("aqua:BurntSushi/ripgrep", PackageBackend.Mise),
        };
        var mise = new PackageHit(new PackageRef(PackageSourceKind.Mise, "ripgrep"), "ripgrep") { OtherIds = ["aqua:BurntSushi/ripgrep"] };
        var search = new PackageSearch([new Scripted("all", (_, _) => Task.FromResult(Found("all",
            Formula("docker"), new PackageHit(new PackageRef(PackageSourceKind.BrewCask, "docker"), "Docker Desktop"), Formula("git"), mise)))], repo);

        var hits = (await search.SearchAsync("any").SingleAsync()).Hits;

        hits.Select(h => h.ListedIn).Should().Equal(null, "Brewfile.work", "Brewfile", "mise's config");
        hits[2].State.Should().Be("in repo");
    }
}
