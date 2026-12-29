using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>How a setup step went.</summary>
/// <param name="Problem">Why it stopped, in the tool's words; null when it worked.</param>
/// <param name="Summary">What was done, for a person.</param>
public sealed record SetupResult(string? Problem, string? Summary = null)
{
    public bool Ok => Problem is null;

    /// <summary>The step worked so far, but chezmoi needs to know which of these profiles this machine is before it
    /// can finish (<see cref="RepoSetup.ChooseProfileAsync"/>).</summary>
    public IReadOnlyList<string>? ProfileChoices { get; init; }

    public bool NeedsProfile => ProfileChoices is not null;

    public bool NeedsOnePassword { get; init; }
}

/// <summary>What a scan of this machine found. Nothing here has been written anywhere.</summary>
/// <param name="Brewfile">Every Homebrew package, as a Brewfile; null when Homebrew isn't here.</param>
/// <param name="WingetConfiguration">Every WinGet package, as a WinGet configuration; null when WinGet isn't here.</param>
/// <param name="Dotfiles">Well-known dotfiles that exist here, as paths under the home directory.</param>
/// <param name="Packages">How many packages the two files list.</param>
/// <param name="Problem">Why the package manager couldn't say what's installed; a draft from this would be wrong.</param>
/// <param name="MiseTools">How many tools mise's config lists, when mise is here and has a config; null otherwise.
/// The config itself is a dotfile, so it's among <paramref name="Dotfiles"/> to add, not copied.</param>
public sealed record MachineScan(string? Brewfile, string? WingetConfiguration, IReadOnlyList<string> Dotfiles, int Packages, string? Problem = null, int? MiseTools = null)
{
    /// <summary>WinGet packages that are here but left out of the draft as parts of Windows itself
    /// (<see cref="RepoSetup.IsPartOfWindows"/>).</summary>
    public IReadOnlyList<string> PartsOfWindows { get; init; } = [];
}

/// <summary>
/// Gets a first-time user from nothing to a spec repo, through the tools HermitCrab already drives: clone one with
/// chezmoi, or start one and draft it from what's on this machine.
///
/// <para>None of it changes the machine: there's no <c>chezmoi apply</c> and no commit, and an existing file is
/// never overwritten. A dotfile's contents can hold secrets, so the draft only names the ones it found, for the user
/// to <c>chezmoi add</c>.</para>
/// </summary>
public static class RepoSetup
{
    private static readonly TimeSpan CloneTimeout = TimeSpan.FromMinutes(5);

    private static readonly string[] WellKnownDotfiles =
    [
        ".zshrc", ".zprofile", ".bashrc", ".bash_profile", ".gitconfig", ".vimrc", ".tmux.conf",
        ".config/ghostty/config", ".config/starship.toml", ".config/nvim/init.lua", ".config/wezterm/wezterm.lua",
        ".config/fish/config.fish", ".wezterm.lua", MiseConfigParser.TargetPath,
    ];

    // WinGet lists these on a clean Windows, but nobody chose them: they come with Windows, or are installed as other apps'
    // dependencies. A draft leaves them out; added by hand, or already in a repo, they're checked like any other package.
    // An id ending in a dot is a family, whatever its version. Only these: Visual C++ redistributables (Microsoft.VCRedist),
    // .NET, PowerShell and Windows Terminal are installed on purpose.
    private static readonly (string Id, string Why)[] WindowsParts =
    [
        ("Microsoft.VCLibs.", "the C++ runtime Store apps are built on, installed with them"),
        ("Microsoft.WindowsAppRuntime.", "the Windows App SDK's runtime, installed with the apps that use it"),
        ("Microsoft.UI.Xaml.", "WinUI's framework, installed with the apps that use it"),
        ("Microsoft.AppInstaller", "App Installer, which is WinGet itself, comes with Windows"),
        ("Microsoft.Edge", "comes with Windows"),
        ("Microsoft.EdgeWebView2Runtime", "comes with Windows, and apps install it when it isn't there"),
    ];

    /// <summary>Clone <paramref name="repo"/> (a GitHub username, or any repo URL) as the spec repo. When the repo has
    /// profiles and this machine has none yet, the result <see cref="SetupResult.NeedsProfile"/>: chezmoi has cloned it
    /// and stopped at its question, which <see cref="ChooseProfileAsync"/> answers.</summary>
    public static async Task<SetupResult> CloneAsync(ITransport transport, TargetInfo target, string sourceDirectory, string repo, CancellationToken ct = default)
    {
        repo = repo.Trim();
        if (repo.Length == 0)
        {
            return new SetupResult("Type a GitHub username or a repo URL first.");
        }

        // A private repo on github.com clones over HTTPS through gh's sign-in, given to chezmoi's git through the
        // environment (GitHub.Credentials), so nothing asks and nothing is written to ~/.gitconfig.
        var credentials = GitHub.IsHttps(repo) ? GitHub.Credentials(await GitHub.AccountAsync(transport, target, ct).ConfigureAwait(false)) : null;
        var run = await ChezmoiInitAsync(transport, target, sourceDirectory, ["--", repo], ct, credentials).ConfigureAwait(false);
        return await InitResultAsync(transport, target, sourceDirectory, Shown(repo), run, ct).ConfigureAwait(false);
    }

