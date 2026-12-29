using HermitCrab.Engine.Transport;

namespace HermitCrab.Tui.Plain;

/// <summary>
/// Where the prerequisite installers' output goes, one file a run: the screen shows a line of it, and this keeps all of
/// it. <c>~/Library/Logs/hermitcrab</c> on macOS (where Console.app looks), <c>%LOCALAPPDATA%\HermitCrab\Logs</c> on
/// Windows, and <c>$XDG_STATE_HOME/hermitcrab/logs</c> (<c>~/.local/state</c>) elsewhere.
/// </summary>
public sealed class SetupLog(TextWriter writer, string path) : IDisposable
{
    /// <summary>The file, as a person would type it (<c>~/…</c> under the home folder).</summary>
    public string Path { get; } = path;

    /// <summary>Where it's written.</summary>
    public TextWriter Writer { get; } = writer;

    /// <summary>The folder for <paramref name="os"/>.</summary>
    public static string Folder(TargetOs os, Func<string, string?> env, string home) => os switch
    {
        TargetOs.MacOS => System.IO.Path.Combine(home, "Library", "Logs", "hermitcrab"),
        TargetOs.Windows => System.IO.Path.Combine(env("LOCALAPPDATA") is { Length: > 0 } local ? local : System.IO.Path.Combine(home, "AppData", "Local"), "HermitCrab", "Logs"),
        _ => System.IO.Path.Combine(env("XDG_STATE_HOME") is { Length: > 0 } state ? state : System.IO.Path.Combine(home, ".local", "state"), "hermitcrab", "logs"),
    };

    /// <summary>A new log in <see cref="Folder"/>, named for <paramref name="now"/> (with <c>-2</c>, <c>-3</c>… when a run
    /// in the same second has the name); null when it can't be written, which leaves the install to go on without one.</summary>
    public static SetupLog? Open(TargetOs os, DateTimeOffset now)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Open(Folder(os, Environment.GetEnvironmentVariable, home), home, os, now);
    }

    internal static SetupLog? Open(string folder, string home, TargetOs os, DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var name = $"setup-{now.LocalDateTime:yyyyMMdd-HHmmss}";
            for (var n = 1; ; n++)
            {
                var file = System.IO.Path.Combine(folder, n == 1 ? $"{name}.log" : $"{name}-{n}.log");
                try
                {
                    // CreateNew: another run's log is never written into.
                    var writer = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
                    return new SetupLog(writer, Shown(file, home, os));
                }
                catch (IOException) when (File.Exists(file) && n < 100)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ~/Library/Logs/hermitcrab/… rather than /Users/me/…; Windows paths stay whole, since ~ means nothing to cmd.
    internal static string Shown(string file, string home, TargetOs os) =>
        os != TargetOs.Windows && home.Length > 0 && file.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + file[home.Length..] : file;

    public void Dispose() => Writer.Dispose();
}
