using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Setup;

/// <summary>One line of the status screen's What's next panel.</summary>
/// <param name="Key">The key that does it, or empty when it's something to do elsewhere.</param>
/// <param name="Text">What to do.</param>
/// <param name="Detail">How it stands.</param>
/// <param name="IsDone">Nothing left to do here.</param>
public sealed record WhatsNextRow(string Key, string Text, string Detail, bool IsDone)
{
    public string Mark => IsDone ? "✓" : Key;
}

/// <summary>What the panel says for a repo in this state. Null when there's nothing left to suggest, so someone who
/// has finished setting up never sees it again.</summary>
public static class WhatsNext
{
    /// <summary>Asks the repo how it stands. Dotfiles count as done once any is managed: nobody adds every file found.</summary>
    /// <param name="counterpartsLeft">How many of another OS's packages are left to find this OS's for
    /// (<see cref="RepoActions.CounterpartsLeftAsync"/>), for the step that offers it; 0 for none, or once the person
    /// has put the step aside.</param>
    public static async Task<IReadOnlyList<WhatsNextRow>?> LoadAsync(RepoActions actions, CancellationToken ct = default, int counterpartsLeft = 0)
    {
        var found = await actions.FindDotfilesAsync(ct);
        return For(found.Count, actions.ManagesDotfiles, await actions.StateAsync(ct), actions.NotRightHere, Counterpart(counterpartsLeft, actions.TargetOs));
    }

    /// <summary>The step that finds this OS's packages for <paramref name="left"/> of another OS's; null for none.</summary>
    public static WhatsNextRow? Counterpart(int left, TargetOs os) => left == 0 ? null
        : new("E", $"Find {Counterparts.OsName(os)} packages",
            $"for {left} {(os == TargetOs.Windows ? "Homebrew" : "WinGet")} {(left == 1 ? "package" : "packages")} in the repo", false);

    /// <param name="notRightHere">How many items this machine's last check left not right; null when it was never
    /// checked here. Above 0 or null, the panel first offers to set the machine up, which a repo just cloned needs.</param>
    /// <param name="counterparts">The step for another OS's packages (<see cref="Counterpart"/>), after setting up: it
    /// shows while any are left, even once everything else is done.</param>
    public static IReadOnlyList<WhatsNextRow>? For(int dotfilesFound, bool managesDotfiles, RepoState state, int? notRightHere = 0, WhatsNextRow? counterparts = null)
    {
        var dotfilesDone = managesDotfiles || dotfilesFound == 0;
        var savedDone = state.IsRepo && state.Changed == 0 && state.Remote is not null;
        var setUpDone = notRightHere == 0;
        if (dotfilesDone && savedDone && setUpDone && counterparts is null)
        {
            return null;
        }

        IReadOnlyList<WhatsNextRow> setUp =
        [
            .. setUpDone ? [] : new[] { new WhatsNextRow("S", "Set up this machine", notRightHere is { } n ? $"{n} item(s) not right yet" : "nothing applied here yet", false) },
            .. counterparts is null ? [] : new[] { counterparts },
        ];
        if (dotfilesDone && savedDone)
        {
            return setUp;
        }

        var saved = !state.IsRepo ? "not in git yet"
            : state.Changed > 0 ? $"{state.Changed} file(s) not committed"
            : state.Remote is null ? "not pushed anywhere"
            : "saved";
        return
        [
            .. setUp,
            new("g", "Add your dotfiles", managesDotfiles ? "done" : dotfilesDone ? "none found" : $"{dotfilesFound} found on this machine", dotfilesDone),
            new("s", "Save this repo", saved, savedDone),
            new("", "Set up another machine", savedDone ? "run HermitCrab there and choose Clone" : "after you've pushed", false),
            new("a", AddItemViewModel.EntryName, "search your package managers, or add a step by hand", false),
        ];
    }
}
