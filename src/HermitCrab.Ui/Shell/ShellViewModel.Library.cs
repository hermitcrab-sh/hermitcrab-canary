using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>A newer version of what an item pins from the library: <c>v</c> in its Enter menu shows every change it
/// makes, and only a yes there moves the pin. Its state and the counts stay as they are either way.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>What moving <paramref name="item"/>'s pin to the newer version would change
    /// (<see cref="RepoActions.ReviewNewerAsync"/>); null when the host can't.</summary>
    public Func<CatalogItem, Task<LibraryReview?>>? ReviewNewer { get; set; }

    /// <summary>Moves the pin to the version reviewed, then loads the repo again (<see cref="RepoActions.AcceptNewerAsync"/>).
    /// Null when the host can't. Only <see cref="AskNewerAsync"/>'s yes calls it.</summary>
    public Func<CatalogItem, LibraryRef, Task>? AcceptNewer { get; set; }

    private MenuAction? NewerAction(ItemViewModel item) =>
        ReviewNewer is not null && AcceptNewer is not null && Status.Detail.NewerFor?.Invoke(item.Item) is { } newer
            ? new MenuAction("v", $"Review {newer}…", () => AskNewerAsync(item))
            : null;

    private async Task AskNewerAsync(ItemViewModel item)
    {
        var accept = AcceptNewer!;
        if (await ReviewNewer!(item.Item) is not { } review)
        {
            Status.Message = $"The library has no newer version of what {item.Id} uses.";
            return;
        }

        var setting = item.Kind == ItemKind.Setting;
        Ask(new Question(review.Title, review.What, review.Refusal is null ? "move" : null,
            review.Refusal is null ? () => accept(item.Item, review.To) : null)
        {
            Footer = review.Refusal is not null ? "HermitCrab changes nothing; the review says why."
                : setting ? $"Only {SpecLoader.FileName} and its script change, uncommitted until you save them."
                : $"Only {SpecLoader.FileName} changes, uncommitted until you save it.",
            Details = review.Details,
            ShowsDetails = true,
        });
    }
}
