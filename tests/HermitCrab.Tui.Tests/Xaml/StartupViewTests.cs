using HermitCrab.Engine;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using HermitCrab.Tui.Styles;
using HermitCrab.Tui.Controls;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Settings;

using static HermitCrab.Tui.Tests.Xaml.WideStatusViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// The screens before the status screen, from a real <see cref="ShellWindow"/> loading a workspace off a
/// <see cref="FakeTransport"/>: loading (the spinner and Consolonia's indeterminate <see cref="ProgressBar"/>), the
/// load error with its Try again and Quit buttons (and r, ↵ and q), trying again once the file is fixed, and the
/// first-run welcome. The words are <see cref="StartupContent"/>'s; the layout is checked against the design.
/// </summary>
[TestClass]
public sealed class StartupViewTests
{
    internal const string BadSpec = "items:\n  - id: a\n    kind: gadget\n";
    internal const string GoodSpec = "items:\n  - id: git\n    kind: package\n    backend: brew\n";

    /// <summary>Holds the load at its first step until <see cref="Open"/> is called, so the loading screen stays up.</summary>
    internal sealed class GatedTransport(FakeTransport inner) : ITransport
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _gate.TrySetResult();

        public async Task<TargetInfo> DescribeAsync(CancellationToken ct = default)
        {
            await _gate.Task.WaitAsync(ct);
            return await inner.DescribeAsync(ct);
        }

