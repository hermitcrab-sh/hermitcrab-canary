using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views;
using HermitCrab.Tui.Views.Settings;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Settings (<c>,</c>, design S1) on Consolonia's controls: the Sections and the form are <see cref="ListBox"/>es,
/// the toggles <see cref="CheckBox"/>es and the Spec repo a <see cref="TextBox"/>. Behaviour (keys and clicks reach
/// the controls, changes reach <c>preferences.json</c>) and the design (layout at 156 and 80 columns, the colours
/// that mean something).
/// </summary>
[TestClass]
public sealed class SettingsViewTests
{
    private static readonly IReadOnlyList<BackendStatus> Found =
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, null, "not on PATH"),
        new("winget", false, null, "not used on macOS"),
    ];

    /// <summary>The six-item machine with Settings on it, editing preferences a real service saves in a folder of
    /// its own. Its probe answers when the test completes it.</summary>
    private sealed record Rig(ShellViewModel Shell, PreferencesService<HermitCrabPreferences> Service,
        TaskCompletionSource<IReadOnlyList<BackendStatus>> Probe) : IDisposable
    {
        public HermitCrabPreferences Prefs => Service.Current;

        public string File => Service.PreferencesPath;

        public void Dispose()
        {
            var dir = Path.GetDirectoryName(File)!;
            Service.Dispose();
            Directory.Delete(dir, recursive: true);
        }
    }

    private static async Task<Rig> Build(Action<HermitCrabPreferences>? prefs = null)
    {
        var rig = StatusRig.Build();
        rig.Transport.Expect(c => c.Arguments.Contains("diff"), Results.Ok(""));
        await rig.Status.CheckAsync();
        var service = new PreferencesService<HermitCrabPreferences>(
            Path.Combine(Path.GetTempPath(), $"hermitcrab-settings-{Guid.NewGuid():N}"), HermitCrabPreferences.JsonResolver);
        service.Initialize();
        prefs?.Invoke(service.Current);
        var probe = new TaskCompletionSource<IReadOnlyList<BackendStatus>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shell = new ShellViewModel(rig.Status, () => { })
        {
            Settings = new SettingsViewModel(service.Current, service.PreferencesPath, rig.Status, _ => probe.Task),
        };
        return new Rig(shell, service, probe);
    }

    private static async Task<XamlHost.OpenWindow> OpenSettings(Rig rig, bool probed = true, ushort columns = XamlHost.Columns,
        ushort rows = XamlHost.Rows)
    {
        var window = await XamlHost.Open(rig.Shell, columns, rows);
        try
        {
            await window.WaitFor(s => s.Width == columns && s.Find("ghostty") is not null, "the status screen");
            await XamlHost.Ui(() => window.Console.Type(','));
            await window.WaitFor(_ => rig.Shell.View == ShellView.Settings, "`,` to open Settings");
            if (probed)
            {
                rig.Probe.SetResult(Found);
                await window.WaitFor("NAME");
            }

            return window;
        }
        catch
        {
            await window.DisposeAsync();   // or the next test waits on this window for ever
            throw;
        }
    }

    [TestMethod]
    public async Task While_the_backends_are_probed_the_form_says_so_and_keeps_the_selection_after()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig, probed: false);

        var screen = await window.WaitFor("Looking for chezmoi, brew, winget and mise…");
        screen.Find("NAME").Should().BeNull();
        screen.Find("[x] Run all checks on launch").Should().NotBeNull("the general settings are there already");

        rig.Probe.SetResult(Found);
        screen = await window.WaitFor("[x]chezmoi");
        screen.Find("Looking for").Should().BeNull();
        rig.Shell.Settings!.Selected.Label.Should().Be("Group status by", "the backends were inserted above it");
        (await XamlHost.Ui(() => FormList(window).SelectedItem)).Should().BeSameAs(rig.Shell.Settings.Selected);
        await window.WaitFor(_ => XamlHost.Ui(() => FocusedRow(window)).Result == rig.Shell.Settings.Selected, "focus on the selected row");
    }

    [TestMethod]
    public async Task The_wide_screen_has_sections_the_backends_table_checkboxes_the_field_and_help()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        var screen = await window.Settled();
        var colors = await Colors();

        // Consolonia's controls, bound to the view model.
        await XamlHost.Ui(() =>
        {
            var view = View(window);
            view.GetVisualDescendants().OfType<CheckBox>().Count(c => c.IsEffectivelyVisible).Should().Be(8, "three backends and five toggles");
            view.GetVisualDescendants().OfType<RadioButton>().Count(c => c.IsEffectivelyVisible).Should().Be(4, "state, kind, backend and stage");
            view.GetVisualDescendants().OfType<TextBox>().Count(t => t.IsEffectivelyVisible).Should().Be(2, "the spec repo, and Enable profiles: the rig's repo has none");
            FormList(window).ItemCount.Should().Be(11, "three backends, the radios, five toggles and the two fields");
        });

        // Three columns: Sections, the form (focused), help.
        // The path in this platform's form (a temp folder: /var/… here, C:\… on Windows), cut to the room the form
        // leaves.
        var sections = Row(screen, "┌─ Sections");
        sections.Should().Contain("┌─ General ─").And.MatchRegex(@" writes \S+… ─┐ ┌─");
        var shown = System.Text.RegularExpressions.Regex.Match(sections, @" writes (\S+)… ─┐").Groups[1].Value;
        Words.Home(rig.File).Should().StartWith(shown, "the start of the preferences file's path");
        At(screen, "┌─ Sections").X.Should().Be(0);
        At(screen, "┌─ Group status by").X.Should().Be(156 - ScreenLayout.RightWidthFor(156), "the help pane, titled with the row");
        var formFrame = At(screen, "┌─ General");
        screen.Fg(formFrame.X, formFrame.Y).Should().Be(colors[Tokens.Accent], "the form has focus");
        var section = At(screen, "› General");
        screen.Fg(section.X, section.Y).Should().Be(colors[Tokens.Accent200]);
        screen.Bg(section.X, section.Y).Should().Be(colors[Tokens.Accent900]);
        screen.Find("  Backends").Should().NotBeNull();

        // The table: enabled, NAME, VERSION, PATH; a path that wasn't found is rose, one not used here dim.
        Row(screen, "NAME").Should().MatchRegex(@"NAME +VERSION +PATH");
        Row(screen, "chezmoi    2.73.3").Should().MatchRegex(@"\[x\]chezmoi +2\.73\.3 +/opt/homebrew/bin/chezmoi");
        At(screen, "NAME").X.Should().Be(At(screen, "chezmoi").X, "the header sits over its column");
        var (fx, fy) = At(screen, "[x]chezmoi");
        screen.Fg(fx, fy).Should().Be(colors[Tokens.OkFg], "on is green");
        var (nx, ny) = At(screen, "not on PATH");
        screen.Fg(nx, ny).Should().Be(colors[Tokens.MissingFg], "not found is rose");
        Row(screen, "[x]brew").Should().Contain("—", "no version");
        var (ux, uy) = At(screen, "[x]winget");
        screen.Fg(ux, uy).Should().Be(colors[Tokens.Neutral600], "a backend not used here can't be turned off, and is dim");

        // The radios under their label: the one chosen accent-200, the others neutral-500.
        var chosen = At(screen, "(•) state");
        chosen.Y.Should().Be(uy + 3, "a blank line and the label above them");
        screen.Fg(chosen.X, chosen.Y).Should().Be(colors[Tokens.Accent200]);
        var other = At(screen, "( ) kind");
        other.Y.Should().Be(chosen.Y);
        screen.Fg(other.X, other.Y).Should().Be(colors[Tokens.Neutral500]);

        // A blank line between the backends and the general settings; the checkboxes [x] green.
        var check = At(screen, "[x] Run all checks on launch");
        check.Y.Should().Be(chosen.Y + 2);
        check.X.Should().Be(fx - 1, "the box where the table's mark column starts, after the row's padding");
        screen.Fg(check.X, check.Y).Should().Be(colors[Tokens.OkFg]);
        screen.Fg(check.X + 4, check.Y).Should().Be(colors[Tokens.Neutral200]);
        screen.Bg(chosen.X, chosen.Y).Should().Be(colors[Tokens.Accent900], "the selected row's band");
        var off = At(screen, "[ ] Show ok items expanded");
        screen.Fg(off.X, off.Y).Should().Be(colors[Tokens.Neutral500], "an empty box is neutral-500");
        screen.Fg(off.X + 4, off.Y).Should().Be(colors[Tokens.Neutral200]);

        // The field: a blank line after the last toggle, its label, and a frame with the placeholder.
        var last = At(screen, "[x] Download library updates");
        last.Y.Should().Be(off.Y + 1);
        var label = Label(screen);
        label.Y.Should().Be(last.Y + 2);
        screen.Fg(label.X, label.Y).Should().Be(colors[Tokens.Neutral500]);
        screen.Row(label.Y + 1).Substring(label.X).Should().StartWith("┌─");
        var placeholder = At(screen, "where `chezmoi source-path` says");
        placeholder.Should().Be((label.X + 2, label.Y + 2));
        screen.Fg(placeholder.X, placeholder.Y).Should().Be(colors[Tokens.Neutral600]);
        screen.Fg(label.X, label.Y + 1).Should().Be(colors[Tokens.Neutral800], "the frame of a field that isn't selected");
        screen.Row(label.Y + 1).IndexOf('┐', label.X).Should().Be(label.X + 69, $"the frame is 70 columns at most:\n{screen.Row(label.Y + 1)}\n{screen.Row(label.Y + 2)}\n{screen.Row(label.Y + 3)}");

        // The help, wrapped in its pane; the status bar.
        screen.Find("How the Items pane groups the list.").Should().NotBeNull();
        screen.Row(41).Should().StartWith(" SETTINGS   saved as you go");
        screen.Row(41).TrimEnd().Should().EndWith("j/k move · ␣ toggle · ↵ edit · [ ] views · esc back");
    }

    [TestMethod]
    public async Task Moving_onto_a_backend_shows_its_version_and_path_in_the_help()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        var colors = await Colors();

        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Type('k');
        });
        await window.WaitFor(_ => rig.Shell.Settings!.SelectedIndex == 0, "k to the first backend");
        var screen = await window.WaitFor("┌─ chezmoi ─");
        screen.Find("┌─ Backends ─").Should().NotBeNull("the form is titled with the section");
        At(screen, "› Backends").Should().NotBeNull();
        screen.Find("version  2.73.3").Should().NotBeNull();
        screen.Find("path     /opt/homebrew/bin/chezmoi").Should().NotBeNull();
        var name = At(screen, "chezmoi    2.73.3");
        screen.Bg(name.X, name.Y).Should().Be(colors[Tokens.Accent900]);
        screen.Fg(name.X, name.Y).Should().Be(colors[Tokens.Accent100]);

        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Shell.Settings!.SelectedIndex == 1, "j to brew");
        screen = await window.WaitFor("┌─ brew ─");
        screen.Find("brew wasn't found").Should().NotBeNull();
        screen.Find("version  ").Should().BeNull("a backend that wasn't found has no version to show");
    }

    [TestMethod]
    public async Task Space_toggles_a_setting_and_the_file_is_saved()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        var colors = await Colors();

        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Press(Key.Space, ' ');
        });
        var screen = await window.WaitFor("[ ] Run all checks on launch");
        rig.Prefs.Status.CheckOnLaunch.Should().BeFalse();
        var box = At(screen, "[ ] Run all checks on launch");
        screen.Fg(box.X, box.Y).Should().Be(colors[Tokens.Neutral500]);
        await Saved(rig, "\"checkOnLaunch\": false");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
            window.Console.Type('j');
            window.Console.Press(Key.Space, ' ');
        });
        await window.WaitFor("[x] Show ok items expanded");
        rig.Prefs.Status.ShowOkExpanded.Should().BeTrue();
        rig.Shell.Status.Groups.Single(g => g.Group == HermitCrab.Ui.Status.DisplayGroup.Ok).IsExpanded.Should().BeTrue("applied at once");
        await Saved(rig, "\"showOkExpanded\": true");
    }

    [TestMethod]
    public async Task Clicking_a_checkbox_toggles_it_and_clicking_a_section_moves_there()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        var screen = await window.Settled();

        var box = At(screen, "[x] Confirm before Fix all");
        await XamlHost.Ui(() => window.Console.Click(box.X + 1, box.Y));
        await window.WaitFor("[ ] Confirm before Fix all");
        rig.Prefs.Status.ConfirmFixAll.Should().BeFalse();
        rig.Shell.Status.Options.ConfirmFixAll.Should().BeFalse("Fix all stops asking straight away");
        await Saved(rig, "\"confirmFixAll\": false");

        var backends = At(screen, "  Backends");
        await XamlHost.Ui(() => window.Console.Click(backends.X + 3, backends.Y));
        await window.WaitFor(_ => rig.Shell.Settings!.SelectedIndex == 0, "the click to select the first backend");
        await window.WaitFor("┌─ Backends ─");
        await window.WaitFor(_ => XamlHost.Ui(() => FocusedRow(window)).Result?.Label == "chezmoi", "the keys back on the form");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Label == "brew", "j moves on in the form");
    }

    [TestMethod]
    public async Task Enter_edits_the_spec_repo_in_its_text_box_and_enter_again_keeps_it()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        var colors = await Colors();
        await MoveToSpecRepo(window, rig);
        var screen = await window.Settled();
        var label = Label(screen);
        screen.Fg(label.X, label.Y + 1).Should().Be(colors[Tokens.Accent], "the selected field's frame");
        screen.Bg(label.X, label.Y).Should().NotBe(colors[Tokens.Accent900], "the field's row isn't banded");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "", "↵ to start editing");
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox).Result, "the text box to take focus");

        await XamlHost.Ui(() =>
        {
            foreach (var c in "~/dotfilesx")
            {
                window.Console.Type(c);
            }

            window.Console.Press(Key.Back, '\b');
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/dotfiles", "typing and a backspace");
        (await XamlHost.Ui(() => ((TextBox)Focused(window)!).Text)).Should().Be("~/dotfiles", "typed into the text box itself");
        screen = await window.WaitFor("~/dotfiles");
        rig.Shell.View.Should().Be(ShellView.Settings, "j, k and the rest typed into the field don't act");

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => rig.Shell.Settings!.Editing is null, "↵ to keep it");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dotfiles");
        screen = await window.WaitFor("Saved. The spec repo takes effect the next time HermitCrab starts.");
        screen.Find("~/dotfiles").Should().NotBeNull("the field shows the saved value");
        await Saved(rig, "\"specRepo\": \"~/dotfiles\"");
        await window.WaitFor(_ => XamlHost.Ui(() => FocusedRow(window)).Result?.IsText == true, "focus back on the row");
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Label == "Download library updates", "k moves again");
    }

    [TestMethod]
    public async Task Esc_throws_an_edit_away()
    {
        using var rig = await Build(p => p.Status.SpecRepo = "~/dotfiles");
        await using var window = await OpenSettings(rig);
        await MoveToSpecRepo(window, rig);
        await window.WaitFor("~/dotfiles");

        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.Enter, '\r');
            window.Console.Type('x');
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/dotfilesx", "editing at the end of the saved value");
        await window.WaitFor("~/dotfilesx");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        // Escape is held back by LeakedEscapeFilter until the next tick, as in a terminal.
        await window.WaitFor(_ => rig.Shell.Settings!.Editing is null, "esc to throw the edit away");
        var screen = await window.WaitFor(s => s.Find("~/dotfilesx") is null && s.Find("~/dotfiles") is not null, "the saved value back");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dotfiles");
        rig.Shell.View.Should().Be(ShellView.Settings, "esc ends the edit, not the screen");
        screen.Should().NotBeNull();
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is not TextBox).Result, "the text box to give up focus");
    }

    /// <summary>A click on another row while the Spec repo is being edited (cubic's review of #8: the list moved, the
    /// view model didn't, and focus left the text box with the edit still open, so typing went nowhere). The edit is
    /// kept, as ↵ keeps it, and the list, the view model and keyboard focus all move to the clicked row; typing then
    /// goes to the form, not the field.</summary>
    [TestMethod]
    public async Task Clicking_another_row_while_editing_keeps_the_edit_and_moves_there()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        await MoveToSpecRepo(window, rig);
        var screen = await window.Settled();

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox).Result, "the text box to take focus");
        await XamlHost.Ui(() =>
        {
            foreach (var c in "~/dots")
            {
                window.Console.Type(c);
            }
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/dots", "the edit typed");

        // A row that is only a row (a check box would take the click itself and toggle).
        var other = At(screen, "brew       —");
        await XamlHost.Ui(() => window.Console.Click(other.X, other.Y));
        var settings = rig.Shell.Settings!;
        await window.WaitFor(_ => settings.Selected.Label == "brew", "the click to select the row");
        settings.Editing.Should().BeNull("the edit ended with the move");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dots", "and was kept, as ↵ keeps it");
        await Saved(rig, "\"specRepo\": \"~/dots\"");
        (await XamlHost.Ui(() => FormList(window).SelectedItem)).Should().BeSameAs(settings.Selected, "the list and the view model agree");
        await window.WaitFor(_ => XamlHost.Ui(() => FocusedRow(window)).Result == settings.Selected, "focus on the clicked row");

        // Keys now go to the form: j moves on from the clicked row, and nothing reaches the field.
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => settings.Selected.Label == "winget", "j to move on in the form");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dots");
        settings.Editing.Should().BeNull();
    }

    /// <summary>A click on another row's check box while the Spec repo is being edited: the box takes the click (it
    /// toggles), so the list never selected its row, and the edit stayed open. Now the one click does what a click on
    /// the row does (the edit kept, the selection, the list and focus on that row) and toggles the box too.</summary>
    [TestMethod]
    public async Task Clicking_a_check_box_while_editing_keeps_the_edit_selects_its_row_and_toggles_it()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        await MoveToSpecRepo(window, rig);
        var screen = await window.Settled();
        rig.Prefs.Status.ShowOkExpanded.Should().BeFalse();

        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => XamlHost.Ui(() => Focused(window) is TextBox).Result, "the text box to take focus");
        await XamlHost.Ui(() =>
        {
            foreach (var c in "~/dots")
            {
                window.Console.Type(c);
            }
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/dots", "the edit typed");

        var box = At(screen, "[ ] Show ok items expanded");
        await XamlHost.Ui(() => window.Console.Click(box.X + 1, box.Y));
        var settings = rig.Shell.Settings!;
        await window.WaitFor(_ => settings.Selected.Label == "Show ok items expanded", "the click to select the box's row");
        await window.WaitFor("[x] Show ok items expanded");
        rig.Prefs.Status.ShowOkExpanded.Should().BeTrue("the box toggled on the same click");
        settings.Editing.Should().BeNull("the edit ended with the move");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dots", "and was kept, as ↵ keeps it");
        (await XamlHost.Ui(() => FormList(window).SelectedItem)).Should().BeSameAs(settings.Selected, "the list and the view model agree");
        await window.WaitFor(_ => XamlHost.Ui(() => FocusedRow(window)).Result == settings.Selected, "focus on the box's row");

        // Keys go to the form now: k moves up from the box's row, and nothing reaches the field.
        await XamlHost.Ui(() => window.Console.Type('k'));
        await window.WaitFor(_ => settings.Selected.Label == "Commit manual ticks to fleet/<host>.yaml", "k to move in the form");
        rig.Prefs.Status.SpecRepo.Should().Be("~/dots");
    }

    /// <summary>Under 120 columns, as the design lays it out: no Sections pane, the form across the screen, and
    /// the help under it (at most 7 rows). The same controls, and the same keys.</summary>
    [TestMethod]
    public async Task Narrow_settings_has_the_form_across_and_the_help_under_it()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig, columns: 80, rows: 24);
        var screen = await window.Settled();

        screen.Find("Sections").Should().BeNull();
        At(screen, "┌─ General ─").X.Should().Be(0);
        Row(screen, "┌─ General ─").TrimEnd().Should().EndWith("┐").And.HaveLength(80);
        Row(screen, "chezmoi    2.73.3").Should().MatchRegex(@"\[x\]chezmoi +2\.73\.3 +/opt/homebrew/bin/chezmoi");
        var help = At(screen, "┌─ Group status by");
        help.X.Should().Be(0);
        // Body rows 2–21 (the tab bar and a blank row above, the command row and status bar below): 20 rows, so
        // the help is 6 rows at the bottom of it.
        help.Y.Should().Be(22 - 6);
        screen.Row(21).Should().StartWith("└");
        // esc back stays at 80 columns; [ ] views is the first hint to go when the bar is short.
        screen.Row(23).TrimEnd().Should().EndWith("j/k move · ␣ toggle · ↵ edit · esc back").And.NotContain("[ ]");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('j');
            window.Console.Type('j');
        });
        await window.WaitFor("┌─ Confirm before Fix all");
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("[ ] Confirm before Fix all");
        rig.Prefs.Status.ConfirmFixAll.Should().BeFalse();

        // Wide again: the Sections pane comes back.
        await window.Resize(156, 42);
        await window.WaitFor("› General");
    }

    [TestMethod]
    public async Task Space_turns_a_backend_off_its_items_say_so_and_the_file_is_saved()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Type('k');
            window.Console.Press(Key.Space, ' ');
        });

        await window.WaitFor("[ ]brew");
        await XamlHost.Ui(() => rig.Shell.Settings!.BackendsApplied);
        var ghostty = rig.Shell.Status.Items.Single(i => i.Id == "ghostty");
        ghostty.Summary.Should().Be("brew is turned off in Settings › Backends.");
        await Saved(rig, "\"brew\"");
    }

    [TestMethod]
    public async Task A_backend_this_OS_doesnt_use_doesnt_toggle_by_key_or_click()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        var screen = await window.Settled();
        var box = At(screen, "[x]winget");

        await XamlHost.Ui(() =>
        {
            window.Console.Type('k');
            window.Console.Press(Key.Space, ' ');
            window.Console.Click(box.X + 1, box.Y);
        });

        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Label == "winget", "k to winget");
        (await window.Settled()).Find("[x]winget").Should().NotBeNull();
        rig.Prefs.Status.DisabledBackends.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Space_moves_the_radio_and_the_list_regroups()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);

        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));

        var screen = await window.WaitFor("(•) kind");
        screen.Find("( ) state").Should().NotBeNull("one radio at a time");
        rig.Prefs.Status.GroupBy.Should().Be(HermitCrab.Ui.Status.GroupBy.Kind);
        await Saved(rig, "\"groupBy\": \"kind\"");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        screen = await window.WaitFor("Dotfiles (1)");
        screen.Find("[1] States").Should().NotBeNull("the States pane is about state whatever the list groups by");
    }

    [TestMethod]
    public async Task Clicking_a_radio_chooses_it_and_selects_its_row()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Label == "Run all checks on launch", "j off the radios");
        var screen = await window.Settled();
        var radio = At(screen, "( ) backend");

        await XamlHost.Ui(() => window.Console.Click(radio.X + 1, radio.Y));

        await window.WaitFor("(•) backend");
        rig.Prefs.Status.GroupBy.Should().Be(HermitCrab.Ui.Status.GroupBy.Backend);
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Label == "Group status by", "the click to select the radios' row");
    }

    /// <summary>Found on a real run: a pasted URL never reached the field, and the push said none had been typed.</summary>
    [TestMethod]
    public async Task A_paste_goes_into_the_field_being_edited_and_nowhere_when_none_is()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);

        await XamlHost.Ui(() => window.Console.Paste("ignored"));
        await MoveToSpecRepo(window, rig);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor(_ => XamlHost.Ui(() => TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox).Result, "focus in the field");

        await XamlHost.Ui(() => window.Console.Paste("~/pasted/dotfiles"));
        await window.WaitFor(_ => rig.Shell.Settings!.Editing == "~/pasted/dotfiles", "the paste in the field");
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));

        await window.WaitFor(_ => rig.Prefs.Status.SpecRepo == "~/pasted/dotfiles", "the paste kept");
    }

    /// <summary>The overlays open over Settings, and the keys come back to the form when they close.</summary>
    [TestMethod]
    public async Task The_palette_opens_over_settings_and_the_form_has_the_keys_after()
    {
        using var rig = await Build();
        await using var window = await OpenSettings(rig);

        await XamlHost.Ui(() => window.Console.Press(Key.P, '\0', RawInputModifiers.Control));
        await window.WaitFor(_ => rig.Shell.Overlay == Overlay.Palette, "^p over Settings");
        await window.WaitFor("› General");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));
        await window.WaitFor(_ => rig.Shell.Overlay == Overlay.None, "esc to close the palette");
        rig.Shell.View.Should().Be(ShellView.Settings);
        await window.WaitFor(_ => XamlHost.Ui(() => FocusedRow(window)).Result is not null, "focus back on the form");
        await XamlHost.Ui(() => window.Console.Type('j'));
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Label == "Run all checks on launch", "j moves the form");
    }

    private static async Task MoveToSpecRepo(XamlHost.OpenWindow window, Rig rig)
    {
        await XamlHost.Ui(() =>
        {
            for (var i = 0; i < 6; i++)
            {
                window.Console.Type('j');
            }
        });
        await window.WaitFor(_ => rig.Shell.Settings!.Selected.Kind == SettingKind.Text, "j to the Spec repo field");
        await window.WaitFor("┌─ Spec repo ─");
    }

    /// <summary>Wait (up to 5 s) for the preferences service's debounced write to put <paramref name="json"/> in the
    /// file.</summary>
    private static async Task Saved(Rig rig, string json)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        string? text = null;
        while (DateTime.UtcNow < deadline)
        {
            text = System.IO.File.Exists(rig.File) ? await System.IO.File.ReadAllTextAsync(rig.File) : null;
            if (text?.Contains(json, StringComparison.Ordinal) == true)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new AssertFailedException($"Waited 5 s for {json} in {rig.File}; it held:\n{text ?? "(no file)"}");
    }

    /// <summary>Where the form's <c>Spec repo</c> label is (not the help pane's title).</summary>
    private static (int X, int Y) Label(Screen screen)
    {
        var (x, y) = At(screen, "│ Spec repo");
        return (x + 2, y);
    }

    private static SettingsView View(XamlHost.OpenWindow window) =>
        window.Window.GetVisualDescendants().OfType<SettingsView>().Single();

    private static ListBox FormList(XamlHost.OpenWindow window) => View(window).FindControl<ListBox>("Rows")!;

    private static Control? Focused(XamlHost.OpenWindow window) => window.Window.FocusManager?.GetFocusedElement() as Control;

    /// <summary>The form row holding keyboard focus, or null. Call on the UI thread.</summary>
    private static SettingRow? FocusedRow(XamlHost.OpenWindow window) =>
        Focused(window) is { } focused && (focused as ListBoxItem ?? focused.FindAncestorOfType<ListBoxItem>()) is { } item
            && item.FindAncestorOfType<ListBox>() == FormList(window)
            ? item.DataContext as SettingRow
            : null;
}
