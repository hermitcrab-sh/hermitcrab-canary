using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using HermitCrab.Ui.Setup;

namespace HermitCrab.Tui.Views.Startup;

/// <summary>Shows <see cref="AddItemViewModel"/> in place of the status screen; <see cref="Shell.ShellWindow"/> opens
/// and closes it and takes its keys. Keyboard focus and the lit frame follow <see cref="AddItemViewModel.Focus"/>.</summary>
public sealed partial class AddItemView : UserControl
{
    private const int BoxWidth = 84;
    private const int BoxHeight = 28;

    /// <summary>Below this width the installer facts go under the installer list rather than beside it, and the box
    /// is that much taller.</summary>
    private const int SideBySideWidth = 76;
    private const int StackedBoxHeight = 33;

    private AddItemViewModel? _form;
    private PackageListViewModel? _list;

    public AddItemView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => SizeBox();
        LibraryFrame.Tapped += (_, _) => _form?.Browse();

        // A click puts focus in a field without going through the keys.
        IdBox.GotFocus += (_, _) => Follow(AddItemField.Id);
        NoteBox.GotFocus += (_, _) => Follow(AddItemField.Note);
        CheckBox.GotFocus += (_, _) => Follow(AddItemField.Check);
        SetBox.GotFocus += (_, _) => Follow(AddItemField.Set);
        StageBox.GotFocus += (_, _) => Follow(AddItemField.Stage);
        LaunchBox.GotFocus += (_, _) => Follow(AddItemField.Launch);
        VersionBox.GotFocus += (_, _) => Follow(AddItemField.Version);
        FolderPathBox.GotFocus += (_, _) => Follow(AddItemField.FolderPath);
        FontPathBox.GotFocus += (_, _) => Follow(AddItemField.FontPath);
        LinkBox.GotFocus += (_, _) => Follow(AddItemField.Link);
    }

    private void SizeBox()
    {
        var windows = _form is { ShowsWindowsLibrary: true };
        WindowsLibrary.IsVisible = windows;
        Box.Width = Math.Max(0, Math.Min(windows ? 136 : BoxWidth, (int)Bounds.Width - 2));
        var sideBySide = Box.Width >= SideBySideWidth;
        Box.Height = Math.Max(0, Math.Min(windows ? 44 : sideBySide ? BoxHeight : StackedBoxHeight, (int)Bounds.Height - 1));
        Arrange(sideBySide);
    }

    internal void ScrollSettingNotes(int lines) => WindowsLibrary.ScrollNotes(lines);

    internal void ScrollRecipe(int lines) => RecipeScroll.Offset = new Vector(0, Math.Max(0, RecipeScroll.Offset.Y + lines));

    public void Show(AddItemViewModel? form)
    {
        if (_form is not null)
        {
            _form.PropertyChanged -= OnFormChanged;
        }

        _form = form;
        DataContext = form;
        WindowsLibrary.Show(form?.WindowsPicker);
        SizeBox();
        Watch(form?.List);
        if (form is not null)
        {
            form.PropertyChanged += OnFormChanged;
            Light();
            // A form opened already filled in (an edit) set its first field before this subscribed: put the keys there.
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_form, form))
                {
                    MoveFocus();
                }
            }, DispatcherPriority.Loaded);
        }
    }

    // The list's own modes move the keys too: its text, a name being edited, or the rows.
    private void Watch(PackageListViewModel? list)
    {
        if (_list is not null)
        {
            _list.PropertyChanged -= OnListChanged;
        }

        _list = list;
        if (list is not null)
        {
            list.PropertyChanged += OnListChanged;
        }
    }

    private void OnListChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PackageListViewModel.IsReviewing) or nameof(PackageListViewModel.IsRenaming) or nameof(PackageListViewModel.IsChoosing))
        {
            Dispatcher.UIThread.Post(MoveFocus, DispatcherPriority.Loaded);
        }
    }

    // The installer facts beside the list, or under it.
    private void Arrange(bool sideBySide)
    {
        Grid.SetColumn(FactsPanel, sideBySide ? 1 : 0);
        Grid.SetRow(FactsPanel, sideBySide ? 0 : 1);
        Grid.SetColumnSpan(FactsPanel, sideBySide ? 1 : 2);
        FactsPanel.Margin = sideBySide ? new Thickness(3, 0, 0, 0) : new Thickness(0);
    }

    private void Follow(AddItemField field)
    {
        if (_form is not null)
        {
            _form.Focus = field;
        }
    }

    private void OnFormChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AddItemViewModel.IsBrowsing))
        {
            WindowsLibrary.Show(_form is { IsBrowsing: true } ? _form.WindowsPicker : null);
            SizeBox();
        }

        if (e.PropertyName == nameof(AddItemViewModel.IsShowingRecipe))
        {
            RecipeScroll.Offset = default;
        }

        if (e.PropertyName == nameof(AddItemViewModel.List))
        {
            Watch(_form?.List);
        }

        if (e.PropertyName is nameof(AddItemViewModel.Focus) or nameof(AddItemViewModel.IsBrowsing) or nameof(AddItemViewModel.IsSearchingPackages)
            or nameof(AddItemViewModel.IsPickingStage) or nameof(AddItemViewModel.IsShowingRecipe) or nameof(AddItemViewModel.List))
        {
            Light();
            Dispatcher.UIThread.Post(MoveFocus, DispatcherPriority.Loaded);
        }
    }

    private void Light()
    {
        var at = _form!.Focus;
        KindLabel.Classes.Set("editing", at == AddItemField.Kind);
        Mark(IdLabel, IdFrame, at == AddItemField.Id);
        Mark(NoteLabel, NoteFrame, at == AddItemField.Note);
        Mark(CheckLabel, CheckFrame, at == AddItemField.Check);
        Mark(SetLabel, SetFrame, at == AddItemField.Set);
        Mark(StageLabel, StageFrame, at == AddItemField.Stage);
        Mark(LaunchLabel, LaunchFrame, at == AddItemField.Launch);
        RuntimeLabel.Classes.Set("editing", at == AddItemField.Runtime);
        InstallerLabel.Classes.Set("editing", at == AddItemField.Installer);
        FnmDefaultLabel.Classes.Set("editing", at == AddItemField.FnmDefault);
        Mark(VersionLabel, VersionFrame, at == AddItemField.Version);
        Mark(PackageLabel, PackageFrame, at == AddItemField.Package);
        DestinationLabel.Classes.Set("editing", at == AddItemField.Destination);
        PairLabel.Classes.Set("editing", at == AddItemField.Pair);
        RecipeLabel.Classes.Set("editing", at == AddItemField.Recipe);
        Mark(LibraryLabel, LibraryFrame, at == AddItemField.Library);
        FolderLabel.Classes.Set("editing", at == AddItemField.Folder);
        Mark(FolderPathLabel, FolderPathFrame, at == AddItemField.FolderPath);
        Mark(FontPathLabel, FontPathFrame, at == AddItemField.FontPath);
        OsLabel.Classes.Set("editing", at == AddItemField.Os);
        Mark(LinkLabel, LinkFrame, at == AddItemField.Link);
        NoneHereLabel.Classes.Set("editing", at == AddItemField.NoneHere);
    }

    private static void Mark(TextBlock label, Border frame, bool on)
    {
        label.Classes.Set("editing", on);
        frame.Classes.Set("editing", on);
    }

    private void MoveFocus()
    {
        if (_form is { ShowsWindowsLibrary: true })
        {
            WindowsLibrary.FocusPicker();
            return;
        }

        var box = _form?.List is { } list ? list.IsEditing ? ListTextBox : list.IsRenaming ? RenameBox : null
            : _form is { IsBrowsing: true } ? QueryBox : _form is { IsSearchingPackages: true } ? PackageQueryBox
            : _form is { IsPickingStage: true } or { IsShowingRecipe: true } ? null : _form?.Focus switch
        {
            AddItemField.Id => IdBox,
            AddItemField.Note => NoteBox,
            AddItemField.Check => CheckBox,
            AddItemField.Set => SetBox,
            AddItemField.Stage => StageBox,
            AddItemField.Launch => LaunchBox,
            AddItemField.Version => VersionBox,
            AddItemField.FolderPath => FolderPathBox,
            AddItemField.FontPath => FontPathBox,
            AddItemField.Link => LinkBox,
            _ => null,
        };
        if (box is not null)
        {
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
        }
        else
        {
            Focus();   // off the text box, so its caret goes too
        }
    }
}
