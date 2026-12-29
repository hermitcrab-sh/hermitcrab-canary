using HermitCrab.Engine.Catalog;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>Editing an item already in the spec repo: <c>c</c>, the Enter menu's Edit… and the palette all open the
/// Add form filled in with what the item has (<see cref="Setup.AddItemViewModel.ForEdit"/>).</summary>
public sealed partial class ShellViewModel
{
    /// <summary>The key that edits the selected item, wherever it does: the Status view, the Enter menu and the palette.</summary>
    public const string EditKey = "c";

    /// <summary>Opens the Add form to edit an item (<see cref="Engine.Setup.RepoActions.BeginEditAsync"/>), or says why it
    /// can't be (<see cref="EditRefused"/>). Null when the host can't.</summary>
    public Func<CatalogItem, Task>? EditItem { get; set; }

    /// <summary>An item the repo has: in <c>hermitcrab.yaml</c>, or in a package file or chezmoi's files.</summary>
    private static bool Editable(ItemViewModel? item) => item is { Item: { InSpec: true } or { Native: not null } };

    private MenuAction? EditAction(ItemViewModel item) =>
        EditItem is { } edit && Editable(item) ? new MenuAction(EditKey, "Edit…", () => edit(item.Item)) : null;

    /// <summary>Why an item can't be edited here: a dotfile, a template, a line HermitCrab can't read back. With a file
    /// to open instead, asks to show it in the Spec view (where e opens the editor); otherwise says it on the status line.</summary>
    public void EditRefused(string why, string? file)
    {
        if (file is null)
        {
            Status.Message = why;
            return;
        }

        Ask(new Question($"Open {file} instead?", why, "open", () => ShowSpecAsync(file))
        {
            Footer = "The Spec view shows it; e there opens your editor.",
        });
    }
}
