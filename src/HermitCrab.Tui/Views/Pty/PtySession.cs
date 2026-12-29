using System.Collections;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;
using Porta.Pty;
using XTerm;
using XTerm.Options;

namespace HermitCrab.Tui.Views.Pty;

/// <summary>
/// One command in a pseudo-terminal (Porta.Pty) with a headless emulator (XTerm.NET) reading its output: what the
/// terminal pane shows (<see cref="TerminalPane"/>).
///
/// <para>The pty is read on a thread of its own; every byte is handed to the UI thread and written to the emulator
/// there, so the emulator is only ever touched on one thread and the view reads it without a lock. The emulator's
/// own replies (cursor position reports, device attributes) go back to the pty, as a terminal's do.</para>
/// </summary>
internal sealed class PtySession : IDisposable
{
    private readonly IPtyConnection _pty;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reader;
    private int _exited;

    /// <summary>Follow <paramref name="pty"/>, already started. The tests pass a fake one.</summary>
    internal PtySession(IPtyConnection pty, XTerm.Terminal terminal)
    {
        _pty = pty;
        Terminal = terminal;
        terminal.DataReceived += (_, e) => Send(Encoding.UTF8.GetBytes(e.Data));
        _reader = Task.Run(ReadAsync);
        pty.ProcessExited += (_, e) => Finish(Code(e.ExitCode, e.ExitSignal));
        // A command that exited before that line raised its event to nobody; Finish runs once either way.
        if (pty.HasExited)
        {
            Finish(Code(pty.ExitCode, pty.ExitSignal));
        }
    }

    /// <summary>The exit code a shell would report: a command killed by a signal is 128 + the signal (137 for SIGKILL), not
    /// the 0 Porta.Pty gives it as its exit code.</summary>
    internal static int Code(int exitCode, int exitSignal) => exitSignal > 0 ? 128 + exitSignal : exitCode;

