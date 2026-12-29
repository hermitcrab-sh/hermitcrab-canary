using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Processes;

/// <summary>An editor to open a file in: the command, and where it came from (<c>$EDITOR</c>, or <c>vi</c> found on the PATH).</summary>
public sealed record EditorChoice(string Command, string From);

/// <summary>
/// The person's text editor, as git finds one: <c>$VISUAL</c>, then <c>$EDITOR</c>, then the platform's own (<c>vi</c>, else
/// <c>nano</c>, on macOS and Linux; Notepad on Windows). It runs with the terminal, in the plain terminal the TUI hands
/// over, so a terminal editor works; the command is the shell's, so <c>EDITOR="code -w"</c> works too.
/// </summary>
public static class Editor
{
    private static readonly string[] UnixDefaults = ["vi", "nano"];

    private static readonly char[] CmdSpecial = ['&', '|', '<', '>', '^', '%', '!', '(', ')', '"'];

    /// <summary>The editor to use, or null when there's none. <paramref name="environment"/> reads a variable;
    /// <paramref name="onPath"/> says whether a command is on the PATH.</summary>
    public static EditorChoice? Find(Func<string, string?> environment, TargetOs os, Func<string, bool> onPath)
    {
        foreach (var name in new[] { "VISUAL", "EDITOR" })
        {
            if (environment(name)?.Trim() is { Length: > 0 } command)
            {
                return new EditorChoice(command, $"${name}");
            }
        }

        if (os == TargetOs.Windows)
        {
            return onPath("notepad.exe") ? new EditorChoice("notepad.exe", "Notepad") : null;
        }

        return UnixDefaults.FirstOrDefault(onPath) is { } found ? new EditorChoice(found, found) : null;
    }

    /// <summary>The command that opens <paramref name="path"/> in <paramref name="editor"/>, with the terminal. On macOS
    /// and Linux through <c>sh</c>, as git runs it, with the path as an argument rather than spliced into the command. On
    /// Windows its words (a quoted one kept whole, for a path with spaces), through <c>cmd /c</c> when the program is a
    /// bare name, which may be a <c>.cmd</c> shim (<c>code</c>) that only cmd can start.</summary>
    public static CommandRequest Request(EditorChoice editor, string path, TargetOs os)
    {
        if (os == TargetOs.Windows)
        {
            var words = WindowsWords(editor.Command);
            // cmd reads its command line as a command, so a path holding & or | could run another: one with any of cmd's
            // special characters starts the program directly, and a shim then fails to start rather than run something.
            var bare = words[0].IndexOfAny(['\\', '/']) < 0 && !words[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && !words.Append(path).Any(w => w.IndexOfAny(CmdSpecial) >= 0);
            return bare
                ? new CommandRequest("cmd.exe", ["/c", .. words, path]) { Interactive = true, Timeout = Timeout.InfiniteTimeSpan }
                : new CommandRequest(words[0], [.. words[1..], path]) { Interactive = true, Timeout = Timeout.InfiniteTimeSpan };
        }

        return new CommandRequest("/bin/sh", ["-c", editor.Command + " \"$1\"", "sh", path]) { Interactive = true, Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>A shell, not the editor, answered: <c>sh</c>'s 127 (not found) and 126 (can't run it).</summary>
    public static bool DidntStart(CliResult run, TargetOs os) =>
        run.Failure == CliFailure.NotStarted || (os != TargetOs.Windows && run.ExitCode is 126 or 127);

    // Words split at spaces, a double-quoted run kept as one word without its quotes.
    private static List<string> WindowsWords(string command)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in command)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ' ' && !quoted)
            {
                if (word.Length > 0)
                {
                    words.Add(word.ToString());
                    word.Clear();
                }
            }
            else
            {
                word.Append(c);
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words.Count > 0 ? words : [command];
    }

    /// <summary>Whether <paramref name="command"/> is a file in one of <paramref name="path"/>'s folders (the PATH
    /// variable's value). This machine's own: the editor runs in this terminal.</summary>
    public static bool OnPath(string command, string? path) =>
        (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, command)));
}
