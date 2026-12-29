using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Status;

/// <summary>Where one item stands on this machine. The spec's five states plus <see cref="CheckFailed"/>: a
/// check that couldn't run (brew missing, a timeout, output nobody can read) is neither "not applicable here"
/// nor drift, and saying either would be dishonest.</summary>
public enum ItemState
{
    /// <summary>The machine matches the spec.</summary>
    Ok,

    /// <summary>Present, but different from the spec (a dotfile edited by hand, a setting changed back).</summary>
    Drifted,

    /// <summary>Should be there and isn't.</summary>
    Missing,

    /// <summary>Doesn't apply to this OS, or needs a session this isn't (a desktop, not SSH).</summary>
    CantCheckHere,

    /// <summary>A manual step, wish or package setup that still needs a person.</summary>
    Manual,

    /// <summary>The check itself failed to produce an answer.</summary>
    CheckFailed,
}

public static class ItemStates
{
    /// <summary>The order a status list groups by: what needs fixing first, what's fine last.</summary>
    public static IReadOnlyList<ItemState> DisplayOrder { get; } =
    [
        ItemState.Drifted,
        ItemState.Missing,
        ItemState.CheckFailed,
        ItemState.Manual,
        ItemState.CantCheckHere,
        ItemState.Ok,
    ];

    /// <summary>How the state reads to a person.</summary>
    public static string Label(this ItemState state) => state switch
    {
        ItemState.Ok => "ok",
        ItemState.Drifted => "drifted",
        ItemState.Missing => "missing",
        ItemState.CantCheckHere => "can't check here",
        ItemState.Manual => "manual",
        ItemState.CheckFailed => "check failed",
        _ => state.ToString(),
    };

    /// <summary>The stable name a state is stored under in a fleet file.</summary>
    public static string Key(this ItemState state) => state switch
    {
        ItemState.CantCheckHere => "cant-check-here",
        ItemState.CheckFailed => "check-failed",
        _ => state.ToString().ToLowerInvariant(),
    };

    public static ItemState? FromKey(string key) =>
        Enum.GetValues<ItemState>().Cast<ItemState?>().FirstOrDefault(s => s!.Value.Key() == key);

    /// <summary>Whether a fix (<c>chezmoi apply</c>) could change this state.</summary>
    public static bool IsFixable(this ItemState state) => state is ItemState.Drifted or ItemState.Missing;

    /// <summary>Whether <c>hermitcrab status</c> counts this state as something wrong, and exits 1 for it: drifted, missing,
    /// or a check that gave no answer.</summary>
    public static bool IsProblem(this ItemState state) => state is ItemState.Drifted or ItemState.Missing or ItemState.CheckFailed;
}

/// <summary>One item's verdict.</summary>
/// <param name="Item">The item.</param>
/// <param name="State">See <see cref="ItemState"/>.</param>
/// <param name="Summary">One line saying why — the tool's own words where it has them.</param>
public sealed record ItemResult(CatalogItem Item, ItemState State, string Summary)
{
    private readonly string _summary = ToolText.Clean(Summary);
    private readonly string? _detail;

    /// <summary>What the status screen and <c>hermitcrab status</c> show for it. Often built from a tool's output, so
    /// it's always <see cref="ToolText.Clean"/>ed.</summary>
    public string Summary
    {
        get => _summary;
        init => _summary = ToolText.Clean(value);
    }

    /// <summary>The longer story for a detail pane: a diff, the check's stderr. Null when there isn't one. Made
    /// <see cref="ToolText.Printable"/>, but not redacted: a diff of the user's own file must read as the file does.</summary>
    public string? Detail
    {
        get => _detail;
        init => _detail = value is null ? null : ToolText.IsPrintable(value) ? value : ToolText.Printable(value);
    }

    /// <summary>For an installed package, what its package manager says about versions; null for anything else, and
    /// when the package manager couldn't say.</summary>
    public PackageVersion? Version { get; init; }

