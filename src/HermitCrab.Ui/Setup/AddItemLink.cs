using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Setup;

/// <summary>
/// The Add screen's links (<see cref="PackageAddition.Counterpart"/>): a package added with its other OS's pair, or found
/// for another OS's package with <c>e</c>, is linked to it on the Brewfile line, so the two show as one item. When
/// <c>e</c> finds this OS's package in the repo already, or the person picks one that is, ↵ writes only the link rather
/// than refusing it as listed.
/// </summary>
public sealed partial class AddItemViewModel
{
    /// <summary>What ↵ links the package to: the other OS's package <c>e</c> found it for, or its pair when that's on.
    /// Null for none, and for a pair that can't be linked (anything but a Homebrew package and a WinGet one).</summary>
    private PackageRef? LinkTo => Package is { } hit && (Original?.Package ?? (AddsPair ? Pair?.Hit.Ref : null)) is { } other
        && RepoActions.CanLink(hit.Ref, other)
            ? other
            : null;

    /// <summary>↵ writes only the link: the package <c>e</c> found is in the repo already.</summary>
    public bool LinksOnly => Original is { } original && Package is { } hit && Destination?.Value is PackageDestination where
        && RepoActions.CanLink(hit.Ref, original.Package)
        && _actions.LinksOnly(new PackageAddition(hit, where) { Counterpart = original.Package });

    /// <summary><c>Mozilla.Firefox is already in configuration.dsc.yaml: ↵ links it to cask "firefox" in Brewfile,
    /// writing only cask "firefox" # winget: Mozilla.Firefox.</c></summary>
    private string? LinkOnlyWrites => LinksOnly && Package is { } hit && Destination?.Value is PackageDestination where && Original is { } original
        ? $"{_actions.AlreadyListed(hit, where)?.TrimEnd('.')}: ↵ links it to {original.Entry} in {_actions.LinkFile(hit.Ref, original.Package) ?? original.Where.File}, writing only {RepoActions.LinkEntry(hit.Ref, original.Package)}."
        : null;

    /// <summary>↵ only remembers the match: the package picked for another OS's is in the repo already, and the two can't
    /// be linked (an App Store app, a mise tool). Nothing in the repo changes; What's next and the review of them all stop
    /// looking for it.</summary>
    public bool RemembersOnly => Original is { } original && Package is { } hit && Destination?.Value is PackageDestination where
        && !RepoActions.CanLink(hit.Ref, original.Package)
        && _actions.AlreadyListed(hit, where) is not null;

    private string? RememberOnlyWrites => RemembersOnly && Package is { } hit && Destination?.Value is PackageDestination where && Original is { } original
        ? $"{_actions.AlreadyListed(hit, where)?.TrimEnd('.')}: ↵ remembers it as {original.Entry}'s {ThisOs} version. The two can't be linked, so they stay separate items."
        : null;

    /// <summary>What an add writes besides the package, kept short for the form's three lines:
    /// <c> Links them (# winget: Mozilla.Firefox).</c></summary>
    private string LinkWrites => LinkTo is { } other && Package is { } hit
        ? $" Links them ({PackageLinks.Comment(hit.Ref.Backend == PackageBackend.Winget ? hit.Ref.Id : other.Id)})."
        : "";

    /// <summary>The hint's ↵ when it only links, or only remembers.</summary>
    private string? LinkOnlyHint => Original is not { } original ? null
        : LinksOnly ? $"↵ link to {original.Entry}"
        : RemembersOnly ? $"↵ remember for {original.Entry}"
        : null;

    /// <summary>The package as ↵ adds it, with what it's linked to.</summary>
    private PackageAddition Addition(PackageHit hit, PackageDestination where, int? stage) =>
        new(hit, where) { Note = Note, Version = Version, Stage = stage, Counterpart = LinkTo };
}
