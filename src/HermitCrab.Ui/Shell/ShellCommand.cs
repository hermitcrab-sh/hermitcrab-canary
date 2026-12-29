namespace HermitCrab.Ui.Shell;

/// <summary>
/// One thing the user can do, reachable three ways: its key, the <c>^p</c> palette, and the <c>?</c> key help.
/// One table feeds all three, so a key can't be documented in one place and do something else in another.
/// </summary>
/// <param name="Id">Stable name: <c>fix.selected</c>.</param>
/// <param name="Label">What the palette shows, worked out when it opens: <c>Fix selected · .zshrc</c>.</param>
/// <param name="Key">The key as the design writes it (<c>f</c>, <c>⇧A</c>, <c>^p</c>), or empty for a command
/// reached only through the palette.</param>
/// <param name="CanRun">Whether it would do anything right now; the palette leaves out commands that wouldn't.</param>
/// <param name="Run">What it does.</param>
public sealed record ShellCommand(string Id, Func<string> Label, string Key, Func<bool> CanRun, Func<Task> Run)
{
    /// <summary>The short label for the status bar's key hints: <c>fix</c>, <c>fix all</c>.</summary>
    public string? Hint { get; init; }
}
