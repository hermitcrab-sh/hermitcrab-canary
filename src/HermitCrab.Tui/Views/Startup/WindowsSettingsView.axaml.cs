using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Views.Startup;

public sealed partial class WindowsSettingsView : UserControl
{
    private WindowsSettingsPicker? _picker;

    public WindowsSettingsView()
    {
        DataContext = null;
        InitializeComponent();
        SizeChanged += (_, _) => LayoutPicker();
        Search.GotFocus += (_, _) => SetFocus(PickerFocus.Search);
        Rows.Tapped += (_, _) => SetFocus(PickerFocus.Settings);
        Rows.AddHandler(Button.ClickEvent, (_, _) => SetFocus(PickerFocus.Settings));
        Sections.Tapped += (_, _) => SetFocus(PickerFocus.Categories);
        Previous.Click += (_, _) => _picker?.MoveSection(-1);
        Next.Click += (_, _) => _picker?.MoveSection(1);
        Category.Click += (_, _) => SetFocus(PickerFocus.Categories);
        Single.Click += (_, _) => _picker?.Single();
        Forward.Click += (_, _) => _picker?.Choose(1);
        Back.Click += (_, _) => _picker?.Back();
        Preset.Click += (_, _) => _picker?.Preview();
        Customize.Click += (_, _) => _picker?.Customize();
        Review.Click += (_, _) => _picker?.Review();
        Confirm.Click += async (_, _) =>
        {
            if (_picker is { } picker)
            {
                await picker.ConfirmAsync();
            }
        };
        Rows.SelectionChanged += (_, _) => Follow(Rows);
        Sections.SelectionChanged += (_, _) => Follow(Sections);
        Rows.SizeChanged += (_, _) => Follow(Rows);
    }

    internal void Show(WindowsSettingsPicker? picker)
    {
        if (_picker is not null)
        {
            _picker.PropertyChanged -= Changed;
        }

        _picker = picker;
        DataContext = picker;
        if (picker is not null)
        {
            picker.PropertyChanged += Changed;
            LayoutPicker();
        }
    }

    private static void Follow(ListBox list) => Dispatcher.UIThread.Post(() =>
    {
        if (list.IsEffectivelyVisible && list.SelectedItem is { } item)
        {
            list.ScrollIntoView(item);
        }
    }, DispatcherPriority.Loaded);

    private void LayoutPicker()
    {
        var wide = Bounds.Width >= 96;
        Sidebar.IsVisible = wide && _picker is { Browsing: true };
        Compact.IsVisible = !wide && _picker is { Browsing: true };
        Commands.IsVisible = Bounds.Height >= 20 && Bounds.Width >= 72;
    }

    private void SetFocus(PickerFocus focus)
    {
        if (_picker is { Browsing: true } picker)
        {
            picker.Focus = focus;
        }
    }

    private void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or nameof(WindowsSettingsPicker.Focus))
        {
            LayoutPicker();
            Dispatcher.UIThread.Post(FocusPicker, DispatcherPriority.Loaded);
        }
    }

    internal void ScrollNotes(int lines) => Notes.Offset = new Vector(0, Notes.Offset.Y + lines);

    internal void FocusPicker()
    {
        if (_picker is { SearchFocused: true })
        {
            Search.Focus();
            Search.CaretIndex = Search.Text?.Length ?? 0;
        }
        else if (_picker is not null)
        {
            Focus();
            if (_picker.ShowsNotes)
            {
                Notes.ScrollToHome();
            }
        }
    }
}
