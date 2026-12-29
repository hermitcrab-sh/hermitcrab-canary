using Avalonia;
using Avalonia.Controls;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Status;

namespace HermitCrab.Tui.Views.Status;

/// <summary>How the list shows the stage column: <c>stage 10</c>, <c>s10</c>, or not at all.</summary>
public enum StageColumn
{
    None,
    Short,
    Full,
}

public sealed partial class ItemsList : UserControl
{
    /// <summary>Show the kind column: the wide layout's four columns rather than the narrow layout's three.</summary>
    public static readonly StyledProperty<bool> ShowKindProperty =
        AvaloniaProperty.Register<ItemsList, bool>(nameof(ShowKind), true);

    /// <summary>The stage column as the list's width allows it (<see cref="FitStage"/>).</summary>
    public static readonly StyledProperty<StageColumn> StageProperty =
        AvaloniaProperty.Register<ItemsList, StageColumn>(nameof(Stage));

    /// <summary>The id keeps this many cells with the stage in full, else it's shortened…</summary>
    public const int IdRoomBesideFullStage = 24;

    /// <summary>…and this many with it short, else the list has no stage column: the id matters most.</summary>
    public const int IdRoomBesideShortStage = 16;

    /// <summary>What's next puts each row's detail under what to do (<see cref="StackNextSteps"/>) where beside it the
    /// detail would have fewer cells than this: room for <c>6 file(s) not committed</c> and the like.</summary>
    public const int NextDetailRoom = 24;

    /// <summary>…but only while the list keeps this many rows under the panel, a line taller for each step; else each
    /// detail stays beside, cut short, and the list keeps its room (the narrow layout on a short terminal).</summary>
    public const int ListRoomUnderNextSteps = 8;

    /// <summary>What's next's detail on a line of its own, under what to do: the list is too narrow for it beside.</summary>
    public static readonly StyledProperty<bool> StackNextStepsProperty =
        AvaloniaProperty.Register<ItemsList, bool>(nameof(StackNextSteps));

    private ShellViewModel? _shell;

    public ItemsList()
    {
        InitializeComponent();
        List.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is CheckBox { DataContext: CleanupAppRow app } && DataContext is ShellViewModel shell)
            {
                shell.Focus = HermitCrab.Ui.Shell.Pane.Items;
                shell.Status.Selected = app;
            }
        });
        List.ContainerPrepared += (_, e) => Space(e.Container, e.Index);
        List.ContainerIndexChanged += (_, e) => Space(e.Container, e.NewIndex);
        List.SizeChanged += (_, _) => FitStage();
        DataContextChanged += (_, _) => FitStage();
        SizeChanged += (_, _) => FitNextSteps();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_shell is not null)
        {
            _shell.PropertyChanged -= OnShellChanged;
        }

        _shell = DataContext as ShellViewModel;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellChanged;
        }

        FitNextSteps();
    }

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.NextSteps))
        {
            FitNextSteps();
        }
    }

    /// <summary>Each detail under what to do where beside it would have fewer than <see cref="NextDetailRoom"/> cells,
    /// while the list keeps <see cref="ListRoomUnderNextSteps"/> rows under the panel.</summary>
    private void FitNextSteps()
    {
        var steps = _shell?.NextSteps?.Count ?? 0;
        // The panel's margin, a cell each side, then the key's 3 and the text's 38; stacked, its heading, a line for
        // each step and its detail, and the blank line after it (ItemsList.axaml).
        StackNextSteps = Bounds.Width - 2 - 3 - 38 < NextDetailRoom && Bounds.Height - (2 + 2 * steps) >= ListRoomUnderNextSteps;
    }

    public bool StackNextSteps
    {
        get => GetValue(StackNextStepsProperty);
        private set => SetValue(StackNextStepsProperty, value);
    }

    public bool ShowKind
    {
        get => GetValue(ShowKindProperty);
        set => SetValue(ShowKindProperty, value);
    }

    public StageColumn Stage
    {
        get => GetValue(StageProperty);
        private set => SetValue(StageProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowKindProperty)
        {
            FitStage();
        }
    }

    /// <summary>The stage column in full while the id keeps <see cref="IdRoomBesideFullStage"/> cells, short while it
    /// keeps <see cref="IdRoomBesideShortStage"/>, else not at all; none when no item has a stage.</summary>
    private void FitStage()
    {
        if (DataContext is not ShellViewModel { Status: { StageColumnWidth: > 0 } status })
        {
            Stage = StageColumn.None;
            return;
        }

        // What the id has once the other columns have theirs, each after its one-cell gap: the glyph, ↑, the kind
        // and the backend. A row is the list's width less a scroll bar's cell.
        var id = List.Bounds.Width - 1 - 2 - 2 - (ShowKind ? 10 : 0) - (status.BackendColumnWidth + 1);
        Stage = id - (status.StageColumnWidth + 1) >= IdRoomBesideFullStage ? StageColumn.Full
            : id - (status.ShortStageColumnWidth + 1) >= IdRoomBesideShortStage ? StageColumn.Short
            : StageColumn.None;
    }

    /// <summary>A blank line before every group header but the first: a margin outside the row, so a selected
    /// header's band stays one line.</summary>
    private void Space(Control container, int index) =>
        container.Margin = index > 0 && index < List.ItemCount && List.Items[index] is GroupViewModel or CleanupViewModel or NotInSetupGroupViewModel ? new Thickness(0, 1, 0, 0) : default;
}
