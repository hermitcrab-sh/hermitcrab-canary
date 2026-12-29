using CommunityToolkit.Mvvm.Input;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

public sealed partial class ShellViewModel
{
    public bool HasCleanup => Status.Cleanup is not null;

    public bool ShowCleanupTab => HasCleanup && (Layout == LayoutMode.Wide || View == ShellView.Cleanup);

    private bool OnCleanupRow => !Board && Status.Selected is CleanupViewModel or CleanupAppRow;

    private async Task OpenCleanup()
    {
        if (Status.Cleanup is not { } cleanup)
        {
            return;
        }

        View = ShellView.Cleanup;
        if (!cleanup.Loaded || cleanup.Error is not null)
        {
            await cleanup.RefreshAsync();
        }
    }

    private Task CleanupKey(KeyPress key)
    {
        if (Global(key) is { } global)
        {
            return global;
        }

        var cleanup = Status.Cleanup!;
        switch (key)
        {
            case { Key: KeyName.Escape }:
                return Toggle(ShellView.Cleanup);
            case { Key: KeyName.Home } or { Char: 'g' }:
                cleanup.Current = cleanup.Apps.FirstOrDefault();
                break;
            case { Key: KeyName.End } or { Char: 'G' }:
                cleanup.Current = cleanup.Apps.LastOrDefault();
                break;
            case { Key: KeyName.Enter }:
                return CleanupActionAsync("p");
            case { Char: { } c } when Step(key) == 0:
                return CleanupActionAsync(c.ToString());
            default:
                cleanup.Move(Step(key));
                break;
        }

        return Task.CompletedTask;
    }

    private Task? CleanupRowKey(KeyPress key)
    {
        if (!OnCleanupRow)
        {
            return null;
        }

        if (Status.Selected is CleanupViewModel group)
        {
            if (key is { Key: KeyName.Enter } or { Char: ' ' })
            {
                return ToggleCleanupAsync();
            }

            if (key is { Key: KeyName.Right } or { Char: 'l' } && !group.IsExpanded)
            {
                return ToggleCleanupAsync();
            }
        }
        else if (key.Key == KeyName.Enter)
        {
            return ShowViewAsync(ShellView.Cleanup);
        }

        return key.Char is ' ' or 'r' or 's' or 'p' or 'a' or 'c' or 'u' ? CleanupActionAsync(key.Char.Value.ToString()) : null;
    }

    [RelayCommand]
    private async Task ToggleCleanupAsync()
    {
        if (Status.Cleanup is not { } cleanup || Overlay != Overlay.None || View != ShellView.Status)
        {
            return;
        }

        Focus = Pane.Items;
        Status.Selected = cleanup;
        if (cleanup.IsExpanded)
        {
            Status.Collapse();
            return;
        }

        Status.Expand();
        if (!cleanup.Loaded || cleanup.Error is not null)
        {
            await cleanup.RefreshAsync();
        }

        if (cleanup.Apps.Length == 0 && !cleanup.IsBusy)
        {
            Status.Message = cleanup.Error ?? "No optional Windows apps found.";
        }
    }

    [RelayCommand]
    private Task CleanupActionAsync(string action)
    {
        if (Status.Cleanup is not { IsBusy: false } cleanup || Overlay != Overlay.None ||
            !(View == ShellView.Cleanup || (View == ShellView.Status && OnCleanupRow)))
        {
            return Task.CompletedTask;
        }

        if (action == "r")
        {
            return cleanup.RefreshAsync();
        }

        if (action == "u" && cleanup.Dirty)
        {
            Ask(new Question("Discard unsaved cleanup edits?", "Reload the saved profile.", "discard",
                () => cleanup.RefreshAsync(discard: true)));
            return Task.CompletedTask;
        }

        if (!cleanup.CanEdit)
        {
            return Say(cleanup.Error ?? "Press r to check Windows apps.");
        }

        switch (action)
        {
            case " " when cleanup.Current is { } row:
                row.IsChecked = !row.IsChecked;
                break;
            case "c":
                foreach (var app in cleanup.Apps)
                {
                    app.IsChecked = false;
                }

                break;
            case "s" or "a" or "p":
                ReviewCleanup(cleanup, action);
                break;
        }

        return Task.CompletedTask;
    }

