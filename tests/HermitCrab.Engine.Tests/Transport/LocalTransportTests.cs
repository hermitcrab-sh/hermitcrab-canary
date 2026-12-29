using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Transport;

/// <summary>The local transport against real processes and the real file system. Kept small: everything that
/// only needs a command's OUTPUT is tested through <see cref="FakeTransport"/> instead.</summary>
[TestClass]
public sealed class LocalTransportTests
{
    private readonly LocalTransport _transport = new();
    private string _dir = "";

    [TestInitialize]
    public void CreateDir()
    {
        _dir = Path.Combine(Path.GetTempPath(), "hermitcrab-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void DeleteDir() => Directory.Delete(_dir, recursive: true);

    // One shell per platform, so these run on the Windows box as well as here.
    private static CommandRequest Shell(string script) => OperatingSystem.IsWindows()
        ? CommandRequest.Of("cmd.exe", "/d", "/c", script)
        : CommandRequest.Of("/bin/sh", "-c", script);

    [TestMethod]
    public async Task Captures_stdout_stderr_and_the_exit_code()
    {
        var result = await _transport.RunAsync(Shell("echo out && echo err 1>&2 && exit 3"));

        result.Ok.Should().BeFalse();
        result.Failure.Should().Be(CliFailure.ExitCode);
        result.ExitCode.Should().Be(3);
        result.Stdout.Trim().Should().Be("out");
        result.Stderr.Trim().Should().Be("err");
    }

    [TestMethod]
    public async Task Passes_stdin_environment_and_working_directory()
    {
        var request = OperatingSystem.IsWindows()
            ? CommandRequest.Of("cmd.exe", "/d", "/c", "echo %HC_TEST%& cd& more")
            : CommandRequest.Of("/bin/sh", "-c", "echo \"$HC_TEST\"; pwd -P; cat");

        var result = await _transport.RunAsync(request with
        {
            WorkingDirectory = _dir,
            Environment = new Dictionary<string, string> { ["HC_TEST"] = "from-env" },
            Stdin = "from-stdin",
        });

        result.Ok.Should().BeTrue(result.Stderr);
        var lines = result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines[0].Should().Be("from-env");
        // /tmp is a symlink on macOS; compare the resolved directory names, not the full paths.
        Path.GetFileName(lines[1]).Should().Be(Path.GetFileName(_dir));
        lines[2].Should().Be("from-stdin");
    }

    [TestMethod]
    public async Task A_missing_executable_is_not_started_rather_than_thrown()
    {
        var result = await _transport.RunAsync(CommandRequest.Of("hermitcrab-no-such-tool-" + Guid.NewGuid().ToString("N")));

        result.Failure.Should().Be(CliFailure.NotStarted);
        result.ExitCode.Should().BeNull();
    }

    [TestMethod]
    public async Task A_command_that_outlives_its_timeout_is_killed()
    {
        var started = DateTime.UtcNow;
        var sleep = OperatingSystem.IsWindows()
            ? CommandRequest.Of("powershell.exe", "-NoProfile", "-Command", "Start-Sleep -Seconds 20")
            : CommandRequest.Of("/bin/sleep", "20");

        var result = await _transport.RunAsync(sleep with { Timeout = TimeSpan.FromMilliseconds(300) });

        result.Failure.Should().Be(CliFailure.TimedOut);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task Output_lines_arrive_while_the_command_is_still_running()
    {
        // One line, a pause, another line: the first must reach the listener before the command ends, or it's
        // not streaming at all (a log view would sit empty for a whole `chezmoi apply`).
        var request = OperatingSystem.IsWindows()
            ? CommandRequest.Of("powershell.exe", "-NoProfile", "-Command", "'one'; [Console]::Out.Flush(); Start-Sleep -Milliseconds 800; 'two'")
            : CommandRequest.Of("/bin/sh", "-c", "echo one; sleep 0.8; echo two");
        var arrivals = new List<(string Line, DateTime At)>();

        var result = await _transport.RunAsync(request with { OnOutputLine = line => arrivals.Add((line, DateTime.UtcNow)) });
        var finished = DateTime.UtcNow;

        result.Ok.Should().BeTrue(result.Stderr);
        arrivals.Select(a => a.Line.Trim()).Should().Equal("one", "two");
        (finished - arrivals[0].At).Should().BeGreaterThan(TimeSpan.FromMilliseconds(500), "the first line came before the pause, not at the end");
        result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Should().Equal("one", "two");
    }

    [TestMethod]
    public async Task Reads_a_missing_file_as_null()
    {
        (await _transport.ReadFileAsync(Path.Combine(_dir, "nope", "hermitcrab.yaml"))).Should().BeNull();
    }

    [TestMethod]
    public async Task Writes_create_parent_directories_replace_atomically_and_leave_no_bom_or_temp_files()
    {
        var path = Path.Combine(_dir, "fleet", "test-mac.yaml");

        await _transport.WriteFileAsync(path, "first: 1\n");
        await _transport.WriteFileAsync(path, "second: 2\n");

        (await _transport.ReadFileAsync(path)).Should().Be("second: 2\n");
        File.ReadAllBytes(path)[0].Should().Be((byte)'s', "the file must not start with a UTF-8 BOM");
        Directory.GetFiles(Path.Combine(_dir, "fleet")).Should().ContainSingle();
    }

    // ---- what hermitcrab reset deletes with: never through a link, and read-only files too ----

    /// <summary>A link to <paramref name="target"/> at <paramref name="link"/>; inconclusive where this account can't make
    /// one (Windows without Developer Mode).</summary>
    private static void Link(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Inconclusive($"Can't make a link here: {ex.Message}");
        }
    }

    [TestMethod]
    public async Task A_copied_file_is_the_same_bytes_and_never_replaces_one()
    {
        var from = Path.Combine(_dir, "a.ttf");
        var to = Path.Combine(_dir, "new", "b.ttf");
        File.WriteAllBytes(from, [0, 1, 0xFF, 0xFE, 0x0D, 0x0A]);

        await _transport.CopyFileAsync(from, to);

        File.ReadAllBytes(to).Should().Equal(0, 1, 0xFF, 0xFE, 0x0D, 0x0A);
        (await _transport.HashFileAsync(to)).Should().Be(await _transport.HashFileAsync(from)).And.HaveLength(64);
        (await _transport.HashFileAsync(Path.Combine(_dir, "none"))).Should().BeNull();
        File.WriteAllBytes(from, [9]);
        await _transport.Invoking(t => t.CopyFileAsync(from, to)).Should().ThrowAsync<IOException>();
        File.ReadAllBytes(to).Should().HaveCount(6);
        (await _transport.HashFileAsync(to)).Should().NotBe(await _transport.HashFileAsync(from));
    }

    [TestMethod]
    public async Task A_path_is_a_file_a_folder_a_link_or_nothing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "real")).FullName;
        var file = Path.Combine(folder, "f.txt");
        await File.WriteAllTextAsync(file, "x");
        var link = Path.Combine(_dir, "link");
        Link(link, folder);

