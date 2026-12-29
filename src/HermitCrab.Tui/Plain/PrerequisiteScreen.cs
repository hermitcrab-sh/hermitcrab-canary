using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Styles;

namespace HermitCrab.Tui.Plain;

/// <summary>
/// HermitCrab's prerequisite step in the plain terminal, before the TUI: the banner, a checklist of what's here and what
/// isn't with why each is needed, then the install as it goes. Each installer's output goes to a <see cref="SetupLog"/>,
/// and the screen keeps one line per prerequisite with its mark, a live line of the current installer's latest output,
/// and the log's path. When an install fails, its last <see cref="TailLines"/> lines are shown, so nothing is hidden
/// when it matters. <c>sudo</c>'s password prompt has the terminal to itself: the checklist is drawn after it.
///
/// <para>Where <see cref="TerminalLook.Live"/>, the checklist is drawn again in place as it changes; otherwise each change
/// is a line of its own and there's no live line. Colours only through <see cref="Tokens"/>, and only where the look has
/// colour.</para>
/// </summary>
public sealed partial class PrerequisiteScreen : IPrerequisiteView, IDisposable
{
    /// <summary>How much of a failed installer's output is shown.</summary>
    public const int TailLines = 15;

    private static readonly TimeSpan Redraw = TimeSpan.FromMilliseconds(100);

    private readonly TextWriter _out;
    private readonly TerminalLook _look;
    private readonly TargetOs _os;
    private readonly string _version;
    private readonly Func<SetupLog?> _openLog;
    private readonly TimeProvider _time;
    private readonly bool _ticking;
    private readonly Lock _gate = new();

    private bool _bannerShown;
    private string? _next;
    private List<Row> _rows = [];
    private Row? _current;
    private string _latest = "";
    private int _drawn;
    private int _frame;
    private DateTimeOffset _lastDraw;
    private ITimer? _timer;
    private SetupLog? _log;
    private bool _logOpened;

    /// <param name="output">The terminal.</param>
    /// <param name="look">What it can show.</param>
    /// <param name="os">This machine's OS, for the welcome.</param>
    /// <param name="version">HermitCrab's version, as <c>--version</c> says it.</param>
    /// <param name="openLog">Opens the log, the first time an installer runs; null when it can't be written.</param>
    /// <param name="next">What happens after the prerequisites, said when they're all here: after the first plan only,
    /// since a later one (Homebrew for a Linux Brewfile) comes after that step.</param>
    /// <param name="banner">Show the banner before the checklist.</param>
    /// <param name="time">The clock, for the elapsed time and the spinner.</param>
    /// <param name="ticking">Redraw every second while an installer runs, so a quiet one still shows it's going.</param>
    public PrerequisiteScreen(
        TextWriter output, TerminalLook look, TargetOs os, string version, Func<SetupLog?> openLog, string? next,
        bool banner = true, TimeProvider? time = null, bool ticking = true)
    {
        _out = output;
        _look = look;
        _os = os;
        _version = version;
        _openLog = openLog;
        _next = next;
        _bannerShown = !banner;
        _time = time ?? TimeProvider.System;
        _ticking = ticking;
    }

    /// <summary>Something was shown: the banner or the checklist.</summary>
    public bool ShowedAnything { get; private set; }

    /// <summary>The banner, once.</summary>
    public void ShowBanner()
    {
        lock (_gate)
        {
            if (_bannerShown)
            {
                return;
            }

            _bannerShown = true;
            ShowedAnything = true;
            foreach (var line in Banner.Lines(_look, _version, _os))
            {
                _out.WriteLine(line);
            }

            _out.WriteLine();
            _out.Flush();
        }
    }

