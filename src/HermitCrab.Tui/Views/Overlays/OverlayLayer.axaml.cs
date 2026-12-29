using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Palette;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>
/// Shows the shell's open overlay over the screen. Follows the shell, its command line, the open palette and the
/// pending fix; on any change it shows the one overlay <see cref="ShellViewModel.Overlay"/> names, at the place
/// <see cref="OverlayContentBuilder"/> gives, with what it shows, and says which control has the keys while it's
/// open (<see cref="BoxFor"/>, <see cref="FocusTargetFor"/>). One way: nothing here writes to a view model; the
/// controls in the overlays do, through their bindings.
/// The compact layout's full-screen detail isn't here: it's the narrow detail's scroll viewer, which takes
/// focus (Views/Board/NarrowStatusView).
/// </summary>
public sealed partial class OverlayLayer : UserControl
{
    private readonly CompletionPopup _completions;
    private readonly PalettePopup _palette;
    private readonly HelpDialog _help;
    private readonly ConfirmDialog _confirm;
    private readonly ItemMenuPopup _menu;
    private readonly QuestionDialog _question;
    private ShellViewModel? _shell;
    private CommandPaletteViewModel? _following;
    private FixConfirmation? _confirmFor;
    private Question? _questionFor;

    public OverlayLayer()
    {
        AvaloniaXamlLoader.Load(this);
        _completions = this.FindControl<CompletionPopup>("Completions")!;
        _palette = this.FindControl<PalettePopup>("Palette")!;
        _help = this.FindControl<HelpDialog>("Help")!;
        _confirm = this.FindControl<ConfirmDialog>("Confirm")!;
        _menu = this.FindControl<ItemMenuPopup>("Menu")!;
        _question = this.FindControl<QuestionDialog>("Question")!;
        _menu.RowTapped += () => _shell?.RunMenuRowCommand.Execute(null);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnChanged;
            _shell.CommandLine.PropertyChanged -= OnChanged;
            _shell.Status.PropertyChanged -= OnStatusChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnChanged;
            _shell.CommandLine.PropertyChanged += OnChanged;
            _shell.Status.PropertyChanged += OnStatusChanged;
        }

        Update();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Queue();

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusViewModel.PendingFix) or nameof(StatusViewModel.Items))
        {
            Queue();
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Queue();

    /// <summary>Update at once, so the overlay is in the same frame as the change that moved it (the ghost and
    /// the popup together). Each change leaves the view model consistent, so a burst of them just repeats.</summary>
    private void Queue() => Update();

    /// <summary>The open overlay's text box, which has the typing while it's open (the palette's query), or null.</summary>
    public TextBox? BoxFor(Overlay overlay) => overlay == Overlay.Palette ? _palette.Query : null;

    /// <summary>The control that has keyboard focus while <paramref name="overlay"/> is open, or null for the ones
    /// drawn elsewhere (the <c>:</c> and <c>/</c> lines are the command row's).</summary>
    public Control? FocusTargetFor(Overlay overlay) => overlay switch
    {
        Overlay.Palette => _palette.FocusTarget,
        Overlay.Confirm => _confirm.FocusTarget,
        Overlay.Help => _help.FocusTarget,
        Overlay.Question => _question.FocusTarget,
        _ => null,
    };

    private void Update()
    {
        Follow(_shell?.Palette);
        var shell = _shell;
        var overlay = shell?.Overlay ?? Overlay.None;
        var (width, height) = shell is null ? (0, 0) : (shell.Columns, shell.Rows);

        // The completions sit on the command line's text box, a sibling of this layer in the window's grid.
        _completions.Line ??= (Parent as Panel)?.Children.OfType<CommandRow>().FirstOrDefault()?.CommandLine;
        Show(_completions, overlay == Overlay.CommandLine ? OverlayContentBuilder.Completions(shell!, width) : null, shell);

        Show(_palette, overlay == Overlay.Palette ? OverlayContentBuilder.Palette(shell!, width, height) : null, shell);

        // Built once per opening, so a resize or a message doesn't rebuild what's on them (and scroll them back up).
        var help = overlay == Overlay.Help ? OverlayContentBuilder.Help(shell!, width, height) : ((Cells, HelpContent)?)null;
        Show(_help, help?.Item1, help is null ? null : _help.DataContext as HelpContent ?? help.Value.Item2);

        var confirm = overlay == Overlay.Confirm ? OverlayContentBuilder.Confirm(shell!, width, height) : null;
        Show(_confirm, confirm?.At, ReferenceEquals(_confirmFor, shell?.Status.PendingFix) ? _confirm.DataContext : confirm?.Content);
        _confirmFor = shell?.Status.PendingFix;

        Show(_menu, overlay == Overlay.Menu ? OverlayContentBuilder.Menu(shell!, width, height) : null, shell?.Menu);

        var question = overlay == Overlay.Question ? OverlayContentBuilder.Question(shell!, width, height) : null;
        Show(_question, question?.At, ReferenceEquals(_questionFor, shell?.Question) ? _question.DataContext : question?.Content);
        // Only once it's on screen: the question is set before its overlay opens, and remembering it then would keep
        // the dialog empty when it does.
        _questionFor = question is null ? null : shell?.Question;
    }

    private static void Show(OverlayPopup popup, Cells? at, object? content) => popup.Show(at, content);

    /// <summary>Follow the open palette's query, selection and results.</summary>
    private void Follow(CommandPaletteViewModel? palette)
    {
        if (ReferenceEquals(palette, _following))
        {
            return;
        }

        if (_following is not null)
        {
            _following.PropertyChanged -= OnChanged;
            if (_following.Results is INotifyCollectionChanged old)
            {
                old.CollectionChanged -= OnCollectionChanged;
            }
        }

        _following = palette;
        if (palette is not null)
        {
            palette.PropertyChanged += OnChanged;
            if (palette.Results is INotifyCollectionChanged results)
            {
                results.CollectionChanged += OnCollectionChanged;
            }
        }
    }
}
