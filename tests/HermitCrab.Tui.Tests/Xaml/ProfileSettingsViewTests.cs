using Avalonia.Input;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Tui.Views.Shell;

using static HermitCrab.Tui.Tests.Xaml.StartupViewTests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>
/// Switching this machine's profile and adding one to the repo, from Settings in a real <see cref="ShellWindow"/> over a
/// <see cref="FakeTransport"/> whose chezmoi keeps the profile <c>init --promptChoice</c> answers: the picker, the
/// question, chezmoi's question answered again, and the repo loaded again with the new profile's Brewfile.
/// </summary>
[TestClass]
public sealed class ProfileSettingsViewTests
{
    private const string Template = ".chezmoi.toml.tmpl";

    private static FakeTransport Repo() => new FakeTransport()
        .WithFile($"/repo/{Template}", Profiles.Template(["standard", "minimal-dev"]))
        .WithFile("/repo/hermitcrab.yaml", "items: []\n")
        .WithFile("/repo/Brewfile", "brew \"git\"\n")
        .WithFile("/repo/Brewfile.standard", "cask \"slack\"\n")
        .WithFile("/repo/Brewfile.minimal-dev", "brew \"docker\"\n")
        .WithChezmoiProfiles(saved: "standard");

    /// <summary>Settings, on its last row and then <paramref name="up"/> rows above it. The repo's shared Brewfile lists a
    /// package, so the last row is "Move shared packages to a profile", with Add a profile above it and the profile row
    /// above that.</summary>
    private static async Task OpenSettingsAtEnd(XamlHost.OpenWindow window, int up)
    {
        await window.WaitFor("test-mac · standard profile");
        await XamlHost.Ui(() => window.Console.Type(','));
        await window.WaitFor("Add a profile");
        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.End);
            for (var i = 0; i < up; i++)
            {
                window.Console.Press(Key.Up);
            }
        });
    }

    private static Task Press(XamlHost.OpenWindow window, string keys) => XamlHost.Ui(() =>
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
    public async Task Switching_answers_chezmois_question_again_and_loads_the_new_profiles_brewfile()
    {
        var fake = Repo();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 140, rows: 40);
        await OpenSettingsAtEnd(window, up: 2);
        await window.WaitFor("↵ switch");

        await Press(window, "\r");
        var screen = await window.WaitFor("standard · this machine's");
        screen.Find("minimal-dev").Should().NotBeNull();
        await Press(window, "2");
        screen = await window.WaitFor("Make this machine the minimal-dev profile?");
        screen.Find("Stops checking slack; starts checking docker.").Should().NotBeNull();
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("init"), "nothing is saved before the yes");
        await Press(window, "y");

        screen = await window.WaitFor("This machine is the minimal-dev profile now.");
        screen.Find("test-mac · minimal-dev profile").Should().NotBeNull("the repo was loaded again");
        fake.Calls.Last(c => c.Arguments.Contains("init")).Arguments.Should()
            .Equal("--source", "/repo", "--no-tty", "init", "--prompt", "--promptChoice", "Which profile is this machine=minimal-dev");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("apply") || c.Arguments.Contains("bundle") && !c.Arguments.Contains("check"),
            "nothing is installed");
    }

    [TestMethod]
    public async Task Adding_a_profile_edits_the_template_and_offers_it_back_on_settings()
    {
        var fake = Repo();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 140, rows: 40);
        await OpenSettingsAtEnd(window, up: 1);

        await Press(window, "\r");
        await window.WaitFor(_ => XamlHost.Ui(() => Avalonia.Controls.TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is Avalonia.Controls.TextBox).Result,
            "focus in the field");
        await Press(window, "kiosk\r");

        var screen = await window.WaitFor("Added the kiosk profile to .chezmoi.toml.tmpl.");
        screen.Find("Add a profile").Should().NotBeNull("back on Settings");
        fake.Files[$"/repo/{Template}"].Should().Be(Profiles.Template(["standard", "minimal-dev", "kiosk"]));
        fake.Files.Should().NotContainKey("/repo/Brewfile.kiosk");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("commit") || c.Arguments.Contains("init"));

        // Settings opens again on its first general row: down to the end, then up past Add a profile to the profile.
        await XamlHost.Ui(() =>
        {
            window.Console.Press(Key.End);
            window.Console.Press(Key.Up);
            window.Console.Press(Key.Up);
        });
        await window.WaitFor("↵ switch");
        await Press(window, "\r");
        screen = await window.WaitFor("standard · this machine's");
        screen.Rows.Should().Contain(r => r.Contains("3") && r.Contains("kiosk") && !r.Contains("Added"), "the picker offers it");

        // The Spec view's p filter offers it too: all, every machine, standard, minimal-dev, then kiosk, which has nothing
        // of its own yet.
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await Press(window, "]");
        await window.WaitFor("r reread");
        await Press(window, "pppp");
        await window.WaitFor("Nothing in the spec repo is for kiosk alone");
    }

    /// <summary>A repo whose template asks no question: "Enable profiles" asks, writes it, answers it with chezmoi init,
    /// and loads the repo again, after which the profile row, Add a profile and the Spec view's p are there.</summary>
    [TestMethod]
    public async Task Enabling_profiles_writes_the_question_answers_it_and_loads_the_repo_again()
    {
        const string template = "[data]\n    email = \"me@example.com\"\n";
        var fake = new FakeTransport()
            .WithFile($"/repo/{Template}", template)
            .WithFile("/repo/hermitcrab.yaml", "items: []\n")
            .WithFile("/repo/Brewfile", "brew \"git\"\n")
            .WithFile("/Users/tester/.config/chezmoi/chezmoi.toml", "[data]\n    email = \"me@example.com\"\n")
            .WithChezmoiProfiles();
        await using var window = await XamlHost.Open(() => new ShellWindow(fake, "/repo", Prefs()), columns: 140, rows: 40);
        await window.WaitFor("test-mac");
        await XamlHost.Ui(() => window.Console.Type(','));
        await window.WaitFor("Enable profiles");
        await XamlHost.Ui(() => window.Console.Press(Key.End));

        await Press(window, "\r");
        await window.WaitFor(_ => XamlHost.Ui(() => Avalonia.Controls.TopLevel.GetTopLevel(window.Window)?.FocusManager?.GetFocusedElement() is Avalonia.Controls.TextBox).Result,
            "focus in the field");
        await Press(window, "\r");
        var screen = await window.WaitFor("Enable profiles, with this machine as standard?");
        screen.Find("Adds the profile question to .chezmoi.toml.tmpl.").Should().NotBeNull();
        fake.Files[$"/repo/{Template}"].Should().Be(template, "nothing is written before the yes");
        await Press(window, "y");

        screen = await window.WaitFor("Profiles are on: this machine is the standard profile");
        screen.Find("This machine's profile").Should().NotBeNull("the repo was loaded again, back on Settings");
        screen.Find("Add a profile").Should().NotBeNull("the question's list is there to add to");
        screen.Find("Enable profiles").Should().BeNull();
        fake.Files[$"/repo/{Template}"].Should().Be(Profiles.QuestionLine("standard") + "[data]\n    profile = {{ $profile | quote }}\n    email = \"me@example.com\"\n");
        fake.Calls.Should().NotContain(c => c.Arguments.Contains("commit") || c.Arguments.Contains("apply"), "left to save, and nothing installed");

        await XamlHost.Ui(() => window.Console.Press(Key.Escape));
        await window.WaitFor("test-mac · standard profile");
        await Press(window, "]");
        await window.WaitFor("r reread");
        await Press(window, "pp");
        await window.WaitFor("Nothing in the spec repo is for standard (this machine) alone");
    }
}
