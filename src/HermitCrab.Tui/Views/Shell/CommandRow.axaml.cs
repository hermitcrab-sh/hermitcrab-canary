using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Shell;

/// <summary>
/// The command-line row. Its text boxes take keyboard focus while their line is open, and give it back to the pane
/// when it closes (<see cref="ShellWindow"/> asks the screen to follow its focus again). Text the view model
/// changes itself (Tab accepting a completion) puts the caret at the end, as typing would have.
/// </summary>
public sealed partial class CommandRow : UserControl
{
    private ShellViewModel? _shell;

    public CommandRow()
    {
        InitializeComponent();
    }

    /// <summary>The typed text's width in cells as a left margin, to lay the ghost over the cells after it (a wide
    /// character takes two).</summary>
    public static IValueConverter Indent { get; } = new IndentConverter();

    /// <summary>The message's colour for its tone: neutral-400 as ever, ok's green for a command that went well, missing's
    /// red for one that failed (the terminal pane's caption uses the same two).</summary>
    public static IValueConverter ToneBrush { get; } = new ToneConverter();

    /// <summary>The token for <paramref name="tone"/>.</summary>
    internal static string TokenFor(MessageTone tone) => tone switch
    {
        MessageTone.Ok => Tokens.OkFg,
        MessageTone.Failed => Tokens.MissingFg,
        _ => Tokens.Neutral400,
    };

    /// <summary>The text box for the open line, or null when neither is open.</summary>
    public TextBox? BoxFor(Overlay overlay) => overlay switch
    {
        Overlay.CommandLine => CommandLine,
        Overlay.Filter => Filter,
        _ => null,
    };

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.CommandLine.PropertyChanged -= OnLineChanged;
            _shell.PropertyChanged -= OnLineChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.CommandLine.PropertyChanged += OnLineChanged;
            _shell.PropertyChanged += OnLineChanged;
        }
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        var (box, text) = e.PropertyName switch
        {
            nameof(CommandLineViewModel.Text) when sender is CommandLineViewModel line => (CommandLine, line.Text),
            nameof(ShellViewModel.FilterText) when sender is ShellViewModel shell => (Filter, shell.FilterText),
            _ => (null, ""),
        };

        // Typed into the box, the box already holds it and its caret is where the typing left it.
        if (box is not null && box.Text != text)
        {
            Dispatcher.UIThread.Post(() => box.CaretIndex = box.Text?.Length ?? 0);
        }
    }

    private sealed class ToneConverter : OneWayConverter
    {
        public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            HermitCrab.Tui.Styles.Theme.Brush(TokenFor(value is MessageTone tone ? tone : MessageTone.Plain));
    }

    private sealed class IndentConverter : OneWayConverter
    {
        public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            new Thickness(value is string text ? Words.Width(text) : 0, 0, 0, 0);
    }
}
