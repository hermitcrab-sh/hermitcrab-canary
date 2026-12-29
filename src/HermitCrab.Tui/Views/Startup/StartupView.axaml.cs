using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using HermitCrab.Engine;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Setup;
using HcTheme = HermitCrab.Tui.Styles.Theme;   // a control's own Theme property would hide it

namespace HermitCrab.Tui.Views.Startup;

/// <summary>A run of text in one colour.</summary>
public sealed record StartupSegment(string Text, IBrush Foreground);

/// <summary>A line of the welcome or load-failed box; no runs is a blank line.</summary>
public sealed record StartupLine(IReadOnlyList<StartupSegment> Segments);

/// <summary>
/// What <see cref="Shell.ShellWindow"/> shows before the status screen exists: <see cref="ShowLoading"/> while the
/// workspace loads, <see cref="ShowFailed"/> when it didn't (the first-run welcome, or the load error). The words
/// and their colours are <see cref="StartupContent"/>'s, laid out as the design puts them: the loading line at the
/// middle row, centred, with the progress bar under it; the box centred, 84 columns at most, as tall as its lines.
/// Its buttons raise <see cref="RetryRequested"/> and <see cref="QuitRequested"/>; the window takes r, ↵ and q.
/// </summary>
public sealed partial class StartupView : UserControl
{
    private WorkspaceLoad? _failed;
    private WelcomeViewModel? _welcome;
    private string? _source;
    private Size _laidOut;

    public StartupView()
    {
        InitializeComponent();
        Retry.Click += (_, _) => RetryRequested?.Invoke(this, EventArgs.Empty);
        Quit.Click += (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty);
        SizeChanged += (_, _) => Layout(force: true);
    }

    /// <summary>Try again was clicked.</summary>
    public event EventHandler? RetryRequested;

    /// <summary>Quit was clicked.</summary>
    public event EventHandler? QuitRequested;

    /// <summary>The loading screen, for <paramref name="source"/> (null: the repo chezmoi names).</summary>
    public void ShowLoading(string? source)
    {
        var changed = _failed is not null || _source != source;
        _failed = null;
        _source = source;
        Bind(null);
        Layout(changed);
    }

    /// <summary>The welcome screen when this is the first run, else the load error. <paramref name="welcome"/> adds
    /// the choices that set up a repo here.</summary>
    public void ShowFailed(WorkspaceLoad load, WelcomeViewModel? welcome = null)
    {
        var changed = !ReferenceEquals(_failed, load) || !ReferenceEquals(_welcome, welcome);
        _failed = load;
        Bind(welcome);
        Layout(changed);
    }

    private void Bind(WelcomeViewModel? welcome)
    {
        if (ReferenceEquals(_welcome, welcome))
        {
            return;
        }

        if (_welcome is not null)
        {
            _welcome.PropertyChanged -= OnWelcomeChanged;
        }

        _welcome = welcome;
        if (_welcome is not null)
        {
            _welcome.PropertyChanged += OnWelcomeChanged;
        }

        Welcome.DataContext = _welcome;
        Welcome.IsVisible = _welcome is not null;
    }

    private void OnWelcomeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WelcomeViewModel.IsEditing))
        {
            // Now, and again after layout: the field only takes focus once IsEditing has reached it.
            Dispatcher.UIThread.Post(FocusField, DispatcherPriority.Loaded);
        }
        else if (e.PropertyName == nameof(WelcomeViewModel.ProfileChoices))
        {
            Layout(force: true);   // the list may be longer than the choices it replaces
        }
    }

    private void FocusField()
    {
        if (_welcome is { IsEditing: true })
        {
            Field.Focus();
            Field.CaretIndex = Field.Text?.Length ?? 0;
        }
    }

    private void Layout(bool force)
    {
        var width = (int)Bounds.Width;
        var height = (int)Bounds.Height;
        if (width <= 0 || height <= 0 || (!force && _laidOut == Bounds.Size))
        {
            return;
        }

        _laidOut = Bounds.Size;
        Loading.IsVisible = _failed is null;
        Box.IsVisible = _failed is not null;
        if (_failed is not { } load)
        {
            var text = StartupContent.LoadingText(_source);
            LoadingText.Text = " " + text;
            var length = 2 + Words.Width(text);   // the spinner, a space, the text (a source path may hold wide characters)
            Progress.Width = length;
            Loading.Margin = new Thickness(Math.Max(0, (width - length) / 2), height / 2, 0, 0);
            return;
        }

        // A terminal too small for the box (under 4 columns or 2 rows) gets none rather than a negative size.
        var boxWidth = Math.Max(0, StartupContent.BoxWidth(width));
        var (title, lines) = StartupContent.Content(load, Math.Max(0, boxWidth - 4));
        Help.Height = HelpRows(boxWidth - 4);
        var boxHeight = Math.Max(0, Math.Min(lines.Count + 4 + WelcomeRows(boxWidth - 4), height - 2));
        Box.Title = title;
        Box.Width = boxWidth;
        Box.Height = boxHeight;
        Box.Margin = new Thickness(Math.Max(0, (width - boxWidth) / 2), Math.Max(0, (height - boxHeight) / 2), 0, 0);
        Lines.ItemsSource = lines.Select(Line).ToList();
    }

    // The welcome's height, the same whatever is highlighted: a blank row, the choices, a blank row, the longest help,
    // the field's frame, and two rows for the hint, what's running or what went wrong.
    // The choices and a clone's profiles share their rows: as many as the longer has.
    private int WelcomeRows(int inner) => _welcome is not { } welcome ? 0 : 1 + ListRows(welcome) + 1 + HelpRows(inner) + 3 + 2;

    private int ListRows(WelcomeViewModel welcome)
    {
        var rows = Math.Max(welcome.Choices.Count, welcome.ProfileChoices.Count);
        Lists.Height = rows;
        return rows;
    }

    private int HelpRows(int inner) => _welcome?.Choices.Select(c => c.Help).Append(WelcomeViewModel.ProfileHelp).Append(WelcomeViewModel.NewProfileHelp)
        .Max(help => Words.Wrap(help, Math.Max(1, inner)).Count) ?? 0;

    private static StartupLine Line(IEnumerable<Seg> segs) => new([.. segs.Select(s => new StartupSegment(s.Text, HcTheme.Brush(s.Fg)))]);
}
