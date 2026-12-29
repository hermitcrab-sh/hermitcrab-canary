namespace HermitCrab.Ui.Shell;

/// <summary>A key that has no character of its own.</summary>
public enum KeyName
{
    None,
    Up,
    Down,
    Left,
    Right,
    PageUp,
    PageDown,
    Home,
    End,
    Enter,
    Escape,
    Tab,
    Backspace,
    Delete,
}

/// <summary>
/// One key press, as the shell sees it: the character it typed, or a named key, plus Ctrl and Shift. The
/// terminal host builds these from its own key events, so everything that decides what a key does is tested
/// without a terminal.
///
/// <para>Printable keys are matched by their character, not their key code: in a terminal <c>?</c> and
/// <c>:</c> arrive as characters with no key code at all, and <c>F</c> versus <c>f</c> is the character's case.</para>
/// </summary>
public readonly record struct KeyPress(char? Char, KeyName Key = KeyName.None, bool Ctrl = false, bool Shift = false)
{
    public static KeyPress Of(char c) => new(c);

    public static KeyPress Named(KeyName key, bool shift = false) => new(null, key, Shift: shift);

    public static KeyPress CtrlOf(char c) => new(char.ToLowerInvariant(c), Ctrl: true);

    public override string ToString() =>
        (Ctrl ? "^" : "") + (Shift ? "⇧" : "") + (Char is { } c ? c.ToString() : Key.ToString());
}
