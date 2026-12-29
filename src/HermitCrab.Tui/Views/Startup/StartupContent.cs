using HermitCrab.Engine;
using HermitCrab.Engine.Spec;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Startup;

/// <summary>A run of text in one colour token.</summary>
public readonly record struct Seg(string Text, string Fg);

/// <summary>
/// What the screens before the status screen say: loading, the first-run welcome when there's no spec repo yet, and
/// the load error when there is one but it doesn't load. Each says what to do next; none of them leaves the user
/// at a blank terminal. <see cref="StartupView"/> lays them out.
/// </summary>
public static class StartupContent
{
    /// <summary>What the loading screen says after its spinner.</summary>
    public static string LoadingText(string? source) => $"Loading {source ?? "the spec repo"}…";

    /// <summary>The load-failed box's width on a terminal <paramref name="width"/> columns wide.</summary>
    public static int BoxWidth(int width) => Math.Min(84, width - 4);

    /// <summary>
    /// Is this the first run? Either chezmoi can't name a source directory (it isn't installed), or it names one
    /// that holds nothing: <c>chezmoi source-path</c> answers <c>~/.local/share/chezmoi</c> even before
    /// <c>chezmoi init</c> has made it, so the workspace loads, empty. A repo with a spec is set up, even with
    /// nothing in it yet.
    /// </summary>
    public static bool IsFirstRun(WorkspaceLoad load) =>
        (load.Workspace is { Items.Count: 0 } && load.Diagnostics.Any(d => d.Message.StartsWith($"No {SpecLoader.FileName} in", StringComparison.Ordinal)))
        || load.Diagnostics.Any(d => d.Message.StartsWith("Couldn't find the spec repo", StringComparison.Ordinal));

    /// <summary>The load-failed screen for a load that threw (an I/O or permissions error reading the target), so
    /// it shows like a spec that didn't load, with r to try again.</summary>
    public static WorkspaceLoad Unreadable(string? source, Exception error) =>
        new(null, [new SpecDiagnostic(DiagnosticSeverity.Error, UnreadablePrefix + error.Message, null)], source ?? "the spec repo");

    private const string UnreadablePrefix = "Couldn't read it: ";

    /// <summary>Can the welcome screen set up a repo itself? It needs chezmoi, and a workspace means chezmoi answered.</summary>
    public static bool CanSetUp(WorkspaceLoad load) => IsFirstRun(load) && load.Workspace is not null;

    /// <summary>The welcome or load-failed box's title and lines, wrapped to <paramref name="inner"/> columns.</summary>
    public static (string Title, List<List<Seg>> Lines) Content(WorkspaceLoad load, int inner)
    {
        var lines = new List<List<Seg>>();
        string title;

        if (IsFirstRun(load))
        {
            title = "Welcome to HermitCrab";
            Add(lines, "HermitCrab checks this machine against a spec repo: your chezmoi source, with a hermitcrab.yaml, a Brewfile or WinGet configuration, and your dotfiles.", Tokens.Neutral200, inner);
            lines.Add([]);
            Add(lines, load.Workspace is { } empty
                ? $"{empty.Context.SourceDirectory} has no hermitcrab.yaml, no package files and no dotfiles yet."
                : load.Diagnostics[0].Message, Tokens.DriftedFg, inner);
            if (!CanSetUp(load))
            {
                lines.Add([]);
                Add(lines, "Install chezmoi, then press r. Or point at a repo somewhere else:", Tokens.Neutral400, inner);
                Step(lines, "hermitcrab --source <dir>", "", inner);
            }
        }
        else
        {
            title = "The spec repo didn't load";
            Add(lines, $"From {load.Source}:", Tokens.Neutral400, inner);
            lines.Add([]);
            foreach (var diagnostic in load.Diagnostics)
            {
                var error = diagnostic.Severity == DiagnosticSeverity.Error;
                var text = diagnostic.Location is { } at ? $"line {at.Line}: {diagnostic.Message}" : diagnostic.Message;
                var wrapped = Words.Wrap(text, inner - 2);
                lines.AddRange(wrapped.Select((l, i) => new List<Seg>
                {
                    new(i == 0 ? (error ? "✗ " : "~ ") : "  ", error ? Tokens.MissingFg : Tokens.DriftedFg),
                    new(l, error ? Tokens.Neutral200 : Tokens.Neutral400),
                }));
            }

            lines.Add([]);
            Add(lines, load.Diagnostics.Any(d => d.Message.StartsWith(UnreadablePrefix, StringComparison.Ordinal))
                ? "Press r to try again once it can be read, or q to quit."
                : "Fix the file, then press r to load it again. `hermitcrab validate` reports the same problems.", Tokens.Neutral400, inner);
        }

        return (title, lines);
    }

    private static void Add(List<List<Seg>> lines, string text, string fg, int width) =>
        lines.AddRange(Words.Wrap(text, width).Select(l => new List<Seg> { new(l, fg) }));

    private static void Step(List<List<Seg>> lines, string command, string why, int width) =>
        lines.Add([new("  ", Tokens.Neutral400), new(command, Tokens.Accent200), new(Words.Fit($"  {why}", width - Words.Width(command) - 2), Tokens.Neutral500)]);
}
