namespace HermitCrab.Ui.Status;

/// <summary>Where a fix of one item has got to (<see cref="FixProgress.Stage"/>): the first four while it lasts, then how
/// it ended.</summary>
public enum FixStage
{
    /// <summary>Behind another fix: chezmoi runs one at a time.</summary>
    Waiting,

    /// <summary>Working out what chezmoi will run.</summary>
    Planning,

    /// <summary><c>chezmoi apply</c> is running.</summary>
    Fixing,

    /// <summary>chezmoi has finished; the item is being checked again.</summary>
    Checking,

    /// <summary>It checks ok now.</summary>
    Fixed,

    /// <summary>chezmoi finished, but the item still isn't right.</summary>
    StillWrong,

    /// <summary>chezmoi failed, or the fix stopped.</summary>
    Failed,

    /// <summary>Nothing a fix from here can do, and why.</summary>
    CantFix,
}

/// <summary>
/// A fix of one item, as its row and the detail show it: what is happening in words, while it lasts, and how it ended,
/// until the item's next check or fix (<see cref="ItemViewModel.Fix"/>).
/// </summary>
/// <param name="Stage">Where it has got to.</param>
/// <param name="Text">What is happening, or how it ended, in a sentence: <c>Fixing: chezmoi apply has run for 12s.</c></param>
public sealed record FixProgress(FixStage Stage, string Text)
{
    /// <summary>How many of chezmoi's latest lines <see cref="Output"/> keeps.</summary>
    public const int OutputLines = 3;

    /// <summary>Still going: the row spins and the item is busy.</summary>
    public bool IsActive => Stage is FixStage.Waiting or FixStage.Planning or FixStage.Fixing or FixStage.Checking;

    /// <summary>When <c>chezmoi apply</c> started, while it runs: what the text's "has run for" counts from.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>chezmoi's latest lines, as the Log has them (<see cref="HermitCrab.Engine.Processes.ToolText.Clean"/>ed), newest last.</summary>
    public IReadOnlyList<string> Output { get; init; } = [];

    /// <summary>A fix with a terminal can do it (an installer that asks for a password), and the host has one: the Enter
    /// menu offers it.</summary>
    public bool InTerminal { get; init; }

    /// <summary>Where the rest of chezmoi's output is, while it runs and after it failed; null otherwise.</summary>
    public string? LogNote => Stage switch
    {
        FixStage.Fixing => "All of chezmoi's output goes to the Log (L).",
        FixStage.Failed when Output.Count > 0 => "The Log (L) has all of chezmoi's output.",
        _ => null,
    };

    /// <summary>This, with <paramref name="line"/> (chezmoi's, already cleaned) as the newest of its output.</summary>
    public FixProgress WithLine(string line) =>
        this with { Output = [.. Output.Skip(Math.Max(0, Output.Count - OutputLines + 1)), line] };
}
