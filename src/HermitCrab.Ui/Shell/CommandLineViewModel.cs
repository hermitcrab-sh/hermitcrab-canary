using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Shell;

/// <summary>One row of the command line's autocomplete popup.</summary>
/// <param name="Text">What Tab puts on the line: <c>ghostty</c>, <c>--group=drifted</c>, <c>fix</c>.</param>
/// <param name="Meta">The right-hand column: <c>package · brew</c>, <c>flag</c>, <c>command</c>.</param>
/// <param name="Group">The item's state group, for its glyph and color; null for flags and verbs.</param>
public sealed record Completion(string Text, string Meta, DisplayGroup? Group = null);

/// <summary>
/// The <c>:</c> command line (design 2a): what's typed, the completions for the word being typed, and the ghost
/// text that Tab would accept. It understands:
/// <list type="bullet">
/// <item><c>fix ID…</c>, <c>fix --all</c>, <c>fix --group=drifted</c></item>
/// <item><c>check [ID…]</c> (all when no ids), <c>tick ID</c>, <c>dry-run [ID…]</c></item>
/// <item><c>log</c>, <c>help</c>, <c>q</c>/<c>quit</c></item>
/// </list>
/// </summary>
public sealed partial class CommandLineViewModel(StatusViewModel status) : ObservableObject
{
    /// <summary>Verbs, in the order an empty line offers them.</summary>
    public static readonly IReadOnlyList<(string Verb, string Meta, bool TakesIds)> Verbs =
    [
        ("fix", "fix items with chezmoi apply", true),
        ("check", "check again (all, or the ids given)", true),
        ("dry-run", "what fix would do; changes nothing", true),
        ("tick", "tick or untick a manual step", true),
        ("setup", "set up this machine: chezmoi apply in the terminal", false),
        ("1password", "check access or sign in to 1Password", false),
        ("log", "show the log", false),
        ("help", "keys and commands", false),
        ("quit", "leave hermitcrab", false),
    ];

    private static readonly string[] FixFlags = ["--all", "--group=drifted", "--group=missing"];

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private int _selectedIndex;

    public IReadOnlyList<Completion> Completions { get; private set; } = [];

    /// <summary>The rest of the selected completion after what's typed (<c>hostty</c> for <c>:fix g</c>), shown
    /// dimmed after the cursor; empty when there's nothing to add.</summary>
    public string Ghost =>
        SelectedIndex >= 0 && SelectedIndex < Completions.Count
        && Completions[SelectedIndex].Text.StartsWith(CurrentWord, StringComparison.OrdinalIgnoreCase)
            ? Completions[SelectedIndex].Text[CurrentWord.Length..]
            : "";

    /// <summary>The word being typed: everything after the last space.</summary>
    public string CurrentWord => Text[(Text.LastIndexOf(' ') + 1)..];

    public void Clear() => Text = "";

    public void Type(char c) => Text += c;

    public void Backspace()
    {
        if (Text.Length > 0)
        {
            Text = Text[..^1];
        }
    }

    public void Move(int delta)
    {
        if (Completions.Count > 0)
        {
            SelectedIndex = (SelectedIndex + delta % Completions.Count + Completions.Count) % Completions.Count;
        }
    }

    /// <summary>Tab: replace the word being typed with the selected completion, and a space after it.</summary>
    public void Accept()
    {
        if (SelectedIndex < 0 || SelectedIndex >= Completions.Count)
        {
            return;
        }

        var head = Text[..(Text.LastIndexOf(' ') + 1)];
        Text = head + Completions[SelectedIndex].Text + " ";
    }

    partial void OnTextChanged(string value) => Refresh();

    partial void OnSelectedIndexChanged(int value) => OnPropertyChanged(nameof(Ghost));

    private void Refresh()
    {
        var words = Text.Split(' ');
        var word = words[^1];
        var verbs = Verbs.AsEnumerable();
        if (status.Workspace.Context.Target is { Os: HermitCrab.Engine.Transport.TargetOs.Windows, HasDesktopSession: true })
        {
            verbs = verbs.Append(("debloat", "review Windows app cleanup", false));
        }

        Completions = words.Length == 1
            ? [.. verbs.Where(v => v.Verb.StartsWith(word, StringComparison.OrdinalIgnoreCase)).Select(v => new Completion(v.Verb, v.Meta))]
            : ArgumentCompletions(words[0].ToLowerInvariant(), word);

        // The selection after the new list: a list bound to both clears its selection when its items are replaced,
        // and writes that back, so a selection set first would be lost.
        SelectedIndex = -1;
        OnPropertyChanged(nameof(Completions));
        SelectedIndex = Completions.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(Ghost));
    }

    private IReadOnlyList<Completion> ArgumentCompletions(string verb, string word)
    {
        if (!Verbs.Any(v => v.Verb == verb && v.TakesIds))
        {
            return [];
        }

        // Ids first, ranked the way the screen is (what needs fixing first), then flags.
        var ids = status.Items
            .Where(i => verb != "tick" || i.IsTickable)
            .Where(i => Matches(i.Id, word))
            .OrderBy(i => i.Id.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => Rank(i.Group))
            .ThenBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .Take(30)
            .Select(i => new Completion(i.Id, i.BackendLabel.Length > 0 ? $"{i.KindLabel} · {i.BackendLabel}" : i.KindLabel, i.Group));
        var flags = verb == "fix" && (word.Length == 0 || word.StartsWith('-'))
            ? FixFlags.Where(f => f.StartsWith(word, StringComparison.OrdinalIgnoreCase)).Select(f => new Completion(f, "flag"))
            : [];
        return [.. ids, .. flags];
    }

    // Missing and drifted first: they're why anyone opens the command line.
    private static int Rank(DisplayGroup? group) => group switch
    {
        DisplayGroup.Missing => 0,
        DisplayGroup.Drifted => 1,
        DisplayGroup.CantCheck => 2,
        DisplayGroup.Manual => 3,
        DisplayGroup.Ok => 4,
        _ => 5,
    };

    /// <summary>Case-insensitive subsequence match, as the palette does: <c>gst</c> finds <c>ghostty</c>.</summary>
    public static bool Matches(string haystack, string needle)
    {
        var at = 0;
        foreach (var c in needle)
        {
            var found = haystack.IndexOf(c.ToString(), at, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return false;
            }

            at = found + 1;
        }

        return true;
    }
}
