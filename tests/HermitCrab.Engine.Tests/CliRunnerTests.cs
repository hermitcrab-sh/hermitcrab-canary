using HermitCrab.Engine.Processes;

namespace HermitCrab.Engine.Tests;

[TestClass]
public sealed class CliRunnerTests
{
    /// <summary>A command that reads its standard input to the end and prints it.</summary>
    private static (string Exe, string[] Args) Cat() =>
        OperatingSystem.IsWindows() ? ("cmd.exe", ["/c", "sort"]) : ("/bin/sh", ["-c", "cat"]);

    [TestMethod]
    public async Task A_child_with_nothing_to_read_gets_a_closed_stdin_not_the_callers()
    {
        // Sharing the caller's stdin is what let checks flip the TUI's terminal back to echo mode; it would also
        // let a child sit reading the user's keyboard. With stdin closed, a reader finishes at once.
        var (exe, args) = Cat();

        var result = await CliRunner.RunAsync(exe, null, args, timeout: TimeSpan.FromSeconds(10));

        result.Ok.Should().BeTrue(result.Stderr);
        result.Stdout.Trim().Should().BeEmpty();
    }

    [TestMethod]
    public async Task Stdin_given_is_written_and_closed()
    {
        var (exe, args) = Cat();

        var result = await CliRunner.RunAsync(exe, null, args, timeout: TimeSpan.FromSeconds(10), stdin: "hello\n");

        result.Ok.Should().BeTrue(result.Stderr);
        result.Stdout.Trim().Should().Be("hello");
    }

    [TestMethod]
    public async Task A_variable_unset_is_left_out_of_what_the_child_inherits_and_the_rest_stay()
    {
        var name = $"HERMITCRAB_TEST_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable($"{name}_GONE", "inherited");
        Environment.SetEnvironmentVariable($"{name}_KEPT", "inherited");
        try
        {
            var (exe, args) = OperatingSystem.IsWindows() ? ("cmd.exe", new[] { "/c", "set" }) : ("/usr/bin/env", Array.Empty<string>());

            var result = await CliRunner.RunAsync(exe, null, args, timeout: TimeSpan.FromSeconds(10),
                env: new Dictionary<string, string> { [$"{name}_ADDED"] = "given" }, unset: [$"{name}_GONE", $"{name}_NOT_THERE"]);

            result.Ok.Should().BeTrue(result.Stderr);
            var mine = result.Stdout.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith(name, StringComparison.Ordinal));
            mine.Should().BeEquivalentTo($"{name}_KEPT=inherited", $"{name}_ADDED=given");
        }
        finally
        {
            Environment.SetEnvironmentVariable($"{name}_GONE", null);
            Environment.SetEnvironmentVariable($"{name}_KEPT", null);
        }
    }
}
