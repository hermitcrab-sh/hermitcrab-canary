using System.ComponentModel;
using System.Text;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>The detail pane on a machine with no cached Homebrew index: it shows what it has at once, fetches the index
/// in the background once, and fills in the homepage for the item still shown, never for one the selection left.</summary>
[TestClass]
public sealed class HomepageFillTests
{
    private const string Formulae =
        """[{"name":"git","full_name":"git","aliases":[],"oldnames":[],"desc":"Version control","homepage":"https://git-scm.com","versions":{"stable":"2.48.1"},"deprecated":false,"disabled":false}]""";

    private const string Casks =
        """[{"token":"ghostty","full_token":"ghostty","name":["Ghostty"],"old_tokens":[],"desc":"Terminal","homepage":"https://ghostty.org/","version":"1.0","deprecated":false,"disabled":false}]""";

    /// <summary>Serves Homebrew's formula and cask lists once released, or fails as offline; counts what it was asked.</summary>
    private sealed class Downloader(bool online = true) : IIndexDownloader
    {
        private int _requests;

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Set at the first request.</summary>
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Requests => Volatile.Read(ref _requests);

        public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _requests);
            Asked.TrySetResult();
            await Release.Task.WaitAsync(ct);
            var body = !online ? null : url == BrewSearchSource.FormulaUrl ? Formulae : url == BrewSearchSource.CaskUrl ? Casks : null;
            if (body is null)
            {
                return new IndexFetch(IndexFetchStatus.Failed, Problem: "offline");
            }

            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
            await read(stream, ct);
            return new IndexFetch(IndexFetchStatus.Downloaded, "\"e1\"");
        }
    }

    // The pane's pages once they satisfy `done`, as the pane announces them; a test that never gets there fails here.
    private static Task<ItemPages> PagesAsync(DetailViewModel detail, Func<ItemPages, bool> done)
    {
        var seen = new TaskCompletionSource<ItemPages>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DetailViewModel.Pages) && done(detail.Pages))
            {
                seen.TrySetResult(detail.Pages);
            }
        }

        detail.PropertyChanged += Changed;
        if (done(detail.Pages))
        {
            seen.TrySetResult(detail.Pages);
        }

        return seen.Task.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(t =>
        {
            detail.PropertyChanged -= Changed;
            return t.Result;
        }, TaskScheduler.Default);
    }

    [TestMethod]
    public async Task With_no_cached_index_the_homepage_fills_in_once_it_downloads_and_the_pane_never_waits()
    {
        var rig = StatusRig.Build();
        var downloader = new Downloader();
        var detail = rig.Status.Detail;
        var warmer = detail.BrewIndex = new BrewIndexWarmer(downloader, rig.Clock);

        var filled = PagesAsync(detail, p => p.Homepage is not null);
        await detail.ShowAsync(rig.Status.Find("git"));
        await downloader.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        detail.Pages.Page.Should().Be("https://formulae.brew.sh/formula/git", "the pane shows what it has while the index downloads");
        detail.Pages.Homepage.Should().BeNull();
        downloader.Release.SetResult();

        (await filled).Homepage.Should().Be("https://git-scm.com");
        rig.Transport.Files.Keys.Should().Contain(k => k.EndsWith("brew-index.json", StringComparison.Ordinal), "it goes in the search's cache");

        var cask = PagesAsync(detail, p => p.Homepage == "https://ghostty.org/");
        await detail.ShowAsync(rig.Status.Find("ghostty"));
        await cask;
        (await warmer.LoadAsync(rig.Workspace.Context)).Should().BeTrue();
        downloader.Requests.Should().Be(2, "formulae and casks once each, for the whole session");
    }

    [TestMethod]
    public async Task Moving_to_another_item_before_it_downloads_never_puts_the_homepage_on_that_one()
    {
        var rig = StatusRig.Build();
        var downloader = new Downloader();
        var detail = rig.Status.Detail;
        var warmer = detail.BrewIndex = new BrewIndexWarmer(downloader, rig.Clock);

        await detail.ShowAsync(rig.Status.Find("git"));
        await downloader.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await detail.ShowAsync(rig.Status.Find(".zshrc"));
        downloader.Release.SetResult();

        // The same task the pane waited on: by the time it's done, git's look-again was already let go.
        (await warmer.LoadAsync(rig.Workspace.Context)).Should().BeTrue();

        detail.Item!.Id.Should().Be(".zshrc");
        detail.Pages.Should().Be(ItemPages.None, "git's homepage isn't shown on the dotfile");
    }

    [TestMethod]
    public async Task A_download_that_fails_shows_nothing_and_isnt_tried_again_this_session()
    {
        var rig = StatusRig.Build();
        var downloader = new Downloader(online: false);
        downloader.Release.SetResult();
        var detail = rig.Status.Detail;
        var warmer = detail.BrewIndex = new BrewIndexWarmer(downloader, rig.Clock);

        await detail.ShowAsync(rig.Status.Find("git"));
        await downloader.Asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        (await warmer.LoadAsync(rig.Workspace.Context)).Should().BeFalse();
        var asked = downloader.Requests;

        var cask = PagesAsync(detail, p => p.WantsBrewIndex && p.Page == "https://formulae.brew.sh/cask/ghostty");
        await detail.ShowAsync(rig.Status.Find("ghostty"));
        var pages = await cask;

        pages.Homepage.Should().BeNull();
        pages.Page.Should().Be("https://formulae.brew.sh/cask/ghostty");
        (await warmer.LoadAsync(rig.Workspace.Context)).Should().BeFalse();
        downloader.Requests.Should().Be(asked, "at most once a session");
    }

    [TestMethod]
    public async Task Without_a_warmer_nothing_is_downloaded()
    {
        var rig = StatusRig.Build();
        var looked = PagesAsync(rig.Status.Detail, p => p.WantsBrewIndex);

        await rig.Status.Detail.ShowAsync(rig.Status.Find("git"));

        (await looked).Homepage.Should().BeNull("the lookup says why there's none, and nothing fetches it");
    }
}