    internal static async Task<SetupResult> ResumeInitAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct)
    {
        var run = await ChezmoiInitAsync(transport, target, sourceDirectory, [], ct).ConfigureAwait(false);
        return await InitResultAsync(transport, target, sourceDirectory, "the repo", run, ct).ConfigureAwait(false);
    }

    private static async Task<SetupResult> InitResultAsync(ITransport transport, TargetInfo target, string sourceDirectory,
        string shown, CliResult run, CancellationToken ct)
    {
        if (run.Ok)
        {
            return new SetupResult(null, $"Cloned {shown}. Nothing has been applied yet.");
        }

        // With no terminal, chezmoi clones and then fails at the first question its config template asks, naming the
        // call (`at <promptChoiceOnce . "profile" …>`). Only when that's the profile question is the answer all that's
        // missing; another question first is chezmoi's error to report.
        if (run.Failure == CliFailure.ExitCode && run.Stderr.Contains("<promptChoiceOnce . \"profile\"", StringComparison.Ordinal)
            && await Profiles.ReadPromptAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false) is { } prompt)
        {
            // Only names HermitCrab can save are offered; a choice with anything else in it couldn't be chosen anyway,
            // and showing it would put whatever it holds on the terminal.
            var choices = prompt.Choices.Where(Profiles.IsValidName).ToList();
            return choices.Count == 0
                ? new SetupResult($"Cloned {shown}, but none of the profiles in {prompt.Template} is a name HermitCrab can use: letters, digits, dots, dashes and underscores.")
                : new SetupResult(null, $"Cloned {shown}.") { ProfileChoices = choices };
        }

        return InitFailure(run, $"chezmoi couldn't clone {shown}.");
    }

    private static SetupResult InitFailure(CliResult run, string fallback)
    {
        // Template errors can include the secret reference. Don't echo them or mistake them for a private GitHub repo.
        if (OnePassword.NeededBy(run))
        {
            return new SetupResult("chezmoi couldn't use 1Password during init.") { NeedsOnePassword = true };
        }

        return new SetupResult(Why(run, fallback));
    }

    /// <summary>Where chezmoi keeps its source on this machine (<c>chezmoi source-path</c>), whether or not anything is
    /// there yet; null when chezmoi can't say.</summary>
    public static async Task<string?> SourceDirectoryAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        var found = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--no-tty", "source-path"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
        return found.Ok && found.Stdout.Trim() is { Length: > 0 } path ? path : null;
    }

    /// <summary>Whether <paramref name="sourceDirectory"/> is already a git repo, so there's nothing to clone into it.</summary>
    public static async Task<bool> IsRepoAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default) =>
        await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, ".git/HEAD", target), ct).ConfigureAwait(false) is not null;

    /// <summary>A repo as it's safe to show: a URL's user name and password (a token pasted into it) left out.</summary>
    internal static string Shown(string repo) =>
        Uri.TryCreate(repo, UriKind.Absolute, out var uri) && uri.UserInfo.Length > 0
            ? new UriBuilder(uri) { UserName = "", Password = "" }.Uri.ToString()
            : repo;

    /// <summary>Answer the repo's profile question with <paramref name="profile"/>, through <c>chezmoi init</c>, which
    /// keeps it in this machine's chezmoi config. Only one of the profiles the question offers: chezmoi takes any answer.
    /// <paramref name="answers"/>, when given, answer the template's other questions on every init (see
    /// <see cref="Profiles.AnswersFor"/>); without them they're worked out only when --prompt needs them.</summary>
    public static async Task<SetupResult> ChooseProfileAsync(ITransport transport, TargetInfo target, string sourceDirectory, string profile, CancellationToken ct = default, IReadOnlyList<string>? answers = null)
    {
        if (await Profiles.ReadPromptAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false) is not { } prompt)
        {
            return new SetupResult("The repo's chezmoi config template doesn't ask for a profile.");
        }

        if (!prompt.Choices.Contains(profile, StringComparer.Ordinal))
        {
            return new SetupResult($"{profile} isn't one of the repo's profiles: {string.Join(", ", prompt.Choices)}.");
        }

        // chezmoi reads --promptChoice as comma-separated prompt=answer pairs, keyed by the question's text.
        if (prompt.Prompt.Contains(',') || prompt.Prompt.Contains('='))
        {
            return new SetupResult($"The question in {prompt.Template} has a comma or = in it, which chezmoi can't be given an answer for. Run chezmoi init in a terminal to answer it.");
        }

        // The answer also names this machine's Brewfile.<profile>, so a comma (another pair) or a path can't be one.
        if (!Profiles.IsValidName(profile))
        {
            return new SetupResult($"{profile} can't be a profile: use letters, digits, dots, dashes and underscores. Rename it in {prompt.Template}.");
        }

        // promptChoiceOnce keeps a profile this machine already has, and init still exits 0 (chezmoi 2.73.3), so the
        // answer is read back. If chezmoi kept the old one, --prompt asks again; it asks every *Once question again,
        // so it's only for that case.
        var answer = $"{prompt.Prompt}={profile}";
        var run = await ChezmoiInitAsync(transport, target, sourceDirectory, ["--promptChoice", answer, .. answers ?? []], ct).ConfigureAwait(false);
        if (!run.Ok)
        {
            return InitFailure(run, "chezmoi couldn't save the profile.");
        }

        var saved = await Profiles.ReadMachineProfileAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        if (saved.Problem is null && saved.Profile != profile)
        {
            // --prompt asks the template's other questions again too: each is answered with what this machine has, as
            // the profile's is, or it's refused before anything changes.
            var others = answers is null ? await OtherAnswersAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false) : (answers, null);
            if (others.Problem is { } cantAnswer)
            {
                return new SetupResult(cantAnswer);
            }

            run = await ChezmoiInitAsync(transport, target, sourceDirectory, ["--prompt", "--promptChoice", answer, .. others.Arguments], ct).ConfigureAwait(false);
            if (!run.Ok)
            {
                return InitFailure(run, "chezmoi couldn't change the profile.");
            }

            saved = await Profiles.ReadMachineProfileAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        }

        if (saved.Problem is { } problem)
        {
            return new SetupResult($"chezmoi ran, but couldn't say which profile it saved: {problem}");
        }

        return saved.Profile == profile
            ? new SetupResult(null, $"This machine is the {profile} profile. Nothing has been applied yet.")
            : new SetupResult($"chezmoi kept this machine's profile as {(saved.Profile is { } kept ? Profiles.Printable(kept) : "none")}, not {profile}. Run chezmoi init --prompt in a terminal to change it.");
    }

    /// <summary>Make this machine <paramref name="profile"/>, a profile the repo doesn't offer yet: added to the end of the
    /// profile question's list in its config template (<see cref="Profiles.AddChoice"/>), then answered as
    /// <see cref="ChooseProfileAsync"/> answers it. A name the list has already is just chosen. The template edit is left
    /// uncommitted, as every spec edit is until it's saved; if chezmoi can't save the answer it's put back, except when
    /// 1Password is what's missing (<see cref="SetupResult.NeedsOnePassword"/>), since choosing again after setting it up
    /// needs the name in the list.</summary>
    public static async Task<SetupResult> AddProfileAsync(ITransport transport, TargetInfo target, string sourceDirectory, string profile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (await Profiles.ReadTemplateAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false) is not { } template
            || Profiles.ParsePrompt(template.Text, template.Name) is not { } prompt)
        {
            return new SetupResult("The repo's chezmoi config template doesn't ask for a profile.");
        }

        if (prompt.Choices.Contains(profile, StringComparer.Ordinal))
        {
            return await ChooseProfileAsync(transport, target, sourceDirectory, profile, ct).ConfigureAwait(false);
        }

        var edit = Profiles.AddChoice(template.Text, template.Name, profile);
        if (edit.Problem is { } problem)
        {
            return new SetupResult(problem);
        }

        var path = BackendResults.Combine(sourceDirectory, template.Name, target);
        await transport.WriteFileAsync(path, edit.Text!, ct).ConfigureAwait(false);
        SetupResult chosen;
        try
        {
            chosen = await ChooseProfileAsync(transport, target, sourceDirectory, profile, ct).ConfigureAwait(false);
        }
        catch
        {
            await transport.WriteFileAsync(path, template.Text, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (chosen.Ok)
        {
            return chosen with { Summary = $"Added {profile} to the repo's profiles in {template.Name}; save the repo to keep it. {chosen.Summary}" };
        }

        if (!chosen.NeedsOnePassword)
        {
            await transport.WriteFileAsync(path, template.Text, ct).ConfigureAwait(false);
        }

        return chosen;
    }

    private static async Task<(IReadOnlyList<string> Arguments, string? Problem)> OtherAnswersAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct)
    {
        var template = await Profiles.ReadTemplateAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        var questions = template is { } t ? Profiles.OtherQuestions(t.Text) : [];
        if (questions.Count == 0)
        {
            return ([], null);
        }

        var (json, problem) = await Profiles.ReadDataAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        return json is null ? ([], $"chezmoi couldn't say what this machine's other answers are: {problem}") : Profiles.AnswersFor(questions, json);
    }

    /// <summary>Start a spec repo and draft it from this machine, as <paramref name="profile"/>: the repo's first
    /// profile, which chezmoi then keeps as this machine's. <paramref name="onStep"/> gets what it's doing.</summary>
    public static async Task<SetupResult> CreateFromMachineAsync(
        ITransport transport, TargetInfo target, string sourceDirectory, Action<string>? onStep = null, string profile = Profiles.DefaultProfile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (!Profiles.IsValidName(profile))
        {
            return new SetupResult(profile.Length == 0
                ? "Name this machine's profile first, such as standard."
                : $"{profile} can't be a profile: use letters, digits, dots, dashes and underscores.");
        }

        // The scan first: if it can't say what's installed, nothing has been created to clear up.
        var scan = await ScanAsync(transport, target, onStep, ct).ConfigureAwait(false);
        if (scan.Problem is { } problem)
        {
            return new SetupResult(problem);
        }

        onStep?.Invoke("Starting the repo with chezmoi…");
        var init = await ChezmoiInitAsync(transport, target, sourceDirectory, [], ct).ConfigureAwait(false);
        if (!init.Ok)
        {
            return new SetupResult(Why(init, "chezmoi couldn't start the repo."));
        }

        onStep?.Invoke("Writing the draft…");
        await WriteDraftAsync(transport, target, sourceDirectory, scan, profile, ct).ConfigureAwait(false);

        // chezmoi asks the new template's question once; answer it, so this machine's config says which profile it is.
        // init then writes the config from the template, so a config of the user's own is set aside first, not lost.
        onStep?.Invoke($"Saving this machine as the {profile} profile…");
        var keptAt = await SetConfigAsideAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        var chosen = await ChooseProfileAsync(transport, target, sourceDirectory, profile, ct).ConfigureAwait(false);
        var kept = keptAt is null ? "" : $" Your chezmoi config is now the repo's template; the one you had is at {keptAt}.";
        if (!chosen.Ok)
        {
            return chosen with { Problem = chosen.Problem + kept };
        }

        var dotfiles = scan.Dotfiles.Count == 0 ? "" : $" Found {scan.Dotfiles.Count} dotfile(s) you can add.";
        if (scan.MiseTools is { } tools)
        {
            dotfiles += $" mise's config, one of them, lists {tools} tool(s).";
        }

        // The guide's first page shows this, so it's where the packages step says what was left out.
        var windows = scan.PartsOfWindows.Count == 0 ? "" : " Parts of Windows itself were left out.";
        return new SetupResult(null, $"Drafted from this machine, as the {profile} profile: {scan.Packages} package(s).{windows}{dotfiles}{kept}");
    }

    /// <summary>Move chezmoi's config file, if there is one, to a backup beside it, and say where; null when there was
    /// none. A backup already there is never overwritten.</summary>
    private static async Task<string?> SetConfigAsideAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct)
    {
        var machine = await Profiles.ReadMachineProfileAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        if (machine.ConfigFile is not { } config || await BackUpConfigAsync(transport, config, ct).ConfigureAwait(false) is not { } backup)
        {
            return null;
        }

        await transport.DeleteFileAsync(config, ct).ConfigureAwait(false);
        return backup;
    }

    /// <summary>Copy chezmoi's config file <paramref name="config"/>, if there is one, to a backup beside it, and say
    /// where; null when there was none. A backup already there is never overwritten.</summary>
    internal static async Task<string?> BackUpConfigAsync(ITransport transport, string config, CancellationToken ct)
    {
        if (await transport.ReadFileAsync(config, ct).ConfigureAwait(false) is not { } text)
        {
            return null;
        }

        var backup = $"{config}.before-hermitcrab";
        for (var n = 2; await transport.ReadFileAsync(backup, ct).ConfigureAwait(false) is not null; n++)
        {
            backup = $"{config}.before-hermitcrab-{n}";
        }

        await transport.WriteFileAsync(backup, text, ct).ConfigureAwait(false);
        return backup;
    }

    /// <summary>What's on this machine. A package manager that isn't here leaves its file out; one that's here and
    /// fails is a <see cref="MachineScan.Problem"/>, not an empty list.</summary>
    public static async Task<MachineScan> ScanAsync(ITransport transport, TargetInfo target, Action<string>? onStep = null, CancellationToken ct = default)
    {
        string? brewfile = null;
        string? winget = null;
        var packages = 0;
        string? problem = null;
        IReadOnlyList<string> windowsParts = [];

        if (target.Os == TargetOs.Windows)
        {
            onStep?.Invoke("Asking WinGet what's installed…");
            if (await ExportWingetAsync(transport, target, ct).ConfigureAwait(false) is { } exported)
            {
                var (chosen, parts) = WithoutWindowsParts(exported);
                windowsParts = parts;
                if (chosen.Count > 0)
                {
                    winget = WingetConfiguration(chosen);
                    packages = chosen.Count;
                }
            }
        }
        else
        {
            onStep?.Invoke("Asking Homebrew what's installed…");

            // Named, because a plain dump also asks cargo, go, npm and more, and any one of them failing fails it all.
            var dump = await ToolLocator.RunAsync(transport, ToolLocator.Brew,
                exe => new CommandRequest(exe, ["bundle", "dump", "--file=-", "--formula", "--cask", "--tap", "--mas"])
                {
                    Environment = InstalledScan.QuietBrew,
                    RemovedEnvironment = InstalledScan.NotUnderTmux,
                    Timeout = InstalledScan.Timeout,
                }, ct).ConfigureAwait(false);
            if (dump.Ok && BrewfileParser.Parse(dump.Stdout).Entries.Count is > 0 and var count)
            {
                brewfile = dump.Stdout;
                packages = count;
            }
            else if (!dump.Ok && dump.Failure != CliFailure.NotStarted)
            {
                problem = $"Homebrew couldn't list what's installed: {InstalledScan.BrewErrorLine(dump)}";
            }
        }

        // mise's config is read only to count its tools: it's a dotfile, so it's named for the user to add with the rest.
        int? miseTools = null;
        onStep?.Invoke("Asking whether mise is here…");
        var mise = await ToolLocator.RunAsync(transport, ToolLocator.Mise(target),
            exe => new CommandRequest(exe, ["--version"]) { Timeout = TimeSpan.FromSeconds(20) }, ct).ConfigureAwait(false);
        if (mise.Ok && await transport.ReadFileAsync(BackendResults.Combine(target.HomeDirectory, MiseConfigParser.TargetPath, target), ct).ConfigureAwait(false) is { } config)
        {
            miseTools = MiseConfigParser.Parse(config).Entries.Count;
        }

        onStep?.Invoke("Looking for dotfiles…");
        return new MachineScan(brewfile, winget, await FindDotfilesAsync(transport, target, ct).ConfigureAwait(false), packages, problem, miseTools)
        {
            PartsOfWindows = windowsParts,
        };
    }

    /// <summary>Whether WinGet package <paramref name="id"/> is part of Windows itself, which a draft leaves out: it came
    /// with Windows or with another app, and nobody chose it. Ids are case-insensitive.</summary>
    public static bool IsPartOfWindows(string id) => WindowsParts.Any(p => p.Id.EndsWith('.')
        ? id.StartsWith(p.Id, StringComparison.OrdinalIgnoreCase)
        : string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));

    /// <summary><paramref name="packages"/> split into what a draft lists and the parts of Windows it leaves out, each in
    /// the order winget gave them.</summary>
    public static (IReadOnlyList<(string Id, string Source)> Chosen, IReadOnlyList<string> PartsOfWindows) WithoutWindowsParts(
        IReadOnlyList<(string Id, string Source)> packages) =>
        ([.. packages.Where(p => !IsPartOfWindows(p.Id))], [.. packages.Where(p => IsPartOfWindows(p.Id)).Select(p => p.Id)]);

    /// <summary>The well-known dotfiles that exist here, as paths under the home directory.</summary>
    public static async Task<IReadOnlyList<string>> FindDotfilesAsync(ITransport transport, TargetInfo target, CancellationToken ct = default)
    {
        var dotfiles = new List<string>();
        foreach (var file in WellKnownDotfiles)
        {
            if (await transport.ReadFileAsync(BackendResults.Combine(target.HomeDirectory, file, target), ct).ConfigureAwait(false) is not null)
            {
                dotfiles.Add(file);
            }
        }

        return dotfiles;
    }

    /// <summary>Write the spec repo's files for <paramref name="scan"/>, leaving any file that's already there.
    /// <paramref name="profile"/> is the one profile the config template offers, and the packages go in its files
    /// (<c>Brewfile.&lt;profile&gt;</c>, <c>configuration.&lt;profile&gt;.dsc.yaml</c>), not the shared ones: they're
    /// what one machine has, and a profile added later starts with only what's shared, which is nothing until a
    /// package is added for every machine. The install scripts run a profile's file with no shared one beside it.</summary>
    public static async Task WriteDraftAsync(
        ITransport transport, TargetInfo target, string sourceDirectory, MachineScan scan, string profile = Profiles.DefaultProfile, CancellationToken ct = default)
    {
        await WriteNewAsync(SpecLoader.FileName, Spec(scan)).ConfigureAwait(false);
        await WriteNewAsync(".chezmoiignore",
            $"{SpecLoader.FileName}\n{Workspace.BrewfileName}\n{Workspace.WingetConfigurationName}\n{string.Join("\n", Workspace.ProfileFilePatterns)}\n{FleetFile.DirectoryName}/**\n{RepoFonts.IgnorePattern}\n").ConfigureAwait(false);
        if (await Profiles.ReadPromptAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false) is null)
        {
            await WriteNewAsync(Profiles.TemplateNames[0], Profiles.Template([profile])).ConfigureAwait(false);
        }

        if (scan.Brewfile is { } brewfile)
        {
            await WriteNewAsync(Profiles.BrewfileName(profile), brewfile).ConfigureAwait(false);
            await WriteNewAsync(PackageScriptName + ".sh.tmpl", BrewScript).ConfigureAwait(false);
        }

        if (scan.WingetConfiguration is { } winget)
        {
            await WriteNewAsync(Profiles.WingetConfigurationName(profile), winget).ConfigureAwait(false);
            await WriteNewAsync(PackageScriptName + ".ps1.tmpl", WingetScript).ConfigureAwait(false);
        }

        // Both OSes' scripts: mise's config serves every machine. Each renders empty until the config is in the repo.
        if (scan.MiseTools is not null)
        {
            await WriteNewAsync(MiseScriptName + ".sh.tmpl", MiseScript).ConfigureAwait(false);
            await WriteNewAsync(MiseScriptName + ".ps1.tmpl", MiseWindowsScript).ConfigureAwait(false);
        }

        async Task WriteNewAsync(string relative, string contents)
        {
            var path = BackendResults.Combine(sourceDirectory, relative, target);
            if (await transport.ReadFileAsync(path, ct).ConfigureAwait(false) is null)
            {
                await transport.WriteFileAsync(path, Lf(contents), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary><paramref name="text"/> with LF line endings, for a file HermitCrab writes into the spec repo from its
    /// own templates. They're raw string literals, which take the line endings of the source they were built from (CRLF
    /// on a Windows checkout), and a Mac or Linux can't run a <c>#!/bin/sh</c> script with a carriage return in it.</summary>
    internal static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>The draft <c>hermitcrab.yaml</c>. Packages come from the native files, so it has no items of its
    /// own yet; it says what's there to add.</summary>
    public static string Spec(MachineScan scan)
    {
        var text = new StringBuilder();
        text.Append("# What this machine should have, beyond the packages in the Brewfile and WinGet configuration.\n");
        text.Append("# Drafted by HermitCrab. Add notes, OS settings and manual steps as items below.\n");
        if (scan.MiseTools is { } tools)
        {
            text.Append($"#\n# mise's config lists {tools} tool(s). Add it with the dotfiles below, and HermitCrab checks them as packages.\n");
        }

        if (scan.Dotfiles.Count > 0)
        {
            text.Append("#\n# Dotfiles found here that chezmoi doesn't manage yet. Add the ones you want:\n");
            foreach (var file in scan.Dotfiles)
            {
                text.Append($"#   chezmoi add ~/{file}\n");
            }
        }

        text.Append("items: []\n");
        return text.ToString();
    }

    /// <summary>A WinGet configuration installing <paramref name="packages"/>, in the form the catalog reads.</summary>
    public static string WingetConfiguration(IReadOnlyList<(string Id, string Source)> packages)
    {
        var text = new StringBuilder("properties:\n  configurationVersion: 0.2.0\n  resources:\n");
        foreach (var (id, source) in packages)
        {
            text.Append($"    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: {id}\n      settings:\n        id: {id}\n        source: {source}\n");
        }

        return text.ToString();
    }

    /// <summary>The packages in the JSON <c>winget export</c> writes.</summary>
    public static IReadOnlyList<(string Id, string Source)> ParseWingetExport(string json)
    {
        using var document = JsonDocument.Parse(json);
        var packages = new List<(string, string)>();
        if (!document.RootElement.TryGetProperty("Sources", out var sources))
        {
            return packages;
        }

        foreach (var source in sources.EnumerateArray())
        {
            var name = source.GetProperty("SourceDetails").GetProperty("Name").GetString() ?? "winget";
            foreach (var package in source.GetProperty("Packages").EnumerateArray())
            {
                if (package.GetProperty("PackageIdentifier").GetString() is { Length: > 0 } id)
                {
                    packages.Add((id, name));
                }
            }
        }

        return packages;
    }

    private static async Task<IReadOnlyList<(string Id, string Source)>?> ExportWingetAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        // The Status view's "not in setup" asks winget the same way (InstalledScan).
        if (await InstalledScan.ExportWingetAsync(transport, target, includeVersions: false, ct).ConfigureAwait(false) is not { Json: { } json })
        {
            return null;
        }

        try
        {
            return ParseWingetExport(json);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Task<CliResult> ChezmoiInitAsync(
        ITransport transport, TargetInfo target, string sourceDirectory, IReadOnlyList<string> arguments, CancellationToken ct, IReadOnlyDictionary<string, string>? environment = null) =>
        ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--source", sourceDirectory, "--no-tty", "init", .. arguments]) { Timeout = CloneTimeout, Environment = environment }, ct);

    private static string Why(CliResult run, string fallback) =>
        run.Failure == CliFailure.TimedOut ? $"{fallback} It didn't finish in time." : BackendResults.FirstLine(run.Message(fallback));

    /// <summary>Where the package scripts go: before_, so in a whole apply Homebrew or WinGet installs mise, fnm and the apps
    /// before chezmoi writes a file or runs any other script (<see cref="ScriptOrder"/>).</summary>
    public const string PackageScriptName = ".chezmoiscripts/run_onchange_before_install-packages";

    // run_onchange_: chezmoi re-runs it when the hash in its comment changes, which is what a package fix relies on.
    // brew may not be on the PATH chezmoi was started with (Homebrew's installer doesn't change the profile), so its
    // places go on it, as for mise.
    // The shared file, then this machine's profile's when there is one, each only when the repo has it (stat): a
    // profile's file needs no shared one beside it, and with neither the script does nothing and succeeds. Each file's
    // hash is in the script, so a change to either, or either appearing, runs it again. `and` stops at a machine with no
    // profile, before `.profile` would be an error. Both run even when the first fails, and either failing fails the
    // script: chezmoi records a script that exits 0 as done, and a run_onchange_ one wouldn't run again until a file
    // changed. Scripts drafted before the shared file had its stat include it whatever (RepoActions.ReadsSharedFile).
    internal const string BrewScript = """
        {{ if ne .chezmoi.os "windows" -}}
        #!/bin/sh
        command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        status=0
        {{ if stat (joinPath .chezmoi.sourceDir "Brewfile") -}}
        # Runs again whenever the Brewfile changes: {{ include "Brewfile" | sha256sum }}
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile" --no-upgrade || status=1
        {{ end -}}
        {{ if and (hasKey . "profile") (stat (joinPath .chezmoi.sourceDir (printf "Brewfile.%s" .profile))) -}}
        # And this machine's profile, {{ .profile }}: {{ include (printf "Brewfile.%s" .profile) | sha256sum }}
        brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile.{{ .profile }}" --no-upgrade || status=1
        {{ end -}}
        exit $status
        {{ end -}}

        """;

    internal const string WingetScript = """
        {{ if eq .chezmoi.os "windows" -}}
        $failed = $false
        {{ if stat (joinPath .chezmoi.sourceDir "configuration.dsc.yaml") -}}
        # Runs again whenever the configuration changes: {{ include "configuration.dsc.yaml" | sha256sum }}
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.dsc.yaml" --accept-configuration-agreements
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        {{ end -}}
        {{ if and (hasKey . "profile") (stat (joinPath .chezmoi.sourceDir (printf "configuration.%s.dsc.yaml" .profile))) -}}
        # And this machine's profile, {{ .profile }}: {{ include (printf "configuration.%s.dsc.yaml" .profile) | sha256sum }}
        winget configure -f "{{ .chezmoi.sourceDir }}\configuration.{{ .profile }}.dsc.yaml" --accept-configuration-agreements
        if ($LASTEXITCODE -ne 0) { $failed = $true }
        {{ end -}}
        if ($failed) { exit 1 }
        {{ end -}}

        """;

    /// <summary>Where the mise install scripts go: after_, so in a whole apply mise reads the config chezmoi has just written.</summary>
    internal const string MiseScriptName = ".chezmoiscripts/run_onchange_after_install-mise-tools";

    // mise's config is a dotfile, so its name in the source carries chezmoi's attributes, and `include` needs that
    // name. These are the ones `chezmoi add` gives it (private_ when ~/.config or the file isn't readable by others,
    // .tmpl when added as a template). With none of them in the source, the script renders empty and chezmoi skips it.
    // A template's hash is of what it renders here, so a profile's change to it runs the script again too.
    private const string MiseConfigSource = """
        {{- $config := "" -}}
        {{- range $dir := list "dot_config" "private_dot_config" -}}
        {{- range $mise := list "mise" "private_mise" -}}
        {{- range $file := list "config.toml" "config.toml.tmpl" "private_config.toml" "private_config.toml.tmpl" -}}
        {{- $path := joinPath $dir $mise $file -}}
        {{- if and (not $config) (stat (joinPath $.chezmoi.sourceDir $path)) -}}{{- $config = $path -}}{{- end -}}
        {{- end -}}{{- end -}}{{- end -}}
        """;

    private const string MiseConfigHash =
        """{{ if hasSuffix ".tmpl" $config }}{{ includeTemplate $config $ | sha256sum }}{{ else }}{{ include $config | sha256sum }}{{ end }}""";

    // mise may not be on the PATH chezmoi was started with (an SSH login's lacks ~/.local/bin), so its usual places
    // go on it, as HermitCrab's own check looks there. The command stays `mise install`, which is what the fixer finds.
    internal const string MiseScript = $$$"""
        {{ if ne .chezmoi.os "windows" -}}
        {{{MiseConfigSource}}}
        {{ if $config -}}
        #!/bin/sh
        # Runs again whenever mise's config changes: {{{MiseConfigHash}}}
        command -v mise >/dev/null 2>&1 || PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        exec mise install
        {{ end -}}
        {{ end -}}

        """;

    // chezmoi starts a .ps1 with Windows PowerShell, so it hands itself to pwsh when that's installed, as a setting's
    // script does (RepoActions.SetScript). mise itself isn't in the WinGet configuration (InstallTool.WingetByScript), so
    // the script installs it with a plain winget install when it isn't here. It looks in ~\.local\bin, WinGet's Links
    // folder and the PATH in the registry (WindowsScriptPath) before installing and again after. winget's exit code
    // decides nothing while mise is then found: a second run's winget says it's installed already and fails. Only when
    // mise still isn't found does a real winget failure fail with its own code.
    internal const string MiseWindowsScript = $$$"""
        {{ if eq .chezmoi.os "windows" -}}
        {{{MiseConfigSource}}}
        {{ if $config -}}
        # Runs again whenever mise's config changes: {{{MiseConfigHash}}}
        $ErrorActionPreference = 'Stop'
        if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
            & pwsh -NoProfile -File $PSCommandPath
            exit $LASTEXITCODE
        }
        {{{WindowsScriptPath.Function}}}
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) { Add-RegistryPath "$HOME\.local\bin", "$env:LOCALAPPDATA\Microsoft\WinGet\Links" }
        if (-not (Get-Command mise -ErrorAction SilentlyContinue)) {
            winget install --id jdx.mise -e --source winget --accept-package-agreements --accept-source-agreements
            $winget = $LASTEXITCODE
            Add-RegistryPath
            if (-not (Get-Command mise -ErrorAction SilentlyContinue)) {
                # 0x8A150061 and 0x8A15002B: installed already, and nothing newer to install.
                if ($winget -notin 0, -1978335135, -1978335189) { exit $winget }
                [Console]::Error.WriteLine("WinGet says mise is installed, but mise.exe isn't in any folder on PATH, with the registry's Machine and User PATH read again. It looked in:")
                foreach ($dir in $env:PATH -split ';') { [Console]::Error.WriteLine("  $dir") }
                exit 1
            }
        }
        mise install
        exit $LASTEXITCODE
        {{ end -}}
        {{ end -}}

        """;

    /// <summary>The SHA-256 of each Windows mise script an earlier HermitCrab wrote, with LF line endings: the one before
    /// it installed mise, then the one that looked only in WinGet's Links folder. A repo's script that is exactly one of
    /// them is HermitCrab's to replace (<see cref="IsEarlierMiseWindowsScript"/>); one a person changed isn't.</summary>
    private static readonly string[] EarlierMiseWindowsScripts =
    [
        "8fd25eba942070fa7299d7a09a19cff972cf6867ca06f4ef2e1af2f25a3941d2",
        "5c4d8bf2ce1cf0f625a41d93d36c80020d0c93112bcf6af5518edba63b785d18",
    ];

    /// <summary>Whether <paramref name="text"/> is exactly a Windows mise script an earlier HermitCrab wrote, whatever its
    /// line endings (a Windows checkout may have made them CRLF).</summary>
    internal static bool IsEarlierMiseWindowsScript(string text) =>
        EarlierMiseWindowsScripts.Contains(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Lf(text)))));
}
