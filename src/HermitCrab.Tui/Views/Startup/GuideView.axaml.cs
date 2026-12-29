using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Views.Startup;

/// <summary>Shows <see cref="GuideViewModel"/> in place of the status screen; <see cref="Shell.ShellWindow"/> opens
/// and closes it and takes its keys.</summary>
public sealed partial class GuideView : UserControl
{
    private const int BoxWidth = 84;
    private const int BoxHeight = 24;

    private GuideViewModel? _guide;

    public GuideView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            Box.Width = Math.Max(0, Math.Min(BoxWidth, (int)Bounds.Width - 2));
            Box.Height = Math.Max(0, Math.Min(BoxHeight, (int)Bounds.Height - 2));
        };
    }

    public void Show(GuideViewModel? guide)
    {
        if (_guide is not null)
        {
            _guide.PropertyChanged -= OnGuideChanged;
        }

        _guide = guide;
        DataContext = guide;
        if (guide is not null)
        {
            guide.PropertyChanged += OnGuideChanged;
        }
    }

    private void OnGuideChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GuideViewModel.ShowsField) or nameof(GuideViewModel.Stage))
        {
            // After layout: the field can't take focus until ShowsField has reached it.
            Dispatcher.UIThread.Post(() =>
            {
                if (_guide is { ShowsField: true })
                {
                    Field.Focus();
                    Field.CaretIndex = Field.Text?.Length ?? 0;
                }
            }, DispatcherPriority.Loaded);
        }
    }
}
