using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Consolonia;
using Consolonia.Themes;
using HermitCrab.Tui.Host;
using HermitCrab.Tui.Theming;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Settings;

namespace HermitCrab.Tui;

/// <summary>Opens the TUI. <c>hermitcrab</c> with no command calls this.</summary>
public static class TuiHost
{
    /// <summary>Where the host passes what the status screen says first, to a TUI it starts again after a handoff.</summary>
    public const string LeadVariable = "HERMITCRAB_AFTER_SETUP";

    /// <summary>The spec repo named by <c>--source DIR</c>, or null to ask chezmoi.</summary>
    internal static string? Source { get; private set; }

    /// <summary>What the status screen says first; null for nothing.</summary>
    internal static string? Lead { get; private set; }

    /// <summary>What the TUI closed to hand the terminal over for, once a person asked for it; null when they just
    /// quit. Only ever one: the TUI closes as soon as it's asked.</summary>
    internal static HandoffRequest? Requested { get; private set; }

    /// <summary>Close the TUI so the host can run <paramref name="request"/> in the plain terminal, then start the TUI
    /// again: what the terminal pane falls back to when it can't be used (Views/Pty/TerminalWork.cs).</summary>
    internal static void Request(HandoffRequest request) => Requested = request;

    /// <summary>Close the TUI so the host can set the machine up in the plain terminal, where installers can ask for a
    /// password, and then start the TUI again. A TUI can't show those prompts: the installer would wait for ever.</summary>
    internal static void RequestSetup(string sourceDirectory) => Requested = new HandoffRequest(SetupSource: sourceDirectory);

    /// <summary>Where the host passes the id of an item it has just uninstalled, so the TUI it starts again offers to remove
    /// it from the spec too: kept there, the next apply installs it again.</summary>
    public const string OfferRemoveVariable = "HERMITCRAB_OFFER_REMOVE";

    /// <summary>The item just uninstalled, to offer removing from the spec; null for none.</summary>
    internal static string? OfferRemove { get; private set; }

    /// <summary>Close the TUI so the host can run <paramref name="plan"/> in the plain terminal, where an uninstaller's
    /// question or a password prompt can reach the person, and then start the TUI again. Only for one item a person
    /// picked and confirmed; nothing else ever asks for it.</summary>
    internal static void RequestUninstall(UninstallPlan plan) => Requested = new HandoffRequest(Uninstall: plan, ConfirmedByPerson: true);

    /// <summary>Close the TUI so the host can open a file in the person's editor with the terminal, and then start the
    /// TUI again on the Spec view at that file, with the spec read again.</summary>
    internal static void RequestEdit(EditRequest edit) => Requested = new HandoffRequest(Edit: edit);

    /// <summary>Where the host passes the spec repo file (repo-relative) the TUI it starts again opens the Spec view at.</summary>
    public const string ShowSpecVariable = "HERMITCRAB_SHOW_SPEC";

    /// <summary>The file to open the Spec view at; null to start on Status.</summary>
    internal static string? ShowSpec { get; private set; }

    /// <summary>Close the TUI so the host can run <paramref name="plan"/> in the plain terminal, as an uninstall is, and
    /// then start the TUI again. Only for one setting a person picked and confirmed; nothing else ever asks for it.</summary>
    internal static void RequestUndo(UndoPlan plan) => Requested = new HandoffRequest(Undo: plan, ConfirmedByPerson: true);

    /// <summary>Close the TUI so the host can install mise in the plain terminal, through chezmoi apply, where an
    /// installer's prompt can reach the person, and then start the TUI again on Settings. Only after a person said yes;
    /// mise is in the spec by then.</summary>
    internal static void RequestMiseInstall(string sourceDirectory) => Requested = new HandoffRequest(MiseInstallSource: sourceDirectory);

    /// <summary>Where the host asks the TUI it starts again to open on Settings (<c>1</c>), after installing mise, so the
    /// backends are found again and mise's row shows how it went.</summary>
    public const string OpenSettingsVariable = "HERMITCRAB_OPEN_SETTINGS";

    /// <summary>Open on Settings rather than the status screen. Once.</summary>
    internal static bool OpenSettings { get; set; }

    /// <summary>Where the host asks the TUI it starts again to open the guide's save step (<c>1</c>), after signing in to
    /// GitHub from it.</summary>
    public const string OpenSaveVariable = "HERMITCRAB_OPEN_SAVE";

