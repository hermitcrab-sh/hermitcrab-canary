using Avalonia.Input;
using HermitCrab.Tui.Host;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// <see cref="KeyTranslator"/>'s guard for docs/consolonia-findings.md, finding 2: Consolonia misdecodes some
/// modified keys (Ctrl+Up arrives as Right with Alt and Shift, Alt+Up as PageUp with Alt and Control), so a chord
/// nothing is bound to is dropped rather than acting as its bare key.
/// </summary>
[TestClass]
public sealed class KeyTranslatorTests
{
    [TestMethod]
    [DataRow(Key.F, KeyModifiers.Alt, "f")]
    [DataRow(Key.Right, KeyModifiers.Alt | KeyModifiers.Shift, null)]
    [DataRow(Key.PageUp, KeyModifiers.Alt | KeyModifiers.Control, null)]
    [DataRow(Key.Up, KeyModifiers.Control, null)]
    public void Chords_nothing_is_bound_to_dont_act_as_the_bare_key(Key key, KeyModifiers modifiers, string? symbol)
    {
        KeyTranslator.Translate(key, modifiers, symbol).Should().BeNull();
    }

    /// <summary>Delete and Backspace both remove the selected item from the spec (after a yes), so both must arrive.</summary>
    [TestMethod]
    [DataRow(Key.Delete, KeyName.Delete)]
    [DataRow(Key.Back, KeyName.Backspace)]
    public void Delete_and_backspace_arrive_as_named_keys(Key key, KeyName name)
    {
        KeyTranslator.Translate(key, KeyModifiers.None, null).Should().Be(KeyPress.Named(name));
    }
}
