using Avalonia.Controls;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Views.Startup;

/// <summary>Shows a <see cref="PackageDetails"/>: its title and page are fitted to the width it's given, so the
/// installs and the page's last part always show.</summary>
public sealed partial class PackageDetailsView : UserControl
{
    // The page's key and the space after it.
    private const int KeyWidth = 4;

    public PackageDetailsView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Fit();
        DataContextChanged += (_, _) => Fit();
    }

    private void Fit()
    {
        var width = (int)Bounds.Width;
        var details = DataContext as PackageDetails;
        TitleText.Text = details?.Fit(width) ?? "";
        PageLink.Text = details?.FitLink(width - KeyWidth) ?? "";
    }
}