    public void Plan(string title, PrerequisitePlan plan)
    {
        ShowBanner();
        lock (_gate)
        {
            ShowedAnything = true;
            _rows = [.. plan.Items.Select((item, i) => new Row(item, item.State switch
            {
                PrerequisiteState.Present => Mark.Here,
                PrerequisiteState.CantInstall => Mark.CantInstall,
                _ when item.Install.Count > 0 => Mark.Next,
                _ => Mark.Comes,
            })
            {
                // git on a Mac: Homebrew's installer brings it, through the Command Line Tools.
                With = plan.Items.Take(i).LastOrDefault(p => p.State == PrerequisiteState.Missing && p.Install.Count > 0)?.Name,
            })];

            _out.WriteLine(Fit([(Tokens.Text, title.TrimStart('=', ' '), true)]));
            foreach (var row in _rows)
            {
                _out.WriteLine(Line(row, purpose: true, planning: true));
                if (row.Mark == Mark.CantInstall)
                {
                    foreach (var wrapped in TerminalLook.Words(row.Item.Detail, Width - 6))
                    {
                        _out.WriteLine("      " + _look.Paint(Tokens.Neutral400, wrapped));
                    }
                }
            }

            _out.WriteLine();
            _out.Flush();
        }
    }

    public void Starting(Prerequisite item, InstallCommand command)
    {
        lock (_gate)
        {
            OpenLog();
            _log?.Writer.WriteLine($"== {_time.GetLocalNow():yyyy-MM-dd HH:mm:ss} {item.Name}: {command.Shown}");
            var row = Find(item);
            if (command.UsesTerminal)
            {
                // Leave the checklist in place so installer prompts appear below it.
                StopTicking();
                _drawn = 0;
                _current = null;
                var message = item.NeedsPassword ? $"  To install {item.Name}, sudo asks for your password once:" : $"  {command.Shown}";
                _out.WriteLine(Fit([(Tokens.Text, message, false)]));
                _out.Flush();
                return;
            }

            if (row is not null && row.Mark != Mark.Installing)
            {
                row.Mark = Mark.Installing;
                row.Started = _time.GetUtcNow();
                if (!_look.Live)
                {
                    _out.WriteLine(Fit([(Tokens.Neutral400, $"  {(item.Feature ? "Turning on" : "Installing")} {item.Name}…", false)]));
                }
            }

            // Until it says something, the line says what it runs.
            _current = row;
            _latest = command.Shown;
            if (_look.Live && _ticking && _timer is null)
            {
                _timer = _time.CreateTimer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            }

            Draw();
        }
    }

    public void Output(string line)
    {
        lock (_gate)
        {
            _log?.Writer.WriteLine(line);
            if (Clean(line) is not { Length: > 0 } clean)
            {
                return;
            }

            _latest = clean;
            if (_current is { } row)
            {
                row.Tail.Enqueue(clean);
                while (row.Tail.Count > TailLines)
                {
                    row.Tail.Dequeue();
                }
            }

            if (_time.GetUtcNow() - _lastDraw >= Redraw)
            {
                Draw();
            }
        }
    }

    public void Ended(Prerequisite item, string? failure)
    {
        lock (_gate)
        {
            StopTicking();
            _log?.Writer.WriteLine(failure is null ? $"== {item.Name}: installed" : $"== {failure}");
            if (Find(item) is { } row)
            {
                row.Mark = failure is null ? Mark.Done : Mark.Failed;
                row.Failure = failure;
            }

            _current = null;
            _latest = "";
            Draw();
        }
    }

    public void Declined()
    {
        lock (_gate)
        {
            _out.WriteLine(Fit([(Tokens.Neutral400, "  Nothing was installed.", false)]));
            _out.Flush();
        }
    }

