using HermitCrab.Tui.Plain;

namespace HermitCrab.Tui.Tests.Plain;

/// <summary>
/// Which of a Windows console's mode bits HermitCrab turns on before a plain prompt, measured from what Consolonia leaves:
/// 0x1b0 after the TUI, where Windows PowerShell started at 0x1f7.
/// </summary>
[TestClass]
public sealed class ConsoleModesTests
{
    [TestMethod]
    public void After_the_tui_line_input_echo_and_processed_input_come_back_on()
    {
        ConsoleModes.Repaired(0x1b0).Should().Be(0x1b7);
    }

    [TestMethod]
    public void A_console_that_has_them_is_left_as_it_is()
    {
        ConsoleModes.Repaired(0x1f7).Should().Be(0x1f7);
    }

    [TestMethod]
    public void Nothing_else_is_turned_on()
    {
        ConsoleModes.Repaired(0).Should().Be(0x7, "only processed input (1), line input (2) and echo (4)");
        ConsoleModes.Repaired(0x200).Should().Be(0x207, "virtual terminal input, when it's on, stays on");
    }

    [TestMethod]
    public void The_reset_after_a_crash_is_written_with_escape_sequences_handled()
    {
        ConsoleModes.WithEscapes(0x3).Should().Be(0x7);
        ConsoleModes.WithEscapes(0x7).Should().Be(0x7);
    }

    [TestMethod]
    public void Off_windows_there_is_nothing_to_save()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Windows has a console mode to save.");
        }

        ConsoleModes.Save().Should().BeNull();
    }
}
