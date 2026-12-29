namespace HermitCrab.Ui.Shell;

/// <summary>
/// Drops escape sequences that reach us as ordinary typed keys. When a terminal's terminfo doesn't define a key
/// (Shift+End under <c>TERM=tmux-256color</c> or <c>screen</c>), Consolonia loses the ESC and delivers the rest of
/// <c>ESC [ 1 ; 2 F</c> one key at a time: <c>[</c>, <c>1</c>, <c>;</c>, <c>2</c>, <c>F</c>. Here those are commands,
/// and <c>F</c> fixes a whole group, so a stray Shift+End overwrote files (found 2026-11-01;
/// docs/consolonia-findings.md, finding 2).
///
/// <para>A <c>[</c> means nothing on its own outside a text field, and it's held until the keys after it show what
/// it was: parameters and a final byte arriving together are a sequence, and all of it is dropped. A <c>[</c> with
/// nothing after it within <see cref="WindowMilliseconds"/> was really typed, and <see cref="Flush"/> releases it,
/// so a text field still gets it, a moment late.</para>
/// </summary>
public sealed class LeakedEscapeFilter
{
    /// <summary>The longest gap between keys of one sequence. A terminal sends them together; a person doesn't.</summary>
    public const long WindowMilliseconds = 100;

    private readonly List<KeyPress> _held = [];
    private long _lastAt;

    /// <summary>A key arrived at <paramref name="now"/> (milliseconds); returns the keys to act on, in order.</summary>
    public IReadOnlyList<KeyPress> Accept(KeyPress key, long now)
    {
        var released = new List<KeyPress>(Flush(now));
        if (_held.Count == 0)
        {
            if (key is { Char: '[', Ctrl: false })
            {
                _held.Add(key);
                _lastAt = now;
            }
            else
            {
                released.Add(key);
            }

            return released;
        }

        switch (key)
        {
            // CSI parameter bytes: the sequence goes on.
            case { Ctrl: false, Char: >= '0' and <= '?' }:
                _held.Add(key);
                _lastAt = now;
                break;

            // A final byte: that was a whole sequence, and none of it was meant as keys.
            case { Ctrl: false, Char: >= '@' and <= '~' }:
                _held.Clear();
                break;

            // Not part of a sequence after all.
            default:
                released.AddRange(_held);
                _held.Clear();
                released.Add(key);
                break;
        }

        return released;
    }

    /// <summary>Release a held <c>[</c> nothing followed in time. The host calls this on its timer.</summary>
    public IReadOnlyList<KeyPress> Flush(long now)
    {
        if (_held.Count == 0 || now - _lastAt <= WindowMilliseconds)
        {
            return [];
        }

        var released = _held.ToList();
        _held.Clear();
        return released;
    }
}
