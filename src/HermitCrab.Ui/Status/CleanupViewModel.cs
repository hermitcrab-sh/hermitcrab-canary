using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using App = HermitCrab.Engine.Setup.WindowsAppCleanup.App;

namespace HermitCrab.Ui.Status;

public sealed partial class CleanupAppRow(CleanupViewModel editor, App app, bool selected) : ObservableObject, IStatusRow
{
    public CleanupViewModel Editor => editor;
    public App App { get; } = app;
    public string Label => App.AllAccounts ? $"All accounts · {App.Title}" : App.Title;
    public string Presence => App.Unknown ? "Unknown" : App.Installed ? "Installed" : "Absent";
    public string Detail => $"{App.Title} · {App.Scope(Editor.User)} · {Presence}\n{App.Identity}{(App.Warning.Length > 0 ? "\n" + App.Warning.Trim() : "")}";

    [ObservableProperty]
    private bool _isSelected;

    private bool _isChecked = selected;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (editor.CanEdit && SetProperty(ref _isChecked, value))
            {
                editor.Changed();
            }
        }
    }
}

/// <summary>One draft for the Items group and the Cleanup tab. Only an explicit save changes the profile.</summary>
public sealed partial class CleanupViewModel(StatusViewModel status) : ObservableObject, IStatusRow
{
    private WindowsAppCleanup.InventorySnapshot? _inventory;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(CanEdit), nameof(Header))]
    private string? _activity;

    public bool IsBusy => Activity is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit), nameof(Header))]
    private string? _error;

    [ObservableProperty]
    private CleanupAppRow[] _apps = [];

    [ObservableProperty]
    private CleanupAppRow? _current;

    partial void OnCurrentChanged(CleanupAppRow? value)
    {
        if (value is not null && status.Selected is CleanupAppRow && status.Rows.Contains(value))
        {
            status.Selected = value;
        }
    }

    public string User => status.Workspace.Context.Target.User;
    public bool Loaded => _inventory is not null;
    public bool CanEdit => Loaded && !IsBusy && Error is null;
    public bool Dirty => Apps.Any(a => a.IsChecked != a.App.Saved);
    public string Mode => _inventory?.Mode ?? "Unchecked";
    public string Scope => Apps.Any(a => a.App.AllAccounts) ? "Office · all accounts" : $"for {User} only";
    public string Profile => $"{_inventory?.File} · {Mode}" + (_inventory?.OfficeUnavailable == true ? " · Office unavailable" : "");
    public IReadOnlyList<string> Skipped => _inventory?.Skipped ?? [];
    public string Counts => $"{Apps.Count(a => a.IsChecked)} selected · {Apps.Count(a => a.IsChecked && a.App.Installed)} pending"
        + (Skipped.Count > 0 ? $" · {Skipped.Count} skipped (see Log)" : "") + (Dirty ? " · unsaved" : "");
    public string Header => $"{(IsExpanded ? "▾" : "▸")} Windows cleanup · "
        + (Activity ?? (Error is not null ? "Check failed · r retry" : Loaded ? $"{Mode} · {Counts}" : "r check"));
    public string Detail => Error ?? (Loaded
        ? $"{Profile}\n{Counts}\n{(Apps.Length == 0 ? "No optional apps here. " : "")}Appx for {User} only. Office for all accounts.\nSpace toggles an app. Enter on an app opens Cleanup.\ns save for review · a automatic · p preview"
        : "Press r to check Windows apps.");

    internal void Changed()
    {
        OnPropertyChanged(nameof(Dirty));
        OnPropertyChanged(nameof(Counts));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(Detail));
    }

    public void Move(int step)
    {
        if (Apps.Length > 0)
        {
            var at = Current is null ? 0 : Array.IndexOf(Apps, Current);
            Current = Apps[Math.Clamp(at + step, 0, Apps.Length - 1)];
        }
    }

    public async Task RefreshAsync(bool discard = false, CancellationToken ct = default)
    {
        if (IsBusy)
        {
            return;
        }

        Activity = "Checking Windows apps…";
        try
        {
            var keep = Dirty && !discard ? Choices().Select(a => a.Family).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            var inventory = await WindowsAppCleanup.InspectAsync(status.Workspace, keep, ct);
            if (keep is not null && _inventory is { } before && !before.SameProfileAs(inventory))
            {
                throw new InvalidDataException($"{inventory.File} changed. Discard edits to reload.");
            }

            var family = Current?.App.Family;
            var selected = status.Selected is CleanupAppRow;
            if (!Skipped.SequenceEqual(inventory.Skipped, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var skipped in inventory.Skipped)
                {
                    status.Log.Append($"Skipped {skipped}. This catalog doesn't recognize it. Kept in {inventory.File}.");
                }
            }

            _inventory = inventory;
            Error = null;
            Apps = [.. inventory.Apps.Select(app => new CleanupAppRow(this, app, keep?.Contains(app.Family) ?? app.Saved))];
            Current = Apps.FirstOrDefault(a => string.Equals(a.App.Family, family, StringComparison.OrdinalIgnoreCase)) ?? Apps.FirstOrDefault();
            status.RefreshRows();
            if (selected && IsExpanded)
            {
                status.Selected = Current is null ? this : Current;
            }

            OnPropertyChanged(nameof(Loaded));
            OnPropertyChanged(nameof(Profile));
            OnPropertyChanged(nameof(Scope));
            Changed();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = ToolText.Clean(ex.Message);
            OnPropertyChanged(nameof(Detail));
            status.Log.Append(Error);
            status.RefreshRows();
        }
        finally
        {
            Activity = null;
        }
    }

    internal App[] Choices() => [.. Apps.Where(a => a.IsChecked).Select(a => a.App)];

    internal async Task SaveAsync(App[] apps, bool automatic, bool allAccounts)
    {
        Activity = "Saving cleanup preferences…";
        try
        {
            await _inventory!.SaveAsync(apps, automatic, allAccounts: allAccounts);
            status.Say($"Saved {_inventory.File} for {(automatic ? "automatic setup" : "review")}. No apps removed.", MessageTone.Ok);
        }
        finally
        {
            Activity = null;
        }

        await RefreshAsync(discard: true);
    }

    internal async Task ApplyAsync(App[] apps)
    {
        var failed = new List<string>();
        var removed = 0;
        try
        {
            foreach (var app in apps.Where(a => a.Installed))
            {
                Activity = $"Removing {app.Title} for {app.Scope(User)}…";
                if (await _inventory!.RemoveAsync(app) is { } failure)
                {
                    failed.Add(ToolText.Clean(failure));
                    status.Log.Append(failure);
                }
                else
                {
                    removed++;
                    status.Log.Append($"Removed {app.Title} for {app.Scope(User)}.");
                }
            }

            status.Say(failed.Count == 0 ? $"Removed {removed}. Profile unchanged."
                : $"{failed.Count} failed. {failed[0]} See Log.", failed.Count == 0 ? MessageTone.Ok : MessageTone.Failed);
        }
        finally
        {
            Activity = null;
            await RefreshAsync();
        }
    }
}
