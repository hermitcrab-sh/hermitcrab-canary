using Avalonia.Input;
using HermitCrab.Tui.Views.Pty;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// <see cref="TerminalKeys.IsStop"/>: Ctrl+] stops the pane's command, as Consolonia reports it from a real terminal (a
/// key with no name, modifiers or symbol) and as a decoded chord, and nothing a command needs does.
/// </summary>
[TestClass]
public sealed class TerminalKeysTests
{
    [TestMethod]
    [DataRow(Key.None, KeyModifiers.None, null, DisplayName = "0x1d from a terminal, through Consolonia 12.1.4.21")]
    [DataRow(Key.None, KeyModifiers.None, "", DisplayName = "the same with an empty symbol")]
    [DataRow(Key.OemCloseBrackets, KeyModifiers.Control, "\u001d", DisplayName = "decoded Ctrl+]")]
    [DataRow(Key.None, KeyModifiers.None, "\u001d", DisplayName = "the control character alone")]
    public void Ctrl_close_bracket_stops(Key key, KeyModifiers modifiers, string? symbol)
    {
        TerminalKeys.IsStop(key, modifiers, symbol).Should().BeTrue();
    }

    [TestMethod]
    [DataRow(Key.None, KeyModifiers.Alt, null, DisplayName = "Ctrl+Alt+] is the command's")]
    [DataRow(Key.None, KeyModifiers.Control, null, DisplayName = "a nameless key with Ctrl")]
    [DataRow(Key.None, KeyModifiers.None, "x", DisplayName = "a nameless key with a symbol")]
    [DataRow(Key.OemCloseBrackets, KeyModifiers.None, "]", DisplayName = "a bare ]")]
    [DataRow(Key.A, KeyModifiers.Control, "\u0001", DisplayName = "Ctrl+A")]
    [DataRow(Key.Escape, KeyModifiers.None, null, DisplayName = "Esc")]
    public void Other_keys_reach_the_command(Key key, KeyModifiers modifiers, string? symbol)
    {
        TerminalKeys.IsStop(key, modifiers, symbol).Should().BeFalse();
    }
}
