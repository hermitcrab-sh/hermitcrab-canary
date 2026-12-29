#:package Porta.Pty@2.2.6
#:package XTerm.NET@3.0.7
#:property PublishAot=false
// Runs a program in a pseudo-terminal (ConPTY on Windows, a pty elsewhere, through Porta.Pty: the terminal pane's own
// pair, at its versions) and reads its screen with a headless emulator (XTerm.NET), following a script of steps.
// What the Python pty scripts here do on a Mac, for Windows, which has no pty module: docs/windows.md runs the TUI
// and its terminal pane with it.
//   wait:<ms>          let it run
//   until:<text>:<ms>  wait until the screen shows <text>; the run exits 1 if it never does
//   send:<text>        type <text>; \r is Enter, \e is Esc
//   dump               print the screen
//   exit:<ms>          wait for it to exit and print its code; killed, and the run exits 1, if it hasn't
// Usage: dotnet run tests/e2e/pty-drive.cs -- <cols>x<rows> <program> [args...] -- <step>...
using System.Collections;
using System.Text;
using Porta.Pty;
using XTerm.Options;

var split = Array.IndexOf(args, "--");
var size = args[0].Split('x');
int cols = int.Parse(size[0]), rows = int.Parse(size[1]);
var app = args[1];
var appArgs = args[2..split];
var steps = args[(split + 1)..];

var env = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (DictionaryEntry v in Environment.GetEnvironmentVariables())
{
    if (v.Key is string k && v.Value is string val) env[k] = val;
}

var terminal = new XTerm.Terminal(new TerminalOptions { Cols = cols, Rows = rows, Scrollback = 0 });
var gate = new object();
var pty = await PtyProvider.SpawnAsync(new PtyOptions
{
    Name = "ptydrive", App = app, CommandLine = appArgs, Cols = cols, Rows = rows,
    Cwd = Environment.CurrentDirectory, Environment = env, InheritEnvironment = false,
}, CancellationToken.None);
terminal.DataReceived += (_, e) => { var b = Encoding.UTF8.GetBytes(e.Data); pty.WriterStream.Write(b); pty.WriterStream.Flush(); };
var exited = new TaskCompletionSource<int>();
pty.ProcessExited += (_, e) => exited.TrySetResult(e.ExitCode);
// A program that exited before that line raised its event to nobody.
if (pty.HasExited)
{
    exited.TrySetResult(pty.ExitCode);
}
_ = Task.Run(async () =>
{
    var buf = new byte[16384];
    try
    {
        int n;
        while ((n = await pty.ReaderStream.ReadAsync(buf)) > 0)
        {
            lock (gate) terminal.Write(buf.AsSpan(0, n).ToArray());
        }
    }
    catch (Exception) { }
});

string Screen()
{
    lock (gate)
    {
        var sb = new StringBuilder();
        var b = terminal.Buffer;
        for (var y = 0; y < rows; y++)
        {
            var line = b.GetLine(b.YBase + y);
            if (line is null) { sb.AppendLine(); continue; }
            var row = new StringBuilder();
            for (var x = 0; x < line.Length; x++)
            {
                var c = line[x];
                if (c.Width == 0) continue;
                row.Append(c.Content is { Length: > 0 } s ? s : " ");
            }
            sb.AppendLine(row.ToString().TrimEnd());
        }
        return sb.ToString();
    }
}

var failed = false;
foreach (var step in steps)
{
    var (verb, rest) = step.IndexOf(':') is var i and > 0 ? (step[..i], step[(i + 1)..]) : (step, "");
    switch (verb)
    {
        case "wait":
            await Task.Delay(int.Parse(rest));
            break;
        case "until":
        {
            var j = rest.LastIndexOf(':');
            var text = rest[..j];
            var deadline = DateTime.UtcNow.AddMilliseconds(int.Parse(rest[(j + 1)..]));
            while (!Screen().Contains(text, StringComparison.Ordinal) && DateTime.UtcNow < deadline) await Task.Delay(100);
            var seen = Screen().Contains(text, StringComparison.Ordinal);
            Console.WriteLine($"[until] {(seen ? "saw" : "TIMED OUT waiting for")} \"{text}\"");
            failed |= !seen;
            break;
        }
        case "send":
        {
            var keys = Encoding.UTF8.GetBytes(rest.Replace("\\r", "\r").Replace("\\e", "\u001b"));
            pty.WriterStream.Write(keys);
            pty.WriterStream.Flush();
            Console.WriteLine($"[send] {rest}");
            break;
        }
        case "dump":
            Console.WriteLine($"[screen {cols}x{rows}]");
            Console.WriteLine("+" + new string('-', cols) + "+");
            foreach (var l in Screen().TrimEnd('\r', '\n').Split('\n')) Console.WriteLine("|" + l.TrimEnd('\r').PadRight(cols) + "|");
            Console.WriteLine("+" + new string('-', cols) + "+");
            break;
        case "exit":
        {
            var done = await Task.WhenAny(exited.Task, Task.Delay(int.Parse(rest)));
            if (done == exited.Task) Console.WriteLine($"[exit] code {exited.Task.Result}");
            else { Console.WriteLine("[exit] STILL RUNNING; killing it"); pty.Kill(); failed = true; }
            break;
        }
    }
}

if (!exited.Task.IsCompleted) { pty.Kill(); }
return failed ? 1 : 0;
