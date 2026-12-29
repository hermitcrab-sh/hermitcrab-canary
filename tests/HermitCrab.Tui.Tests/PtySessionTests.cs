using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using HermitCrab.Tui.Tests.Xaml;
using HermitCrab.Tui.Views.Pty;
using Porta.Pty;

namespace HermitCrab.Tui.Tests;

/// <summary>
/// When <see cref="PtySession"/> says its command exited, against a fake pty that controls the order
/// of events. A command that exited before the session subscribed is still reported; the exit is reported only once the
/// command's last output is on screen, however late it comes after the exit; and output that never ends (a process left
/// holding the pty) holds the exit back only for <see cref="PtySession.DrainLimit"/>.
/// </summary>
[TestClass]
public sealed class PtySessionTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task A_command_that_exited_before_the_session_subscribed_is_still_reported()
    {
        var pty = new FakePty();
        pty.ExitQuietly(5);   // exited, and its event went to nobody
        pty.EndOutput();

        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await XamlHost.Ui(() => new PtySession(pty, new XTerm.Terminal()).Exited += exited.SetResult);

        (await exited.Task.WaitAsync(Wait)).Should().Be(5);
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task The_exit_is_reported_after_the_commands_last_output_even_when_that_comes_late()
    {
        var pty = new FakePty();
        var exited = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await XamlHost.Ui(() =>
        {
            var session = new PtySession(pty, new XTerm.Terminal());
            // What the screen holds at the moment the session says the command exited.
            session.Exited += _ => exited.SetResult(session.Terminal.Buffer.GetLine(0)?.TranslateToString(true) ?? "");
        });

        await pty.Output("first ");
        pty.Exit(0);                       // Porta's reaper often reports the exit before the reader has drained
        await Task.Delay(300);
        await pty.Output("last line\r\n");
        pty.EndOutput();

        (await exited.Task.WaitAsync(Wait)).Should().Be("first last line");
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task Output_that_never_ends_holds_the_exit_back_only_for_the_drain_limit()
    {
        var pty = new FakePty();
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        await XamlHost.Ui(() => new PtySession(pty, new XTerm.Terminal()).Exited += exited.SetResult);

        var started = DateTime.UtcNow;
        pty.Exit(3);   // and the output stays open, as when a background process keeps the pty

        (await exited.Task.WaitAsync(Wait)).Should().Be(3);
        (DateTime.UtcNow - started).Should().BeGreaterThanOrEqualTo(PtySession.DrainLimit - TimeSpan.FromMilliseconds(50));
    }

    /// <summary>A pty whose output, exit and exit event the test drives.</summary>
    private sealed class FakePty : IPtyConnection
    {
        private readonly Pipe _output = new();
        private volatile bool _exited;

        public FakePty() => ReaderStream = _output.Reader.AsStream();

        public Stream ReaderStream { get; }

        public Stream WriterStream { get; } = new MemoryStream();

        public int Pid => 4242;

        public int ExitCode { get; private set; }

        public event EventHandler<PtyExitedEventArgs>? ProcessExited;

        public async Task Output(string text) => await _output.Writer.WriteAsync(Encoding.UTF8.GetBytes(text));

        public void EndOutput() => _output.Writer.Complete();

        /// <summary>The command exits and Porta raises the event.</summary>
        public void Exit(int code)
        {
            ExitQuietly(code);
            var args = (PtyExitedEventArgs)RuntimeHelpers.GetUninitializedObject(typeof(PtyExitedEventArgs));
            args.ExitCode = code;
            ProcessExited?.Invoke(this, args);
        }

        /// <summary>The command has exited, with no event: as when it exits before anyone subscribes.</summary>
        public void ExitQuietly(int code)
        {
            ExitCode = code;
            _exited = true;
        }

        public bool WaitForExit(int milliseconds) => _exited;

        public void Kill() => Exit(137);

        public void Resize(int cols, int rows)
        {
        }

        public void Dispose() => _output.Writer.Complete();
    }
}