    /// <summary>Open the guide's save step once the spec is loaded. Once.</summary>
    internal static bool OpenSave { get; set; }

    /// <summary>Where the host gives the TUI it starts again the repo typed into the welcome screen's clone field, after
    /// signing in to GitHub from there.</summary>
    public const string CloneRepoVariable = "HERMITCRAB_CLONE_REPO";

    /// <summary>The repo to put back in the welcome screen's clone field. Once.</summary>
    internal static string? CloneRepo { get; set; }

    /// <summary>Where the host names the file this process, the TUI child, writes its <see cref="HandoffRequest"/> to.
    /// Set, this process runs the TUI and nothing else (<see cref="RunChild"/>).</summary>
    public const string RequestVariable = "HERMITCRAB_TUI_REQUEST";

    /// <summary>What the host adds to its own environment to start the TUI child with: how to start it, and where to write
    /// what it closed for.</summary>
    public static Dictionary<string, string> ChildEnvironment(TuiStart start, string requestFile) =>
        new()
        {
            [RequestVariable] = requestFile,
            [LeadVariable] = start.Lead ?? "",
            [OfferRemoveVariable] = start.OfferRemove ?? "",
            [ShowSpecVariable] = start.ShowSpec ?? "",
            [OpenSettingsVariable] = start.OpenSettings ? "1" : "",
            [OpenSaveVariable] = start.OpenSave ? "1" : "",
            [CloneRepoVariable] = start.CloneRepo ?? "",
        };

    /// <summary>The TUI as the host's child: run it with how the host said to start it (<see cref="LeadVariable"/>,
    /// <see cref="OfferRemoveVariable"/>, <see cref="ShowSpecVariable"/>, <see cref="OpenSettingsVariable"/>), then write
    /// what it closed for, if anything, to <paramref name="requestFile"/> and exit, taking Consolonia's threads with it.
    /// Returns the exit code.</summary>
    public static int RunChild(string? source, string requestFile)
    {
        // Read once and taken out of the environment, so nothing the TUI starts sees them.
        var lead = Take(LeadVariable);
        var offerRemove = Take(OfferRemoveVariable);
        var openSettings = Take(OpenSettingsVariable) == "1";
        OpenSave = Take(OpenSaveVariable) == "1";
        CloneRepo = Take(CloneRepoVariable);
        Take(RequestVariable);
        var code = Run(source, lead, offerRemove, openSettings);
        if (Requested is { } request)
        {
            HandoffFile.Write(requestFile, request);
        }

        return code;

        static string? Take(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
            return string.IsNullOrEmpty(value) ? null : value;
        }
    }

    /// <summary>Run the TUI in this terminal until the user quits. Returns the exit code. Only ever in the TUI child
    /// (<see cref="RunChild"/>): once Consolonia has run, this process can't hand the terminal to anything else.</summary>
    /// <param name="offerRemove">The item just uninstalled or undone (<see cref="OfferRemoveVariable"/>), to offer removing from the
    /// spec; null or empty for none.</param>
    /// <param name="openSettings">Open on Settings (<see cref="OpenSettingsVariable"/>).</param>
    internal static int Run(string? source, string? lead = null, string? offerRemove = null, bool openSettings = false)
    {
        Source = source;
        Lead = lead;
        OfferRemove = string.IsNullOrWhiteSpace(offerRemove) ? null : offerRemove;
        // Read once and taken out of the environment, as the item to offer removing is, so a TUI started from this one
        // doesn't open the Spec view too.
        ShowSpec = Environment.GetEnvironmentVariable(ShowSpecVariable) is { Length: > 0 } showSpec ? showSpec : null;
        Environment.SetEnvironmentVariable(ShowSpecVariable, null);
        OpenSettings = openSettings;

        KeepingContext(() =>
        {
            AppBuilder.Configure<TuiApp>()
                .UseConsolonia()
                .UseOwnedGlyphRuns()
                .UseAutoDetectedConsole()
                .LogToException()
                .StartWithConsoleLifetime([]);
        });
        return 0;
    }

