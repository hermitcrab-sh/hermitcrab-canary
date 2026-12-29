using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A line the shell profile needs for a tool's installs to be found.</summary>
/// <param name="Tool">Homebrew, mise or fnm.</param>
/// <param name="Line">The line itself. Each one does nothing where its tool isn't installed, so a profile shared with
/// other machines stays harmless there.</param>
public sealed record ShellLine(string Tool, string Line);

/// <summary>Whether chezmoi manages the shell profile.</summary>
public enum ProfileState
{
    /// <summary>chezmoi manages it, in a source file HermitCrab can add a line to.</summary>
    Managed,

    /// <summary>It's on this machine, but chezmoi doesn't manage it.</summary>
    Unmanaged,

    /// <summary>There's no such file here, and chezmoi doesn't manage one.</summary>
    Absent,

    /// <summary>chezmoi manages it in a form a line can't just be added to (encrypted, a modify_ script, a symlink, or
    /// create_, which chezmoi never writes over an existing file).</summary>
    NotEditable,

    /// <summary>The login shell isn't zsh, bash or PowerShell, whose lines HermitCrab knows.</summary>
    UnknownShell,

    /// <summary>PowerShell reads it from a Documents folder outside the home folder, where chezmoi can't write, and
    /// nothing links it back to <c>~\Documents</c> (see <see cref="WindowsFolders.Script"/>).</summary>
    OutsideHome,
}

/// <summary>What the shell profile is missing, and where it would go.</summary>
/// <param name="Profile">The profile, as a person would name it: <c>~/.zshrc</c>.</param>
/// <param name="Target">Its path on this machine.</param>
/// <param name="Source">Its file in the source repo: where chezmoi keeps it, or where it would start to.</param>
/// <param name="State">See <see cref="ProfileState"/>.</param>
/// <param name="Lines">The lines it doesn't have yet. Empty: nothing to do.</param>
public sealed record ShellPlan(string Profile, string Target, string? Source, ProfileState State, IReadOnlyList<ShellLine> Lines)
{
    public bool IsEmpty => Lines.Count == 0;

    /// <summary>The lines, one per line, for a person to add by hand.</summary>
    public string Text => string.Join('\n', Lines.Select(l => l.Line));
}

