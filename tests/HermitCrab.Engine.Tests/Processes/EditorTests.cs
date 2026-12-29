using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests;

/// <summary>Which editor the Spec view's <c>e</c> opens, and opening a file in one: a fake editor here, a script that
/// writes down what it was asked to open, never a real one.</summary>
[TestClass]
public sealed class EditorTests
{
    private static Func<string, string?> Env(params (string Name, string Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    [TestMethod]
    public void Visual_comes_before_editor_as_in_git()
    {
        Editor.Find(Env(("EDITOR", "nano"), ("VISUAL", "code -w")), TargetOs.MacOS, _ => true)
            .Should().Be(new EditorChoice("code -w", "$VISUAL"));
        Editor.Find(Env(("EDITOR", "nano"), ("VISUAL", "  ")), TargetOs.MacOS, _ => true)
            .Should().Be(new EditorChoice("nano", "$EDITOR"));
    }

    [TestMethod]
    public void Without_either_it_is_the_platforms_own()
    {
        Editor.Find(Env(), TargetOs.MacOS, c => c == "vi").Should().Be(new EditorChoice("vi", "vi"));
        Editor.Find(Env(), TargetOs.Linux, c => c == "nano").Should().Be(new EditorChoice("nano", "nano"));
        Editor.Find(Env(), TargetOs.Windows, c => c == "notepad.exe").Should().Be(new EditorChoice("notepad.exe", "Notepad"));
    }

    [TestMethod]
    public void With_none_on_the_path_there_is_no_editor()
    {
        Editor.Find(Env(), TargetOs.MacOS, _ => false).Should().BeNull();
        Editor.Find(Env(), TargetOs.Windows, _ => false).Should().BeNull();
    }

    [TestMethod]
    public void The_file_is_an_argument_to_the_shell_not_part_of_its_command()
    {
        var request = Editor.Request(new EditorChoice("code -w", "$EDITOR"), "/repo/it's here.yaml", TargetOs.MacOS);

        request.Executable.Should().Be("/bin/sh");
        request.Arguments.Should().Equal("-c", "code -w \"$1\"", "sh", "/repo/it's here.yaml");
        request.Interactive.Should().BeTrue("the editor gets the terminal");
    }

    [TestMethod]
    public void On_windows_a_bare_name_goes_through_cmd_which_can_start_a_cmd_shim()
    {
        var request = Editor.Request(new EditorChoice("code -w", "$EDITOR"), @"C:\repo\Brewfile", TargetOs.Windows);

        request.Executable.Should().Be("cmd.exe");
        request.Arguments.Should().Equal("/c", "code", "-w", @"C:\repo\Brewfile");
    }

    [TestMethod]
    public void On_windows_a_path_cmd_would_read_as_a_second_command_never_goes_through_cmd()
    {
        var request = Editor.Request(new EditorChoice("code -w", "$EDITOR"), @"C:\a&calc\Brewfile", TargetOs.Windows);

        request.Executable.Should().Be("code", "started directly: a shim then fails to start rather than cmd running calc");
        request.Arguments.Should().Equal("-w", @"C:\a&calc\Brewfile");
    }

    [TestMethod]
    public void On_windows_a_quoted_path_with_spaces_is_one_program()
    {
        var request = Editor.Request(new EditorChoice("\"C:\\Program Files\\Sublime Text\\subl.exe\" -w", "$EDITOR"), @"C:\repo\Brewfile", TargetOs.Windows);

        request.Executable.Should().Be(@"C:\Program Files\Sublime Text\subl.exe");
        request.Arguments.Should().Equal("-w", @"C:\repo\Brewfile");
    }

    [TestMethod]
    public void A_missing_editor_is_sh_saying_127_and_isnt_the_editors_own_failure()
    {
        Editor.DidntStart(CliResult.Failed(CliFailure.ExitCode, "", "sh: nope: not found", 127), TargetOs.MacOS).Should().BeTrue();
        Editor.DidntStart(CliResult.Failed(CliFailure.ExitCode, "", "", 1), TargetOs.MacOS).Should().BeFalse();
        Editor.DidntStart(CliResult.Failed(CliFailure.NotStarted, "", "not found"), TargetOs.Windows).Should().BeTrue();
    }

    [TestMethod]
    public async Task A_fake_editor_is_handed_the_file_with_its_own_arguments()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("The fake editor is a shell script.");
            return;
        }

        var dir = Directory.CreateTempSubdirectory("hc-editor-").FullName;
        try
        {
            var editor = Path.Combine(dir, "fake-editor");
            var opened = Path.Combine(dir, "opened");
            await File.WriteAllTextAsync(editor, $"#!/bin/sh\nprintf '%s|' \"$@\" > '{opened}'\n");
            File.SetUnixFileMode(editor, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var file = Path.Combine(dir, "Brewfile with space");

            var run = await new LocalTransport().RunAsync(Editor.Request(new EditorChoice($"'{editor}' --wait", "$EDITOR"), file, TargetOs.MacOS));

            run.Ok.Should().BeTrue(run.Stderr);
            (await File.ReadAllTextAsync(opened)).Should().Be($"--wait|{file}|");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void On_path_looks_in_each_folder()
    {
        var dir = Directory.CreateTempSubdirectory("hc-path-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "vi"), "");

            Editor.OnPath("vi", $"/nowhere{Path.PathSeparator}{dir}").Should().BeTrue();
            Editor.OnPath("nano", $"/nowhere{Path.PathSeparator}{dir}").Should().BeFalse();
            Editor.OnPath("vi", null).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
