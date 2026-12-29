using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Status;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>The Enter menu on a package that's installed here but not in the setup (<see cref="StatusViewModel.NotInSetupGroup"/>):
/// its own menu, not an item's, since it isn't one; nothing that acts on the spec's items is offered.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Opens the Add screen on the package, as if picked from its search (<see cref="Setup.AddItemViewModel.AddInstalledAsync"/>).
    /// Null when the host can't.</summary>
    public Action<InstalledPackage>? AddInstalled { get; set; }

    /// <summary>What the Enter menu offers for <paramref name="item"/>: add it to the setup (not while it's left out:
    /// bring it back first), leave it out on this machine or bring it back, open its homepage when its package manager
    /// named one, uninstall it when there's a plan and the host can, and in the compact layout its details.</summary>
    public IReadOnlyList<MenuAction> ActionsForNotInSetup(NotInSetupItemViewModel item)
    {
        var s = Status;
        var actions = new List<MenuAction>();
        if (!item.IsLeftOut && AddInstalled is { } add)
        {
            actions.Add(new("a", "Add to the setup…", () => Do(() => add(item.Package.Package))));
        }

        actions.Add(item.IsLeftOut
            ? new("b", "Bring it back into Not in setup", () => s.SetLeftOutAsync(item, leave: false))
            : new("x", "Leave it out on this machine", () => s.SetLeftOutAsync(item, leave: true)));

        if (item.Homepage is { } homepage)
        {
            actions.Add(new("o", $"Open its homepage · {homepage}", () => s.OpenPageAsync(homepage)));
        }

        if (Uninstall is not null && NotInSetup.UninstallPlan(item.Package, s.Os) is { } plan)
        {
            actions.Add(new("u", "Uninstall…", () => Do(() => AskUninstall(item.Id, plan))));
        }

        if (Layout == LayoutMode.Compact)
        {
            actions.Add(new("l", "Details…", () => Do(() => Open(Overlay.Detail))));
        }

        return actions;
    }

    /// <summary>↵ on a "not in setup" row: its group folds or opens, a package opens its menu, and a line opens its
    /// detail in the compact layout. False when the selection isn't one of them.</summary>
    private bool EnterNotInSetup()
    {
        switch (Status.Selected)
        {
            case NotInSetupGroupViewModel group:
                if (group.IsExpanded)
                {
                    Status.Collapse();
                }
                else
                {
                    Status.Expand();
                }

                return true;
            case NotInSetupItemViewModel item:
                Menu = new ItemMenuViewModel(null, ActionsForNotInSetup(item), item.Id);
                OnPropertyChanged(nameof(Menu));
                Open(Overlay.Menu);
                return true;
            case NotInSetupNoteViewModel:
                if (Layout == LayoutMode.Compact)
                {
                    Open(Overlay.Detail);
                }

                return true;
            default:
                return false;
        }
    }
}
