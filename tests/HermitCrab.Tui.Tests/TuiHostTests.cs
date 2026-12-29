namespace HermitCrab.Tui.Tests;

/// <summary>
/// What the host does after the TUI closes, on the thread the TUI ran on: hand the terminal over (set up, uninstall) and
/// await what runs there. Avalonia leaves its synchronization context on that thread, and once its loop has ended
/// nothing posted to it ever runs, so a host await that captured it never came back (seen when brew uninstalled the
/// formula, then no summary and no prompt). <see cref="TuiHost.Run"/> can't run here (Avalonia starts once per process,
/// and the XAML tests have it), so these run what it wraps the TUI in.
/// </summary>
[TestClass]
public sealed class TuiHostTests
{
    /// <summary>Avalonia's context once the TUI has closed: it takes a continuation and never runs it.</summary>
    private sealed class EndedDispatcherContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    [TestMethod]
    public void An_await_after_the_TUI_closes_comes_back()
    {
        var cameBack = false;
        var thread = new Thread(() =>
        {
            // As Program.cs: top-level awaits on the main thread, blocked on until done.
            cameBack = HostAsync().Wait(TimeSpan.FromSeconds(5));
        });
        thread.Start();
        thread.Join();

        cameBack.Should().BeTrue("the uninstall's await must resume after the command exits, not wait on the TUI's ended dispatcher");

        static async Task HostAsync()
        {
            TuiHost.KeepingContext(() => SynchronizationContext.SetSynchronizationContext(new EndedDispatcherContext()));
            await Task.Delay(10);   // a command running with the terminal, finishing a moment later
        }
    }

    [TestMethod]
    public void The_thread_gets_back_its_own_context_even_when_the_TUI_throws()
    {
        var mine = new SynchronizationContext();
        SynchronizationContext? after = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(mine);
            try
            {
                TuiHost.KeepingContext(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(new EndedDispatcherContext());
                    throw new InvalidOperationException("the TUI failed");
                });
            }
            catch (InvalidOperationException)
            {
            }

            after = SynchronizationContext.Current;
        });
        thread.Start();
        thread.Join();

        after.Should().BeSameAs(mine);
    }
}
