using System.Runtime.InteropServices;

namespace HermitCrab.Tui.Plain;

/// <summary>
/// On Windows, the console's input and output modes. Consolonia turns line input, echo and processed input off for the
/// TUI and doesn't turn them back on, however the TUI ends: after a quit with q, Ctrl+C or a crash the input mode is
/// 0x1b0 where it was 0x1f7, in Windows PowerShell 5.1 and PowerShell 7 alike. Command Prompt sets its own modes again
/// before the next program; PowerShell doesn't. A plain prompt then shows nothing that's typed, and Enter sends only a
/// carriage return, so Console.ReadLine takes a second one and looks frozen.
///
/// <para>So the TUI's host saves both modes before each TUI child and puts them back after it (<see cref="Save"/>), and a
/// process that may ask in the plain terminal turns those three on first (<see cref="RepairInput"/>): the window may have
/// been left that way already, by an earlier run, an older HermitCrab or another program, and saving it as it is would
/// only keep it broken.</para>
/// </summary>
public sealed class ConsoleModes
{
    private const int StdInput = -10;
    private const int StdOutput = -11;
    private const uint ProcessedInput = 0x0001;
    private const uint LineInput = 0x0002;
    private const uint EchoInput = 0x0004;
    private const uint VirtualTerminalProcessing = 0x0004;

    private readonly nint _inputHandle;
    private readonly uint _input;
    private readonly nint _outputHandle;
    private readonly uint? _output;

    private ConsoleModes(nint inputHandle, uint input, nint outputHandle, uint? output)
    {
        _inputHandle = inputHandle;
        _input = input;
        _outputHandle = outputHandle;
        _output = output;
    }

    /// <summary>What a plain prompt needs of the input mode: typed characters shown, Enter ending the line, and Ctrl+C a
    /// signal. Echo works only with line input.</summary>
    internal const uint PlainInput = ProcessedInput | LineInput | EchoInput;

    /// <summary><paramref name="mode"/> with <see cref="PlainInput"/> on and everything else as it was.</summary>
    internal static uint Repaired(uint mode) => mode | PlainInput;

    /// <summary>An output <paramref name="mode"/> that handles escape sequences.</summary>
    internal static uint WithEscapes(uint mode) => mode | VirtualTerminalProcessing;

    /// <summary>Turn on <see cref="PlainInput"/> in this console, before anything is asked in it. Nothing on any other OS,
    /// when input is redirected, or when it's already on.</summary>
    public static void RepairInput()
    {
        if (!OperatingSystem.IsWindows() || Console.IsInputRedirected)
        {
            return;
        }

        var handle = GetStdHandle(StdInput);
        if (GetConsoleMode(handle, out var mode) != 0 && Repaired(mode) != mode)
        {
            SetConsoleMode(handle, Repaired(mode));
        }
    }

    /// <summary>This console's input and output modes now, to <see cref="Restore"/> later. Null on any other OS, or when
    /// input isn't the console.</summary>
    public static ConsoleModes? Save()
    {
        if (!OperatingSystem.IsWindows() || Console.IsInputRedirected)
        {
            return null;
        }

        var input = GetStdHandle(StdInput);
        if (GetConsoleMode(input, out var inputMode) == 0)
        {
            return null;
        }

        var output = GetStdHandle(StdOutput);
        return new ConsoleModes(input, inputMode, output, GetConsoleMode(output, out var outputMode) != 0 ? outputMode : null);
    }

    /// <summary>Put the saved modes back. <paramref name="escapes"/>, when given, is written first, with escape sequences
    /// handled while it is, for a screen a crashed TUI left on; where the console can't handle them it isn't
    /// written.</summary>
    public void Restore(string? escapes = null)
    {
        SetConsoleMode(_inputHandle, _input);
        if (_output is not { } output)
        {
            return;
        }

        if (escapes is not null && SetConsoleMode(_outputHandle, WithEscapes(output)) != 0)
        {
            Console.Out.Write(escapes);
            Console.Out.Flush();
        }

        SetConsoleMode(_outputHandle, output);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    private static extern int GetConsoleMode(nint handle, out uint mode);

    [DllImport("kernel32.dll")]
    private static extern int SetConsoleMode(nint handle, uint mode);
}