    /// <summary>Run <paramref name="tui"/>, then give this thread back the synchronization context it had. Avalonia
    /// installs its own on the thread it runs on and leaves it there when the TUI closes, and any await on that thread
    /// afterwards would post its continuation to a dispatcher that no longer runs. Handoffs now run in the
    /// host, which never runs the TUI; this keeps whatever the TUI child does after it closes safe.</summary>
    internal static void KeepingContext(Action tui)
    {
        var context = SynchronizationContext.Current;
        try
        {
            tui();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }
}

/// <summary>A spec repo file to open in the person's editor: where it is, its path in the repo (where the Spec view
/// opens again), and the editor.</summary>
public sealed record EditRequest(string Path, string RepoPath, EditorChoice Editor);

internal sealed class TuiApp : Application
{
    /// <summary>The theme preset every color comes from.</summary>
    public const string ThemeName = "hermitcrab-nocturne";

    public override void OnFrameworkInitializationCompleted()
    {
        var lifetime = (ConsoloniaLifetime)ApplicationLifetime!;
        ApplyLook(this);
        // Avalloy's place for an app's settings: the platform's config folder, unless HERMITCRAB_PREFS_DIR names
        // another (the test scripts use it, since that folder doesn't follow a throwaway HOME).
        var prefs = new PreferencesService<HermitCrabPreferences>(
            PreferencesLocation.Resolve([], HermitCrabPreferences.AppFolder, HermitCrabPreferences.DirectoryVariable),
            HermitCrabPreferences.JsonResolver);
        prefs.Initialize();
        lifetime.MainWindow = new Views.Shell.ShellWindow(new LocalTransport(), TuiHost.Source, prefs, TuiHost.Lead);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Consolonia's theme, HermitCrab's shared styles (Styles/HermitCrab.axaml) and the theme preset.</summary>
    internal static void ApplyLook(Application app)
    {
        app.Styles.Add(new ModernTheme());
        app.Styles.Add(new Styles.HermitCrabStyles());
        ApplyTheme(app);
    }

    /// <summary>Load the theme preset with Theming/ (Avalloy's machinery, copied) and cascade its tokens into the resources.</summary>
    internal static void ApplyTheme(Application app)
    {
        var catalog = PresetCatalog.Load(Assembly.GetExecutingAssembly(), "HermitCrab.Tui.Themes");
        var theme = catalog.GetTheme(ThemeName) ?? throw new InvalidOperationException($"Theme preset {ThemeName} isn't embedded.");
        var schema = new TokenSchema(theme.Tokens.Keys.ToDictionary(k => k, _ => TokenKind.Color));
        ResourceCascade.For(app.Resources, schema).ApplyTheme(theme);

        // Consolonia's controls colour themselves from a palette of its own (ThemeChooserBackgroundBrush and the
        // rest, in Modern's ThemeDictionaries). The application's resources are looked up before the theme's, so
        // naming each of them after a token here makes every Consolonia control HermitCrab's colours, including
        // the ones Styles/HermitCrab.axaml doesn't restyle (scroll bars, check boxes, menus).
        foreach (var (consolonia, token) in ConsoloniaPalette)
        {
            app.Resources[consolonia] = app.Resources[token];
        }
    }

    /// <summary>Consolonia's palette keys and the token each one becomes. The shade brushes are left as
    /// Consolonia's: they're translucent, and no token is.</summary>
    internal static IReadOnlyList<(string Consolonia, string Token)> ConsoloniaPalette { get; } =
    [
        ("ThemeForegroundBrush", "Hc.Text"),
        ("ThemeBackgroundBrush", "Hc.Bg"),
        ("ThemeAlternativeBackgroundBrush", "Hc.Surface"),
        ("ThemeBorderBrush", "Hc.Neutral800"),
        ("ThemeChooserBackgroundBrush", "Hc.Accent900"),
        ("ThemeChooserForegroundBrush", "Hc.Accent100"),
        ("ThemeActionBackgroundBrush", "Hc.Accent800"),
        ("ThemeSelectionBackgroundBrush", "Hc.Neutral900"),
        ("ThemeSelectionForegroundBrush", "Hc.Neutral200"),
        ("ThemeHighlightForegroundBrush", "Hc.Accent300"),
        ("ThemeHighlightForegroundBrush2", "Hc.Accent200"),
        ("ThemeNoDisturbBrush", "Hc.Neutral600"),
        ("ThemeErrorBrush", "Hc.MissingFg"),
    ];
}
