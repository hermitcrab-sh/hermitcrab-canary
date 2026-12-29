// Adapted from Tweed.TestSupport.FakeGitRunner (Tweed, (c) John Campion Jr), generalized from git to any
// command and extended with an in-memory file system and a scripted target description.

using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>
/// A target that answers from a rule table and an in-memory file system instead of touching a machine. Strict:
/// any command without a rule comes back as a failure naming it, so a test declares every command it depends
/// on. This is how backends are tested against recorded <c>chezmoi</c>/<c>brew</c>/<c>winget</c> output on any
/// OS, in milliseconds.
/// </summary>
internal sealed class FakeTransport : ITransport
{
    private readonly List<(Func<CommandRequest, bool> Match, Func<CommandRequest, CliResult> Result)> _rules = [];
    private readonly List<CommandRequest> _calls = [];
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>A macOS desktop session; replace it to test other targets.</summary>
    public TargetInfo Target { get; set; } = new(
        TargetOs.MacOS, "macOS 26.0 (build 25A354)", "arm64", "test-mac", "tester", "/Users/tester",
        SessionKind.Desktop, "Fake desktop session.")
    {
        TempDirectory = "/tmp",
    };

    /// <summary>Every command run so far, in order.</summary>
    public IReadOnlyList<CommandRequest> Calls
    {
        get { lock (_gate) { return [.. _calls]; } }
    }

    /// <summary>The files on the fake target, by path.</summary>
    public IReadOnlyDictionary<string, string> Files
    {
        get { lock (_gate) { return new Dictionary<string, string>(_files); } }
    }

    /// <summary>Answer commands matching <paramref name="match"/> with <paramref name="result"/>.</summary>
    public FakeTransport Expect(Func<CommandRequest, bool> match, CliResult result) => Expect(match, _ => result);

    /// <inheritdoc cref="Expect(Func{CommandRequest,bool},CliResult)"/>
    public FakeTransport Expect(Func<CommandRequest, bool> match, Func<CommandRequest, CliResult> result)
    {
        lock (_gate) { _rules.Add((match, result)); }
        return this;
    }

    /// <summary>Answer <c>exe arg0 arg1…</c> when the call starts with exactly those arguments.</summary>
    public FakeTransport Expect(string executable, string[] argumentPrefix, CliResult result) =>
        Expect(c => c.Executable == executable && c.Arguments.Take(argumentPrefix.Length).SequenceEqual(argumentPrefix), result);

    /// <inheritdoc cref="Expect(string,string[],CliResult)"/>
    public FakeTransport Expect(string executable, string[] argumentPrefix, Func<CommandRequest, CliResult> result) =>
        Expect(c => c.Executable == executable && c.Arguments.Take(argumentPrefix.Length).SequenceEqual(argumentPrefix), result);