    private void ReviewCleanup(CleanupViewModel cleanup, string action)
    {
        if (Status.IsChecking || Status.Items.Any(i => i.IsBusy))
        {
            Status.Message = "Wait for the check or fix to finish.";
            return;
        }

        var apps = cleanup.Choices();
        var automatic = action == "a";
        var apply = action == "p";
        var pending = apps.Count(a => a.Installed);
        if (automatic && !apps.Any(a => !a.Manual))
        {
            Status.Message = "Select an eligible app first. Manual-only apps require review.";
            return;
        }

        if (apply && apps.Length == 0)
        {
            Status.Message = "Select an app to preview first.";
            return;
        }

        var office = apps.Any(a => a.AllAccounts);
        var mixed = automatic && office && apps.Any(a => !a.AllAccounts && !a.Manual);
        Task Confirm(bool allAccounts)
        {
            if (!cleanup.CanEdit || Status.IsChecking || Status.Items.Any(i => i.IsBusy) || !cleanup.Choices().SequenceEqual(apps))
            {
                return Say("Selection changed or busy. Review again.");
            }

            return apply ? cleanup.ApplyAsync(apps) : cleanup.SaveAsync(apps, automatic, allAccounts);
        }

        if (apply)
        {
            var desktop = apps.Count(a => a.AllAccounts && a.Installed);
            var question = desktop == 0 ? $"Remove {pending} for {cleanup.User} only?"
                : desktop == pending ? "Remove Office for all accounts?" : "Office for all accounts? Appx for you?";
            Ask(new Question("Windows cleanup preview", question,
                pending > 0 ? "apply" : null, pending > 0 ? () => Confirm(office) : null)
            {
                Footer = office ? "Sync notebooks. Local data may be lost." : "Local app data can be deleted.",
                ShowsDetails = true,
                Details = [.. apps.Select(a => $"{(a.Installed ? "Remove" : a.Unknown ? "Skip unknown" : "Skip absent")} · {a.Title} for {a.Scope(cleanup.User)} ({a.Identity}){a.Warning}")],
            });
            return;
        }

        Ask(new Question(automatic ? "Enable automatic cleanup?" : apps.Length == 0 ? "Clear visible cleanup choices?" : "Save for review only?",
            automatic && office ? mixed ? "Add Office for all accounts with b?" : "Automate Office for all accounts?" : "No apps will be removed now.",
            mixed ? "Appx" : "save", () => Confirm(automatic && office && !mixed))
        {
            Both = mixed ? "both" : null,
            OnBoth = mixed ? () => Confirm(true) : null,
            Footer = automatic && office ? "Sync notebooks first. No removals now." : null,
            ShowsDetails = true,
            Details =
            [
                .. mixed ? new[] { "y automates Appx only. b also removes selected Office products for all accounts in administrator setup." } : Array.Empty<string>(),
                cleanup.Profile + " (current)",
                .. cleanup.Skipped.Select(f => $"Keep · {f} (unknown to this catalog)"),
                automatic
                    ? "Setup will remove eligible apps on every Windows desktop using this profile, including --yes. Local app data can be deleted. Manual-only apps are skipped."
                    : "Automatic cleanup will be off for every machine using this profile.",
                .. apps.Select(a => $"{a.Title} for {a.Scope(cleanup.User)} ({a.Identity}){a.Warning}"),
            ],
        });
    }

    public bool CleanupBlocksReload()
    {
        if (Status.Cleanup is not ({ Dirty: true } or { IsBusy: true }))
        {
            return false;
        }

        Status.Message = "Finish cleanup first. In Cleanup, save or press u to discard edits.";
        return true;
    }

    private void RequestQuit()
    {
        if (Status.Cleanup is { IsBusy: true })
        {
            Status.Message = "Wait for Windows cleanup to finish.";
        }
        else if (Status.Cleanup is { Dirty: true })
        {
            Ask(new Question("Discard cleanup edits and quit?", "The saved profile stays unchanged.", "quit", () => Do(_quit)));
        }
        else
        {
            _quit();
        }
    }
}