    /// <summary>How long an exit waits for the pty's output to end. The reader ends when the last process holding the
    /// pty closes it, which is normally the command itself; a background process it left behind can hold it open for
    /// ever, and this is the backstop for that.</summary>
    internal static TimeSpan DrainLimit { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The emulator: its buffer is what the pane shows. UI thread only.</summary>
    public XTerm.Terminal Terminal { get; }

    /// <summary>The exit code once the command has exited; null while it runs.</summary>
    public int? ExitCode { get; private set; }

    /// <summary>The screen changed. Raised on the UI thread.</summary>
    public event Action? Changed;

    /// <summary>The command exited, with its code. Raised once, on the UI thread, after its last output.</summary>
    public event Action<int>? Exited;

    /// <summary>Start <paramref name="app"/> with <paramref name="args"/> in a <paramref name="cols"/> ×
    /// <paramref name="rows"/> pseudo-terminal, in this process's working directory, with this process's environment as
    /// .NET has it, given whole: the TUI child takes its handoff variables out of .NET's copy, and the process's native
    /// environment, which the pty would otherwise start from, still has them.</summary>
    public static async Task<PtySession> StartAsync(string app, IReadOnlyList<string> args, int cols, int rows)
    {
        cols = Math.Max(2, cols);
        rows = Math.Max(1, rows);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
        {
            if (variable.Key is string name && variable.Value is string value)
            {
                environment[name] = value;
            }
        }

        environment["TERM"] = "xterm-256color";
        var terminal = new XTerm.Terminal(new TerminalOptions { Cols = cols, Rows = rows, Scrollback = 2000 });
        var pty = await PtyProvider.SpawnAsync(new PtyOptions
        {
            Name = "hermitcrab",
            App = app,
            CommandLine = [.. args],
            Cols = cols,
            Rows = rows,
            Cwd = Environment.CurrentDirectory,
            Environment = environment,
            InheritEnvironment = false,
        }, CancellationToken.None);
        return new PtySession(pty, terminal);
    }

    /// <summary>How long a stop waits after SIGTERM before SIGKILL.</summary>
    internal static TimeSpan StopGrace { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Stop the command the person asked to stop: SIGTERM to its process group (the pty made it a session leader,
    /// so whatever it started in the foreground goes too), then SIGKILL to the group if anything in it is still running
    /// after <see cref="StopGrace"/>. Returns once the group is gone, or once SIGKILL is sent. On Windows the pty is
    /// killed at once, both times.</summary>
    public async Task StopAsync()
    {
        if (ExitCode is not null || Volatile.Read(ref _exited) == 1)
        {
            return;
        }

        Signal(SigTerm);
        var deadline = DateTime.UtcNow + StopGrace;
        while (DateTime.UtcNow < deadline)
        {
            // Done when the command and everything it started are gone, not the command alone: a child that ignored
            // SIGTERM, still in its group after the command exited, gets SIGKILL with the rest.
            if (!AnyLeft())
            {
                return;
            }

            await Task.Delay(50).ConfigureAwait(true);
        }

        Signal(SigKill);
    }

    private const int EPerm = 1;

    /// <summary>Whether the command, or anything left in its process group, is still running.</summary>
    private bool AnyLeft()
    {
        var commandLeft = Volatile.Read(ref _exited) == 0 && !_pty.HasExited;
        if (OperatingSystem.IsWindows())
        {
            return commandLeft;
        }

        // Signal 0 only asks: 0 when a member is there, EPERM when one is there but isn't ours to signal (a sudo'd child).
        return commandLeft || Kill(-_pty.Pid, 0) == 0 || Marshal.GetLastPInvokeError() == EPerm;
    }

    private const int SigTerm = 15;
    private const int SigKill = 9;

    private void Signal(int signal)
    {
        if (OperatingSystem.IsWindows())
        {
            _pty.Kill();
            return;
        }

        // The group first; if it's already gone, the process alone.
        if (Kill(-_pty.Pid, signal) != 0)
        {
            Kill(_pty.Pid, signal);
        }
    }

    // Blittable, so nothing to marshal and safe under Native AOT.
    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);

    /// <summary>Send what the person typed (already encoded as the terminal would send it).</summary>
    public void Send(string text) => Send(Encoding.UTF8.GetBytes(text));

    public void Send(byte[] bytes)
    {
        if (ExitCode is not null || bytes.Length == 0)
        {
            return;
        }

        try
        {
            _pty.WriterStream.Write(bytes);
            _pty.WriterStream.Flush();
        }
        catch (IOException)
        {
            // The command exited between the check and the write; Exited says so.
        }
    }

    /// <summary>Resize both the emulator and the pty, so the command gets SIGWINCH and the new size.</summary>
    public void Resize(int cols, int rows)
    {
        cols = Math.Max(2, cols);
        rows = Math.Max(1, rows);
        if (cols == Terminal.Cols && rows == Terminal.Rows)
        {
            return;
        }

        Terminal.Resize(cols, rows);
        if (ExitCode is null)
        {
            try
            {
                _pty.Resize(cols, rows);
            }
            catch (Exception) when (ExitCode is not null)
            {
            }
        }

        Changed?.Invoke();
    }

    public void Kill()
    {
        if (ExitCode is null)
        {
            _pty.Kill();
        }
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var read = await _pty.ReaderStream.ReadAsync(buffer, _stop.Token);
                if (read <= 0)
                {
                    break;
                }

                var chunk = buffer.AsSpan(0, read).ToArray();
                Dispatcher.UIThread.Post(() =>
                {
                    Terminal.Write(chunk);
                    Changed?.Invoke();
                });
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested || Volatile.Read(ref _exited) == 1)
        {
        }
        catch (IOException)
        {
            // macOS raises EIO on the pty's master once the command and everything holding the slave have exited.
        }
    }

    /// <summary>Porta raises ProcessExited on its reaper thread, often before the reader has drained the command's last
    /// output. So the exit waits for the reader to end, and is then posted behind every write the reader posted: the
    /// pane says "exited" only after the command's last line is on screen.</summary>
    private void Finish(int code)
    {
        if (Interlocked.Exchange(ref _exited, 1) == 1)
        {
            return;
        }

        _ = ReportExitAsync(code);
    }

    private async Task ReportExitAsync(int code)
    {
        await Task.WhenAny(_reader, Task.Delay(DrainLimit)).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            ExitCode = code;
            Exited?.Invoke(code);
            Changed?.Invoke();
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        Kill();
        _pty.Dispose();
        Terminal.Dispose();
    }
}
