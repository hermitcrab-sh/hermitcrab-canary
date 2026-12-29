using Avalonia;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Transport;
using Avalonia.Threading;
using Consolonia;
using Consolonia.Core.Drawing.PixelBufferImplementation;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The app the XAML tests run: HermitCrab's look (Consolonia's theme, the shared styles, the preset).</summary>
internal sealed class TestApp : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        TuiApp.ApplyLook(this);
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>
/// Consolonia, started once per test run on a UI thread of its own, rendering into a <see cref="TestConsole"/>.
/// Avalonia can be set up only once in a process, so every XAML test shares it, one window at a time.
/// </summary>
internal static class XamlHost
{
    public const ushort Columns = 156;
    public const ushort Rows = 42;

    private static readonly Lazy<TestConsole> Started = new(Start);
    private static readonly SemaphoreSlim OneWindow = new(1, 1);

    public static TestConsole Console => Started.Value;

    /// <summary>Run <paramref name="action"/> on the UI thread. Consolonia is started first: a test's first touch of
    /// <c>Dispatcher.UIThread</c> would otherwise make the test's thread its owner (finding 0), and the invoke would
    /// wait for ever on a loop nobody runs.</summary>
    public static Task<T> Ui<T>(Func<T> action)
    {
        _ = Started.Value;
        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    public static Task Ui(Action action)
    {
        _ = Started.Value;
        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    /// <summary>Open a <see cref="ShellWindow"/> on <paramref name="shell"/>, at the terminal size given.</summary>
    public static Task<OpenWindow> Open(ShellViewModel shell, ushort columns = Columns, ushort rows = Rows) =>
        OpenWith(() =>
        {
            var w = new ShellWindow();
            w.Show();
            w.Present(shell);
            return w;
        }, columns, rows);

    /// <summary>Open the window <paramref name="create"/> makes without presenting a shell: one that loads its own,
    /// for the startup screens.</summary>
    public static Task<OpenWindow> Open(Func<ShellWindow> create, ushort columns = Columns, ushort rows = Rows) =>
        OpenWith(() =>
        {
            var w = create();
            w.Show();
            return w;
        }, columns, rows);

    /// <summary>Open a bare window holding <paramref name="content"/> (made on the UI thread) over
    /// <paramref name="dataContext"/>: one view on its own, at the size it would have on screen.</summary>
    public static Task<OpenWindow> OpenContent(Func<Control> content, object dataContext, ushort columns, ushort rows) =>
        OpenWith(() =>
        {
            var w = new Window { Content = content(), DataContext = dataContext, Background = Theme.Brush(Tokens.Bg) };
            w.Show();
            return w;
        }, columns, rows);

    /// <summary>Wait for the console, size it, and show the window <paramref name="show"/> makes on the UI thread.
    /// The console is forgotten first, so the new window's first frame isn't confused with the last one's.</summary>
    private static async Task<OpenWindow> OpenWith(Func<Window> show, ushort columns, ushort rows)
    {
        var console = Console;
        await OneWindow.WaitAsync();
        try
        {
            var window = await Ui(() =>
            {
                if (console.Size.Width != columns || console.Size.Height != rows)
                {
                    console.Resize(columns, rows);
                }

                console.Forget();
                return show();
            });
            return new OpenWindow(window, console);
        }
        catch
        {
            OneWindow.Release();
            throw;
        }
    }

    private static TestConsole Start()
    {
        var console = new TestConsole(Columns, Rows);
        Exception? failed = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            try
            {
                _ = Dispatcher.UIThread;   // this thread owns the dispatcher (docs/consolonia-findings.md, finding 0)
                AppBuilder.Configure<TestApp>()
                    .UseConsole(console)
                    .UseConsolonia()
                    .UseOwnedGlyphRuns()
                    .UseConsoleColorMode(new RgbConsoleColorMode())
                    .LogToException()
                    .SetupWithoutStarting();
            }
            catch (Exception ex)
            {
                failed = ex;
            }

            ready.Set();
            if (failed is null)
            {
                Dispatcher.UIThread.MainLoop(CancellationToken.None);
            }
        })
        {
            IsBackground = true,
            Name = "Consolonia UI",
        };
        thread.Start();
        ready.Wait();
        return failed is null ? console : throw new InvalidOperationException("Consolonia didn't start.", failed);
    }

    /// <summary>A window on screen; disposing closes it and lets the next test open one.</summary>
    internal sealed class OpenWindow(Window window, TestConsole console) : IAsyncDisposable
    {
        public Window Window { get; } = window;

        public TestConsole Console { get; } = console;

        /// <summary>Wait (up to 5 s) for a frame that satisfies <paramref name="ready"/>, and return it
        /// <see cref="Settled"/>: the first frame to show a change can predate the rest of it (a selection's shade, a
        /// focused border), so the settled frame is returned when it still satisfies <paramref name="ready"/>, and
        /// the matching one only when the state was passing (a spinner's frame).</summary>
        public async Task<Screen> WaitFor(Func<Screen, bool> ready, string what)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            Screen? last = null;
            while (DateTime.UtcNow < deadline)
            {
                last = Console.Latest;
                if (last is not null && ready(last))
                {
                    var settled = await Settled();
                    return ready(settled) ? settled : last;
                }

                await Task.Delay(20);
            }

            throw new AssertFailedException($"Waited 5 s for {what}; the screen was:\n{last?.Dump() ?? "(nothing rendered)"}");
        }

        /// <summary>Resize the terminal under the window, as a terminal resizes, and wait for a frame of the new
        /// size.</summary>
        public async Task<Screen> Resize(ushort columns, ushort rows)
        {
            await Ui(() => Console.Resize(columns, rows));
            return await WaitFor(s => s.Width == columns && s.Height == rows, $"a {columns}×{rows} frame");
        }

        /// <summary>Wait for a frame showing <paramref name="text"/>.</summary>
        public Task<Screen> WaitFor(string text) => WaitFor(s => s.Find(text) is not null, $"`{text}`");

        /// <summary>Wait for the frame that shows everything done so far, and return it.</summary>
        /// <remarks>Consolonia draws on its render timer's thread, not the UI thread, and Avalonia holds a new
        /// compositor batch back until the last one is applied there, so neither a drained UI thread nor a sleep
        /// means the frame is drawn. Below input priority, the UI thread has run the input, bindings, layout and its
        /// own render pass queued before; the batch asked for then carries every change they made, and its
        /// <see cref="CompositionBatch.Rendered"/> completes only after the render pass that drew it.</remarks>
        public async Task<Screen> Settled()
        {
            var batch = await Dispatcher.UIThread.InvokeAsync(
                () => ElementComposition.GetElementVisual(Window)?.Compositor.RequestCompositionBatchCommitAsync(),
                DispatcherPriority.Background).GetTask();
            if (batch is not null)
            {
                try
                {
                    // Continued on the thread pool: Rendered runs its continuations inline on the render thread.
                    await batch.Rendered.ContinueWith(_ => { }, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException)
                {
                    throw new AssertFailedException(
                        $"Waited 5 s for the UI's changes to be drawn; the screen was:\n{Console.Latest?.Dump() ?? "(nothing rendered)"}");
                }
            }

            return Console.Latest ?? throw new AssertFailedException("Nothing rendered.");
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Ui(Window.Close);
            }
            finally
            {
                OneWindow.Release();
            }
        }
    }
}
