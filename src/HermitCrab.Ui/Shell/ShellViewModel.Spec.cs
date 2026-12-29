using HermitCrab.Ui.Spec;

namespace HermitCrab.Ui.Shell;

/// <summary>The views' <c>]</c> and <c>[</c>, and the Spec view's keys.</summary>
public sealed partial class ShellViewModel
{
    // ── Views: ] and [ ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>The views in the tab bar's order, which <c>]</c> and <c>[</c> step through.</summary>
    public static IReadOnlyList<ShellView> ViewOrder { get; } = [ShellView.Status, ShellView.Spec, ShellView.Log, ShellView.Settings, ShellView.Cleanup];

    /// <summary>Whether <paramref name="view"/> can be shown: Settings needs preferences to edit.</summary>
    public bool IsAvailable(ShellView view) => view switch
    {
        ShellView.Settings => Settings is not null,
        ShellView.Cleanup => HasCleanup,
        _ => true,
    };

    /// <summary>The view <paramref name="step"/> along the tab bar from this one, round the end, past one that can't be
    /// shown.</summary>
    public ShellView NextView(int step)
    {
        var at = Math.Max(0, IndexOfView(View));
        for (var i = 1; i <= ViewOrder.Count; i++)
        {
            var view = ViewOrder[((at + step * i) % ViewOrder.Count + ViewOrder.Count) % ViewOrder.Count];
            if (IsAvailable(view))
            {
                return view;
            }
        }

        return View;
    }

    private static int IndexOfView(ShellView view)
    {
        for (var i = 0; i < ViewOrder.Count; i++)
        {
            if (ViewOrder[i] == view)
            {
                return i;
            }
        }

        return -1;
    }

    private Task CycleView(int step) => ShowViewAsync(NextView(step));

    // ── Spec ────────────────────────────────────────────────────────────────────────────────────────────

    private Task OpenSpec()
    {
        View = ShellView.Spec;
        return Spec.LoadAsync();
    }

    /// <summary>Show the Spec view at <paramref name="path"/> (repo-relative): where the editor hands back to.</summary>
    public Task ShowSpecAsync(string path)
    {
        Spec.Prefer = path;
        return ShowViewAsync(ShellView.Spec);
    }

    /// <summary>The Spec view's keys: ⇥ and 1–2 between the panes, j/k and PgUp/PgDn through the files (the tree takes
    /// ↑↓ j/k h/l itself), ↵ into the file, e to edit it, r to read the repo again, p and P through the profiles (in a
    /// repo with them), L and , to the Log and Settings, and esc back: from the file to the files, from the files to
    /// Status.</summary>
    private Task SpecKey(KeyPress key)
    {
        if (Global(key) is { } global)
        {
            return global;
        }

        var spec = Spec;
        switch (key)
        {
            case { Key: KeyName.Tab }:
                spec.Focus = spec.Focus == SpecPane.Files ? SpecPane.Content : SpecPane.Files;
                break;
            case { Char: '1' }:
                spec.Focus = SpecPane.Files;
                break;
            case { Char: '2' }:
                spec.Focus = SpecPane.Content;
                break;
            case { Key: KeyName.PageDown or KeyName.PageUp } when spec.Focus == SpecPane.Files:
                return spec.MoveAsync(Step(key));
            case { Char: 'j' } or { Key: KeyName.Down } when spec.Focus == SpecPane.Files:
                return spec.MoveAsync(1);
            case { Char: 'k' } or { Key: KeyName.Up } when spec.Focus == SpecPane.Files:
                return spec.MoveAsync(-1);
            case { Char: 'h' } or { Key: KeyName.Left } when spec.Focus == SpecPane.Files:
                spec.Fold(open: false);
                break;
            case { Char: 'l' } or { Key: KeyName.Right } when spec.Focus == SpecPane.Files:
                spec.Fold(open: true);
                break;
            case { Key: KeyName.Enter } when spec.Selected is { IsGroup: true } group:
                group.IsExpanded = !group.IsExpanded;
                break;
            case { Key: KeyName.Enter }:
                spec.Focus = SpecPane.Content;
                break;
            case { Key: KeyName.Escape } when spec.Focus == SpecPane.Content:
                spec.Focus = SpecPane.Files;
                break;
            case { Key: KeyName.Escape }:
                View = ShellView.Status;
                break;
            case { Char: 'e' }:
                return EditSpecFile();
            case { Char: 'r' }:
                return Guard(() => spec.LoadAsync());
            case { Char: 'p' or 'P' } when spec.HasProfiles:
                return Guard(() => spec.CycleProfileAsync(key.Char == 'P' ? -1 : 1));
            case { Char: 'L' }:
                View = ShellView.Log;
                break;
            case { Char: ',' } when Settings is not null:
                return Guard(OpenSettings);
        }

        return Task.CompletedTask;
    }

    private Task EditSpecFile()
    {
        if (Spec.SelectedFullPath is not { } path)
        {
            return Say("Choose a file to edit first.");
        }

        if (Spec.SelectedIsHermitCrabs)
        {
            return Say($"HermitCrab writes {Spec.SelectedPath} itself; it isn't for editing.");
        }

        if (CleanupBlocksReload())
        {
            return Task.CompletedTask;
        }

        if (EditFile is null)
        {
            return Say($"HermitCrab can't open an editor here. The file is at {path}");
        }

        return EditFile(path) ? Task.CompletedTask : Say($"No editor found: set $EDITOR (or $VISUAL). The file is at {path}");
    }
}