    /// <summary>A chezmoi whose <c>init</c> keeps the profile a <c>--promptChoice</c> answers, as the real one does
    /// through its config: a profile already saved stays unless <c>--prompt</c> asks again (chezmoi 2.73.3), and
    /// <c>chezmoi data</c> gives it back with the config file's path.</summary>
    public FakeTransport WithChezmoiProfiles(string? saved = null, string configFile = "/Users/tester/.config/chezmoi/chezmoi.toml")
    {
        var profile = saved;
        Expect(c => c.Arguments.Contains("init"), c =>
        {
            if (c.Arguments.SkipWhile(a => a != "--promptChoice").Skip(1).FirstOrDefault() is { } answer
                && (profile is null || c.Arguments.Contains("--prompt")))
            {
                profile = answer[(answer.IndexOf('=') + 1)..];
            }

            return Results.Ok();
        });
        return Expect(c => c.Arguments.Contains("data"), _ => Results.Ok(
            $"{{\"chezmoi\":{{\"configFile\":\"{System.Text.Json.JsonEncodedText.Encode(configFile)}\"}}{(profile is null ? "" : $",\"profile\":\"{profile}\"")}}}"));
    }

    /// <summary>Put a file on the fake target.</summary>
    public FakeTransport WithFile(string path, string contents)
    {
        lock (_gate) { _files[path] = contents; }
        return this;
    }

    public Task<TargetInfo> DescribeAsync(CancellationToken ct = default) => Task.FromResult(Target);

    /// <summary>Answer commands matching <paramref name="match"/> only when the task <paramref name="result"/> hands back
    /// completes: a command held open, as a long <c>chezmoi apply</c> is, so a test can see what shows while it runs.
    /// Checked before the other rules, the latest first. Nothing is streamed for it: the test prints through the request's
    /// <see cref="CommandRequest.OnOutputLine"/> itself, while it holds the command open.</summary>
    public FakeTransport Hold(Func<CommandRequest, bool> match, Func<CommandRequest, Task<CliResult>> result)
    {
        lock (_gate) { _held.Add((match, result)); }
        return this;
    }

    private readonly List<(Func<CommandRequest, bool> Match, Func<CommandRequest, Task<CliResult>> Result)> _held = [];

    public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default)
    {
        Func<CommandRequest, CliResult>? matched = null;
        Func<CommandRequest, Task<CliResult>>? held = null;
        lock (_gate)
        {
            _calls.Add(request);
            held = _held.LastOrDefault(r => r.Match(request)).Result;
            matched = _rules.FirstOrDefault(r => r.Match(request)).Result;
        }

        if (held is not null)
        {
            return held(request);
        }

        var result = matched?.Invoke(request) ?? Results.Fail($"FakeTransport had no rule for `{request}`");

        // Stream the scripted output line by line, the way the real runner does when asked to. A command that never
        // started printed nothing: its message is the runner's own.
        if (request.OnOutputLine is { } onLine && result.Failure != CliFailure.NotStarted)
        {
            foreach (var line in (result.Stdout + result.Stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                onLine(line.TrimEnd('\r'));
            }
        }

        return Task.FromResult(result);
    }

    public Task<string?> ReadFileAsync(string path, CancellationToken ct = default)
    {
        lock (_gate) { return Task.FromResult(_files.GetValueOrDefault(path)); }
    }

    /// <summary>Make every write take this long, so two writers started together really overlap. Without it,
    /// writes complete synchronously and a race between them can't happen in a test.</summary>
    public TimeSpan WriteDelay { get; set; }

    /// <summary>A write to a path this matches throws, as a full disk or a read-only file would.</summary>
    public Func<string, bool>? FailWrite { get; set; }

    public async Task WriteFileAsync(string path, string contents, CancellationToken ct = default)
    {
        if (FailWrite?.Invoke(path) == true)
        {
            throw new IOException($"Can't write {path}.");
        }

        if (WriteDelay > TimeSpan.Zero)
        {
            await Task.Delay(WriteDelay, ct);
        }

        lock (_gate) { _files[path] = contents; }
    }

    public Task<string?> HashFileAsync(string path, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_files.TryGetValue(path, out var text)
                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))) : null);
        }
    }

    public async Task CopyFileAsync(string from, string to, CancellationToken ct = default)
    {
        var text = Files.GetValueOrDefault(from) ?? throw new FileNotFoundException($"Could not find file '{from}'.");
        if (Files.ContainsKey(to))
        {
            throw new IOException($"The file '{to}' already exists.");
        }

        await WriteFileAsync(to, text, ct);
    }

    public async Task<T> WithTempDirectoryAsync<T>(Func<string, Task<T>> action)
    {
        var path = $"temp-{Guid.NewGuid():N}";
        try
        {
            return await action(path);
        }
        finally
        {
            lock (_gate)
            {
                foreach (var key in _files.Keys.Where(k => k.StartsWith(path, StringComparison.Ordinal)).ToArray())
                {
                    _files.Remove(key);
                }
            }
        }
    }

    public Task DeleteFileAsync(string path, CancellationToken ct = default)
    {
        if (FailDelete?.Invoke(path) == true)
        {
            throw new IOException($"The process cannot access the file '{path}' because it is being used by another process.");
        }

        lock (_gate)
        {
            _files.Remove(path);
            _links.Remove(path);
        }

        return Task.CompletedTask;
    }

    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);
    private readonly HashSet<string> _links = new(StringComparer.Ordinal);

    /// <summary>A delete of a path this matches throws, as a file another program has open would on Windows. A folder
    /// deleted with everything in it loses the rest and keeps the matching ones.</summary>
    public Func<string, bool>? FailDelete { get; set; }

    /// <summary>Put an empty folder on the fake target; folders holding a file or a link are there already.</summary>
    public FakeTransport WithFolder(string path)
    {
        lock (_gate) { _folders.Add(path); }
        return this;
    }

    /// <summary>Put a link on the fake target: a symbolic link or a junction, never followed.</summary>
    public FakeTransport WithLink(string path)
    {
        lock (_gate) { _links.Add(path); }
        return this;
    }

    private static bool Under(string path, string folder) =>
        path.Length > folder.Length + 1 && path.StartsWith(folder, StringComparison.Ordinal) && path[folder.Length] is '/' or '\\';

    private IEnumerable<string> Everything() => _files.Keys.Concat(_folders).Concat(_links);

    /// <summary>Remove the folder and all of it, as a real <c>chezmoi purge</c> would; for a rule that stands in for one.</summary>
    public void RemoveTree(string path)
    {
        lock (_gate)
        {
            foreach (var p in Everything().Where(p => p == path || Under(p, path)).ToArray())
            {
                _files.Remove(p);
                _folders.Remove(p);
                _links.Remove(p);
            }
        }
    }

    public Task<PathKind> GetPathKindAsync(string path, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(
                _links.Contains(path) ? PathKind.Link
                : _files.ContainsKey(path) ? PathKind.File
                : _folders.Contains(path) || Everything().Any(p => Under(p, path)) ? PathKind.Directory
                : PathKind.None);
        }
    }

    public Task<IReadOnlyList<string>?> ListDirectoryAsync(string path, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!_folders.Contains(path) && !Everything().Any(p => Under(p, path)))
            {
                return Task.FromResult<IReadOnlyList<string>?>(null);
            }

            return Task.FromResult<IReadOnlyList<string>?>([.. Everything().Where(p => Under(p, path))
                .Select(p => p[(path.Length + 1)..].Split('/', '\\')[0]).Distinct().Order(StringComparer.Ordinal)]);
        }
    }

    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var inside = Everything().Where(p => Under(p, path)).ToArray();
            if (!recursive && inside.Length > 0)
            {
                throw new IOException($"Directory not empty: '{path}'");
            }

            var failed = inside.Where(p => FailDelete?.Invoke(p) == true).ToArray();
            foreach (var p in inside.Except(failed))
            {
                _files.Remove(p);
                _folders.Remove(p);
                _links.Remove(p);
            }

            if (failed.Length > 0)
            {
                throw new IOException($"The process cannot access the file '{failed[0]}' because it is being used by another process.");
            }

            _folders.Remove(path);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Canned results, built through <see cref="CliResult"/>'s own factories so the exit code stays in
/// step with the failure kind, exactly as the real runner reports it.</summary>
internal static class Results
{
    public static CliResult Ok(string stdout = "") => CliResult.Success(stdout);

    public static CliResult Fail(string stderr, int exitCode = 1, string stdout = "") =>
        CliResult.Failed(CliFailure.ExitCode, stdout, stderr, exitCode);

    public static CliResult NotStarted(string stderr = "not found") => CliResult.Failed(CliFailure.NotStarted, "", stderr);

    public static CliResult TimedOut() => CliResult.Failed(CliFailure.TimedOut, "", "timed out");
}
