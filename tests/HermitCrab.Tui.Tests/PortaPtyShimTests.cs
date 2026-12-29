using System.Text;
using Porta.Pty;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// HermitCrab's copy of Porta.Pty's native shim (src/HermitCrab.Cli/Native/PortaPty), which these tests load in place
/// of the package's dylib (PortaPty.targets). Our copy prepares the child's environment and resolves the program before
/// fork, so the forked child of this multithreaded process calls nothing but async-signal-safe functions up to execve;
/// 2.2.4 called setenv in the child, which can hang the spawn on a libc lock another thread held at fork. These check
/// that the environment and the program come out as the package's do, and that many spawns, in a row and at once, all start
/// and exit.
/// </summary>
[TestClass]
public sealed class PortaPtyShimTests
{
    /// <summary>Each command's deadline: a spawn that hangs fails here rather than stalling the run.</summary>
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private static async Task<(int Exit, string Output)> RunAsync(string app, string[] args, Dictionary<string, string>? env = null, bool inherit = true)
    {
        using var cts = new CancellationTokenSource(Deadline);
        using var pty = await PtyProvider.SpawnAsync(new PtyOptions
        {
            App = app,
            CommandLine = args,
            Cols = 200,
            Rows = 24,
            Cwd = Environment.CurrentDirectory,
            Environment = env ?? [],
            InheritEnvironment = inherit,
        }, cts.Token);

        var output = new StringBuilder();
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                var read = await pty.ReaderStream.ReadAsync(buffer, cts.Token);
                if (read <= 0)
                {
                    break;
                }

                output.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }
        }
        catch (IOException)
        {
            // macOS reports EIO on the controller once the child and everything holding the pty have gone.
        }

        pty.WaitForExit((int)Deadline.TotalMilliseconds).Should().BeTrue($"{app} {string.Join(' ', args)} exits");
        return (pty.ExitCode, output.ToString());
    }

    [TestMethod]
    public void The_shim_loaded_is_ours_not_the_packages()
    {
        if (!OperatingSystem.IsMacOS())
        {
            Assert.Inconclusive("HermitCrab builds its own shim on macOS only.");
        }

        // PortaPty.targets builds ours universal (arm64 and x86_64); the package's is one architecture. A fat Mach-O
        // starts 0xCAFEBABE, big-endian.
        var dylib = Directory.GetFiles(AppContext.BaseDirectory, "libporta_pty.dylib", SearchOption.AllDirectories);
        dylib.Should().NotBeEmpty();
        foreach (var path in dylib)
        {
            File.ReadAllBytes(path)[..4].Should().Equal([0xCA, 0xFE, 0xBA, 0xBE], $"{path} is the universal dylib PortaPty.targets builds");
        }
    }

    /// <summary>With InheritEnvironment (the default), Porta.Pty's managed side merges the environment itself and passes
    /// the result: a variable given is set, and TERM is set. Since 2.2.5 an empty value unsets an inherited variable (in
    /// 2.2.4 it survived, because the child started from the process's own environment); pinned here so a change to it is
    /// noticed. HermitCrab's own spawn (PtySession) doesn't inherit, so this doesn't reach it.</summary>
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task The_child_gets_the_environment_given_and_an_empty_value_unsets_an_inherited_one()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        home.Should().NotBeNullOrEmpty("the test needs an inherited variable");
        var (exit, output) = await RunAsync("sh", ["-c", "printf 'term=%s added=%s home=[%s]\\n' \"$TERM\" \"$HC_ADDED\" \"$HOME\""],
            new() { ["HC_ADDED"] = "yes", ["HOME"] = "" });

        exit.Should().Be(0, "sh is found on the PATH");
        output.Should().Contain("added=yes", "a variable given is set")
            .And.Contain("term=xterm", "TERM is set for the child")
            .And.Contain("home=[]", $"an empty value unsets the inherited HOME ({home}), as Porta.Pty does since 2.2.5");
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task Without_inheriting_the_child_gets_exactly_the_environment_given_and_its_path()
    {
        var (exit, output) = await RunAsync("sh", ["-c", "printf 'only=%s home=[%s] empty=%s\\n' \"$HC_ONLY\" \"$HOME\" \"${HC_EMPTY+set}\""],
            new() { ["PATH"] = "/usr/bin:/bin", ["HC_ONLY"] = "1", ["HC_EMPTY"] = "" }, inherit: false);

        exit.Should().Be(0, "sh is found on the PATH given");
        output.Should().Contain("only=1").And.Contain("home=[]", "nothing is inherited")
            .And.Contain("empty=set", "an empty value given is set, empty, when nothing is inherited, so PtySession hands an empty variable on as it is");
    }

    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task A_program_that_isnt_there_exits_with_enoent_as_execvp_did()
    {
        var (exit, _) = await RunAsync("hermitcrab-no-such-program", []);

        exit.Should().Be(2, "the child exits with execvp's errno, ENOENT");
    }

    /// <summary>A new folder in the test's temp directory; the caller removes it.</summary>
    private static string TempFolder(string name)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hc-shim-{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Executable(string path, string text)
    {
        File.WriteAllText(path, text);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>execvp tries each PATH entry with execve: a script whose interpreter is missing fails with ENOENT there,
    /// and the search goes on to the next entry. Choosing one candidate up front by stat and access (the first attempt
    /// at a fork-safe shim) picked the broken one and exited 2.</summary>
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task A_script_whose_interpreter_is_missing_falls_through_to_a_later_path_entry()
    {
        var broken = TempFolder("broken");
        var working = TempFolder("working");
        try
        {
            Executable(Path.Combine(broken, "hc-probe"), "#!/hermitcrab/no/such/interpreter\necho from-broken\n");
            Executable(Path.Combine(working, "hc-probe"), "#!/bin/sh\necho from-working\n");

            var (exit, output) = await RunAsync("hc-probe", [], new() { ["PATH"] = $"{broken}:{working}:/usr/bin:/bin" });

            exit.Should().Be(0, output);
            output.Should().Contain("from-working").And.NotContain("from-broken");
        }
        finally
        {
            Directory.Delete(broken, recursive: true);
            Directory.Delete(working, recursive: true);
        }
    }

    /// <summary>execve on a directory fails with EACCES, which execvp remembers: with nothing else found, the child exits
    /// 13, not 2.</summary>
    [TestMethod]
    [Timeout(30_000, CooperativeCancellation = true)]
    public async Task A_lone_directory_on_path_exits_with_eacces_as_execvp_does()
    {
        var folder = TempFolder("dir");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "hc-probe-dir"));

            var (exit, _) = await RunAsync("hc-probe-dir", [], new() { ["PATH"] = folder });

            exit.Should().Be(13, "execve on a directory is EACCES, and execvp reports it when nothing ran");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    [Timeout(50_000, CooperativeCancellation = true)]
    public async Task Many_short_commands_in_a_row_and_at_once_all_start_and_exit()
    {
        for (var i = 0; i < 40; i++)
        {
            var (exit, output) = await RunAsync("echo", [$"row-{i}"], new() { ["HC_N"] = i.ToString() });
            exit.Should().Be(0);
            output.Should().Contain($"row-{i}");
        }

        var runs = Enumerable.Range(0, 48).Select(i => Task.Run(() => RunAsync("sh", ["-c", $"echo par-$HC_N-{i}"], new() { ["HC_N"] = "x" })));
        var results = await Task.WhenAll(runs);

        results.Should().OnlyContain(r => r.Exit == 0);
        for (var i = 0; i < results.Length; i++)
        {
            results[i].Output.Should().Contain($"par-x-{i}");
        }
    }
}
