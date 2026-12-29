using CommunityToolkit.Mvvm.Input;
using HermitCrab.Engine;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>The Enter menu on a package or toolchain, and the questions asked before an item leaves the spec or is
/// uninstalled. Nothing here uninstalls anything: <see cref="Uninstall"/> hands a plan to the host only after the person
/// picked it for one item and said yes.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Takes an item out of the spec repo and loads it again; nothing on the machine changes. Null when the host can't.</summary>
    public Func<CatalogItem, Task>? RemoveItem { get; set; }

    /// <summary>Takes a linked package out with the other OS's package it's linked to; null where the host can't.</summary>
    public Func<CatalogItem, Task>? RemoveLinked { get; set; }

    /// <summary>Uninstalls with a terminal, where a password prompt can reach the person: the host's terminal pane, or the
    /// plain terminal it hands over. Null when the host can't. Only <see cref="AskUninstall"/>'s yes calls it.</summary>
    public Action<UninstallPlan>? Uninstall { get; set; }

    /// <summary>Works out what undoing a setting from the library would run, from the value its script saved on this
    /// machine before setting it. Null when the host can't.</summary>
    public Func<CatalogItem, Task<UndoPlan?>>? PlanUndo { get; set; }

    /// <summary>Undoes a setting with a terminal, as <see cref="Uninstall"/> does. Null when the host can't. Only
    /// <see cref="AskUndoAsync"/>'s yes calls it.</summary>
    public Action<UndoPlan>? Undo { get; set; }

    public Func<SpecItem, bool, Task<MachineSettingPlan>>? PlanMachineSetting { get; set; }

    /// <summary>Opens the Add screen to find this OS's package for another OS's
    /// (<see cref="Setup.AddItemViewModel.FindCounterpartAsync"/>). Null when the host can't.</summary>
    public Action<ForeignPackage>? FindCounterpart { get; set; }

    /// <summary>Marks another OS's package as having no version for this OS (true), or takes the mark off (false), then
    /// loads the repo again. Null when the host can't. Marking asks first (<see cref="AskMarkNone"/>).</summary>
    public Func<ForeignPackage, bool, Task>? MarkNoCounterpart { get; set; }

    /// <summary>Opens the Add screen's review of every one of the repo's packages for another OS
    /// (<see cref="Setup.AddItemViewModel.FindAllCounterpartsAsync"/>). Null when the host can't.</summary>
    public Action? FindAllCounterparts { get; set; }

    /// <summary>How many of the repo's packages for another OS are left to look for, as What's next and the review count
    /// them (<see cref="RepoActions.CounterpartsLeftAsync"/>): the host sets it once it's read. Until then, the ones not
    /// marked as having no version for this one.</summary>
    public int? CounterpartsLeft { get; set; }

    /// <summary>What <c>E</c> looks for: <see cref="CounterpartsLeft"/>.</summary>
    public int CounterpartsToFind => CounterpartsLeft
        ?? Status.Items.Count(i => Counterparts.Of(i.Item, Status.Os) is not null && !Counterparts.IsMarked(i.Item, Status.Os));

    /// <summary>The open Enter menu, or null.</summary>
    public ItemMenuViewModel? Menu { get; private set; }

    /// <summary>The open yes-or-no, or null.</summary>
    public Question? Question { get; private set; }

    /// <summary>What the Enter menu offers for <paramref name="item"/>, in its state: fix (an install, for a missing item)
    /// only when it's missing or drifted and the fix's plan has actions, check again unless a check is running, its
    /// homepage (o) and its package page (i) when each is known and they differ, uninstall only when it's seen installed and the host
    /// can, undo only for a setting from the library (one written by hand has nothing to undo with), remove when the host can. No "update": a fix never updates (the Brewfile's script runs
    /// <c>brew bundle --no-upgrade</c>), and HermitCrab has no other way to.</summary>
    public IReadOnlyList<MenuAction> ActionsFor(ItemViewModel item)
    {
        var s = Status;
        var actions = new List<MenuAction>();
        // Only a fix the plan has worked out: one it refuses (no script installs it) or is still working out does
        // nothing yet, and pane [4]'s fix line says which.
        var planned = s.Detail.Item == item && s.Detail.FixActions is { Count: > 0 };
        if (OnePasswordAction(item) is { } onePassword)
        {
            actions.Add(onePassword);
        }

        if (PlanMachineSetting is not null && MachineSetting.Matches(item.Item.Item, s.Os))
        {
            // Not in place, it's the fix, on f, as everywhere else; a does the same.
            actions.Add(item.IsFixable
                ? new("f", "Fix · apply as administrator…", () => AskMachineSettingAsync(item, undo: false)) { Also = 'a' }
                : new("a", "Apply as administrator…", () => AskMachineSettingAsync(item, undo: false)));
            actions.Add(new("u", "Undo as administrator…", () => AskMachineSettingAsync(item, undo: true)));
        }
        else if (item.IsFixable && (planned || (FixWithTerminal is not null && item.Fix is { InTerminal: true })))
        {
            // One f refused for want of a terminal (an installer that asks for a password) goes there.
            var how = !planned ? (RunsInPane ? "in a terminal pane here" : "in the terminal")
                : s.Detail.Item == item && s.Detail.FixPath is { } path ? path : "through chezmoi apply";
            actions.Add(new("f", $"{(item.Result?.State == ItemState.Missing ? "Fix (install)" : "Fix")} · {how}",
                () => FixWithTerminal is { } withTerminal ? withTerminal([item]) : s.FixItemsAsync([item])));
            actions.Add(new("d", "Dry run · what the fix would do, into the Log", () => s.DryRunItemsAsync([item])));
        }

        if (item.Item.ByHand is { } byHand)
        {
            actions.Add(new("o", "Open Settings to choose it", () => s.OpenSettingsPageAsync(byHand.Page)));
        }

        if (EditAction(item) is { } edit)
        {
            actions.Add(edit);
        }

        if (NewerAction(item) is { } newer)
        {
            actions.Add(newer);
        }

        // Another OS's package: find this OS's, or say it has none (or look again once it's marked so).
        if (Counterparts.Of(item.Item, s.Os) is { } foreign)
        {
            var os = Counterparts.OsName(s.Os);
            if (FindCounterpart is { } find)
            {
                actions.Add(new("e", $"Find its {os} package…", () => Do(() => find(foreign))));
            }

            if (MarkNoCounterpart is { } mark)
            {
                actions.Add(Counterparts.IsMarked(item.Item, s.Os)
                    ? new("n", $"Look for a {os} version again", () => mark(foreign, false))
                    : new("n", $"No {os} version…", () => Do(() => AskMarkNone(foreign, mark))));
            }

            if (FindAllCounterparts is { } findAll && CounterpartsToFind is var count and > 1)
            {
                actions.Add(new("E", $"Find {os} packages for all {count}…", () => Do(findAll)));
            }
        }

        if (!s.IsChecking)
        {
            actions.Add(new("r", "Check it again", () => s.CheckAsync([item])));
        }

        // o: the project's own site; i: its package manager's page, when that's another page. A Homebrew package's
        // homepage comes from a lookup: until it's known there's no o, only i.
        if (s.Detail.Item == item && s.Detail.Pages.Site is { } site)
        {
            actions.Add(new("o", $"Open its homepage · {site}", () => s.OpenPageAsync(site)));
        }

        if (s.Detail.Item == item && s.Detail.Pages.PackagePage is { } packagePage)
        {
            actions.Add(new("i", $"Open its package page · {packagePage}", () => s.OpenPageAsync(packagePage)));
        }

        if (Uninstall is not null && Uninstalls.For(item.Item, item.Result, s.Os) is { } plan)
        {
            actions.Add(new("u", "Uninstall…", () => Do(() => AskUninstall(item.Id, plan))));
        }

        // Under 60 columns there's no detail pane beside the list, and ↵ opens this menu: the detail is a row of it.
        if (Layout == LayoutMode.Compact)
        {
            actions.Add(new("l", "Details…", () => Do(() => Open(Overlay.Detail))));
        }

        if (Undo is not null && PlanUndo is not null && TweakCatalog.ForSetting(item.Item.Item, s.Os)?.Undo is not null)
        {
            actions.Add(new("u", "Undo…", () => AskUndoAsync(item)));
        }

        if (RemoveItem is not null)
        {
            actions.Add(new("del", "Remove from the spec…", () => Do(() => AskRemove(item))));
        }

        return actions;
    }

    private void OpenMenu(ItemViewModel item)
    {
        Menu = new ItemMenuViewModel(item, ActionsFor(item));
        OnPropertyChanged(nameof(Menu));
        Open(Overlay.Menu);
    }

    private Task MenuKey(KeyPress key)
    {
        var menu = Menu!;
        switch (key)
        {
            case { Key: KeyName.Escape }:
                return Close();
            case { Char: 'j' } or { Key: KeyName.Down }:
                menu.Move(1);
                return Task.CompletedTask;
            case { Char: 'k' } or { Key: KeyName.Up }:
                menu.Move(-1);
                return Task.CompletedTask;
            case { Key: KeyName.Enter }:
                return RunMenu(menu.Selected);
            case { Key: KeyName.Delete or KeyName.Backspace }:
                return RunMenu(menu.Actions.FirstOrDefault(a => a.Key == "del"));
            case { Char: { } c }:
                return RunMenu(menu.For(c));
            default:
                return Task.CompletedTask;
        }
    }

    private Task RunMenu(MenuAction? action)
    {
        if (action is null)
        {
            return Task.CompletedTask;
        }

        _ = Close();
        if (action.Key is "del" or "n" or "e" or "E" or "u" or "v" || (action.Key == "f" && FixWithTerminal is not null))
        {
            if (CleanupBlocksReload())
            {
                return Task.CompletedTask;
            }
        }

        return Guard(action.Run);
    }

    /// <summary>Ask before taking <paramref name="item"/> out of the spec, saying plainly that nothing on this machine
    /// changes. <paramref name="afterUninstall"/>: the person has just uninstalled it (or, for a setting, undone it), and
    /// keeping it in the spec means the next apply installs it (or sets it) again.</summary>
    public void AskRemove(ItemViewModel item, bool afterUninstall = false)
    {
        if (RemoveItem is not { } remove)
        {
            return;
        }

        var here = MachineName(Status.Os);
        var (what, more) = item.Kind switch
        {
            ItemKind.Package or ItemKind.Toolchain => ($"It stays installed on {here}.", "HermitCrab just stops managing it."),
            ItemKind.Dotfile => ($"~/{item.Item.Native?.Id ?? item.Id} stays on {here} as it is.", "chezmoi just stops managing it (chezmoi forget)."),
            ItemKind.Setting => ($"The setting stays as it is on {here}.", "HermitCrab just stops checking it."),
            ItemKind.Folder => ($"The folder stays where it is on {here}.", "HermitCrab just stops checking it."),
            ItemKind.Font when item.Item.Native is { } font => ($"It stays installed on {here}.", $"Its files are deleted from the repo: {font.Id}."),
            ItemKind.Font => ($"Nothing on {here} changes.", $"Only its entry goes: the repo has no {item.Item.Item.Path}."),
            _ => ($"Nothing on {here} changes.", "HermitCrab just stops listing it."),
        };
        if (afterUninstall)
        {
            more = $"Removing it from the spec changes nothing else on {here}.";
            what = item.Kind == ItemKind.Setting ? "Kept in the spec, the next apply sets it again." : "Kept in the spec, the next apply installs it again.";
        }

        if (item.Item.Linked is { } linked && item.Kind == ItemKind.Package && RemoveLinked is { } removeBoth)
        {
            AskRemoveLinked(item, linked, what, more, afterUninstall, remove, removeBoth);
            return;
        }

        Ask(new Question(afterUninstall ? $"Also remove {item.Id} from the spec?" : $"Remove {item.Id} from your spec?", what, "remove",
            () => remove(item.Item))
        {
            Footer = "Only the spec changes, uncommitted until you save it.",
            Details = [more],
        });
    }

    /// <summary>A package linked to another OS's: y takes out only this OS's, which unlinks the other; b both. No is the
    /// default, as ever. The question names the one that stays.</summary>
    private void AskRemoveLinked(ItemViewModel item, CatalogItem linked, string what, string more, bool afterUninstall,
        Func<CatalogItem, Task> remove, Func<CatalogItem, Task> removeBoth)
    {
        var winget = linked.Item.Backend == PackageBackend.Winget;
        var other = linked.Native is { } native ? (winget ? native.Id : $"{native.Subtype ?? "brew"} \"{native.Id}\"") : linked.Id;
        var otherFile = linked.Native?.File ?? (winget ? Workspace.WingetConfigurationName : Workspace.BrewfileName);
        var otherOs = winget ? "Windows" : "macOS and Linux";
        Ask(new Question(afterUninstall ? $"Also remove {item.Id} from the spec?" : $"Remove {item.Id} from your spec?",
            $"It's linked to {other}, for {otherOs}: y keeps it, unlinked.", $"only {item.Id}", () => remove(item.Item))
        {
            Both = "both",
            OnBoth = () => removeBoth(item.Item),
            Footer = "Only the spec changes, uncommitted until you save it.",
            Details = [what, more, $"y keeps {other} in {otherFile}, without the link.", $"b takes {other} out of {otherFile} too, for every OS."],
        });
    }

    /// <summary>Ask before marking <paramref name="package"/> as having no version for this OS, saying what changes in
    /// <c>hermitcrab.yaml</c> and that nothing does on its own OS.</summary>
    private void AskMarkNone(ForeignPackage package, Func<ForeignPackage, bool, Task> mark)
    {
        var os = Counterparts.OsName(Status.Os);
        var list = Counterparts.Marked(package.Item.Item.Os, package.Package, Status.Os);
        Ask(new Question($"Mark {package.Item.Id} as having no {os} version?", $"HermitCrab stops looking for one, here and on every {os} machine.", "mark",
            () => mark(package, true))
        {
            Footer = $"Only {SpecLoader.FileName} changes, uncommitted until you save it.",
            Details =
            [
                list is null ? $"Its os list names only OSes it doesn't install on, so it can't be marked; edit {SpecLoader.FileName} by hand."
                    : $"It gets os: {Counterparts.OsText(list)}. On {Counterparts.HomeOs(package.Package)} it's checked and installed as before.",
                $"n in this menu looks again; e still finds a {os} package by hand.",
            ],
        });
    }

    /// <summary>Show exactly what uninstalling <paramref name="id"/> runs, and run it only on a yes. Where there's no
    /// safe single command, say so and keep the steps behind i; nothing runs. An item's, or a package not in the setup.</summary>
    private void AskUninstall(string id, UninstallPlan plan)
    {
        if (!plan.CanRun)
        {
            Ask(new Question($"Uninstall {id} yourself", plan.What, null, null)
            {
                Footer = "HermitCrab has no safe command for this; i shows the steps.",
                Details = [.. Steps(plan.ManualSteps), .. plan.Notes],
                Link = plan.Link,
            });
            return;
        }

        var hand = Uninstall!;
        Ask(new Question($"Uninstall {id}?", plan.What, "uninstall", () => Do(() => hand(plan)))
        {
            Commands = [.. plan.Commands.Select(c => c.Display)],
            Footer = RunsInPane ? "Runs in a pane here; it may ask for a password." : "Runs in the terminal; it may ask for a password.",
            Details = plan.Notes,
        });
    }

    /// <summary><c>f</c>: the selected item's fix. A built-in administrator setting's opens its own question, as <c>a</c>
    /// does; nothing else ever elevates.</summary>
    private Task FixSelectedAsync() =>
        Status.SelectedItem is { IsFixable: true } item && PlanMachineSetting is not null && Status.NeedsAdministrator(item)
            ? AskMachineSettingAsync(item, undo: false)
            : Status.FixSelectedAsync();

    private async Task AskMachineSettingAsync(ItemViewModel item, bool undo)
    {
        // Windows' approval prompt shows on the desktop, which an SSH session or a headless one doesn't have.
        if (!Status.Workspace.Context.Target.HasDesktopSession)
        {
            Status.CantFix(item, "Open HermitCrab on this PC's Windows desktop: only there can it ask Windows for administrator approval.");
            return;
        }

        // Asking again while its fix waits on Windows or is being checked does nothing more: no second question.
        if (item.Fix is { IsActive: true })
        {
            Status.Message = $"{item.Id} is already being fixed.";
            return;
        }

        var plan = await PlanMachineSetting!(item.Item.Item, undo);
        if (plan.Execute is not { } execute || plan.Command is not { } command)
        {
            if (undo)
            {
                Status.Message = plan.What;
            }
            else
            {
                // Nothing to run ("already in that state"): the row may be out of date, so it's checked again.
                await Status.FixAsAdministratorAsync(item, plan);
            }

            return;
        }

        var verb = undo ? "Undo" : "Apply";
        Ask(new Question($"{verb} for {(plan.AllUsers ? "all users" : "your account")}?", plan.What, undo ? "undo" : "apply", async () =>
        {
            if (!undo)
            {
                // As any fix: the row spins, it's checked again, and how it went stays on the item.
                await Status.FixAsAdministratorAsync(item, execute);
                return;
            }

            var result = await execute();
            await Status.CheckAsync([item]);
            Status.Message = result.Problem ?? result.Summary;
        })
        {
            Commands = [command],
            Footer = $"{plan.Caveat ?? "Windows may ask for administrator approval."} This affects {(plan.AllUsers ? "all users" : "only your account")}.",
        });
    }

    /// <summary>Show exactly what undoing <paramref name="item"/> runs, and run it only on a yes.</summary>
    private async Task AskUndoAsync(ItemViewModel item)
    {
        var hand = Undo!;
        if (await PlanUndo!(item.Item) is not { } plan)
        {
            Status.Message = $"HermitCrab has no undo for {item.Id}.";
            return;
        }

        if (!plan.CanRun)
        {
            Ask(new Question($"Undo {item.Id}", plan.What, null, null)
            {
                Footer = "HermitCrab changes nothing; i says why.",
                Details = plan.Notes,
            });
            return;
        }

        Ask(new Question($"Undo {item.Id}?", plan.What, "undo", () => Do(() => hand(plan)))
        {
            Commands = [.. plan.Shown.Select(c => c.Display)],
            Footer = RunsInPane ? "Runs in a pane here; it may ask for a password." : "Runs in the terminal, then comes back here.",
            Details = plan.Notes,
        });
    }

    private static IEnumerable<string> Steps(string? steps) =>
        (steps ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void Ask(Question question)
    {
        Question = question;
        OnPropertyChanged(nameof(Question));
        Open(Overlay.Question);
    }

    /// <summary>A click on a menu row: run it, as ↵ does on the selected row.</summary>
    [RelayCommand]
    private Task RunMenuRowAsync() => Menu is { } menu ? RunMenu(menu.Selected) : Task.CompletedTask;

    /// <summary>The question's yes button: as y.</summary>
    [RelayCommand]
    private Task AnswerYesAsync() => Question is null ? Task.CompletedTask : QuestionKey(KeyPress.Of('y'));

    /// <summary>The question's second yes button: as b.</summary>
    [RelayCommand]
    private Task AnswerBothAsync() => Question is null ? Task.CompletedTask : QuestionKey(KeyPress.Of('b'));

    /// <summary>The question's no button: as n.</summary>
    [RelayCommand]
    private Task AnswerNoAsync() => Question is null ? Task.CompletedTask : QuestionKey(KeyPress.Of('n'));

    /// <summary>The question's more button: as i.</summary>
    [RelayCommand]
    private Task ToggleQuestionDetailsAsync() => Question is null ? Task.CompletedTask : QuestionKey(KeyPress.Of('i'));

    // No is the default: only y says yes. i shows or hides the details and answers nothing.
    private Task QuestionKey(KeyPress key)
    {
        var question = Question!;
        switch (key)
        {
            case { Char: 'i' or 'I' } when question.HasDetails:
                Question = question with { ShowsDetails = !question.ShowsDetails };
                OnPropertyChanged(nameof(Question));
                return Task.CompletedTask;
            case { Char: 'y' or 'Y' } when question.OnYes is { } yes:
                _ = Close();
                return Guard(yes);
            case { Char: 'b' or 'B' } when question.OnBoth is { } both:
                _ = Close();
                return Guard(both);
            case { Char: 'n' or 'N' } or { Key: KeyName.Escape or KeyName.Enter }:
                _ = Close();
                if (question.OnYes is not null)
                {
                    Status.Message = "Nothing changed.";
                }

                return Task.CompletedTask;
            default:
                return Task.CompletedTask;
        }
    }

    private static string MachineName(TargetOs os) => os switch
    {
        TargetOs.MacOS => "this Mac",
        TargetOs.Windows => "this PC",
        _ => "this machine",
    };
}