        (await _transport.GetPathKindAsync(folder)).Should().Be(PathKind.Directory);
        (await _transport.GetPathKindAsync(file)).Should().Be(PathKind.File);
        (await _transport.GetPathKindAsync(link)).Should().Be(PathKind.Link, "a link to a folder is a link, not the folder");
        (await _transport.GetPathKindAsync(Path.Combine(_dir, "none"))).Should().Be(PathKind.None);
        (await _transport.ListDirectoryAsync(_dir)).Should().BeEquivalentTo("real", "link");
        (await _transport.ListDirectoryAsync(file)).Should().BeNull();
    }

    [TestMethod]
    public async Task Deleting_a_folder_removes_a_link_in_it_but_not_what_it_points_to()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_dir, "outside")).FullName;
        var kept = Path.Combine(outside, "keep.txt");
        await File.WriteAllTextAsync(kept, "keep me");
        var doomed = Directory.CreateDirectory(Path.Combine(_dir, "doomed", "sub")).FullName;
        Link(Path.Combine(doomed, "to-outside"), outside);

        await _transport.DeleteDirectoryAsync(Path.Combine(_dir, "doomed"), recursive: true);

        Directory.Exists(Path.Combine(_dir, "doomed")).Should().BeFalse();
        File.ReadAllText(kept).Should().Be("keep me");
    }

    [TestMethod]
    public async Task Deleting_a_folder_removes_read_only_files_as_git_leaves_its_objects()
    {
        var objects = Directory.CreateDirectory(Path.Combine(_dir, "repo", ".git", "objects", "ab")).FullName;
        var blob = Path.Combine(objects, "cdef");
        await File.WriteAllTextAsync(blob, "blob");
        File.SetAttributes(blob, FileAttributes.ReadOnly);

        await _transport.DeleteDirectoryAsync(Path.Combine(_dir, "repo"), recursive: true);

        Directory.Exists(Path.Combine(_dir, "repo")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Removing_a_folder_that_isnt_empty_is_refused_and_keeps_it()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "config")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "key.txt"), "key");

        var remove = () => _transport.DeleteDirectoryAsync(folder, recursive: false);

        await remove.Should().ThrowAsync<IOException>();
        File.Exists(Path.Combine(folder, "key.txt")).Should().BeTrue();

        File.Delete(Path.Combine(folder, "key.txt"));
        await _transport.DeleteDirectoryAsync(folder, recursive: false);
        Directory.Exists(folder).Should().BeFalse();
    }
}
