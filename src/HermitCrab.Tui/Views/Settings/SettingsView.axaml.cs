using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Tui.Views.Settings;

/// <summary>
/// The Settings screen. Its controls bind to <see cref="SettingsViewModel"/> (the panes' <c>DataContext</c>; the
/// view's own is the shell, which says the width and whether Settings is showing). Here: the panes placed for the
/// width (the design's rule: Sections and help beside the form from 120 columns, the help under it below), the
/// caption's path cut to the room, a blank line above a new section and around the radios and the text field, and keyboard focus
/// on the highlighted row, or in the field's text box while it's being edited.
/// </summary>
public sealed partial class SettingsView : UserControl
{
    private ShellViewModel? _shell;
    private SettingsViewModel? _settings;

    public SettingsView()
    {
        InitializeComponent();
        Rows.ContainerPrepared += (_, e) => Space(e.Container, e.Index);
        Rows.ContainerIndexChanged += (_, e) => Space(e.Container, e.NewIndex);
        // Choosing a section moves the form's selection; the keys stay with the form.
        Sections.SelectionChanged += (_, _) => Follow();
        // A check box takes its own click (it toggles), so its row isn't selected by the list. Select it here, as a
        // click on the row would: an open edit is kept first, as ↵ keeps it, and focus follows the selection.
        Rows.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (_settings is not { } settings)
            {
                return;
            }

            if (e.Source is CheckBox { DataContext: SettingRow row })
            {
                settings.Selected = row;
            }
            else if (e.Source is RadioButton { DataContext: SettingChoice choice })
            {
                settings.Selected = choice.Row;
            }
        });
        SizeChanged += (_, _) => Place();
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

        Bind();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.View))
        {
            Bind();   // Settings isn't observable; it's set before the screen opens
        }
        else if (e.PropertyName is nameof(ShellViewModel.Columns))
        {
            Place();
        }
    }

    private void Bind()
    {
        var settings = _shell?.Settings;
        if (!ReferenceEquals(settings, _settings))
        {
            if (_settings is not null)
            {
                _settings.PropertyChanged -= OnSettingsChanged;
            }

            _settings = settings;
            if (_settings is not null)
            {
                _settings.PropertyChanged += OnSettingsChanged;
            }

            Columns.DataContext = _settings;
        }

        Place();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.SelectedIndex) or nameof(SettingsViewModel.Editing))
        {
            Follow();
        }
    }

    /// <summary>Wide: Sections, the form and the help side by side, the help as wide as the Status screen's detail.
    /// Narrow: the form across the screen and the help under it, at most 7 rows, a third of the body.</summary>
    private void Place()
    {
        if (_shell is not { } shell || _settings is not { } settings)
        {
            return;
        }

        var wide = shell.Layout == LayoutMode.Wide;
        var right = wide ? ScreenLayout.RightWidthFor(shell.Columns) : 0;
        Columns.ColumnDefinitions[4].Width = new GridLength(right);
        SectionsPane.IsVisible = wide;
        Grid.SetColumn(Form, wide ? 2 : 0);
        Grid.SetColumnSpan(Form, wide ? 1 : 5);
        Grid.SetRow(Help, wide ? 0 : 1);
        Grid.SetColumn(Help, wide ? 4 : 0);
        Grid.SetColumnSpan(Help, wide ? 1 : 5);
        var helpHeight = Math.Min(7, (int)Columns.Bounds.Height / 3);
        Help.Height = wide ? double.NaN : helpHeight;
        Help.IsVisible = wide || helpHeight >= 3;

        var formWidth = wide ? shell.Columns - ScreenLayout.LeftWidth - 2 - right : shell.Columns;
        Writes.Text = $"writes {Words.Fit(Words.Home(settings.Path), Math.Max(10, formWidth - 30))}";
    }

    /// <summary>A blank line above the first row of a section after another, and above the text field (its label
    /// and frame): a margin outside the row, so a selected row's band stays one line. The field's row isn't banded;
    /// its frame shows the selection.</summary>
    private void Space(Control container, int index)
    {
        if (index < 0 || index >= Rows.ItemCount || Rows.Items[index] is not SettingRow row)
        {
            return;
        }

        var above = index > 0 ? Rows.Items[index - 1] as SettingRow : null;
        var apart = above is not null && (above.Section != row.Section || above.IsChoice);
        container.Margin = apart || row.IsText ? new Thickness(0, 1, 0, 0) : default;
        container.Classes.Set("field", row.IsText);
    }

    /// <summary>Put keyboard focus on the highlighted row (so ↑↓ move from it), or in the field being edited (so
    /// typing goes there): now, and again after layout, when the row's container exists.</summary>
    public void Follow()
    {
        FollowNow();
        Dispatcher.UIThread.Post(FollowNow, DispatcherPriority.Loaded);
    }

    private void FollowNow()
    {
        if (_shell is not { View: ShellView.Settings, Overlay: Overlay.None } || _settings is not { } settings || !IsEffectivelyVisible)
        {
            return;
        }

        if (Rows.ContainerFromItem(settings.Selected) is not { } row)
        {
            Rows.ScrollIntoView(settings.Selected);
            return;
        }

        Control target = settings.Editing is not null && row.FindDescendantOfType<TextBox>() is { } box ? box : row;
        if (ReferenceEquals(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement(), target))
        {
            return;
        }

        target.Focus();
        if (target is TextBox field)
        {
            field.CaretIndex = field.Text?.Length ?? 0;   // editing starts at the end of what's there
        }
    }
}
