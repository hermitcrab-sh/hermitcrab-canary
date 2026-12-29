using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Setup;
using HermitCrab.Ui.Settings;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>Install mise from Settings: <c>i</c> on mise's row, only while mise is missing, asks first (No the default)
/// with the file, the line and the commands, and only a yes hands the offer to the host.</summary>
[TestClass]
public sealed class InstallMiseTests
{
    private static readonly MiseOffer Offer = new(
        [new MiseAddition("Brewfile", "brew \"mise\"")],
        ["chezmoi --source /repo --no-tty state delete --bucket=entryState --key=/Users/t/.chezmoiscripts/install-packages.sh",
            "chezmoi --source /repo --no-tty apply --force /Users/t/.chezmoiscripts/install-packages.sh"],
        null);

    private static IReadOnlyList<BackendStatus> Backends(bool miseFound) =>
    [
        new("chezmoi", true, "2.73.3", "/opt/homebrew/bin/chezmoi"),
        new("brew", true, "4.4.2", "/opt/homebrew/bin/brew"),
        new("winget", false, null, "not used on macOS"),
        miseFound ? new("mise", true, "2026.12.0", "/opt/homebrew/bin/mise") : new("mise", true, null, "not found"),
    ];

    private sealed class Rig
    {
        public required ShellViewModel Shell { get; init; }

        public List<MiseOffer> Installed { get; } = [];

        public int Offered { get; set; }

        public SettingsViewModel Settings => Shell.Settings!;

        public void Select(string backend) => Settings.Selected = Settings.Rows.Single(r => r.Label == backend);
    }

    private static async Task<Rig> Build(bool miseFound = false, MiseOffer? offer = null)
    {
        var status = StatusRig.Build().Status;
        await status.CheckAsync();
        Rig rig = null!;
        rig = new Rig
        {
            Shell = new ShellViewModel(status, () => { })
            {
                Settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", status, _ => Task.FromResult(Backends(miseFound))),
                OfferMise = _ =>
                {
                    rig.Offered++;
                    return Task.FromResult(offer ?? Offer);
                },
                InstallMise = o =>
                {
                    rig.Installed.Add(o);
                    return Task.CompletedTask;
                },
            },
        };
        await rig.Shell.HandleKeyAsync(KeyPress.Of(','));
        return rig;
    }

    [TestMethod]
    public async Task I_is_offered_on_mises_row_only_while_mise_is_missing()
    {
        var rig = await Build();

        rig.Select("brew");
        rig.Shell.CanInstallMise.Should().BeFalse("brew isn't mise");
        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));
        rig.Offered.Should().Be(0);
        rig.Shell.Hints(rig.Shell.Layout).Should().NotContain(("i", "install mise"));

        rig.Select("mise");
        rig.Shell.CanInstallMise.Should().BeTrue();
        rig.Shell.Hints(rig.Shell.Layout).Should().Contain(("i", "install mise"));
        rig.Settings.Selected.Help.Should().StartWith("mise wasn't found, so its tools can't be checked. i installs it");

        var found = await Build(miseFound: true);
        found.Select("mise");
        found.Shell.CanInstallMise.Should().BeFalse("mise is installed");
        await found.Shell.HandleKeyAsync(KeyPress.Of('i'));
        found.Offered.Should().Be(0);
        found.Shell.Overlay.Should().Be(Overlay.None);
    }

    [TestMethod]
    public async Task The_question_shows_the_file_the_line_and_the_commands_and_no_is_the_default()
    {
        var rig = await Build();
        rig.Select("mise");

        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));

        rig.Shell.Overlay.Should().Be(Overlay.Question);
        var question = rig.Shell.Question!;
        question.Title.Should().Be("Add mise to your spec and install it?");
        question.What.Should().Be("Adds Brewfile: brew \"mise\"");
        question.Commands.Should().Equal(Offer.Commands);
        question.Yes.Should().Be("install");

        await rig.Shell.HandleKeyAsync(KeyPress.Named(KeyName.Enter));
        rig.Installed.Should().BeEmpty("↵ is No");
        rig.Shell.Status.Message.Should().Be("Nothing changed.");

        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));
        await rig.Shell.HandleKeyAsync(KeyPress.Of('y'));
        rig.Installed.Should().Equal(Offer);
    }

    [TestMethod]
    public async Task Mise_in_the_spec_but_not_installed_offers_only_the_install()
    {
        var rig = await Build(offer: Offer with { Additions = [] });
        rig.Select("mise");

        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));

        rig.Shell.Question!.Title.Should().Be("Install mise?");
        rig.Shell.Question.What.Should().Be("mise is in your spec already; nothing is added.");
        rig.Shell.Question.Commands.Should().Equal(Offer.Commands);
    }

    /// <summary>An earlier HermitCrab's mise script, replaced: nothing is added, so the question doesn't say it is.</summary>
    [TestMethod]
    public async Task An_earlier_script_replaced_is_asked_as_an_update_not_an_addition()
    {
        var rig = await Build(offer: Offer with { Additions = [new MiseAddition(".chezmoiscripts/install-mise-tools.ps1.tmpl", "an earlier HermitCrab's script", Replaces: true)] });
        rig.Select("mise");

        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));

        rig.Shell.Question!.Title.Should().Be("Update mise's install script and install mise?");
        rig.Shell.Question.What.Should().Be("Replaces .chezmoiscripts/install-mise-tools.ps1.tmpl: an earlier HermitCrab's script");
    }

    [TestMethod]
    public async Task An_offer_that_cant_be_carried_out_says_why_and_asks_nothing()
    {
        var rig = await Build(offer: new MiseOffer([], [], "No chezmoi script in the spec repo would install mise here, so there's nothing to run."));
        rig.Select("mise");

        await rig.Shell.HandleKeyAsync(KeyPress.Of('i'));

        rig.Shell.Overlay.Should().Be(Overlay.None);
        rig.Shell.Status.Message.Should().Be("Can't install mise: No chezmoi script in the spec repo would install mise here, so there's nothing to run.");
    }

    [TestMethod]
    [DataRow("brew", "Homebrew is one of HermitCrab's prerequisites")]
    [DataRow("chezmoi", "It's one of HermitCrab's prerequisites")]
    [DataRow("winget", "App Installer from the Microsoft Store")]
    public async Task Each_missing_backend_says_how_to_get_it(string name, string says)
    {
        var status = StatusRig.Build().Status;
        var settings = new SettingsViewModel(new HermitCrabPreferences(), "/prefs/preferences.json", status,
            _ => Task.FromResult<IReadOnlyList<BackendStatus>>([new(name, true, null, "not found")]));

        await settings.LoadAsync();

        settings.Rows.Single(r => r.Label == name).Help.Should().Contain(says).And.NotContain("put it on PATH");
    }
}
