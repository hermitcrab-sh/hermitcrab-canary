using HermitCrab.Engine;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Status;

/// <summary>One file or folder of the repo tree, with the items it stands for.</summary>
/// <param name="Key">Stays the same while <paramref name="Name"/> changes (<c>3 more, in step</c>).</param>
/// <param name="IsChild">Inside <c>dotfiles/</c>.</param>
public sealed record RepoFile(string Key, string Name, IReadOnlyList<ItemViewModel> Items, bool IsChild, DisplayGroup? Worst,
    bool IsHighlighted, bool IsMuted);

/// <summary>
/// The spec repo as HermitCrab reads it: its own spec, the package files, the dotfiles that need attention (the
/// rest are counted), and this machine's fleet file. Each file carries the worst state of the items it lists, and
/// the file behind the selected item is highlighted.
/// </summary>
public static class RepoTree
{
    /// <summary>The tree's files in order, children right after <c>dotfiles/</c>.</summary>
    public static List<RepoFile> Files(StatusViewModel status)
    {
        var selected = status.SelectedItem;
        var entries = new List<(string Key, string Name, IReadOnlyList<ItemViewModel> Items, bool Child)>
        {
            // A Homebrew or WinGet package no file lists is only in the spec, so it's under the spec.
            (SpecLoader.FileName, SpecLoader.FileName, [.. status.Items.Where(i => i.Kind is ItemKind.Setting or ItemKind.Manual or ItemKind.Wish or ItemKind.Toolchain or ItemKind.Folder
                || i.Item is { Native: null, Item.Backend: PackageBackend.Brew or PackageBackend.Winget })], false),
        };
        // Each package under the file that lists it, the shared one first, then the profiles' (Brewfile.work). A file whose
        // every package is linked to another OS's still holds them.
        foreach (var backend in new[] { PackageBackend.Brew, PackageBackend.Winget })
        {
            var files = status.Items.Where(i => Listed(i.Item, backend)).Select(i => FileOf(i.Item))
                .Concat(status.Items.Select(i => i.Item.Linked).Where(l => l is not null && Listed(l, backend)).Select(l => FileOf(l!)))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(f => f == SharedFile(backend) ? 0 : 1).ThenBy(f => f, StringComparer.Ordinal);
            foreach (var file in files)
            {
                entries.Add((file, file, [.. status.Items.Where(i => Listed(i.Item, backend) && FileOf(i.Item) == file)], false));
            }
        }

        // mise's config is a dotfile too, but its tools are packages: it stands for them, under its home path.
        var mise = status.Items.Where(i => i.Item.Item.Backend == PackageBackend.Mise).ToList();
        if (mise.Count > 0)
        {
            entries.Add(("mise", MiseConfigParser.TargetPath, mise, false));
        }

        var fonts = status.Items.Where(i => i.Kind == ItemKind.Font).ToList();
        if (fonts.Count > 0)
        {
            entries.Add(("fonts/", "fonts/", fonts, false));
        }

        var dotfiles = status.Items.Where(i => i.Kind == ItemKind.Dotfile).ToList();
        var shown = dotfiles.Where(d => d.Group is DisplayGroup.Drifted or DisplayGroup.Missing or DisplayGroup.CantCheck || ReferenceEquals(d, selected)).ToList();
        if (dotfiles.Count > 0)
        {
            entries.Add(("dotfiles/", "dotfiles/", [.. dotfiles], false));
            entries.AddRange(shown.Select(d => ("dotfiles/" + d.Id, d.Id, (IReadOnlyList<ItemViewModel>)[d], true)));
            if (dotfiles.Count > shown.Count)
            {
                // Keyed with a NUL, which no file name holds, so a dotfile whose id is `…` keeps a node of its own.
                entries.Add(("dotfiles/\0more", $"{dotfiles.Count - shown.Count} more, in step", [], true));
            }
        }

        // Named as the file is written: the host in file-name form, which may differ from the host name in case.
        entries.Add(("fleet", FleetFile.RepoPath(FleetFile.NormalizeHost(status.Host)), [], false));

        return [.. entries.Select(e => new RepoFile(e.Key, e.Name, e.Items, e.Child,
            // The dotfiles folder lists its problem files below it, so it doesn't repeat their glyph.
            e.Name == "dotfiles/" && shown.Count > 0 ? null : Worst(e.Items),
            selected is not null && (e.Child ? e.Items.Contains(selected) : e.Items.Contains(selected) && selected.Kind != ItemKind.Dotfile || LinkedIn(selected, e.Key)),
            e.Child && e.Items.Count == 0))];
    }

    // The other OS's package of a linked item is in that package manager's file, so the file is highlighted for it too. Its
    // state isn't that file's: on Windows the Brewfile isn't checked, so a missing WinGet package doesn't mark it.
    private static bool LinkedIn(ItemViewModel selected, string key) =>
        selected.Item.Linked is { Native: not null, Item.Backend: PackageBackend.Brew or PackageBackend.Winget } linked && key == FileOf(linked);

    // A package of backend's that one of its files lists.
    private static bool Listed(CatalogItem side, PackageBackend backend) => side.Item.Backend == backend && side.Native is not null;

    // The package file that lists a Homebrew or WinGet package: a profile's, or the shared one.
    private static string FileOf(CatalogItem side) => side.Native?.File ?? SharedFile(side.Item.Backend ?? PackageBackend.Brew);

    private static string SharedFile(PackageBackend backend) =>
        backend == PackageBackend.Winget ? Workspace.WingetConfigurationName : Workspace.BrewfileName;

    /// <summary>The worst problem among <paramref name="items"/>: missing, then drifted, then can't check.</summary>
    private static DisplayGroup? Worst(IReadOnlyList<ItemViewModel> items) =>
        items.Any(i => i.Group == DisplayGroup.Missing) ? DisplayGroup.Missing
        : items.Any(i => i.Group == DisplayGroup.Drifted) ? DisplayGroup.Drifted
        : items.Any(i => i.Group == DisplayGroup.CantCheck) ? DisplayGroup.CantCheck
        : null;
}
