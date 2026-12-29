using System.Runtime.InteropServices;
using System.Text;

namespace HermitCrab.Tui.Plain;

/// <summary>
/// On Windows, the console's code pages while HermitCrab runs. A console starts on the OEM code page (437 in the US),
/// where the plain terminal's marks and crab don't exist: .NET's encoder best-fits them, ✓ to √ and ○ to a tab, and the
/// rest to ?. So the output code page is switched to UTF-8 (65001) when stdout is the console, and both code pages are
/// put back as they were when HermitCrab exits, on Ctrl+C and on a crash, so the shell it ran from is left as it was.
/// That also undoes the TUI child, which Consolonia switches to UTF-8 and doesn't put back.
///
/// <para>Where the switch can't be made, or stdout isn't the console, <see cref="TerminalLook.Detect()"/> reads the code
/// page still in effect and draws ASCII, and Console.Out writes without best fit, so no other character can turn into a
/// tab, a bell or another control character on the way out.</para>
/// </summary>
public sealed class ConsoleCodePage : IDisposable
{
    private const uint Utf8 = 65001;

    // The console's own, read and set through kernel32: Console.OutputEncoding and InputEncoding keep the first value they
    // read, and wouldn't see the TUI child's change.
    private readonly uint _output;
    private readonly uint _input;
    private readonly PosixSignalRegistration[] _signals;
    private int _restored;

    private ConsoleCodePage(uint output, uint input)
    {
        _output = output;
        _input = input;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        // Not cancelled, so Ctrl+C and Ctrl+Break still end the process, after this.
        _signals = [PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => Restore()), PosixSignalRegistration.Create(PosixSignal.SIGQUIT, _ => Restore())];
    }

    /// <summary>UTF-8 for this console until disposed. Nothing on any other OS, or with no console.</summary>
    public static IDisposable UseUtf8()
    {
        if (!OperatingSystem.IsWindows() || GetConsoleOutputCP() == 0)
        {
            return Nothing.Instance;
        }

        var codePage = new ConsoleCodePage(GetConsoleOutputCP(), GetConsoleCP());
        if (!Console.IsOutputRedirected && codePage._output != Utf8)
        {
            try
            {
                // Through Console, so Console.Out is made again to write UTF-8.
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch (IOException)
            {
                // What's in effect stays, and is drawn in ASCII.
            }
        }

        if (GetConsoleOutputCP() is not Utf8 and var inEffect)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), WithoutBestFit((int)inEffect), 256, leaveOpen: true) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), WithoutBestFit((int)inEffect), 256, leaveOpen: true) { AutoFlush = true });
        }

        return codePage;
    }

    /// <summary><paramref name="codePage"/>'s encoding with a ? for whatever it doesn't have, where .NET's own would
    /// best-fit it, sometimes to a control character (○ to a tab, • to a bell in 437). ASCII when the code page is
    /// unknown, which every code page a console starts on has.</summary>
    internal static Encoding WithoutBestFit(int codePage)
    {
        var (encoder, decoder) = (new EncoderReplacementFallback("?"), new DecoderReplacementFallback("?"));
        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(codePage, encoder, decoder) ?? Encoding.GetEncoding(codePage, encoder, decoder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.GetEncoding("us-ascii", encoder, decoder);
        }
    }

    public void Dispose()
    {
        Restore();
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        foreach (var signal in _signals)
        {
            signal.Dispose();
        }
    }

    private void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e) => Restore();

    // Once, whichever of exit, Ctrl+C or a crash comes first; only what's changed, so a console left as it was isn't touched.
    private void Restore()
    {
        if (Interlocked.Exchange(ref _restored, 1) == 1)
        {
            return;
        }

        if (GetConsoleOutputCP() != _output)
        {
            SetConsoleOutputCP(_output);
        }

        if (_input != 0 && GetConsoleCP() != _input)
        {
            SetConsoleCP(_input);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleOutputCP();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleCP();

    [DllImport("kernel32.dll")]
    private static extern int SetConsoleOutputCP(uint codePage);

    [DllImport("kernel32.dll")]
    private static extern int SetConsoleCP(uint codePage);

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose()
        {
        }
    }
}