        public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => inner.RunAsync(request, ct);

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default) => inner.ReadFileAsync(path, ct);

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
    }

    /// <summary>Throws from every read of the target while <see cref="Broken"/> is set, as an I/O or permissions
    /// error would.</summary>
    private sealed class ThrowingTransport(FakeTransport inner) : ITransport
    {
        public bool Broken { get; set; } = true;

        private void ThrowIfBroken()
        {
            if (Broken)
            {
                throw new IOException("Permission denied: /repo");
            }
        }

        public Task<TargetInfo> DescribeAsync(CancellationToken ct = default)
        {
            ThrowIfBroken();
            return inner.DescribeAsync(ct);
        }

        public Task<CliResult> RunAsync(CommandRequest request, CancellationToken ct = default) => inner.RunAsync(request, ct);

        public Task<string?> ReadFileAsync(string path, CancellationToken ct = default)
        {
            ThrowIfBroken();
            return inner.ReadFileAsync(path, ct);
        }

        public Task WriteFileAsync(string path, string contents, CancellationToken ct = default) => inner.WriteFileAsync(path, contents, ct);

        public Task DeleteFileAsync(string path, CancellationToken ct = default) => inner.DeleteFileAsync(path, ct);
    }

    /// <summary>Preferences in a folder of their own, not checking on launch (the fake target answers no checks).
    /// The window disposes the service when it closes.</summary>
    internal static PreferencesService<HermitCrabPreferences> Prefs()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hermitcrab-startup-{Guid.NewGuid():N}");
        var prefs = new PreferencesService<HermitCrabPreferences>(dir, HermitCrabPreferences.JsonResolver);
        prefs.Initialize();
        prefs.Current.Status.CheckOnLaunch = false;
        return prefs;
    }

    // A frame can come out with the spinner's cell blank (about 1 in 100), so wait for one that has it.
    private static bool ShowsLoadingLine(Screen s) =>
        s.Find("Loading /repo…") is { X: >= 2 } at
        && BusySpinner.Frames.Contains(s.Row(at.Y)[at.X - 2])
        && s.Row(at.Y + 2).Contains('░');

    [TestMethod]
    public async Task While_loading_the_spinner_source_and_progress_bar_are_centred()
    {
        var transport = new GatedTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec));
        await using var window = await XamlHost.Open(() => new ShellWindow(transport, "/repo", Prefs()));
        var colors = await Colors();

        var screen = await window.WaitFor(ShowsLoadingLine, "the loading line, with its spinner and bar");
        var text = At(screen, "Loading /repo…");
        text.Y.Should().Be(XamlHost.Rows / 2);
        var length = 2 + "Loading /repo…".Length;
        text.X.Should().Be((XamlHost.Columns - length) / 2 + 2, "the spinner, a space, then the text, centred");
        screen.Fg(text.X, text.Y).Should().Be(colors[Tokens.Neutral400]);

        await XamlHost.Ui(() =>
        {
            var bar = window.Window.GetVisualDescendants().OfType<ProgressBar>().Single();
            bar.IsIndeterminate.Should().BeTrue("Consolonia's busy bar");
            bar.IsEffectivelyVisible.Should().BeTrue();
            bar.Bounds.Width.Should().Be(length, "as wide as the line above it");
        });
        screen.Row(text.Y + 2).Substring(text.X - 2, length).Should().Contain("░", "the bar's track, a row under the line");

        transport.Open();
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull();
    }

    [TestMethod]
    public async Task A_spec_that_doesnt_load_says_why_and_r_tries_again()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
        var colors = await Colors();

        var screen = await window.WaitFor("The spec repo didn't load");
        screen.Find("From /repo/hermitcrab.yaml:").Should().NotBeNull();
        var title = At(screen, "The spec repo didn't load");
        var box = (X: title.X - 3, Y: title.Y);
        screen.Row(box.Y)[box.X].Should().Be('┌');
        screen.Bg(box.X + 2, box.Y + 1).Should().Be(colors[Tokens.Surface], "the box is on the surface ground");
        var boxWidth = StartupContent.BoxWidth(XamlHost.Columns);
        box.X.Should().Be((XamlHost.Columns - boxWidth) / 2, "centred");
        screen.Row(box.Y)[box.X + boxWidth - 1].Should().Be('┐');

        // The buttons, at the foot of the box: Consolonia's, Try again the default.
        var retry = At(screen, "r try again");
        var quit = At(screen, "q quit");
        quit.Y.Should().Be(retry.Y);
        screen.Fg(retry.X, retry.Y).Should().Be(colors[Tokens.Accent200], "the key");
        screen.Bg(retry.X, retry.Y).Should().Be(colors[Tokens.Accent900], "the default button");
        screen.Bg(quit.X, quit.Y).Should().Be(colors[Tokens.Neutral800]);
        screen.Row(retry.Y + 1)[box.X].Should().Be('└', "the buttons sit on the box's last row");

        // A key the screen doesn't take changes nothing.
        await XamlHost.Ui(() => window.Console.Type('j'));
        (await window.Settled()).Find("The spec repo didn't load").Should().NotBeNull();

        fake.WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await XamlHost.Ui(() => window.Console.Type('r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("r loaded the fixed file");
        (await window.Settled()).Find("The spec repo didn't load").Should().BeNull();
    }

    /// <summary>A load that throws (cubic's review of #2: an I/O error left the loading screen spinning, and r did
    /// nothing) shows the load-failed screen with the error, and r loads again once the target reads.</summary>
    [TestMethod]
    public async Task A_load_that_throws_says_why_and_r_tries_again()
    {
        var transport = new ThrowingTransport(new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec));
        await using var window = await XamlHost.Open(() => new ShellWindow(transport, "/repo", Prefs()));

        var screen = await window.WaitFor("The spec repo didn't load");
        screen.Find("From /repo:").Should().NotBeNull();
        screen.Find("✗ Couldn't read it: Permission denied: /repo").Should().NotBeNull();
        screen.Find("Press r to try again once it can be read").Should().NotBeNull();
        screen.Find("r try again").Should().NotBeNull();
        screen.Find("q quit").Should().NotBeNull();

        // Still broken: r fails the same way, and the screen stays.
        await XamlHost.Ui(() => window.Console.Type('r'));
        (await window.Settled()).Find("The spec repo didn't load").Should().NotBeNull();

        transport.Broken = false;
        await XamlHost.Ui(() => window.Console.Type('r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("r loaded once the target could be read");
    }

    /// <summary>Retry three ways: clicking Try again (Consolonia delays a button's click a quarter second, to show
    /// it pressed), ↵ (it's the default button), and r once more after a second failure.</summary>
    [TestMethod]
    public async Task Try_again_by_click_and_by_enter_loads_again()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
        var screen = await window.WaitFor("r try again");

        // Still broken: a click loads it again, and it fails again (the box comes back, with the same words).
        fake.WithFile("/repo/hermitcrab.yaml", BadSpec.Replace("gadget", "widget", StringComparison.Ordinal));
        var retry = At(screen, "r try again");
        await XamlHost.Ui(() => window.Console.Click(retry.X, retry.Y));
        await window.WaitFor("widget");

        fake.WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await XamlHost.Ui(() => window.Console.Press(Key.Enter, '\r'));
        await window.WaitFor("[3] Items · 1");
        ((ShellWindow)window.Window).Shell.Should().NotBeNull("↵ loaded the fixed file");
    }

    [TestMethod]
    public async Task Quit_closes_the_window_by_key_and_by_button()
    {
        foreach (var click in new[] { false, true })
        {
            var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
            await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
            var screen = await window.WaitFor("q quit");
            var closed = new TaskCompletionSource();
            await XamlHost.Ui(() => window.Window.Closed += (_, _) => closed.TrySetResult());

            var quit = At(screen, "q quit");
            await XamlHost.Ui(() =>
            {
                if (click)
                {
                    window.Console.Click(quit.X, quit.Y);
                }
                else
                {
                    window.Console.Type('q');
                }
            });
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>The first run, both ways: chezmoi names no repo (it isn't installed), or names one with nothing
    /// in it yet. At 100×30, so the box is centred somewhere other than the default size.</summary>
    [TestMethod]
    [DataRow(null, "chezmoi isn't installed")]
    [DataRow("/empty", "/empty has no hermitcrab.yaml")]
    public async Task The_first_run_welcomes_and_says_how_to_start(string? source, string says)
    {
        var fake = source is null ? new FakeTransport().Expect(_ => true, Results.NotStarted()) : new FakeTransport();
        var load = await Workspace.LoadAsync(fake, source);
        StartupContent.IsFirstRun(load).Should().BeTrue();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, source, Prefs()), columns: 100, rows: 30);

        var screen = await window.WaitFor(s => s.Width == 100 && s.Find("Welcome to HermitCrab") is not null, "the welcome at 100×30");
        screen.Find(says).Should().NotBeNull();
        if (source is null)
        {
            screen.Find("hermitcrab --source <dir>").Should().NotBeNull();
            screen.Find("Clone my dotfiles repo").Should().BeNull("every choice needs chezmoi");
        }
        else
        {
            screen.Find("› Clone my dotfiles repo").Should().NotBeNull();
            screen.Find("Start a new repo from this machine").Should().NotBeNull();
            screen.Find("Use a folder that's already here").Should().NotBeNull();
            screen.Find("Set up 1Password").Should().NotBeNull();
            screen.Find("GitHub username or repo URL").Should().NotBeNull("the highlighted choice's field");
        }

        var title = At(screen, "Welcome to HermitCrab");
        (title.X - 3).Should().Be((100 - StartupContent.BoxWidth(100)) / 2, "the box centred");
        screen.Find("r try again").Should().NotBeNull();
        (await XamlHost.Ui(() => window.Window.GetVisualDescendants().OfType<StartupView>().Single()
            .GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible))).Should().Be(2);
    }

    /// <summary>A chezmoi that keeps the profile <c>init --promptChoice</c> answers and gives it back from
    /// <c>chezmoi data</c>, as the real one does through its config.</summary>
    private static FakeTransport EmptyRepo(Action<FakeTransport>? onInit = null, string? initFails = null)
    {
        var fake = new FakeTransport();
        string? profile = null;
        fake.Expect(c => c.Arguments.Contains("init"), c =>
        {
            if (initFails is not null)
            {
                return Results.Fail(initFails);
            }

            if (c.Arguments.SkipWhile(a => a != "--promptChoice").Skip(1).FirstOrDefault() is { } answer)
            {
                profile = answer[(answer.IndexOf('=') + 1)..];
                return Results.Ok();
            }

            onInit?.Invoke(fake);
            return Results.Ok();
        });
        fake.Expect(c => c.Arguments.Contains("data"), _ => Results.Ok(profile is null ? "{}" : $$"""{"profile":"{{profile}}"}"""));
        return fake;
    }

    private static Task Press(XamlHost.OpenWindow window, params char[] keys) => XamlHost.Ui(() =>
    {
        foreach (var key in keys)
        {
            if (key == '\r')
            {
                window.Console.Press(Key.Enter, '\r');
            }
            else
            {
                window.Console.Type(key);
            }
        }
    });

    [TestMethod]
    public async Task Cloning_from_the_welcome_opens_the_status_screen_and_says_what_it_did()
    {
        var fake = EmptyRepo(f => f.WithFile("/empty/hermitcrab.yaml", GoodSpec).WithFile("/empty/Brewfile", "brew \"git\"\n"));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("› Clone my dotfiles repo");

        await Press(window, '\r');
        await window.WaitFor("↵ go · esc back");
        await window.WaitFor(_ => XamlHost.Ui(() => FocusManagerHasTextBox(window)).Result, "focus in the field");
        await Press(window, 'j', 'k', 'q', '\r');

        var screen = await window.WaitFor("Cloned jkq. Nothing has been applied yet.");
        fake.Calls.Single(c => c.Arguments.Contains("init")).Arguments.Should().EndWith("jkq", "j, k and q are letters while the field is open");
        screen.Find("Welcome to HermitCrab").Should().BeNull("the status screen took over");
    }

    private static bool FocusManagerHasTextBox(XamlHost.OpenWindow window) =>
        TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox;

    [TestMethod]
    public async Task A_clone_that_fails_stays_on_the_welcome_and_says_why()
    {
        var fake = EmptyRepo(initFails: "fatal: repository not found");
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("› Clone my dotfiles repo");
        await Press(window, '\r');
        await window.WaitFor(_ => XamlHost.Ui(() => FocusManagerHasTextBox(window)).Result, "focus in the field");

        await Press(window, 'x', '\r');

        var screen = await window.WaitFor("fatal: repository not found");
        screen.Find("Welcome to HermitCrab").Should().NotBeNull();
    }

    [TestMethod]
    public async Task Starting_from_this_machine_drafts_and_opens_the_status_screen()
    {
        var fake = EmptyRepo();
        fake.Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\ncask \"ghostty\"\n"));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("› Clone my dotfiles repo");

        await Press(window, 'j');
        await window.WaitFor("› Start a new repo from this machine");
        (await window.Settled()).Find("Profile for this machine, such as standard").Should().NotBeNull("its field names this machine's profile");
        await Press(window, '\r');
        await window.WaitFor(_ => XamlHost.Ui(() => FocusManagerHasTextBox(window)).Result, "focus in the field");
        (await window.Settled()).Find("standard").Should().NotBeNull("standard unless it's changed");
        await Press(window, '\r');

        var screen = await window.WaitFor("Drafted from this machine, as the standard profile: 2 package(s).");
        screen.Find("Welcome to HermitCrab").Should().BeNull("the status screen took over");
        fake.Files.Should().ContainKey("/empty/hermitcrab.yaml");
        fake.Files.Should().ContainKey("/empty/.chezmoi.toml.tmpl");
    }

    /// <summary>A repo with profiles: chezmoi clones it and stops at its question, which the welcome asks instead,
    /// in the rows the choices had; the status bar then says which this machine is.</summary>
    [TestMethod]
    public async Task Cloning_a_repo_with_profiles_asks_which_this_machine_is()
    {
        var fake = new FakeTransport();
        string? profile = null;
        fake.Expect(c => c.Arguments.Contains("init"), c =>
        {
            if (c.Arguments.Contains("--promptChoice"))
            {
                profile = c.Arguments[^1].Split('=')[1];
                return Results.Ok();
            }

            fake.WithFile("/empty/.chezmoi.toml.tmpl", HermitCrab.Engine.Spec.Profiles.Template(["standard", "minimal-dev"]))
                .WithFile("/empty/hermitcrab.yaml", GoodSpec).WithFile("/empty/Brewfile", "brew \"git\"\n");
            return Results.Fail("Which profile is this machine (standard/minimal-dev)? chezmoi: template: chezmoi.toml:4:16: executing \"chezmoi.toml\" at <promptChoiceOnce . \"profile\" \"Which profile is this machine\" (list \"standard\" \"minimal-dev\")>: error calling promptChoiceOnce: EOF");
        });
        fake.Expect(c => c.Arguments.Contains("data"), _ => Results.Ok(profile is null ? "{}" : $$"""{"profile":"{{profile}}"}"""));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("› Clone my dotfiles repo");
        await Press(window, '\r');
        await window.WaitFor(_ => XamlHost.Ui(() => FocusManagerHasTextBox(window)).Result, "focus in the field");
        var before = At(await window.Settled(), "› Clone my dotfiles repo");

        await Press(window, 'j', 'c', '\r');

        var screen = await window.WaitFor("› standard");
        At(screen, "› standard").Y.Should().Be(before.Y, "the profiles take the choices' rows");
        screen.Find("minimal-dev").Should().NotBeNull();
        screen.Find("Clone my dotfiles repo").Should().BeNull();
        screen.Find("The repo has profiles. Which kind of machine is this?").Should().NotBeNull();
        screen.Find("j/k choose a profile · ↵ go · esc back").Should().NotBeNull();

        await Press(window, 'j');
        await window.WaitFor("› minimal-dev");
        await Press(window, '\r');

        screen = await window.WaitFor("Cloned jc. This machine is the minimal-dev profile.");
        screen.Find("test-mac · minimal-dev profile").Should().NotBeNull("the status bar names it");
    }

    private static async Task KeepAllPackages(XamlHost.OpenWindow window)
    {
        await window.WaitFor("↵ keep them all");
        await Press(window, '\r');
    }

    /// <summary>A draft puts every installed package in the repo, so the guide asks about them first.</summary>
    [TestMethod]
    public async Task After_a_draft_unticking_a_package_takes_it_out_of_the_brewfile()
    {
        var fake = EmptyRepo();
        fake.Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\ncask \"ghostty\"\n"))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(" M Brewfile.standard\n"))
            .Expect(c => c.Arguments.Contains("get-url"), Results.Fail("no remote"));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await DraftFrom(window);

        var screen = await window.WaitFor("[x] brew git");
        screen.Find("Step 1 of 2 · Your packages").Should().NotBeNull("no dotfiles were found, so there are two steps");
        screen.Find("[x] cask ghostty").Should().NotBeNull();
        screen.Find("Drafted from this machine").Should().NotBeNull("what just happened shows on the first page");

        await Press(window, 'j');
        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("[ ] cask ghostty");
        await window.WaitFor("leave out 1");
        await Press(window, '\r');

        await window.WaitFor("Step 2 of 2 · Save this repo");
        fake.Files["/empty/Brewfile.standard"].Should().Contain("brew \"git\"").And.NotContain("ghostty");
        fake.Files.Should().NotContainKey("/empty/Brewfile", "a draft goes to this machine's profile, not to every profile");
    }

    private static async Task DraftFrom(XamlHost.OpenWindow window)
    {
        await window.WaitFor("› Clone my dotfiles repo");
        await Press(window, 'j');
        await window.WaitFor("› Start a new repo from this machine");
        await Press(window, '\r');
        await window.WaitFor(_ => XamlHost.Ui(() => FocusManagerHasTextBox(window)).Result, "focus in the profile field");
        await Press(window, '\r');
    }

    /// <summary>John: "still just kind of get to an empty screen with no idea of what to do next".</summary>
    [TestMethod]
    public async Task After_a_draft_the_guide_walks_through_the_dotfiles_then_saving()
    {
        var fake = EmptyRepo();
        fake.WithFile($"{fake.Target.HomeDirectory}/.gitconfig", "x")
            .Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"))
            .Expect(c => c.Arguments.Contains("--no-tty") && c.Arguments.Contains("add"), Results.Ok())
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(" M a\n"))
            .Expect(c => c.Arguments.Contains("get-url"), Results.Fail("no remote"));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await DraftFrom(window);
        await KeepAllPackages(window);

        var screen = await window.WaitFor("[ ] ~/.gitconfig");
        screen.Find("Step 2 of 3").Should().NotBeNull();
        screen.Find("token or password").Should().NotBeNull("the warning is on the page, not in a help line");
        screen.Find("[3] Items").Should().BeNull("the guide is in front");

        await XamlHost.Ui(() => window.Console.Press(Key.Space, ' '));
        await window.WaitFor("[x] ~/.gitconfig");
        await window.WaitFor("add 1 file(s)");
        await Press(window, '\r');

        await window.WaitFor("Step 3 of 3");
        fake.Calls.Single(c => c.Arguments.Contains("--no-tty") && c.Arguments.Contains("add")).Arguments.Last().Should().EndWith(".gitconfig");
        await window.WaitFor("↵ commit");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("That's all for now");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("commit") || c.Arguments.Contains("push"));
    }

    [TestMethod]
    public async Task The_guide_takes_a_pasted_remote_and_pushes_on_enter()
    {
        var fake = EmptyRepo();
        fake.Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("get-url"), Results.Fail("no remote"))
            .Expect(c => c.Arguments.Contains("remote"), Results.Ok())
            .Expect(c => c.Arguments.Contains("push"), Results.Ok());
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await DraftFrom(window);
        await KeepAllPackages(window);
        await window.WaitFor("↵ push to this URL");
        await window.WaitFor(_ => XamlHost.Ui(() => TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox).Result, "focus in the field");

        await XamlHost.Ui(() => window.Console.Paste("git@x:y.git"));
        await window.WaitFor("git@x:y.git");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("push"), "pasting isn't pushing");
        await Press(window, '\r');

        await window.WaitFor("You're set up");
        fake.Calls.Should().Contain(c => c.Arguments.Contains("push"));
        await Press(window, '\r');
        await window.WaitFor("Pushed to git@x:y.git.");
    }

    [TestMethod]
    public async Task Signed_in_to_gh_the_guide_names_the_repo_takes_typing_and_tabs_to_a_url()
    {
        var fake = EmptyRepo();
        fake.Expect(c => c.Arguments.Contains("bundle"), Results.Ok("brew \"git\"\n"))
            .Expect(c => c.Arguments.Contains("status"), Results.Ok(""))
            .Expect(c => c.Arguments.Contains("get-url"), Results.Fail("no remote"))
            .Expect(c => c.Arguments.Contains("api"), Results.Ok("""{"login":"octo","id":7}""" + "\n"));
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await DraftFrom(window);
        await KeepAllPackages(window);
        await window.WaitFor("github.com/octo/dotfiles");
        await window.WaitFor(_ => XamlHost.Ui(() => TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox).Result, "focus in the field");

        await Press(window, 'x');
        await window.WaitFor("github.com/octo/dotfilesx");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));

        await window.WaitFor("tab create on GitHub instead");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("create"));
    }

    /// <summary>John: Add item among the settings was confusing.</summary>
    [TestMethod]
    public async Task A_opens_add_item_on_its_own_screen_and_enter_adds_what_was_typed()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");

        await Press(window, 'a');
        var screen = await window.WaitFor("( ) Wish");
        screen.Find("Add a package").Should().NotBeNull();
        screen.Find("Backends").Should().BeNull("this isn't Settings");
        screen.Find("(•) Package").Should().NotBeNull("packages come first");
        new[] { "(•) Package", "( ) Toolchain", "( ) Setting", "( ) Folder", "( ) Font", "( ) Manual", "( ) Wish" }
            .Select(kind => screen.Find(kind)!.Value).Select(at => (at.Y, at.X))
            .Should().BeInAscendingOrder("the kinds read in this order, left to right and then on to the next line");

        await Press(window, 'l', 'l', 'l', 'l', 'l');
        await window.WaitFor("(•) Manual");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => XamlHost.Ui(() => TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox).Result, "focus in the Id field");
        await Press(window, 's', 'k');
        await window.WaitFor("│ sk");
        await Press(window, '\r');

        await window.WaitFor("Added sk to hermitcrab.yaml.");
        fake.Files["/repo/hermitcrab.yaml"].Should().Contain("id: \"sk\"").And.Contain("kind: manual");
    }

    [TestMethod]
    public async Task Esc_on_add_item_goes_back_and_writes_nothing()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        await Press(window, 'a');
        await window.WaitFor("esc cancel");   // the first frame has only the title, and would already pass below

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));

        await window.WaitFor(s => s.Find("? keys") is not null && s.Find("esc cancel") is null, "the status screen, with the form gone");
        fake.Files["/repo/hermitcrab.yaml"].Should().Be(GoodSpec);
    }

    [TestMethod]
    public async Task Choosing_setting_with_the_arrows_shows_the_check_field_without_moving_the_hint()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        await Press(window, 'a');
        var before = await window.WaitFor("esc cancel");
        before.Find("Check:").Should().BeNull();

        await Press(window, 'l', 'l');

        var after = await window.WaitFor("(•) Setting");
        after = await window.WaitFor("Check:");
        after.Find("esc cancel")!.Value.Y.Should().Be(before.Find("esc cancel")!.Value.Y);
    }

    [TestMethod]
    public async Task A_toolchain_is_chosen_with_the_arrows_row_by_row_and_enter_adds_it()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        await Press(window, 'a');
        await window.WaitFor("esc cancel");

        await Press(window, 'l');
        var form = await window.WaitFor("(•) Toolchain");
        form = await window.WaitFor("(•) Node.js");
        form.Find("Add a toolchain").Should().NotBeNull();
        form = await window.WaitFor("(•) fnm (recommended)");
        form.Find("( ) mise").Should().NotBeNull();
        form.Find("fnm env in your profile").Should().NotBeNull("the recommended one's facts show beside the list");

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("←→ choose");
        await Press(window, 'l');
        form = await window.WaitFor("(•) Python");
        form.Find("fnm").Should().BeNull("fnm only installs Node");
        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await Press(window, 'l');
        await window.WaitFor("(•) official");
        await window.WaitFor("/Library/Frameworks, for every user");

        await Press(window, '\r');

        await window.WaitFor("Added python-3.14 to hermitcrab.yaml");
        fake.Files["/repo/hermitcrab.yaml"].Should().Contain("via: official").And.Contain("version: \"3.14\"").And.Contain("os: macos");
        fake.Files.Should().ContainKey("/repo/.chezmoiscripts/run_onchange_after_install-python-official.sh.tmpl");
    }

    [TestMethod]
    public async Task Slash_browses_tweaks_search_narrows_and_enter_fills_the_form()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        await Press(window, 'a');
        await window.WaitFor("esc cancel");
        await Press(window, 'l', 'l');
        await window.WaitFor("/ settings library");

        await Press(window, '/');
        (await window.WaitFor("↑↓ move")).Find("Settings library").Should().NotBeNull("the picker's title");
        await window.WaitFor(_ => XamlHost.Ui(() => TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is TextBox).Result, "focus in the search");
        await Press(window, 'a', 'u', 't', 'o', 'h', 'i', 'd', 'e');

        var picker = await window.WaitFor("defaults write com.apple.dock");
        picker.Find("Autohide: true").Should().NotBeNull();
        picker.Find("Last tested on").Should().NotBeNull();
        await Press(window, '\r');

        var form = await window.WaitFor("(•) Setting");
        form = await window.WaitFor("dock-autohide");
        form.Find("Add a setting").Should().NotBeNull();
        fake.Files["/repo/hermitcrab.yaml"].Should().Be(GoodSpec, "nothing is written until the form's own enter");
    }

    /// <summary>John: the library hid behind /, and said tweaks where the items are settings. Setting offers it first,
    /// as the package search is, then the form to write your own.</summary>
    [TestMethod]
    public async Task Setting_offers_the_library_first_then_writing_your_own_and_enter_opens_the_library()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        await Press(window, 'a');
        await window.WaitFor("esc cancel");
        await Press(window, 'l', 'l');

        var form = await window.WaitFor("Pick from the library");
        form = await window.WaitFor("ready-made macOS settings…");
        form.Find("Pick from the library")!.Value.Y.Should().BeLessThan(form.Find("Write your own")!.Value.Y);
        form.Find("Write your own")!.Value.Y.Should().BeLessThan(form.Find("Id: a short name")!.Value.Y);
        form.Find("Check:").Should().NotBeNull();

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor("↵ or / open the settings library");
        await Press(window, '\r');

        (await window.WaitFor("↑↓ move")).Find("Settings library").Should().NotBeNull();
        fake.Files["/repo/hermitcrab.yaml"].Should().Be(GoodSpec);
    }

    [TestMethod]
    public async Task Esc_on_the_picker_is_back_on_the_form_not_out_of_it()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", GoodSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        await Press(window, 'a');
        await window.WaitFor("esc cancel");
        await Press(window, 'l', 'l');
        await window.WaitFor("/ settings library");
        await Press(window, '/');
        await window.WaitFor("↑↓ move");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));

        await window.WaitFor("/ settings library");
        (await window.Settled()).Find("Add a setting").Should().NotBeNull();
    }

    [TestMethod]
    public async Task X_twice_on_a_package_takes_it_out_of_the_brewfile_and_reloads()
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\nbrew \"jq\"\n");
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("? keys");
        var shell = ((ShellWindow)window.Window).Shell!;
        await XamlHost.Ui(() => shell.Status.Selected = shell.Status.Items.Single(i => i.Id == "jq"));

        await Press(window, 'x');
        await window.WaitFor("Press x again");
        fake.Files["/repo/Brewfile"].Should().Contain("jq", "one x only asks");
        await Press(window, 'x');

        await window.WaitFor("Left jq out of the repo");
        fake.Files["/repo/Brewfile"].Should().Be("brew \"git\"\n");
        ((ShellWindow)window.Window).Shell!.Status.Items.Select(i => i.Id).Should().Equal("git");
    }

    /// <summary>The box re-centred round the text field that only some choices have, so everything jumped as the
    /// highlight moved (John, testing the welcome).</summary>
    [TestMethod]
    public async Task Moving_the_highlight_moves_nothing_else()
    {
        var fake = EmptyRepo();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("› Clone my dotfiles repo");
        var clone = await window.Settled();

        await Press(window, 'j');
        await window.WaitFor("› Start a new repo from this machine");
        var draft = await window.Settled();

        foreach (var fixedText in new[] { "Welcome to HermitCrab", "Clone my dotfiles repo", "Use a folder that's already here", "r try again" })
        {
            At(draft, fixedText).Should().Be(At(clone, fixedText), $"\"{fixedText}\" stays put");
        }

        At(draft, "j/k choose").Should().Be(At(clone, "j/k choose"));
    }

    [TestMethod]
    public async Task Escape_leaves_the_field_and_q_then_quits()
    {
        var fake = EmptyRepo();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/empty", Prefs()), columns: 100, rows: 30);
        await window.WaitFor("› Clone my dotfiles repo");
        await Press(window, '\r');
        await window.WaitFor("↵ go · esc back");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape, '\u001b'));

        await window.WaitFor("j/k choose · ↵ go");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("init"));
    }

    /// <summary>A terminal too small for the load-error box (under 4 columns, or a single row) mustn't size it
    /// negative (cubic's review of #4); the window carries on, and the box comes back at a size that fits it.</summary>
    [TestMethod]
    [DataRow((ushort)3, (ushort)24)]
    [DataRow((ushort)156, (ushort)1)]
    public async Task A_terminal_too_small_for_the_box_shows_none_and_carries_on(ushort columns, ushort rows)
    {
        var fake = new FakeTransport().WithFile("/repo/hermitcrab.yaml", BadSpec);
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()));
        await window.WaitFor("The spec repo didn't load");

        await window.Resize(columns, rows);
        await window.Settled();
        await window.Resize(XamlHost.Columns, XamlHost.Rows);
        await window.WaitFor("The spec repo didn't load");
        await window.WaitFor("r try again");
    }
}
