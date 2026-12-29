using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>One line of the Enter menu: its key, what it does, and the work.</summary>
public sealed record MenuAction(string Key, string Label, Func<Task> Run)
{
    /// <summary>Another key that runs it, not shown: <c>a</c> on an administrator setting's fix, which <c>f</c> is listed as.</summary>
    public char? Also { get; init; }
}

/// <summary>The Enter menu on a package, toolchain or setting: what can be done with it in its state, each with a key. ↑↓ and
/// j/k choose, ↵ or an action's key runs it, esc closes it (<see cref="ShellViewModel"/>). Settings' profile picker is one
/// too, with a title and no item.</summary>
public sealed partial class ItemMenuViewModel(ItemViewModel? item, IReadOnlyList<MenuAction> actions, string? title = null) : ObservableObject
{
    public ItemViewModel? Item { get; } = item;

    /// <summary>What its frame says: the item's id, or the title it was given.</summary>
    public string Title { get; } = title ?? item?.Id ?? "";

    public IReadOnlyList<MenuAction> Actions { get; } = actions;

    [ObservableProperty]
    private int _selectedIndex;

    public MenuAction? Selected => SelectedIndex >= 0 && SelectedIndex < Actions.Count ? Actions[SelectedIndex] : null;

    public void Move(int step) => SelectedIndex = Math.Clamp(SelectedIndex + step, 0, Math.Max(0, Actions.Count - 1));

    /// <summary>The action whose key is <paramref name="key"/>, or null.</summary>
    public MenuAction? For(char key) => Actions.FirstOrDefault(a => a.Key.Length == 1 && a.Key[0] == key)
        ?? Actions.FirstOrDefault(a => a.Also == key);
}

/// <summary>A yes or no the person answers before something changes the repo or the machine, in a short fixed shape that
/// reads at a glance: what it does in one line, each command on one line, one line on how it runs, then the answers.
/// Everything else (notes, the commands in full, a link) is behind i, never shown by default. No is the default: ↵, n and
/// esc all answer it; only y says yes, and i only shows or hides the details. With no <see cref="Yes"/> there's nothing to
/// say yes to, only to read (an uninstall HermitCrab leaves to the person).</summary>
/// <param name="Title">The question: <c>Remove ripgrep from your spec?</c></param>
/// <param name="What">What it does, in one short line: <c>Homebrew formula ripgrep 14.1.1</c>.</param>
/// <param name="Yes">The yes button's label (<c>remove</c>, <c>uninstall</c>); null for none.</param>
/// <param name="OnYes">What y does.</param>
public sealed record Question(string Title, string What, string? Yes, Func<Task>? OnYes)
{
    /// <summary>The exact commands a yes runs, as they'll be typed; drawn one line each, in full behind i.</summary>
    public IReadOnlyList<string> Commands { get; init; } = [];

    /// <summary>One short line on how it runs: <c>Runs in the terminal; it may ask for your password.</c></summary>
    public string? Footer { get; init; }

    /// <summary>Everything else worth knowing, shown only after i.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>Where to read more, shown with the details.</summary>
    public string? Link { get; init; }

    /// <summary>A second yes, on b: its button's label (<c>both</c>, for a linked package's two sides); null for none.</summary>
    public string? Both { get; init; }

    /// <summary>What b does.</summary>
    public Func<Task>? OnBoth { get; init; }

    /// <summary>i has opened the details.</summary>
    public bool ShowsDetails { get; init; }

    /// <summary>There's something behind i.</summary>
    public bool HasDetails => More.Count > 0;

    /// <summary>What i shows: the details, the commands in full, and the link.</summary>
    public IReadOnlyList<string> More =>
    [
        .. Details,
        .. Commands.Count > 0 ? ["Runs exactly:", .. Commands.Select(c => "  " + c)] : Array.Empty<string>(),
        .. Link is { } link ? [link] : Array.Empty<string>(),
    ];
}
