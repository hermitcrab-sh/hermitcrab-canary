using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Transport;

/// <summary>
/// The only way the engine touches a machine. Every check, every fix, every file read goes through one of
/// these, so the same engine drives the box it runs on (<see cref="LocalTransport"/>) and, in phase 2, a box
/// reached over SSH with nothing installed on it. Backends must never call <c>Process</c>, <c>File</c> or
/// <c>RuntimeInformation</c> themselves: the answer would describe the machine running HermitCrab, not the
/// target.
///
/// Paths are the TARGET's paths, in its own flavor (<c>C:\Users\me</c> on Windows).
/// </summary>
public interface ITransport
{
    /// <summary>What the target is: OS, architecture, hostname, home directory and session kind. Stable for
    /// the transport's lifetime, so implementations probe once and cache.</summary>
    Task<TargetInfo> DescribeAsync(CancellationToken ct = default);

    /// <summary>Run one command on the target. Never throws for a failing, missing or hung command — that is
    /// reported in-band through <see cref="CliResult.Failure"/>, because "brew isn't installed" is a status to
    /// show, not an exception.</summary>
    Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default);

    /// <summary>The file's text, or null when it doesn't exist. Other failures (permissions, I/O) throw.</summary>
    Task<string?> ReadFileAsync(string path, CancellationToken ct = default);

    /// <summary>Replace the file's contents, creating parent directories as needed. A reader never sees a
    /// half-written file.</summary>
    Task WriteFileAsync(string path, string contents, CancellationToken ct = default);

    /// <summary>Run with a private, empty directory on the target and discard it on every exit.</summary>
    Task<T> WithTempDirectoryAsync<T>(Func<string, Task<T>> action) =>
        throw new NotSupportedException("This transport cannot isolate a package stage.");

    /// <summary>The SHA-256 of the file's bytes, in hex, or null when it doesn't exist: for a file that isn't text.</summary>
    Task<string?> HashFileAsync(string path, CancellationToken ct = default) =>
        throw new NotSupportedException("This transport cannot hash a file.");

    /// <summary>Copy a file on the target to another place on it, byte for byte, creating parent directories as needed. A
    /// file already at <paramref name="to"/> is never replaced: that throws.</summary>
    Task CopyFileAsync(string from, string to, CancellationToken ct = default) =>
        throw new NotSupportedException("This transport cannot copy a file.");

    /// <summary>Remove the file if it exists. A missing file is not an error.</summary>
    Task DeleteFileAsync(string path, CancellationToken ct = default);

    /// <summary>What is at <paramref name="path"/>, without following a link: nothing, a file, a folder, or a link (a
    /// symbolic link, or a junction on Windows).</summary>
    Task<PathKind> GetPathKindAsync(string path, CancellationToken ct = default) =>
        throw new NotSupportedException("This transport cannot look at a path.");

    /// <summary>The names of what's in the folder (files, folders and links, none followed), or null when it isn't a folder.</summary>
    Task<IReadOnlyList<string>?> ListDirectoryAsync(string path, CancellationToken ct = default) =>
        throw new NotSupportedException("This transport cannot list a folder.");

    /// <summary>Remove the folder. <paramref name="recursive"/>: with everything in it, read-only files included, a link
    /// inside it removed itself and never followed; anything that can't be removed throws, leaving the rest removed.
    /// Otherwise only an empty folder is removed, and one with anything in it throws. A missing folder is not an error.</summary>
    Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct = default) =>
        throw new NotSupportedException("This transport cannot remove a folder.");
}

/// <summary>What is at a path, as <see cref="ITransport.GetPathKindAsync"/> sees it.</summary>
public enum PathKind
{
    None,
    File,
    Directory,

    /// <summary>A symbolic link or a junction, to a file or a folder: never followed.</summary>
    Link,
}

/// <summary>One command to run on a target. The arguments are a LIST, never a command string, so there is no
/// shell and no quoting to get wrong; a spec's own <c>check</c> command is run through an explicit shell by the
/// backend that owns it.</summary>
/// <param name="Executable">Name (resolved against the target's PATH) or full path.</param>
/// <param name="Arguments">Passed individually.</param>
public sealed record CommandRequest(string Executable, IReadOnlyList<string> Arguments)
{
    /// <summary>Working directory on the target; null inherits the transport's.</summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>Extra environment layered over the target's own.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Variables left out of the target's own environment; <see cref="Environment"/> is layered on after.</summary>
    public IReadOnlyList<string>? RemovedEnvironment { get; init; }

    /// <summary>Written to standard input, which is then closed.</summary>
    public string? Stdin { get; init; }

    /// <summary>Per-command ceiling; <see cref="CliRunner.DefaultTimeout"/> when null.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Called with each line of output (stdout and stderr, one at a time) as it arrives, for a view that
    /// streams a long run. The result still carries the full output. Null: just collect it.</summary>
    public Action<string>? OnOutputLine { get; init; }

    /// <summary>Give the command the terminal: its input and output are the user's, not collected, so an installer can
    /// ask for a password and the user sees its progress as it runs. The result carries only the exit code. Only for a
    /// plain terminal, never while the TUI is on screen: it would read the keys and draw over the screen.
    /// <see cref="Stdin"/> and <see cref="OnOutputLine"/> don't apply.</summary>
    public bool Interactive { get; init; }

    /// <summary>Shorthand for the common case.</summary>
    public static CommandRequest Of(string executable, params string[] arguments) => new(executable, arguments);

    /// <inheritdoc/>
    public override string ToString() =>
        Arguments.Count == 0 ? Executable : $"{Executable} {string.Join(' ', Arguments)}";
}