    public void Finished(PrerequisitePlan before, PrerequisiteOutcome outcome)
    {
        lock (_gate)
        {
            StopTicking();
            foreach (var row in _rows)
            {
                var after = outcome.After.Items.FirstOrDefault(i => i.Name == row.Item.Name);
                var failure = outcome.Failures.FirstOrDefault(f => f.StartsWith(row.Item.Name + ":", StringComparison.Ordinal));
                if (row.Mark is Mark.Next or Mark.Comes or Mark.Done or Mark.Installing)
                {
                    var came = row.Mark == Mark.Comes;
                    row.Mark = after?.State == PrerequisiteState.Present ? Mark.Done : Mark.Failed;
                    row.Failure ??= came && row.Mark == Mark.Failed && _rows.Any(r => r.Item.Name == row.With && r.Mark == Mark.Failed)
                        ? $"it comes with {row.With}, which didn't install."
                        : failure;
                }
            }

            _current = null;
            _latest = "";
            if (_look.Live)
            {
                Draw();
            }
            else
            {
                foreach (var row in _rows)
                {
                    _out.WriteLine(Line(row, purpose: false, planning: false));
                }
            }

            _drawn = 0;
            _out.WriteLine();
            var failed = _rows.Where(r => r.Mark == Mark.Failed).ToList();
            foreach (var row in failed)
            {
                var why = row.Failure is { } f && f.StartsWith(row.Item.Name + ": ", StringComparison.Ordinal) ? f[(row.Item.Name.Length + 2)..] : row.Failure ?? "it still isn't here.";
                _out.WriteLine(Fit([(Tokens.MissingFg, $"  {row.Item.Name} didn't {(row.Item.Feature ? "turn on" : "install")}: ", true), (Tokens.Text, why, false)]));
                if (row.Tail.Count > 0)
                {
                    _out.WriteLine(Fit([(Tokens.Neutral400, "  The last of what it said:", false)]));
                    foreach (var said in row.Tail)
                    {
                        _out.WriteLine(Fit([(Tokens.Neutral500, _look.Unicode ? "  │ " : "  | ", false), (Tokens.Neutral300, said, false)]));
                    }
                }

                _out.WriteLine();
            }

            if (outcome.After.IsComplete)
            {
                var names = Prerequisites.Listed(outcome.After.Items.Select(i => i.Name));
                _out.WriteLine(Fit([(Tokens.OkFg, "  All set: ", true), (Tokens.Text, $"{names} {(outcome.After.Items.Count == 1 ? "is" : "are")} ready.", false)]));
                if (_next is not null)
                {
                    _out.WriteLine(Fit([(Tokens.Text, "  " + _next, false)]));
                }
            }

            _next = null;
            if (_log is not null)
            {
                // Whole, never cut: it's the one line a person copies. Nothing is redrawn after it, so wrapping is harmless.
                _out.WriteLine(_look.Paint(Tokens.Neutral500, $"  {(failed.Count > 0 ? "Everything the installers said" : "The installers' output")} is in {_log.Path}"));
            }

            _out.WriteLine();
            _out.Flush();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            StopTicking();
            _log?.Dispose();
        }
    }

    // The terminal's own width, however narrow: a line cut wider than it would wrap and throw the redraw out.
    private int Width => Math.Max(2, _look.Width());

    private void Tick()
    {
        lock (_gate)
        {
            _frame++;
            Draw();
        }
    }

    private void StopTicking()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void OpenLog()
    {
        if (!_logOpened)
        {
            _logOpened = true;
            _log = _openLog();
        }
    }

    private Row? Find(Prerequisite item) => _rows.FirstOrDefault(r => r.Item.Name == item.Name);

    // The checklist, drawn again over itself: every row, then the current installer's latest line and the log's path.
    private void Draw()
    {
        if (!_look.Live || _rows.Count == 0)
        {
            return;
        }

        var lines = _rows.Select(r => Line(r, purpose: false, planning: false)).ToList();
        if (_current is not null)
        {
            lines.Add(Fit([(Tokens.Neutral500, "      " + _latest, false)]));
            if (_log is not null)
            {
                lines.Add(Fit([(Tokens.Neutral600, $"      All of it: {_log.Path}", false)]));
            }
        }

        var text = new StringBuilder();
        if (_drawn > 0)
        {
            text.Append($"\r\e[{_drawn}A");
        }

        foreach (var line in lines)
        {
            text.Append('\r').Append(line).Append("\e[K\n");
        }

        if (lines.Count < _drawn)
        {
            text.Append("\e[J");
        }

        _out.Write(text.ToString());
        _out.Flush();
        _drawn = lines.Count;
        _lastDraw = _time.GetUtcNow();
    }

    private string Line(Row row, bool purpose, bool planning)
    {
        var nameWidth = _rows.Max(r => r.Item.Name.Length);
        var statusWidth = Math.Max("already installed".Length, _rows.Max(r => Status(r, planning).Length));
        var (mark, token) = Glyph(row.Mark);
        var status = Status(row, planning);
        List<(string, string, bool)> parts =
        [
            (token, $"  {mark} ", false),
            (Tokens.Text, row.Item.Name.PadRight(nameWidth) + "  ", false),
            (row.Mark switch { Mark.Failed => Tokens.MissingFg, Mark.Installing => Tokens.Accent, Mark.CantInstall => Tokens.DriftedFg, _ => Tokens.Neutral400 },
                purpose ? status.PadRight(statusWidth) : status, false),
        ];
        if (purpose && Prerequisites.Purpose(row.Item.Name) is { Length: > 0 } why)
        {
            parts.Add((Tokens.Neutral500, "  " + why, false));
        }

        return Fit(parts);
    }

    // A feature (WinGet configure) is turned on, not installed.
    private string Status(Row row, bool planning) => row.Mark switch
    {
        Mark.Here => row.Item.Feature ? "already on" : "already installed",
        Mark.Next => planning ? row.Item.Feature ? "to turn on" : "to install" : "next",
        Mark.Comes => $"comes with {row.With ?? "the others"}",
        Mark.Installing => $"{(row.Item.Feature ? "turning on" : "installing")}{(_look.Unicode ? "…" : "...")}{Elapsed(row)}",
        Mark.Done => row.Item.Feature ? "turned on" : "installed",
        Mark.Failed => "failed",
        _ => "can't install here",
    };

    private string Elapsed(Row row)
    {
        if (!_look.Live)
        {
            return "";
        }

        var span = _time.GetUtcNow() - row.Started;
        return $" {(int)span.TotalMinutes}:{span.Seconds:00}";
    }

    private (string Mark, string Token) Glyph(Mark mark) => mark switch
    {
        Mark.Here or Mark.Done => (_look.Unicode ? "✓" : "+", Tokens.OkFg),
        Mark.Failed => (_look.Unicode ? "✗" : "x", Tokens.MissingFg),
        Mark.Installing => (_look.Unicode ? Spinner[_frame % Spinner.Length] : AsciiSpinner[_frame % AsciiSpinner.Length], Tokens.Accent),
        Mark.CantInstall => ("!", Tokens.DriftedFg),
        _ => (_look.Unicode ? "○" : "-", Tokens.Neutral500),
    };

    private static readonly string[] Spinner = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];
    private static readonly string[] AsciiSpinner = ["|", "/", "-", "\\"];

    // The parts, painted, cut to fit one line of the terminal: a line that wrapped would throw the redraw out.
    private string Fit(IReadOnlyList<(string Token, string Text, bool Bold)> parts)
    {
        var room = Width - 1;
        var line = new StringBuilder();
        foreach (var (token, text, bold) in parts)
        {
            if (room <= 0)
            {
                break;
            }

            var shown = text.Length <= room ? text : text[..Math.Max(0, room - 1)] + (_look.Unicode ? "…" : "~");
            room -= shown.Length;
            line.Append(_look.Paint(token, shown, bold));
        }

        return line.ToString().TrimEnd();
    }

    // An installer's line as it would look once its terminal had drawn it: colours dropped, and a progress bar's
    // carriage returns leaving only its last state.
    internal static string Clean(string line)
    {
        var plain = Escapes().Replace(line, "");
        var last = plain.Split('\r').LastOrDefault(s => s.Trim().Length > 0) ?? "";
        return new string([.. last.Replace('\t', ' ').Where(c => !char.IsControl(c))]).Trim();
    }

    [GeneratedRegex(@"\x1B(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex Escapes();

    private enum Mark
    {
        Here,
        Next,
        Comes,
        Installing,
        Done,
        Failed,
        CantInstall,
    }

    private sealed record Row(Prerequisite Item, Mark Mark)
    {
        public Mark Mark { get; set; } = Mark;

        public string? With { get; init; }

        public DateTimeOffset Started { get; set; }

        public string? Failure { get; set; }

        public Queue<string> Tail { get; } = new();
    }
}
