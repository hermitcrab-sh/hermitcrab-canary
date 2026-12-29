using HermitCrab.Engine.Setup;

namespace HermitCrab.Ui.Shell;

/// <summary>Install mise from Settings: <c>i</c> on mise's row when it wasn't found. HermitCrab installs nothing itself;
/// it shows what goes into the spec and what chezmoi will run, and only a yes hands that to the host.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Works out what installing mise would add to the spec and run. Null when the host can't install it.</summary>
    public Func<CancellationToken, Task<MiseOffer>>? OfferMise { get; set; }

    /// <summary>Puts mise in the spec (unless the offer says it's there) and installs it with a terminal (the host's
    /// terminal pane, or the plain terminal it hands over), where a prompt can reach the person, then comes back to
    /// Settings. Only <see cref="AskInstallMise"/>'s yes calls it.</summary>
    public Func<MiseOffer, Task>? InstallMise { get; set; }

    /// <summary>Whether <c>i</c> does anything here: Settings, on mise's row, mise not found, and a host that can.</summary>
    public bool CanInstallMise => View == ShellView.Settings && Settings is { MiseMissing: true } && OfferMise is not null && InstallMise is not null;

    /// <summary>Ask before installing mise: what it adds to which file, and the commands that will run.</summary>
    public async Task AskInstallMise()
    {
        if (!CanInstallMise || CleanupBlocksReload())
        {
            return;
        }

        var offer = await OfferMise!(CancellationToken.None);
        if (offer.Problem is { } problem)
        {
            Status.Message = $"Can't install mise: {problem}";
            return;
        }

        var install = InstallMise!;
        // An earlier HermitCrab's script that is replaced isn't something added.
        var adds = offer.Additions.Select(a => $"{(a.Replaces ? "replaces" : "adds")} {a.File}: {a.Line}").ToList();
        var title = offer.InSpec ? "Install mise?"
            : offer.Additions.All(a => a.Replaces) ? "Update mise's install script and install mise?" : "Add mise to your spec and install it?";
        Ask(new Question(title,
            offer.InSpec ? "mise is in your spec already; nothing is added." : char.ToUpperInvariant(adds[0][0]) + adds[0][1..], "install", () => install(offer))
        {
            Commands = offer.Commands,
            Footer = (RunsInPane, offer.InSpec) switch
            {
                (true, true) => "Runs in a pane here, then back to Settings.",
                (true, false) => "Runs in a pane here; save the repo to keep it.",
                (false, true) => "Runs in the terminal, then back to Settings.",
                (false, false) => "Runs in the terminal; save the repo to keep it.",
            },
            Details = [.. adds.Skip(1).Select(a => $"Also {a}")],
        });
    }
}
