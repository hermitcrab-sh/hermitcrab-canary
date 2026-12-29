using XKey = XTerm.Input.Key;
using XModifiers = XTerm.Input.KeyModifiers;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// A key as Consolonia reports it, turned into the bytes a terminal sends for it, for the command in the terminal pane.
/// The pane takes keys raw, before the shell's <c>KeyTranslator</c> and leaked-escape filter: Alt, the function keys,
/// Insert and an immediate Esc reach the command, and nothing a person types is held back or dropped. XTerm.NET does the
/// encoding, so the cursor keys follow the command's application-cursor mode.
/// </summary>
internal static class TerminalKeys
{
    /// <summary>Ctrl+], the pane's own key: stop the command (after asking). Telnet's escape key, for the same reason:
    /// installers, shells and password prompts don't use it. Only the bare chord: Ctrl+Alt+] is the command's.
    ///
    /// <para>Consolonia 12.1.4.21 (and 12.1.4.14-alpha before it) can't name the byte a terminal sends for it, 0x1d: it
    /// arrives as a key with no name, no modifiers and no symbol, as Ctrl+\, Ctrl+^ and Ctrl+_ do too (measured in a raw
    /// pty on macOS 26). So that key stops it as well. Nothing is lost: <see cref="Encode"/> has nothing to
    /// send the command for it.</para></summary>
    public static bool IsStop(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers, string? symbol) =>
        !modifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt)
        && !modifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta)
        && (symbol == "\u001d"
            || (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) && (key == Avalonia.Input.Key.OemCloseBrackets || symbol == "]"))
            || (key == Avalonia.Input.Key.None && modifiers == Avalonia.Input.KeyModifiers.None && string.IsNullOrEmpty(symbol)));

    public static string Encode(XTerm.Terminal terminal, Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers, string? symbol)
    {
        var ctrl = modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control);
        var alt = modifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt) || modifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta);
        var shift = modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);
        var x = (ctrl ? XModifiers.Control : XModifiers.None) | (alt ? XModifiers.Alt : XModifiers.None) | (shift ? XModifiers.Shift : XModifiers.None);

        if (Named(key) is { } named)
        {
            return terminal.GenerateKeyInput(named, x);
        }

        // Ctrl+letter by its key: Consolonia's symbol for it may be the letter or the control character.
        if (ctrl && key is >= Avalonia.Input.Key.A and <= Avalonia.Input.Key.Z)
        {
            return terminal.GenerateCharInput((char)('a' + (key - Avalonia.Input.Key.A)), x & ~XModifiers.Shift);
        }

        if (symbol is not { Length: > 0 })
        {
            return "";
        }

        // A control character the terminal already decoded (Ctrl+] as 0x1d) goes as it came.
        if (symbol.Length == 1 && char.IsControl(symbol[0]))
        {
            return alt ? "\u001b" + symbol : symbol;
        }

        return ctrl || alt
            ? string.Concat(symbol.Select(c => terminal.GenerateCharInput(c, x & ~XModifiers.Shift)))
            : symbol;
    }

    private static XKey? Named(Avalonia.Input.Key key) => key switch
    {
        Avalonia.Input.Key.Enter => XKey.Enter,
        Avalonia.Input.Key.Tab => XKey.Tab,
        Avalonia.Input.Key.Back => XKey.Backspace,
        Avalonia.Input.Key.Escape => XKey.Escape,
        Avalonia.Input.Key.Up => XKey.UpArrow,
        Avalonia.Input.Key.Down => XKey.DownArrow,
        Avalonia.Input.Key.Left => XKey.LeftArrow,
        Avalonia.Input.Key.Right => XKey.RightArrow,
        Avalonia.Input.Key.Home => XKey.Home,
        Avalonia.Input.Key.End => XKey.End,
        Avalonia.Input.Key.PageUp => XKey.PageUp,
        Avalonia.Input.Key.PageDown => XKey.PageDown,
        Avalonia.Input.Key.Insert => XKey.Insert,
        Avalonia.Input.Key.Delete => XKey.Delete,
        >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F12 => XKey.F1 + (key - Avalonia.Input.Key.F1),
        _ => null,
    };
}
