using Avalonia.Input;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Host;

/// <summary>
/// Turns Consolonia's key events into the shell's <see cref="KeyPress"/>. In a terminal, printable keys are
/// best read from <see cref="KeyEventArgs.KeySymbol"/>: <c>?</c> and <c>:</c> arrive with no <see cref="Key"/> at
/// all (seen on macOS in tmux, 2026-10-31), and the symbol's case already says whether Shift was down.
/// </summary>
internal static class KeyTranslator
{
    public static KeyPress? Translate(Key key, KeyModifiers modifiers, string? symbol)
    {
        var shift = modifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = modifiers.HasFlag(KeyModifiers.Control);

        // Nothing is bound to Alt or Meta, and an unbound chord must not act as the bare key: Alt+F isn't f. Terminals
        // also decode modified keys unreliably (Ctrl+Up arrived as Alt+Shift+Right under xterm-256color:
        // docs/consolonia-findings.md, finding 2).
        if (modifiers.HasFlag(KeyModifiers.Alt) || modifiers.HasFlag(KeyModifiers.Meta))
        {
            return null;
        }

        KeyName? named = key switch
        {
            Key.Up => KeyName.Up,
            Key.Down => KeyName.Down,
            Key.Left => KeyName.Left,
            Key.Right => KeyName.Right,
            Key.PageUp => KeyName.PageUp,
            Key.PageDown => KeyName.PageDown,
            Key.Home => KeyName.Home,
            Key.End => KeyName.End,
            Key.Enter => KeyName.Enter,
            Key.Escape => KeyName.Escape,
            Key.Tab => KeyName.Tab,
            Key.Back => KeyName.Backspace,
            Key.Delete => KeyName.Delete,
            _ => null,
        };
        if (named is { } name)
        {
            return ctrl ? null : new KeyPress(null, name, false, shift);
        }

        if (ctrl && key is >= Key.A and <= Key.Z)
        {
            return new KeyPress((char)('a' + (key - Key.A)), Ctrl: true, Shift: shift);
        }

        return symbol is { Length: 1 } s && !char.IsControl(s[0]) ? new KeyPress(s[0], Shift: shift) : null;
    }
}