/// <summary>
/// The lines a shell needs so what mise, fnm and Homebrew installed is on PATH there: <c>mise activate</c>, <c>fnm env</c>
/// and Homebrew's <c>shellenv</c> (Homebrew's installer doesn't add it on Apple silicon or Linux, whose prefixes aren't on
/// PATH by default). The profile is a dotfile, so HermitCrab adds a line to its chezmoi source, never to the file itself,
/// and chezmoi writes it in the same apply as everything else. A profile chezmoi doesn't manage is only changed when the
/// user agrees to start managing it; otherwise the lines are shown for them to add.
///
/// <para>Each line is the one its tool documents (mise: https://mise.jdx.dev/getting-started.html; fnm: its README;
/// Homebrew: https://docs.brew.sh/Installation), behind a test that its tool is there.</para>
/// </summary>
public static class ShellSetup
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);

    // Prefixes whose bin isn't on a new shell's PATH. /usr/local/bin is, so an Intel Mac's Homebrew needs no line.
    private static readonly string[] BrewPrefixes = ["/opt/homebrew", "/home/linuxbrew/.linuxbrew"];

    /// <summary>The profile for this machine's shell, and the lines it lacks for what <paramref name="items"/> installs here.</summary>
    public static async Task<ShellPlan> PlanAsync(
        ITransport transport, TargetInfo target, string sourceDirectory, IReadOnlyList<CatalogItem> items, string? profile = null, CancellationToken ct = default)
    {
        var shell = await ShellAsync(transport, target, ct).ConfigureAwait(false);
        var known = shell is "zsh" or "bash" or "pwsh";
        var syntax = known ? shell : "zsh";
        var windowsPowerShell = shell == "pwsh" && target.Os == TargetOs.Windows;
        var powerShell = windowsPowerShell ? await PowerShellProfileAsync(transport, target, items, profile, ct).ConfigureAwait(false) : default;
        var (relative, sourceName) = shell switch
        {
            "pwsh" => (powerShell.Relative ?? PowerShellProfile, powerShell.Relative ?? PowerShellProfile),
            "bash" => (".bashrc", "dot_bashrc"),
            _ => (".zshrc", "dot_zshrc"),
        };
        var targetPath = BackendResults.Combine(target.HomeDirectory, relative, target);
        var shown = target.Os == TargetOs.Windows ? $"~\\{relative.Replace('/', '\\')}" : $"~/{relative}";
        if (windowsPowerShell && powerShell.Relative is null)
        {
            targetPath = shown = powerShell.Actual!;
        }

        var here = items.Where(i => i.Item.AppliesTo(target.Os) && i.Item.AppliesToProfile(profile)).ToList();
        var wanted = new List<(string Marker, ShellLine Line)>();
        if (target.Os != TargetOs.Windows && here.Any(i => i.Item.Backend == PackageBackend.Brew))
        {
            foreach (var prefix in BrewPrefixes)
            {
                if ((await transport.RunAsync(new CommandRequest($"{prefix}/bin/brew", ["--prefix"]) { Timeout = QueryTimeout }, ct).ConfigureAwait(false)).Ok)
                {
                    wanted.Add(("brew shellenv", BrewLine(prefix)));
                    break;
                }
            }
        }

        if (here.Any(i => i.Item.Backend == PackageBackend.Mise || i.Item is { Kind: ItemKind.Toolchain, Via: ToolchainInstaller.Mise }))
        {
            wanted.Add(("mise activate", MiseLine(shell, syntax)));
        }

        if (here.Any(i => i.Item is { Kind: ItemKind.Toolchain, Via: ToolchainInstaller.Fnm }))
        {
            wanted.Add(("fnm env", new ShellLine("fnm", shell == "pwsh"
                ? "if (Get-Command fnm -ErrorAction SilentlyContinue) { fnm env --use-on-cd --shell powershell | Out-String | Invoke-Expression }"
                : $"command -v fnm >/dev/null 2>&1 && eval \"$(fnm env --use-on-cd --shell {syntax})\"")));
        }

        if (wanted.Count == 0)
        {
            return new ShellPlan(shown, targetPath, null, ProfileState.Absent, []);
        }

        if (!known)
        {
            return new ShellPlan(shell, targetPath, null, ProfileState.UnknownShell, [.. wanted.Select(w => w.Line)]);
        }

        if (windowsPowerShell && powerShell.Relative is null)
        {
            var actual = await transport.ReadFileAsync(targetPath, ct).ConfigureAwait(false);
            return new ShellPlan(shown, targetPath, null, ProfileState.OutsideHome,
                [.. wanted.Where(w => actual is null || !actual.Contains(w.Marker, StringComparison.Ordinal)).Select(w => w.Line)]);
        }

        var managed = await ChezmoiAsync(transport, target, sourceDirectory, ["source-path", targetPath], ct).ConfigureAwait(false);
        string? source;
        ProfileState state;
        string? text;
        if (managed.Ok && managed.Stdout.Trim() is { Length: > 0 } path)
        {
            source = path;
            var name = path.Replace('\\', '/')[(path.Replace('\\', '/').LastIndexOf('/') + 1)..];
            state = name.StartsWith("encrypted_", StringComparison.Ordinal) || name.StartsWith("modify_", StringComparison.Ordinal)
                || name.StartsWith("symlink_", StringComparison.Ordinal) || name.StartsWith("create_", StringComparison.Ordinal)
                ? ProfileState.NotEditable : ProfileState.Managed;
            text = await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        }
        else
        {
            text = await transport.ReadFileAsync(targetPath, ct).ConfigureAwait(false);
            state = text is null ? ProfileState.Absent : ProfileState.Unmanaged;
            source = BackendResults.Combine(sourceDirectory, sourceName, target);
        }

        var lines = wanted.Where(w => text is null || !text.Contains(w.Marker, StringComparison.Ordinal)).Select(w => w.Line).ToList();
        return new ShellPlan(shown, targetPath, source, state, lines);
    }

    /// <summary>What a new shell needs for mise at <paramref name="misePath"/>: with <paramref name="onPath"/> false, the
    /// line that puts its folder on PATH (Homebrew's <c>shellenv</c> for a Homebrew prefix), behind a test that mise is
    /// there, so a profile shared with machines that lack it doesn't put a folder ahead of the system's; then mise's own
    /// activation line, when the profile doesn't have one yet. With the profile they go in, as a person names it. For a
    /// shell whose lines HermitCrab doesn't know (fish, nu), no lines: the caller says where mise is and points to mise's
    /// own docs.</summary>
    public static async Task<(string Profile, IReadOnlyList<ShellLine> Lines, bool KnownShell)> MiseLinesAsync(
        ITransport transport, TargetInfo target, string misePath, bool onPath, CancellationToken ct = default)
    {
        var shell = await ShellAsync(transport, target, ct).ConfigureAwait(false);
        if (shell is not ("zsh" or "bash" or "pwsh"))
        {
            return ($"{shell}'s profile", [], false);
        }

        var (profile, relative) = shell switch
        {
            "pwsh" => ("your PowerShell $PROFILE", PowerShellProfile),
            "bash" => ("~/.bashrc", ".bashrc"),
            _ => ("~/.zshrc", ".zshrc"),
        };
        var profilePath = BackendResults.Combine(target.HomeDirectory, relative, target);
        if (shell == "pwsh" && target.Os == TargetOs.Windows)
        {
            profilePath = (await PowerShellProfileAsync(transport, target, [], null, ct).ConfigureAwait(false)).Actual ?? profilePath;
        }

        var lines = new List<ShellLine>();
        if (!onPath)
        {
            var folder = misePath[..Math.Max(0, misePath.LastIndexOfAny(['/', '\\']))];
            var prefix = BrewPrefixes.FirstOrDefault(p => folder == $"{p}/bin");
            var home = folder.StartsWith(target.HomeDirectory + "/", StringComparison.Ordinal) ? "$HOME" + folder[target.HomeDirectory.Length..] : folder;
            lines.Add(prefix is not null && shell != "pwsh" ? BrewLine(prefix)
                : shell == "pwsh" ? new ShellLine("mise", $"if (Test-Path '{folder}\\mise.exe') {{ $env:PATH = \"{folder};$env:PATH\" }}")
                : new ShellLine("mise", $"[ -x \"{home}/mise\" ] && export PATH=\"{home}:$PATH\""));
        }

        var text = await transport.ReadFileAsync(profilePath, ct).ConfigureAwait(false);
        if (text?.Contains("mise activate", StringComparison.Ordinal) != true)
        {
            lines.Add(MiseLine(shell, shell is "bash" ? "bash" : "zsh"));
        }

        return (profile, lines, true);
    }

    // PowerShell 7's profile for the console, under Documents.
    private const string PowerShellProfile = "Documents/PowerShell/Microsoft.PowerShell_profile.ps1";

    // What the Documents query prints for a PowerShell folder that's a folder of its own, not a link.
    private const string OwnFolder = "<folder>";

    /// <summary>Where PowerShell reads its profile here, which follows Documents wherever Windows has it, and where chezmoi
    /// writes it, relative to the home folder: <c>Documents/PowerShell/…</c> when Documents is the home folder's own, or
    /// when its <c>PowerShell</c> folder is a junction to that one (as the folders script makes it, or will on the next
    /// apply, for a <c>folder: documents</c> item for where it is now); its own place under the home folder (OneDrive's
    /// <c>~\OneDrive\Documents</c>); null when it's outside the home folder and nothing links it back. Where Windows
    /// can't say, the home folder's.</summary>
    private static async Task<(string? Relative, string? Actual)> PowerShellProfileAsync(
        ITransport transport, TargetInfo target, IReadOnlyList<CatalogItem> items, string? profile, CancellationToken ct)
    {
        var home = target.HomeDirectory.TrimEnd('\\', '/');
        var homeDocuments = BackendResults.Combine(home, "Documents", target);
        const string script = "$d = [Environment]::GetFolderPath('MyDocuments'); $d; "
            + "$l = Get-Item -LiteralPath (Join-Path $d 'PowerShell') -Force -ErrorAction SilentlyContinue; "
            + "if ($l -and $l.LinkType) { \"$($l.Target)\".Replace('\\??\\', '') } elseif ($l) { '" + OwnFolder + "' } else { '' }";
        var run = await transport.RunAsync(ShellCommand.For(target, script) with { Timeout = QueryTimeout }, ct).ConfigureAwait(false);
        if (run.Failure == Processes.CliFailure.NotStarted)
        {
            run = await transport.RunAsync(ShellCommand.WindowsPowerShellFallback(script) with { Timeout = QueryTimeout }, ct).ConfigureAwait(false);
        }

        var lines = run.Ok ? run.Stdout.Replace("\r", "", StringComparison.Ordinal).Split('\n') : [];
        var documents = lines.FirstOrDefault()?.Trim() is { Length: > 0 } found ? WindowsFolders.Normalize(found) : homeDocuments;
        var link = lines.Skip(1).FirstOrDefault()?.Trim() ?? "";
        var actual = BackendResults.Combine(documents, "PowerShell/Microsoft.PowerShell_profile.ps1", target);

        // A folder item for where Documents is links it on the next apply, unless a PowerShell folder of its own is in the
        // way: the folders script leaves that alone, so PowerShell would go on reading it.
        var linked = WindowsFolders.SamePath(link, BackendResults.Combine(homeDocuments, "PowerShell", target))
            || link != OwnFolder && items.Any(i => i.Item is { Kind: ItemKind.Folder, Folder: "documents" } folder && folder.AppliesTo(target.Os)
                && folder.AppliesToProfile(profile) && WindowsFolders.SamePath(folder.Path, documents));
        if (WindowsFolders.SamePath(documents, homeDocuments) || linked)
        {
            return (PowerShellProfile, actual);
        }

        return documents.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase)
            ? ($"{documents[(home.Length + 1)..].Replace('\\', '/')}/PowerShell/Microsoft.PowerShell_profile.ps1", actual)
            : (null, actual);
    }

    private static ShellLine BrewLine(string prefix) =>
        new(Prerequisites.Homebrew, $"[ -x {prefix}/bin/brew ] && eval \"$({prefix}/bin/brew shellenv)\"");

    private static ShellLine MiseLine(string shell, string syntax) => new("mise", shell == "pwsh"
        ? "if (Get-Command mise -ErrorAction SilentlyContinue) { (&mise activate pwsh) | Out-String | Invoke-Expression }"
        : $"command -v mise >/dev/null 2>&1 && eval \"$(mise activate {syntax})\"");

    /// <summary>Add the plan's lines to the profile's source, at the end, for chezmoi to write. An unmanaged profile is
    /// added to chezmoi first (<c>chezmoi add</c>, which copies it as it stands), and an absent one starts as a new source
    /// file; only with <paramref name="manage"/>, since either puts a file in the repo every machine gets.</summary>
    public static async Task<SetupResult> ApplyAsync(ITransport transport, TargetInfo target, string sourceDirectory, ShellPlan plan, bool manage, CancellationToken ct = default)
    {
        if (plan.IsEmpty)
        {
            return new SetupResult(null);
        }

        var addByHand = $"Add to {plan.Profile} by hand:\n{plan.Text}";
        switch (plan.State)
        {
            case ProfileState.UnknownShell:
                return new SetupResult($"Your shell is {plan.Profile}, and HermitCrab knows only zsh's, bash's and PowerShell's lines. Set up {string.Join(", ", plan.Lines.Select(l => l.Tool))} for {plan.Profile} as their docs say; in zsh the lines would be:\n{plan.Text}");
            case ProfileState.NotEditable:
                return new SetupResult($"chezmoi keeps {plan.Profile} as {plan.Source}, which a line can't be added to. {addByHand}");
            case ProfileState.OutsideHome:
                return new SetupResult($"PowerShell reads its profile from {plan.Profile}, outside your home folder, where chezmoi can't write. "
                    + $"A `folder: documents` item for where Documents is now links its PowerShell folder back to ~\\Documents\\PowerShell, where chezmoi keeps it. {addByHand}");
            case ProfileState.Unmanaged or ProfileState.Absent when !manage:
                return new SetupResult($"chezmoi doesn't manage {plan.Profile}, so it was left alone. {addByHand}");
            case ProfileState.Unmanaged:
                var added = await ChezmoiAsync(transport, target, sourceDirectory, ["add", plan.Target], ct).ConfigureAwait(false);
                if (!added.Ok)
                {
                    return new SetupResult($"chezmoi couldn't start managing {plan.Profile}: {BackendResults.FirstLine(added.Message("no output"))} {addByHand}");
                }

                break;
        }

        // chezmoi add names the source file itself (it may make it private_ or a template), so it's asked again.
        var source = plan.Source!;
        if (plan.State == ProfileState.Unmanaged
            && await ChezmoiAsync(transport, target, sourceDirectory, ["source-path", plan.Target], ct).ConfigureAwait(false) is { Ok: true } found
            && found.Stdout.Trim() is { Length: > 0 } path)
        {
            source = path;
        }

        var text = await transport.ReadFileAsync(source, ct).ConfigureAwait(false) ?? "";
        var lines = string.Join("", plan.Lines.Select(l => $"# {l.Tool}, added by HermitCrab\n{l.Line}\n"));
        await transport.WriteFileAsync(source, (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + (text.Length == 0 ? "" : "\n") + lines, ct).ConfigureAwait(false);

        var how = plan.State switch
        {
            ProfileState.Unmanaged => $"chezmoi now manages {plan.Profile}, and",
            ProfileState.Absent => $"{plan.Profile} is new in the repo, and",
            _ => "",
        };
        return new SetupResult(null, $"{how} {plan.Profile} gets {string.Join(", ", plan.Lines.Select(l => l.Tool))}'s line{(plan.Lines.Count == 1 ? "" : "s")} when chezmoi applies it. Open a new shell afterwards.".TrimStart());
    }

    // The login shell's name. Windows is PowerShell; elsewhere $SHELL's last part, and with no $SHELL the OS's default.
    private static async Task<string> ShellAsync(ITransport transport, TargetInfo target, CancellationToken ct)
    {
        if (target.Os == TargetOs.Windows)
        {
            return "pwsh";
        }

        var run = await transport.RunAsync(new CommandRequest("/bin/sh", ["-c", "printf '%s' \"${SHELL:-}\""]) { Timeout = QueryTimeout }, ct).ConfigureAwait(false);
        var name = run.Ok ? run.Stdout.Trim()[(run.Stdout.Trim().LastIndexOf('/') + 1)..] : "";
        return name.Length > 0 ? name : target.Os == TargetOs.Linux ? "bash" : "zsh";
    }

    private static Task<Processes.CliResult> ChezmoiAsync(ITransport transport, TargetInfo target, string sourceDirectory, IReadOnlyList<string> arguments, CancellationToken ct) =>
        ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--source", sourceDirectory, "--no-tty", .. arguments]) { Timeout = QueryTimeout }, ct);
}
