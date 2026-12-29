using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// The terminal pane: one command in a pseudo-terminal, over the body, that has every key while it's up, so an
/// installer's question or a password prompt is answered there (<see cref="TerminalWork"/> runs the TUI's installs,
/// uninstalls, undos and setup in it).
///
/// <para>Keys reach the command raw (<see cref="TerminalKeys"/>): Alt, the function keys and Esc included. Two are the
/// pane's own: ⇧PgUp and ⇧PgDn scroll back through the output, as the mouse wheel does, and Ctrl+] (or the caption's
/// stop button) asks before stopping the command. A yes sends SIGTERM, then SIGKILL if it hasn't exited after a few
/// seconds; anything else keeps it running and goes no further. Once the command has exited the caption shows its exit
/// code and the output stays until the person closes the pane with ↵ or esc.</para>
/// </summary>
public sealed partial class TerminalPane : UserControl
{
    private PtySession? _session;
    private Action<int?>? _closed;
    private Action<int>? _exited;
    private bool _askingToStop;
    private bool _stopping;
    private bool _starting;
    private int _runs;

    public TerminalPane()
    {
        InitializeComponent();
        StopButton.Click += (_, _) => AskToStop();
    }

    /// <summary>How a command is started; the tests put one in that can't start, to see the fallback.</summary>
    internal static Func<string, IReadOnlyList<string>, int, int, Task<PtySession>> Start { get; set; } = PtySession.StartAsync;

    /// <summary>The exit code of the command on screen once it has exited; null while it runs or with none on screen.</summary>
    internal int? ExitCode => _session?.ExitCode;

    /// <summary>Whether the pane has the keys: it's on screen.</summary>
    public bool WantsKeys => IsVisible;

    /// <summary>Start <paramref name="app"/> with <paramref name="args"/>, titled <paramref name="title"/>. False when the
    /// pseudo-terminal couldn't start (the pane is hidden again and nothing is kept, so the caller can hand the terminal
    /// over instead). <paramref name="exited"/> runs when the command exits, with its exit code, while its output is still
    /// on screen; <paramref name="closed"/> runs when the person closes the pane, with the exit code, or null when the
    /// command never exited.</summary>
    public async Task<bool> RunAsync(string title, string app, IReadOnlyList<string> args, Action<int?>? closed = null, Action<int>? exited = null)
    {
        Close(notify: false);
        var run = _runs;
        IsVisible = true;
        Frame.Title = title;
        ShowState("starting…", null);
        // Laid out at its full size first, so the pty starts at the size it will be shown at.
        UpdateLayout();
        var (cols, rows) = Surface.Cells;
        PtySession session;
        _starting = true;
        try
        {
            session = await Start(app, args, cols > 0 ? cols : 80, rows > 0 ? rows : 24);
        }
        catch (Exception)
        {
            // No pseudo-terminal here (an OS Porta.Pty doesn't support, its shim not loading): the caller hands over.
            _starting = false;
            IsVisible = false;
            return false;
        }

        _starting = false;
        if (run != _runs)
        {
            // Closed while it started (the TUI closing): nothing is left running unseen.
            session.Dispose();
            return true;
        }

        _session = session;
        _closed = closed;
        _exited = exited;
        session.Exited += code =>
        {
            // An earlier run's exit, posted after a new one started, isn't this run's to report.
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            _askingToStop = false;
            _stopping = false;

            // The surface draws output a frame at a time; without this, the caption could say exited over a screen still
            // waiting for the command's last lines.
            Surface.InvalidateVisual();
            ShowState($"exited {code} · ↵ closes", code == 0 ? Tokens.OkFg : Tokens.MissingFg);
            _exited?.Invoke(code);
        };
        ShowRunning();
        Surface.Session = session;
        return true;
    }

    /// <summary>One key, as Consolonia reported it, before the shell's own key handling.</summary>
    public void Key(Key key, KeyModifiers modifiers, string? symbol)
    {
        if (_session is not { } session)
        {
            // While it starts, keys go nowhere: closing now would leave the command to start unseen.
            if (!_starting && key is Avalonia.Input.Key.Escape or Avalonia.Input.Key.Enter)
            {
                Close(notify: true);
            }

            return;
        }

        if (_askingToStop)
        {
            // Only y stops it; anything else keeps it running, and goes no further.
            _askingToStop = false;
            if (symbol is "y" or "Y" && session.ExitCode is null)
            {
                _ = StopAsync(session);
            }
            else
            {
                ShowRunning();
            }

            return;
        }

        if (modifiers.HasFlag(KeyModifiers.Shift) && key is Avalonia.Input.Key.PageUp or Avalonia.Input.Key.PageDown)
        {
            var page = Math.Max(1, Surface.Cells.Rows - 1);
            Surface.Scroll(key == Avalonia.Input.Key.PageUp ? -page : page);
            return;
        }

        if (session.ExitCode is null)
        {
            if (TerminalKeys.IsStop(key, modifiers, symbol))
            {
                AskToStop();
                return;
            }

            if (!_stopping)
            {
                session.Terminal.ScrollToBottom();
                session.Send(TerminalKeys.Encode(session.Terminal, key, modifiers, symbol));
            }

            return;
        }

        if (key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape || symbol is "q")
        {
            Close(notify: true);
        }
    }

    /// <summary>Pasted text, to the command while it runs: XTerm.NET brackets it when the command asked for bracketed
    /// paste, as a terminal does.</summary>
    public void Paste(string text)
    {
        if (_session is { ExitCode: null } running && !_askingToStop && !_stopping)
        {
            running.Terminal.ScrollToBottom();
            running.Terminal.Paste(text);
        }
    }

    /// <summary>Ctrl+] or the stop button: ask before stopping the running command. Nothing is sent to it yet.</summary>
    internal void AskToStop()
    {
        if (_session is not { ExitCode: null } || _stopping)
        {
            return;
        }

        _askingToStop = true;
        StopButton.IsVisible = false;
        ShowState("stop it? y stops it · any other key keeps it running", Tokens.DriftedFg);
    }

    private async Task StopAsync(PtySession session)
    {
        _stopping = true;
        StopButton.IsVisible = false;
        ShowState("stopping…", Tokens.DriftedFg);
        await session.StopAsync();
    }

    private void ShowRunning()
    {
        ShowState("running", null);
        StopButton.IsVisible = true;
    }

    private void ShowState(string text, string? token)
    {
        State.Text = text;
        if (token is null)
        {
            State.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            State.Foreground = TerminalColors.Brush(token);
        }

        if (text != "running")
        {
            StopButton.IsVisible = false;
        }
    }

    /// <summary>Hide the pane, killing the command if it still runs (only when the TUI itself closes; a person stops
    /// one with Ctrl+]). <paramref name="notify"/>: tell whoever started it, with the exit code.</summary>
    public void Close(bool notify = false)
    {
        var closed = _closed;
        int? code = null;
        if (_session is { } session)
        {
            code = session.ExitCode;
            Surface.Session = null;
            session.Dispose();
            _session = null;
        }

        _closed = null;
        _exited = null;
        _runs++;
        _askingToStop = false;
        _stopping = false;
        IsVisible = false;
        if (notify)
        {
            closed?.Invoke(code);
        }
    }
}