    /// <summary>For a toolchain, what its own installer said and the other installs of its runtime; null for anything else.</summary>
    public ToolchainFindings? Toolchain { get; init; }

    /// <summary>It isn't right, and this session can't put it right: it waits on a person, of the kind named. Null for
    /// everything a fix here can do, or that's left for another reason.</summary>
    public PersonNeeded? NeedsPerson { get; init; }

    /// <summary>It couldn't be checked because a chezmoi template needs 1Password, and chezmoi couldn't use it
    /// (<see cref="Setup.OnePassword.NeededBy"/>).</summary>
    public bool NeedsOnePassword { get; init; }

    public string Id => Item.Id;
}

/// <summary>Who an item waits on, when this session can't put it right itself (<see cref="ItemResult.NeedsPerson"/>).</summary>
public enum PersonNeeded
{
    /// <summary>An administrator, for a one-time install this session can't elevate to: official Python on Windows
    /// installs the Python install manager's MSI that way.</summary>
    Administrator,
}

/// <summary>Another install of a toolchain's runtime, beside the one the spec chose. HermitCrab never removes one.</summary>
/// <param name="Owner">Who put it there: "Homebrew", "Microsoft's .pkg installer".</param>
/// <param name="What">What's there: "node 26.12.1", "8.0.422 and 10.0.301", or the path found on PATH.</param>
/// <param name="Remove">How a person takes it off.</param>
public sealed record OtherInstall(string Owner, string What, string Remove);

/// <summary>A toolchain's check, in its two parts.</summary>
/// <param name="Installer">What the chosen installer's own check said. The item's state is this, or drifted when it's
/// ok and other installs are there: a fix can put the chosen one right, but only a person removes the others.</param>
/// <param name="Others">The other installs of the runtime found here.</param>
public sealed record ToolchainFindings(ItemState Installer, IReadOnlyList<OtherInstall> Others);

/// <summary>
/// An installed package's version and the newest its package manager knows of. Information only: the Brewfile and the
/// WinGet configuration don't pin versions, so an update being available never changes an item's state.
/// </summary>
/// <param name="Installed">The version installed, in the package manager's own form (<c>1.1_7</c>, <c>&gt; 1.8.10</c>).</param>
/// <param name="Newest">The newest version the package manager's index has, or null when it has none.</param>
/// <param name="UpdateAvailable">The package manager itself counts the package as outdated.</param>
public sealed record PackageVersion(string Installed, string? Newest, bool UpdateAvailable)
{
    /// <summary>Pinned in the package manager, so an upgrade would leave it where it is.</summary>
    public bool Pinned { get; init; }

    /// <summary>The app updates itself (a cask with <c>auto_updates</c>). <see cref="Installed"/> is the app's own
    /// version when <see cref="Recorded"/> is set; otherwise it's the version the package manager installed, which the
    /// app may have moved past.</summary>
    public bool UpdatesItself { get; init; }

    /// <summary>The version the package manager recorded when it installed the app, set only when
    /// <see cref="Installed"/> was read from the app itself.</summary>
    public string? Recorded { get; init; }

    /// <summary>Whose index <see cref="Newest"/> comes from: <c>Homebrew</c>, <c>winget</c>.</summary>
    public string Index { get; init; } = "";

    /// <summary>When that index was last refreshed (Homebrew's last <c>brew update</c>), when it can be told.
    /// "Newest" is only as fresh as this.</summary>
    public DateTimeOffset? IndexUpdatedAt { get; init; }

    /// <summary>Text from a package's own metadata, made safe to print: a control character (an escape sequence's
    /// ESC, a line break) becomes <c>?</c>, so a version can't redraw the terminal or spill onto another line.</summary>
    internal static string Printable(string text) =>
        text.Any(char.IsControl) ? string.Concat(text.Select(c => char.IsControl(c) ? '?' : c)) : text;
}
