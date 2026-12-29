using System.Text.Json;
using Avalonia.Media;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;
using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Colours only through theme tokens (John's rule, 2026-10-29): every token the views name is in the preset, and
/// every colour the window draws, Consolonia's own controls included, is one of the preset's.
/// </summary>
[TestClass]
public sealed class ThemeTokenTests
{
    [TestMethod]
    public void Every_token_the_views_name_is_in_the_theme_preset()
    {
        Tokens.All.Should().NotBeEmpty();
        PresetTokens().Should().Contain(Tokens.All, "a token missing from the theme throws when a view asks for it");
    }

    [TestMethod]
    public async Task Every_cell_on_every_screen_is_a_theme_colour()
    {
        var (shell, rig) = await Build();
        shell.Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", rig.Status,
            _ => Task.FromResult<IReadOnlyList<BackendStatus>>(
                [new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"), new("winget", false, null, "not used on macOS")]));
        var palette = await XamlHost.Ui(() => PresetTokens().Select(t => ((ISolidColorBrush)Theme.Brush(t)).Color).ToHashSet());
        var screens = new List<(string When, Screen Screen)>();

        // Before there's a shell: loading (the spinner and the progress bar), the load error and the welcome, each
        // with its buttons.
        var gated = new StartupViewTests.GatedTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", StartupViewTests.GoodSpec));
        await using (var loading = await XamlHost.Open(() => new ShellWindow(gated, "/repo", StartupViewTests.Prefs())))
        {
            screens.Add(("loading", await loading.WaitFor("Loading /repo…")));
        }

        var bad = new FakeTransport().WithFile("/repo/hermitcrab.yaml", StartupViewTests.BadSpec);
        await using (var failed = await XamlHost.Open(() => new ShellWindow(bad, "/repo", StartupViewTests.Prefs())))
        {
            screens.Add(("the load error", await failed.WaitFor("q quit")));
        }

        await using (var welcome = await XamlHost.Open(() => new ShellWindow(new FakeTransport(), "/empty", StartupViewTests.Prefs())))
        {
            screens.Add(("the welcome", await welcome.WaitFor(s => s.Find("Welcome to HermitCrab") is not null && s.Find("q quit") is not null, "the welcome")));
        }

        await using var window = await XamlHost.Open(shell);
        screens.Add(("wide", await window.WaitFor("checked 0s ago")));

        async Task Key(char c, string when, string shows)
        {
            await XamlHost.Ui(() => window.Console.Type(c));
            screens.Add((when, await window.WaitFor(shows)));
        }

        await Key('?', "the help", "any key closes");
        await Key('x', "the help closed", "checked 0s ago");
        await Key('v', "the board", "6 items · 1 ok");
        await Key('L', "the Log", "Log · ");
        await Key('L', "the Log closed", "checked 0s ago");
        await Key('v', "the board closed", "list board v");
        await Key(',', "Settings", "[x] Run all checks on launch");
        await XamlHost.Ui(() => window.Console.Press(Avalonia.Input.Key.Escape, '\u001b'));
        await window.WaitFor(_ => shell.View == ShellView.Status, "esc to leave Settings");
        // A resize's first frame can come before layout; wait for the screen drawn at the new size.
        await window.Resize(80, 24);
        screens.Add(("narrow", await window.WaitFor(s => s.Width == 80 && s.Find("? keys") is not null, "the narrow screen")));
        await window.Resize(50, 20);
        screens.Add(("compact", await window.WaitFor(s => s.Width == 50 && s.Find("? keys") is not null, "the compact screen")));

        foreach (var (when, screen) in screens)
        {
            var strays = new HashSet<string>();
            for (var y = 0; y < screen.Height; y++)
            {
                for (var x = 0; x < screen.Width; x++)
                {
                    // A blank cell's foreground draws nothing; its background always does.
                    var ch = screen.Row(y)[x];
                    if (ch != ' ' && !palette.Contains(screen.Fg(x, y)))
                    {
                        strays.Add($"fg {screen.Fg(x, y)} at ({x}, {y}) `{ch}`");
                    }

                    if (!palette.Contains(screen.Bg(x, y)))
                    {
                        strays.Add($"bg {screen.Bg(x, y)} at ({x}, {y}) `{ch}`");
                    }
                }
            }

            strays.Should().BeEmpty($"{when} draws only the preset's colours:\n{screen.Dump()}");
        }
    }

    private static HashSet<string> PresetTokens()
    {
        using var stream = typeof(Tokens).Assembly.GetManifestResourceStream("HermitCrab.Tui.Themes.hermitcrab-nocturne.json")
            ?? throw new InvalidOperationException("theme not embedded");
        using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        return [.. json.RootElement.GetProperty("tokens").EnumerateObject().Select(p => p.Name)];
    }
}
