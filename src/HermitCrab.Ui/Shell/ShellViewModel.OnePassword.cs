using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>The guided 1Password setup from where someone looks for it: ↵ on Settings › 1Password (and <c>i</c> while
/// the app or op is missing, as on mise's row), and the Enter menu of an item a chezmoi template's 1Password stopped.
/// Each runs the palette's <c>setup.1password</c> command, so it waits for a check or fix that's running as
/// <c>:1password</c> does.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Whether ↵ does anything on Settings' highlighted row because it's 1Password's: the row can set up here,
    /// and so can the host.</summary>
    public bool CanSetUpOnePasswordHere => View == ShellView.Settings && Settings is { OnOnePassword: true } && SetUpOnePassword is not null;

    private Task SetUpOnePasswordNow() => Run(Commands.First(c => c.Id == "setup.1password"));

    /// <summary>Settings' hints on a tool row: ↵ and, while something's missing, i. Nothing where the setup can't run,
    /// since there's nothing for a key to do.</summary>
    private IEnumerable<(string Key, string Label)> OnePasswordSettingsHints()
    {
        if (!CanSetUpOnePasswordHere)
        {
            yield break;
        }

        yield return ("↵", "set up 1Password");
        if (Settings is { OnePasswordMissing: true })
        {
            yield return ("i", "install");
        }
    }

    /// <summary>The Enter menu's way to 1Password, for an item that couldn't be checked because a template needs it.</summary>
    private MenuAction? OnePasswordAction(ItemViewModel item) =>
        item.Result is { NeedsOnePassword: true } && SetUpOnePassword is not null
            ? new MenuAction("p", "Set up 1Password · a template here needs it", SetUpOnePasswordNow)
            : null;
}
