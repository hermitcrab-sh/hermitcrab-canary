using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Ui.Settings;

public sealed partial class SettingRow
{
    /// <summary>A <see cref="SettingKind.Tool"/> row's version column; null shows a dash.</summary>
    public string? Version { get; init; }

    /// <summary>A <see cref="SettingKind.Tool"/> row's last column: what's installed, and what wasn't checked.</summary>
    public string? State { get; init; }

    public bool IsTool => Kind == SettingKind.Tool;

    /// <summary>↵ on the row starts its guided setup here. False where it can't run, and the help says why.</summary>
    public bool CanSetUp { get; init; }

    /// <summary>Something the setup installs wasn't found: <c>i</c> starts it too, as on mise's row.</summary>
    public bool IsMissing { get; init; }
}

/// <summary>Settings › 1Password: what's installed, found without asking 1Password anything, and ↵ to start the
/// guided setup (the <c>setup.1password</c> command). 1Password isn't a backend: no item is checked with it and it can't
/// be turned off, so it's a row of its own after the backends, in their columns.</summary>
public sealed partial class SettingsViewModel
{
    public const string OnePasswordSection = "1Password";

    public const string OnePasswordLabel = "1Password";

    private IReadOnlyList<string>? _sections;

    /// <summary>Finds the desktop app and <c>op --version</c> when Settings first opens (<see cref="OnePassword.FindAsync"/>).
    /// It never runs <c>op vault list</c> or anything else that can make 1Password ask for approval. Null leaves the row out.</summary>
    public Func<CancellationToken, Task<OnePasswordInstall>>? FindOnePassword { get; init; }

    /// <summary>Why the guided setup can't run here (Linux, over SSH): the row says so and offers nothing, and nothing is
    /// looked for. Null where it can.</summary>
    public string? OnePasswordUnsupported { get; init; }

    private bool HasOnePassword => FindOnePassword is not null || OnePasswordUnsupported is not null;

    /// <summary>The Sections pane: the backends, 1Password when it has a row, then the general settings.</summary>
    public IReadOnlyList<string> Sections => _sections ??= HasOnePassword
        ? ["Backends", OnePasswordSection, "General"]
        : ["Backends", "General"];

    /// <summary>The highlighted row is 1Password's and its setup can start here.</summary>
    public bool OnOnePassword => Selected is { Kind: SettingKind.Tool, CanSetUp: true };

    /// <summary>The highlighted row is 1Password's, its setup can start here, and the app or op wasn't found.</summary>
    public bool OnePasswordMissing => Selected is { Kind: SettingKind.Tool, CanSetUp: true, IsMissing: true };

    private async Task<SettingRow?> OnePasswordRowAsync(CancellationToken ct)
    {
        if (!HasOnePassword)
        {
            return null;
        }

        if (OnePasswordUnsupported is { } why)
        {
            return new SettingRow(SettingKind.Tool, OnePasswordSection, OnePasswordLabel, why) { State = "can't set up here" };
        }

        OnePasswordInstall found;
        try
        {
            found = await FindOnePassword!(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SettingRow(SettingKind.Tool, OnePasswordSection, OnePasswordLabel,
                $"HermitCrab couldn't look for 1Password: {ex.Message} ↵ starts the guided setup anyway: it looks again, installs what's missing after asking, and checks access.")
            {
                State = "couldn't look",
                CanSetUp = true,
            };
        }

        return new SettingRow(SettingKind.Tool, OnePasswordSection, OnePasswordLabel, OnePasswordHelp(found, _status.Os))
        {
            Version = found.CliVersion,
            State = OnePasswordState(found),
            CanSetUp = true,
            IsMissing = !found.App || !found.Cli,
        };
    }

    internal static string OnePasswordState(OnePasswordInstall found) => found switch
    {
        { App: true, Cli: true } when !found.IsComplete => "app installed · op isn't 1Password CLI 2",
        { App: true, Cli: true } => "app and op installed · access not checked",
        { App: true } => "app installed · op missing",
        { Cli: true } => "app missing · op installed",
        _ => "app and op missing",
    };

    private static string OnePasswordHelp(OnePasswordInstall found, TargetOs os)
    {
        var manager = os == TargetOs.Windows ? "WinGet" : "Homebrew";
        var missing = (found.App, found.Cli) switch
        {
            (false, false) => "The 1Password app and its CLI, op, aren't installed. ",
            (false, true) => "The 1Password app isn't installed. ",
            (true, false) => "The 1Password CLI, op, isn't installed. ",
            _ when !found.IsComplete => $"op on PATH says {found.CliVersion ?? "nothing"} to --version; chezmoi needs 1Password CLI 2. ",
            _ => $"The 1Password app and its CLI (op {found.CliVersion}) are installed. ",
        };
        var install = found.App && found.Cli ? "" : $"installs what's missing through {manager}, after asking, then ";
        return missing
            + "Whether op can reach your vaults isn't checked here: asking would make 1Password want your approval. "
            + $"↵{(found.App && found.Cli ? "" : " (or i)")} starts the guided setup in the terminal: it {install}checks access with op vault list, "
            + "and helps you sign in or turn on the app's CLI integration if that fails. Use it when a chezmoi template needs 1Password.";
    }
}
