using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Search;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Setup;

/// <summary>Where the spec repo stands in git.</summary>
/// <param name="IsRepo">It's a git repo at all.</param>
/// <param name="Changed">How many files have uncommitted changes, leaving out the fleet files checks write.</param>
/// <param name="Remote">The <c>origin</c> remote's URL, or null when there isn't one.</param>
public sealed record RepoState(bool IsRepo, int Changed, string? Remote);

/// <summary>Who git says makes the spec repo's commits: <c>user.name</c> and <c>user.email</c> from any of its config
/// files, each null when none sets it.</summary>
public sealed record GitIdentity(string? Name, string? Email)
{
    public bool IsComplete => Name is not null && Email is not null;
}

/// <summary>A file a package can be added to.</summary>
/// <param name="File">Its name in the repo (<c>Brewfile</c>, <c>Brewfile.work</c>), or "mise's config".</param>
/// <param name="Profile">The profile it's for; null when it's every machine's.</param>
/// <param name="ThisMachine">It applies to this machine: the shared file, or this machine's profile's. Another profile's
/// installs nothing here, and its packages show as "can't check here".</param>
public sealed record PackageDestination(string File, string? Profile, bool ThisMachine = true);

/// <summary>One package for <see cref="RepoActions.AddPackagesAsync"/> to add: what a search found and the file it
/// goes in. A batch may mix package managers, and an app's packages for different OSes (the cask <c>firefox</c>, WinGet's
/// <c>Mozilla.Firefox</c>) are an addition each.</summary>
/// <param name="Package">What the search found.</param>
/// <param name="Destination">One of <see cref="RepoActions.PackageDestinationsAsync"/>'s for it.</param>
public sealed record PackageAddition(PackageHit Package, PackageDestination Destination)
{
    /// <summary>Why it's there, for the detail pane: a package item in <c>hermitcrab.yaml</c>. Nothing goes in the spec
    /// without one or a <see cref="Stage"/>.</summary>
    public string? Note { get; init; }

    /// <summary>mise only: the version to ask for; <c>latest</c> when empty.</summary>
    public string? Version { get; init; }

    /// <summary>brew and WinGet only: the numbered setup stage that installs it, before the ordinary apply; null for none.</summary>
    public int? Stage { get; init; }

    /// <summary>The other OS's package for the same app, which the person confirmed: the pair added with it, or the
    /// package in the repo it's this OS's version of. The Brewfile line is linked to the WinGet package
    /// (<see cref="PackageLinks"/>), so the two show as one. When the repo lists <see cref="Package"/> already, only the
    /// link is written. A Homebrew package's counterpart is a WinGet one and the other way round; null for none.</summary>
    public PackageRef? Counterpart { get; init; }

    /// <summary>The library recipe its item names (<c>recipe: tailscale@1</c>), which the person accepted on the Add
    /// screen: it goes in <c>hermitcrab.yaml</c> with the note and stage, creating the item when there's none. Refused
    /// unless that version fits the package on every OS it's for (<see cref="RecipeMatch.Covers"/>); null for none.</summary>
    public LibraryRef? Recipe { get; init; }
}

/// <summary>
/// What a new user does next with a spec repo: bring in dotfiles, save it, add what chezmoi can't see. Each is an
/// explicit step the user asked for. Failures come back in the tool's words rather than being thrown.
/// </summary>
public sealed partial class RepoActions(Workspace workspace)
{
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PushTimeout = TimeSpan.FromMinutes(2);

    // No credential prompt can be answered from here, so git fails and says why rather than waiting for ever.
    private static readonly Dictionary<string, string> NoPrompts = new() { ["GIT_TERMINAL_PROMPT"] = "0", ["GH_PROMPT_DISABLED"] = "1" };

    private CheckContext Context => workspace.Context;

    /// <summary>The OS of the machine this runs on, which decides the shell a setting's commands are written for.</summary>
    public TargetOs TargetOs => Context.Target.Os;

    /// <summary>Packages a native file lists and the spec doesn't name: what a draft wrote, and what
    /// <see cref="LeaveOutAsync"/> can take out.</summary>
    public IReadOnlyList<CatalogItem> ListedPackages =>
        [.. workspace.AllItems.Where(i => i.Kind == ItemKind.Package && i.Native is not null && !i.InSpec)];

    /// <summary>The spec repo holds at least one dotfile.</summary>
    public bool ManagesDotfiles => workspace.Items.Any(i => i.Kind == ItemKind.Dotfile);

    /// <summary>The ids the spec already has, which a new item's can't be.</summary>
    public IReadOnlySet<string> SpecIds => workspace.AllItems.Where(i => i.InSpec).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The setup stages to choose from: the suggested ones, and those the spec uses on any OS.</summary>
    public IReadOnlyList<SetupStage> Stages =>
        SetupStages.With(workspace.AllItems.Where(i => i.InSpec && i.Item.Stage is not null).Select(i => (i.Item.Stage!.Value, i.Id)));

    /// <summary>How many items this machine's last check found drifted, missing or unable to be checked, from its fleet
    /// file; null when it has never been checked here, as on a machine the repo was just cloned to.</summary>
    public int? NotRightHere => Context.Fleet.Results.Count == 0 ? null
        : Context.Fleet.Results.Values.Count(r => r.State is ItemState.Drifted or ItemState.Missing or ItemState.CheckFailed);

    /// <summary>Well-known dotfiles that exist on this machine and chezmoi doesn't manage yet.</summary>
    public async Task<IReadOnlyList<string>> FindDotfilesAsync(CancellationToken ct = default)
    {
        var managed = workspace.Items.Where(i => i.Kind == ItemKind.Dotfile).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = await RepoSetup.FindDotfilesAsync(Context.Transport, Context.Target, ct).ConfigureAwait(false);
        return [.. found.Where(f => !managed.Contains(f))];
    }

    /// <summary>Take packages out of the Brewfile, WinGet configuration or mise's config, so other machines don't get
    /// them. They stay installed here. Every file is worked out before any is written, and each is read back to prove
    /// that exactly those entries went: anything that can't be taken out cleanly is refused, not guessed at. mise's
    /// config is edited in its source (a template's too), which chezmoi names.</summary>
    public async Task<SetupResult> LeaveOutAsync(IReadOnlyList<CatalogItem> packages, CancellationToken ct = default)
    {
        if (packages.Count == 0)
        {
            return new SetupResult("Nothing to leave out.");
        }

        if (packages.FirstOrDefault(p => p.InSpec || p.Native is null) is { } named)
        {
            return new SetupResult($"{SpecLoader.FileName} names {named.Id} itself; take it out there first.");
        }

        IReadOnlyList<SpecItem> spec = [.. workspace.AllItems.Where(i => i.InSpec).Select(i => i.Item)];
        foreach (var package in packages)
        {
            if (NeededBy(package, spec) is { Count: > 0 } dependents)
            {
                return new SetupResult(NeededProblem(package, dependents));
            }
        }

        var writes = new List<(string Path, string Text)>();
        // Each from the file that lists it: the shared one, or a profile's. Brewfile.Work and Brewfile.work are one
        // file on a Mac's or Windows' disk, so they're one group there: two writes would put back what the first took out.
        var sameFile = Context.Target.Os == TargetOs.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        foreach (var group in packages.GroupBy(p => $"{p.Item.Backend}/{p.Native!.File}", sameFile))
        {
            var first = group.First();
            var (path, updated, problem) = await WithoutNativeEntriesAsync(
                first.Item.Backend, first.Native!.File, [.. group.Select(p => p.Native!.Id)], first.Id, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return new SetupResult(problem);
            }

            writes.Add((path!, updated!));
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        // mise's config is also this machine's: once chezmoi applies it, mise stops putting the tool on PATH here.
        var mise = packages.Any(p => p.Item.Backend == PackageBackend.Mise)
            ? $" chezmoi apply takes it out of ~/{MiseConfigParser.TargetPath} here too, so mise stops providing it."
            : "";
        return new SetupResult(null, packages.Count == 1
            ? $"Left {packages[0].Id} out of the repo. It stays installed on this machine.{mise}"
            : $"Left {packages.Count} packages out of the repo. They stay installed on this machine.{mise}");
    }

    // One native file without the entries ids names, read and checked but not written: the Brewfile or a profile's
    // (file), the WinGet configuration or a profile's, or mise's config in the source chezmoi names, which is refused
    // when it's encrypted. who names the package in what's refused.
    private async Task<(string? Path, string? Text, string? Problem)> WithoutNativeEntriesAsync(
        PackageBackend? backend, string? file, IReadOnlyList<string> ids, string who, CancellationToken ct)
    {
        string name, path;
        if (backend == PackageBackend.Mise)
        {
            if (await MiseConfigSourceAsync(ct).ConfigureAwait(false) is not { } source)
            {
                return (null, null, $"chezmoi couldn't say where ~/{MiseConfigParser.TargetPath} is in the spec repo.");
            }

            if (source.Contains("encrypted_", StringComparison.Ordinal))
            {
                return (null, null, $"mise's config is encrypted in the spec repo; take {who} out with chezmoi edit ~/{MiseConfigParser.TargetPath}.");
            }

            (name, path) = (MiseConfigName, source);
        }
        else
        {
            name = file ?? (backend == PackageBackend.Brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName);
            path = BackendResults.Combine(Context.SourceDirectory, name, Context.Target);
        }

        if (await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not { } text)
        {
            return (null, null, $"There's no {name} in the spec repo.");
        }

        var set = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (updated, problem) = backend switch
        {
            PackageBackend.Brew => WithoutBrewEntries(text, set, name),
            PackageBackend.Mise => WithoutMiseTools(text, set),
            _ => WithoutWingetPackages(text, set, name),
        };
        // The Brewfile's and WinGet's writers take out what they find, which may be nothing.
        if (problem is null && updated == text)
        {
            problem = $"Couldn't find {string.Join(", ", ids)} in {(name == Workspace.BrewfileName ? "the Brewfile" : name)}; edit it by hand.";
        }

        return problem is null ? (path, updated, null) : (null, null, problem);
    }

    // The source file chezmoi writes ~/.config/mise/config.toml from: dot_config/mise/config.toml, a .tmpl, private_….
    internal async Task<string?> MiseConfigSourceAsync(CancellationToken ct)
    {
        var target = BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target);
        var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
            exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "source-path", target]) { Timeout = GitTimeout }, ct).ConfigureAwait(false);
        return run.Ok && run.Stdout.Trim() is { Length: > 0 } path ? path : null;
    }

    /// <summary>mise's config without <paramref name="ids"/>: each tool's own lines, a <c>[tools.&lt;name&gt;]</c> table
    /// with its header. In a template's source a tool must be written out as it renders, or it's refused.</summary>
    internal static (string? Text, string? Problem) WithoutMiseTools(string config, IReadOnlySet<string> ids)
    {
        const string name = "mise's config";
        var before = MiseConfigParser.ReadTools(config);
        var found = before.Where(t => ids.Contains(t.Entry.Id)).ToList();
        if (ids.FirstOrDefault(id => !found.Any(t => string.Equals(t.Entry.Id, id, StringComparison.OrdinalIgnoreCase))) is { } absent)
        {
            return (null, $"Couldn't find {absent} written out in the source of {name}; edit it by hand.");
        }

        var lines = config.Split('\n').ToList();
        var drop = new SortedSet<int>();
        foreach (var (_, first, end) in found)
        {
            for (var at = first; at < end; at++)
            {
                drop.Add(at);
            }
        }

        foreach (var at in drop.Reverse())
        {
            lines.RemoveAt(at);
        }

        var text = string.Join('\n', lines);
        var after = MiseConfigParser.ReadTools(text);
        return after.Any(t => ids.Contains(t.Entry.Id)) || after.Count != before.Count - found.Count
            ? (null, $"Couldn't take that out of {name} cleanly; edit it by hand.")
            : (text, null);
    }

    internal static (string? Text, string? Problem) WithoutBrewEntries(string brewfile, IReadOnlySet<string> ids, string name = Workspace.BrewfileName)
    {
        var before = BrewfileParser.Parse(brewfile).Entries;
        var lines = brewfile.Split('\n').ToList();
        var drop = new SortedSet<int>();
        foreach (var entry in before.Where(e => ids.Contains(e.Id)))
        {
            var at = entry.Location!.Value.Line - 1;
            if (lines[at].TrimEnd().EndsWith(',') || lines[at].TrimEnd().EndsWith('\\'))
            {
                return (null, $"{entry.Id} goes on past its line in the {name}; take it out by hand.");
            }

            drop.Add(at);
        }

        foreach (var at in drop.Reverse())
        {
            lines.RemoveAt(at);
        }

        var text = string.Join('\n', lines);
        var after = BrewfileParser.Parse(text).Entries;
        return after.Any(e => ids.Contains(e.Id)) || after.Count != before.Count - drop.Count
            ? (null, $"Couldn't take that out of the {name} cleanly; edit it by hand.")
            : (text, null);
    }

    internal static (string? Text, string? Problem) WithoutWingetPackages(string yaml, IReadOnlySet<string> ids, string name = Workspace.WingetConfigurationName)
    {
        var before = WingetConfigurationParser.Parse(yaml).Packages;
        var lines = yaml.Split('\n').ToList();
        var drop = new SortedSet<int>();
        foreach (var resource in before.Where(p => ids.Contains(p.PackageId)))
        {
            var (start, end, dash) = ResourceLines(lines, resource);
            if (dash < 0)
            {
                return (null, $"Couldn't find where {resource.PackageId} starts in {name}; edit it by hand.");
            }

            for (var at = start; at < end; at++)
            {
                drop.Add(at);
            }
        }

        foreach (var at in drop.Reverse())
        {
            lines.RemoveAt(at);
        }

        // `resources:` with nothing under it reads as no list at all; say it's an empty one, keeping its comment.
        if (drop.Count > 0 && ResourcesKey(string.Join('\n', lines)) is (var key, YamlScalarNode { Value: null or "", Style: YamlDotNet.Core.ScalarStyle.Plain })
            && BareResourcesKey().IsMatch(lines[key]))
        {
            var colon = lines[key].IndexOf(':') + 1;
            var rest = lines[key][colon..];
            lines[key] = lines[key][..colon] + " []" + (rest.Trim().Length == 0 ? rest.TrimStart(' ', '\t') : rest);
        }

        var text = string.Join('\n', lines);
        var after = WingetConfigurationParser.Parse(text);
        return after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || after.Packages.Any(p => ids.Contains(p.PackageId))
            || after.Packages.Count != before.Count - before.Count(p => ids.Contains(p.PackageId))
            ? (null, $"Couldn't take that out of {name} cleanly; edit it by hand.")
            : (text, null);
    }

    // A resource's lines: its `- resource:` line and everything indented deeper than its dash, less the blank lines
    // after it, which belong to what follows (the gap before the next resource, the file's last newline). Dash is -1
    // when the line it starts on has no dash.
    private static (int Start, int End, int Dash) ResourceLines(List<string> lines, WingetPackageResource resource)
    {
        var start = resource.Location.Line - 1;
        var dash = start >= 0 && start < lines.Count ? lines[start].IndexOf('-') : -1;
        if (dash < 0)
        {
            return (start, start, -1);
        }

        var end = start + 1;
        while (end < lines.Count && (lines[end].Trim().Length == 0 || lines[end].TakeWhile(c => c == ' ').Count() > dash))
        {
            end++;
        }

        while (end > start + 1 && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }

        return (start, end, dash);
    }

    // The 0-based line of a WinGet configuration's `properties.resources` key and its value; null when the YAML doesn't
    // load or has no such key.
    private static (int Line, YamlNode Value)? ResourcesKey(string yaml)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return null;
        }

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root
            || !root.Children.TryGetValue(new YamlScalarNode("properties"), out var properties) || properties is not YamlMappingNode map
            || map.Children.Keys.FirstOrDefault(k => k is YamlScalarNode { Value: "resources" }) is not { } key)
        {
            return null;
        }

        return ((int)key.Start.Line - 1, map.Children[key]);
    }

    // `resources:` with nothing after it but a comment.
    [GeneratedRegex(@"^[ \t]*resources:[ \t]*(#.*)?\r?$")]
    private static partial Regex BareResourcesKey();

    // `resources: []`, the empty list removing the last package leaves, with its comment and a CRLF file's \r.
    [GeneratedRegex(@"^(?<indent>[ \t]*)resources:[ \t]*\[[ \t]*\](?<comment>[ \t]*#[^\r]*)?[ \t]*(?<cr>\r?)$")]
    private static partial Regex EmptyResourcesKey();

    /// <summary><c>chezmoi add</c>: copies each file, as it stands, into the spec repo.</summary>
    public async Task<SetupResult> AddDotfilesAsync(IReadOnlyList<string> files, CancellationToken ct = default)
    {
        if (files.Count == 0)
        {
            return new SetupResult("Tick the files to add first.");
        }

        var paths = files.Select(f => BackendResults.Combine(Context.Target.HomeDirectory, f, Context.Target));
        var run = await ToolLocator.RunAsync(Context.Transport, ToolLocator.Chezmoi(Context.Target),
            exe => new CommandRequest(exe, ["--source", Context.SourceDirectory, "--no-tty", "add", "--", .. paths]) { Timeout = GitTimeout }, ct).ConfigureAwait(false);
        return run.Ok
            ? new SetupResult(null, $"Added {files.Count} dotfile(s) to the spec repo.")
            : new SetupResult(BackendResults.FirstLine(run.Message("chezmoi add failed.")));
    }

    public async Task<RepoState> StateAsync(CancellationToken ct = default)
    {
        var status = await GitAsync(["status", "--porcelain"], ct).ConfigureAwait(false);
        if (!status.Ok)
        {
            return new RepoState(false, 0, null);
        }

        var remote = await GitAsync(["remote", "get-url", "origin"], ct).ConfigureAwait(false);
        // Every check rewrites this machine's fleet file, so counting it would leave the repo changed for good.
        var changed = status.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Count(l => !IsFleetFile(l));
        return new RepoState(true, changed, remote.Ok && remote.Stdout.Trim() is { Length: > 0 } url ? url : null);
    }

    // A porcelain line is "XY path", with the path in quotes if it has spaces.
    internal static bool IsFleetFile(string line) =>
        line.Contains($" {FleetFile.DirectoryName}/", StringComparison.Ordinal) || line.Contains($" \"{FleetFile.DirectoryName}/", StringComparison.Ordinal);

    /// <summary>Commit everything changed in the spec repo. Never pushes.</summary>
    public async Task<SetupResult> CommitAsync(string message, CancellationToken ct = default)
    {
        var added = await GitAsync(["add", "-A"], ct).ConfigureAwait(false);
        if (!added.Ok)
        {
            return new SetupResult(BackendResults.FirstLine(added.Message("git add failed.")));
        }

        var status = await GitAsync(["status", "--porcelain"], ct).ConfigureAwait(false);
        if (status.Ok && status.Stdout.Trim().Length == 0)
        {
            return new SetupResult(null, "Nothing to commit: the repo is up to date.");
        }

        var committed = await GitAsync(["commit", "-m", message], ct).ConfigureAwait(false);
        return committed.Ok
            ? new SetupResult(null, "Committed the spec repo. It's still only on this machine until you push.")
            : new SetupResult(BackendResults.FirstLine(committed.Message("git commit failed.")));
    }

    /// <summary>Push the current branch to <c>origin</c>, adding it as <paramref name="remote"/> if there's none.</summary>
    public async Task<SetupResult> PushAsync(string? remote, CancellationToken ct = default)
    {
        remote = remote?.Trim();
        var state = await StateAsync(ct).ConfigureAwait(false);
        if (state.Remote is null)
        {
            if (string.IsNullOrEmpty(remote))
            {
                return new SetupResult("Type a remote URL first.");
            }

            if (remote.StartsWith('-'))
            {
                return new SetupResult($"{remote} isn't a remote URL.");
            }

            var add = await GitAsync(["remote", "add", "origin", remote], ct).ConfigureAwait(false);
            if (!add.Ok)
            {
                return new SetupResult(BackendResults.FirstLine(add.Message("git remote add failed.")));
            }
        }

        // A private repo on github.com over HTTPS, through gh's sign-in when there is one, with nothing written to ~/.gitconfig.
        var credentials = GitHub.IsHttps(state.Remote ?? remote!) ? GitHub.Credentials(await GitHubAccountAsync(ct).ConfigureAwait(false)) : null;
        var push = await GitAsync(["push", "-u", "origin", "HEAD"], ct, PushTimeout, credentials).ConfigureAwait(false);
        return push.Ok
            ? new SetupResult(null, $"Pushed to {state.Remote ?? remote}. Clone it from the welcome screen on your next machine.")
            : new SetupResult(BackendResults.FirstLine(push.Message("git push failed.")));
    }

    public Task<GitHubAccount> GitHubAccountAsync(CancellationToken ct = default) => GitHub.AccountAsync(Context.Transport, Context.Target, ct);

    /// <summary>Who git says commits here, from every config file it reads (<c>git config --get</c>).</summary>
    public async Task<GitIdentity> IdentityAsync(CancellationToken ct = default)
    {
        var name = await GitAsync(["config", "--get", "user.name"], ct).ConfigureAwait(false);
        var email = await GitAsync(["config", "--get", "user.email"], ct).ConfigureAwait(false);
        return new GitIdentity(name.Ok && name.Stdout.Trim() is { Length: > 0 } n ? n : null, email.Ok && email.Stdout.Trim() is { Length: > 0 } e ? e : null);
    }

    /// <summary>Give the spec repo the name and email git is missing, in its own <c>.git/config</c> (<c>git config
    /// --local</c>): never <c>~/.gitconfig</c>, which the repo may manage, so the next apply finds it as chezmoi left it.
    /// One git already has, from any config file, is never replaced: only what's still missing when this runs is set.</summary>
    public async Task<SetupResult> SetIdentityAsync(string? name, string? email, CancellationToken ct = default)
    {
        name = name?.Trim();
        email = email?.Trim();
        var have = await IdentityAsync(ct).ConfigureAwait(false);
        if (have.Name is null && (string.IsNullOrEmpty(name) || name.Contains('\n') || name.Contains('\r') || name.StartsWith('-')))
        {
            return new SetupResult(string.IsNullOrEmpty(name) ? "Type your name first." : $"{name} can't be a name for git: it can't start with a dash or have more than one line.");
        }

        if (have.Email is null && (string.IsNullOrEmpty(email) || !email.Contains('@') || email.Any(char.IsWhiteSpace) || email.StartsWith('-')))
        {
            return new SetupResult(string.IsNullOrEmpty(email) ? "Type your email first." : $"{email} isn't an email address.");
        }

        foreach (var (key, value) in new[] { ("user.name", have.Name is null ? name : null), ("user.email", have.Email is null ? email : null) })
        {
            if (value is not null && await GitAsync(["config", "--local", key, value], ct).ConfigureAwait(false) is { Ok: false } set)
            {
                return new SetupResult(BackendResults.FirstLine(set.Message($"git config {key} failed.")));
            }
        }

        return new SetupResult(null, "Saved your name and email in this repo's git settings.");
    }

    /// <summary>Create a private GitHub repo called <paramref name="name"/>, make it <c>origin</c> and push. Private
    /// because a dotfiles repo shouldn't go public by accident; anyone who wants that can change it on GitHub.</summary>
    public async Task<SetupResult> CreateGitHubRepoAsync(string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (!RepoName().IsMatch(name))
        {
            return new SetupResult(name.Length == 0 ? "Give the repo a name first." : $"{name} can't be a repo name: use letters, digits, dots, dashes and underscores.");
        }

        // gh's own git push gets its helper through the environment too, so the push asks nothing and writes nothing.
        var credentials = GitHub.Credentials(await GitHubAccountAsync(ct).ConfigureAwait(false));
        var run = await GhAsync(["repo", "create", name, "--private", "--source", Context.SourceDirectory, "--remote", "origin", "--push"], PushTimeout, ct, credentials).ConfigureAwait(false);
        return run.Ok
            ? new SetupResult(null, $"Created {name}, a private repo on GitHub, and pushed to it.")
            : new SetupResult(BackendResults.FirstLine(run.Message("gh repo create failed.")));
    }

    /// <summary>Add a manual step, wish or setting to <c>hermitcrab.yaml</c>. The result is checked with the same
    /// parser that loads it, so a bad entry is refused rather than breaking the next start. A setting needs a
    /// <paramref name="check"/> command, and is limited to this OS because its commands are written for this OS's
    /// shell; the others ignore both. <paramref name="set"/> becomes the chezmoi script that puts a setting in place.
    /// <paramref name="tweak"/> is the library tweak the add screen filled the form from: while the check is still that
    /// tweak's, the item records it and its newest version (<c>tweak: id@2</c>) and its script first saves what was there, which is what makes it
    /// undoable. A setting written by hand, or one whose check was changed, records nothing and can't be undone.
    /// A <paramref name="stage"/> makes a setting a setup checkpoint instead: setup waits at that stage until the check
    /// passes, and nothing sets it, so it can't have a <paramref name="set"/>. <paramref name="launch"/> is what setup
    /// offers to run while it waits, and is a checkpoint's only.</summary>
    public async Task<SetupResult> AddItemAsync(ItemKind kind, string id, string? note, string? check, string? set = null, string? tweak = null,
        int? stage = null, string? launch = null, CancellationToken ct = default)
    {
        id = id.Trim();
        if (id.Length == 0)
        {
            return new SetupResult("Give it an id first.");
        }

        if (kind == ItemKind.Setting && string.IsNullOrWhiteSpace(check))
        {
            return new SetupResult("A setting needs a check command: exit 0 means it's set.");
        }

        if (kind != ItemKind.Setting)
        {
            (stage, launch) = (null, null);
        }

        if (stage is not null && !string.IsNullOrWhiteSpace(set))
        {
            return new SetupResult("Setup only waits for a setting with a stage, so it can't have a set command. Clear one of them.");
        }

        var path = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        var yaml = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "items: []\n";
        var script = kind == ItemKind.Setting && !string.IsNullOrWhiteSpace(set) ? ScriptPath(id, Context.Target.Os) : null;
        // The add screen offers each tweak's newest version, and the item records which it was.
        var newest = TweakCatalog.LibraryFor(Context.Target.Os).FirstOrDefault(t => t.Id == tweak);
        // One done by hand can be a checkpoint too, but given a set command it's the person's own setting.
        var fromLibrary = kind == ItemKind.Setting && newest is not null && (newest.ByHand is null ? stage is null : script is null)
            ? TweakCatalog.ForSetting(new SpecItem(id, kind) { Check = check, Tweak = newest.Id, TweakVersion = newest.Version }, Context.Target.Os)
            : null;
        if (kind == ItemKind.Setting && MachineSetting.Library.Any(t => t.Id == tweak)
            && (fromLibrary?.MachineSlot is null || script is not null || !string.IsNullOrWhiteSpace(launch)))
        {
            return new SetupResult("Administrator settings require the original check and cannot have a script, launch command or stage.");
        }

        var updated = WithItem(yaml, kind, id, note, check, kind == ItemKind.Setting ? Context.Target.Os : null, script, fromLibrary?.Ref.ToString(), stage, launch);
        var parsed = SpecLoader.Parse(updated, path);
        if (parsed.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return new SetupResult(error.Message);
        }

        if (script is not null)
        {
            var scriptFile = BackendResults.Combine(Context.SourceDirectory, script, Context.Target);
            if (await Context.Transport.ReadFileAsync(scriptFile, ct).ConfigureAwait(false) is not null)
            {
                return new SetupResult($"{script} already exists. Give it a different id.");
            }

            // A setting from the library saves what was there before it sets it, for Undo; one written by hand can't.
            var command = set!.Trim();
            if (fromLibrary?.Undo is { } undo)
            {
                command = SettingUndo.SaveScript(undo, Context.Target.Os) + "\n" + command;
            }

            await Context.Transport.WriteFileAsync(scriptFile, SetScript(command, Context.Target.Os), ct).ConfigureAwait(false);
        }

        await Context.Transport.WriteFileAsync(path, updated, ct).ConfigureAwait(false);
        return new SetupResult(null, fromLibrary?.MachineSlot is not null
            ? $"Added {id}. Press f on it to set it; Windows asks for administrator approval."
            : stage is not null
            ? $"Added {id} to {SpecLoader.FileName}. Setup waits at stage {stage} until its check passes."
            : fromLibrary?.ByHand is not null
            ? $"Added {id} to {SpecLoader.FileName}. {OnlyYou}"
            : script is null
            ? $"Added {id} to {SpecLoader.FileName}."
            : $"Added {id} to {SpecLoader.FileName}, with a chezmoi script that sets it.");
    }

    /// <summary>The spec's folder items, in its order: what the Add screen suggests the next one from.</summary>
    public IReadOnlyList<SpecItem> SpecFolders =>
        [.. workspace.Items.Where(i => i.InSpec && i.Kind == ItemKind.Folder).Select(i => i.Item)];

    /// <summary>Add a <c>folder</c> item to <c>hermitcrab.yaml</c>: <paramref name="folder"/> (one of
    /// <see cref="WindowsFolders.Names"/>) goes to <paramref name="path"/> on Windows. Checked with the parser that loads
    /// the spec, so a path Windows can't take, or a folder the spec already puts somewhere, is refused before anything is
    /// written. A Dropbox path has to end in Dropbox, the folder Dropbox makes inside the one chosen in the app: the loader
    /// only warns about one that doesn't, but here it's refused, since it's never where Dropbox is.</summary>
    public async Task<SetupResult> AddFolderAsync(string folder, string path, string id, string? note = null, CancellationToken ct = default)
    {
        if (!WindowsFolders.Names.Contains(folder, StringComparer.Ordinal))
        {
            return new SetupResult($"{folder} isn't a folder HermitCrab knows; it knows {string.Join(", ", WindowsFolders.Names)}.");
        }

        var display = WindowsFolders.Display(folder);
        id = id.Trim();
        path = path.Trim();
        if (id.Length == 0)
        {
            return new SetupResult("Give it an id first.");
        }

        if (path.Length == 0)
        {
            return new SetupResult($"Give it a path, such as C:\\Data\\{display}.");
        }

        if (folder == WindowsFolders.Dropbox && WindowsFolders.IsValidPath(path) && !WindowsFolders.EndsInDropbox(path))
        {
            return new SetupResult($"Dropbox names its folder itself, Dropbox, inside the one you choose in the app: end the path in Dropbox, such as {path.TrimEnd('\\', '/')}\\Dropbox.");
        }

        var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        var yaml = await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n";
        var updated = WithFolder(yaml, id, folder, path, note);
        if (SpecLoader.Parse(updated, specPath).Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return new SetupResult(error.Message);
        }

        await Context.Transport.WriteFileAsync(specPath, updated, ct).ConfigureAwait(false);
        return new SetupResult(null, folder == WindowsFolders.Dropbox
            ? $"Added {id} to {SpecLoader.FileName}. Only Dropbox moves its folder: on Windows, f says how."
            : $"Added {id} to {SpecLoader.FileName}. On Windows, f moves {display} to {path}.");
    }

    /// <summary>A search across this machine's package managers, for <see cref="AddPackageAsync"/> to add what it finds.</summary>
    public PackageSearch NewPackageSearch() => PackageSearch.For(workspace);

    /// <summary>What finds a package's counterpart on the other OS, sharing <paramref name="search"/>'s Homebrew index
    /// when it has one (<see cref="PackagePairing.For"/>).</summary>
    public IPackagePairs NewPackagePairing(PackageSearch? search = null) => PackagePairing.For(workspace, search);

    /// <summary>The OS <paramref name="package"/> is for when it isn't this machine's: <c>Windows</c> for a WinGet
    /// package off Windows, <c>macOS</c> for a cask or an App Store app off a Mac, <c>macOS and Linux</c> for a formula
    /// on Windows; null when it installs here.</summary>
    public string? OtherOs(PackageRef package) => OtherOs(package, TargetOs);

    private static string? OtherOs(PackageRef package, TargetOs os) => package.Kind switch
    {
        PackageSourceKind.Winget when os != TargetOs.Windows => "Windows",
        PackageSourceKind.BrewCask or PackageSourceKind.MasApp when os != TargetOs.MacOS => "macOS",
        PackageSourceKind.BrewFormula when os == TargetOs.Windows => "macOS and Linux",
        _ => null,
    };

    /// <summary>Where the other OS's <paramref name="pair"/> goes when its package goes in <paramref name="main"/>: its
    /// own package manager's file for the same machines (the shared file for the shared file, <c>work</c>'s for
    /// <c>work</c>'s), never installed here. A profile's file needs no shared one beside it, unless the repo's install
    /// script for it is one that reads the shared file whatever (<see cref="ReadsSharedFile"/>): then the pair can't go
    /// in, and the problem says why rather than writing it where it would give it to every machine.</summary>
    public async Task<(PackageDestination? Destination, string? Problem)> PairDestinationAsync(PackageRef pair, PackageDestination main, CancellationToken ct = default) =>
        PairDestination(pair, main, await PackageDestinationsAsync(pair, ct).ConfigureAwait(false));

    /// <summary><see cref="PairDestinationAsync"/> from <paramref name="options"/>, the pair's own
    /// <see cref="PackageDestinationsAsync"/>, for a screen that has them already.</summary>
    public static (PackageDestination? Destination, string? Problem) PairDestination(PackageRef pair, PackageDestination main, IReadOnlyList<PackageDestination> options)
    {
        if (main.Profile is not { } profile)
        {
            return (options[0] with { ThisMachine = false }, null);
        }

        return options.FirstOrDefault(d => d.Profile == profile) is { } same
            ? (same with { ThisMachine = false }, null)
            : (null, NoSharedFile(pair.Id, pair.Backend == PackageBackend.Brew ? Profiles.BrewfileName(profile) : Profiles.WingetConfigurationName(profile),
                options[0].File, "both"));
    }

    /// <summary>Where a package a search found can go: the shared file first, then this machine's profile's file and
    /// each of the repo's other profiles'. A profile's file needs no shared one beside it: the install script runs each
    /// file the repo has. The exception is an install script drafted before that (<see cref="ReadsSharedFile"/>), which
    /// fails without the shared file: with one of those and no shared file, only the shared file is offered. A repo with
    /// no profiles has only the shared file. mise's config has no profile files: a template's <c>if</c> does that.</summary>
    public async Task<IReadOnlyList<PackageDestination>> PackageDestinationsAsync(PackageRef package, CancellationToken ct = default)
    {
        if (package.Backend == PackageBackend.Mise)
        {
            return [new PackageDestination(MiseConfigName, null)];
        }

        var brew = package.Backend == PackageBackend.Brew;
        var shared = new PackageDestination(brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName, null);
        var here = workspace.Profile is { } own && Profiles.IsValidName(own) ? own : null;
        var profiles = Workspace.ProfileFileProfiles(here, workspace.RepoProfiles, [], Context.Target.Os).ToList();
        if (profiles.Count == 0 || await NeedsSharedFileAsync(package.Backend, [], ct).ConfigureAwait(false))
        {
            return [shared];
        }

        return [shared, .. profiles.Select(p => new PackageDestination(brew ? Profiles.BrewfileName(p) : Profiles.WingetConfigurationName(p), p, ThisMachine: p == here))];
    }

    // The names the package scripts have been drafted under, without their .sh.tmpl or .ps1.tmpl: now, and before they
    // ran first (ScriptOrder).
    private static readonly string[] PackageScriptNames = [RepoSetup.PackageScriptName, ".chezmoiscripts/run_onchange_install-packages"];

    /// <summary>Whether <paramref name="script"/> reads the shared file <paramref name="shared"/> (<c>Brewfile</c>,
    /// <c>configuration.dsc.yaml</c>) without asking whether the repo has it, as the install scripts drafted before
    /// <see cref="RepoSetup.BrewScript"/> had its <c>stat</c> did: chezmoi can't render one of those without the file.</summary>
    internal static bool ReadsSharedFile(string script, string shared) =>
        (script.Contains($"\"{shared}\"", StringComparison.Ordinal) || script.Contains($"/{shared}\"", StringComparison.Ordinal)
            || script.Contains($"\\{shared}\"", StringComparison.Ordinal))
        && !script.Contains($"stat (joinPath .chezmoi.sourceDir \"{shared}\")", StringComparison.Ordinal);

    // A profile's file can't go in: the repo, as writes leaves it, has no shared file for backend, and has an install
    // script for it that fails without one.
    private async Task<bool> NeedsSharedFileAsync(PackageBackend backend, List<(string Path, string Text)> writes, CancellationToken ct)
    {
        var brew = backend == PackageBackend.Brew;
        var shared = brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName;
        var sharedPath = BackendResults.Combine(Context.SourceDirectory, shared, Context.Target);
        return Pending(writes, sharedPath) is null && await Context.Transport.ReadFileAsync(sharedPath, ct).ConfigureAwait(false) is null
            && await ScriptReadsSharedFileAsync(backend, writes, ct).ConfigureAwait(false);
    }

    // The repo, as writes leaves it, has an install script for backend that reads the shared file whatever, and fails
    // without it (ReadsSharedFile).
    private async Task<bool> ScriptReadsSharedFileAsync(PackageBackend backend, List<(string Path, string Text)> writes, CancellationToken ct)
    {
        var brew = backend == PackageBackend.Brew;
        var shared = brew ? Workspace.BrewfileName : Workspace.WingetConfigurationName;
        foreach (var name in PackageScriptNames)
        {
            var path = BackendResults.Combine(Context.SourceDirectory, name + (brew ? ".sh.tmpl" : ".ps1.tmpl"), Context.Target);
            if ((Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)) is { } script && ReadsSharedFile(script, shared))
            {
                return true;
            }
        }

        return false;
    }

    // Why a profile's file can't be written beside an install script that fails without the shared file; adding is
    // what choosing every machine adds ("both" for a pair).
    private static string NoSharedFile(string id, string file, string shared, string adding = "it") =>
        $"{id} can't go in {file} yet: the repo has no {shared}, which its install script reads first. Choose every machine to add {adding}.";

    /// <summary>Why <paramref name="package"/> can't go in <paramref name="destination"/> because the repo lists it
    /// already, or null when it can: the shared file is every machine's, so a package there is refused everywhere, and
    /// one in profiles' files is refused for those profiles and the shared file, but can go in another profile's too
    /// (the catalog makes it one item for each profile that lists it).</summary>
    public string? AlreadyListed(PackageHit package, PackageDestination destination)
    {
        if (PackageSearch.Listing(workspace.AllItems, package) is not { } listed)
        {
            return null;
        }

        // No profiles means the shared file lists it (with or without a profile's file too): it's every machine's already.
        if (destination.Profile is { } profile && listed.Item.Profiles.Count > 0)
        {
            return listed.Item.Profiles.Contains(profile, StringComparer.Ordinal) ? $"{package.Id} is already in {destination.File}." : null;
        }

        return $"{package.Id} is already in {PackageSearch.ListedIn(listed)}.";
    }

    // The Python install manager's ids in WinGet: the Store's, and winget's own. Both are its MSIX package.
    private static readonly string[] PythonInstallManagerMsix = ["9NQ7512CXL7T", "Python.PythonInstallManager"];

    /// <summary>Why a WinGet package a search found can't be a unit of the WinGet configuration, or null when it can.
    /// One failing unit fails the whole <c>winget configure</c>, on every machine: the units after it still apply (seen
    /// with winget 1.30, December 2026), but the run exits with an error, so its chezmoi script fails and runs again on
    /// every apply. What's known to fail there is refused, saying how to add it instead:
    /// <list type="bullet">
    /// <item>a tool whose own script installs it (<see cref="InstallTool.WingetByScript"/>: mise, whose VC++ dependency
    /// fails inside <c>winget configure</c>);</item>
    /// <item>Python's install manager as WinGet has it, an MSIX package, which installs only while someone is signed in
    /// at the desktop (the Python toolchain installs it from python.org's MSI instead);</item>
    /// <item>anything from the Microsoft Store, whose apps are mostly MSIX too;</item>
    /// <item>anything from another source, since the configuration installs from <c>winget</c>'s.</item>
    /// </list></summary>
    public static string? WingetRefusal(PackageRef package)
    {
        if (package.Kind != PackageSourceKind.Winget)
        {
            return null;
        }

        var id = package.Id;
        if (RuntimeCatalog.Tools.Values.FirstOrDefault(t => t.WingetByScript && string.Equals(t.Winget, id, StringComparison.OrdinalIgnoreCase)) is { } tool)
        {
            return $"{id} isn't put in the WinGet configuration: inside winget configure its dependencies fail to install. Add a tool from {tool.Name}'s own results instead, and its script installs {tool.Name} with a plain winget install.";
        }

        if (PythonInstallManagerMsix.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            return $"{id} is the Python install manager, an MSIX package: it installs only while someone is signed in at the desktop, and failing would stop the whole WinGet configuration. Add Python as a toolchain installed by the official installer instead, which installs the install manager from python.org's MSI.";
        }

        if (string.Equals(package.Channel, "msstore", StringComparison.OrdinalIgnoreCase))
        {
            return $"{id} comes from the Microsoft Store, whose apps are mostly MSIX packages: those install only while someone is signed in at the desktop, and failing would stop the whole WinGet configuration. Install it from the Store, or add it as a manual step.";
        }

        // The configuration installs from the winget source; an id only another source has wouldn't be found there.
        return !package.FromOtherWingetSource
            ? null
            : $"{id} comes from the {package.Channel} source, but the WinGet configuration installs from winget's, where {id} wouldn't be found, and failing would stop the whole configuration. Install it with winget install --source {package.Channel}, or add it as a manual step.";
    }

    /// <summary>What adding <paramref name="package"/> writes, as its file has it: <c>brew "ripgrep"</c>,
    /// <c>cask "firefox"</c>, <c>mas "Xcode", id: 497799835</c>, <c>ripgrep = "latest"</c>, or a WinGet package's id and
    /// the source it's written with.</summary>
    public static string PackageEntry(PackageRef package, string? version = null) => package.Kind switch
    {
        PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask or PackageSourceKind.MasApp =>
            $"{package.BrewfileWord} \"{package.Id}\"{package.BrewfileOptions}",
        PackageSourceKind.Winget => $"{package.Id} (from winget)",
        _ => $"{package.Id} = \"{(string.IsNullOrWhiteSpace(version) ? "latest" : version.Trim())}\"",
    };

    /// <summary>
    /// Add a package a search found to the file its package manager reads, so the usual fix installs it through
    /// chezmoi: a <c>brew</c> or <c>cask</c> line in the Brewfile or <c>Brewfile.&lt;profile&gt;</c>, a WinGetPackage
    /// resource in the WinGet configuration or a profile's, or a <c>[tools]</c> entry in mise's config (in its source,
    /// with the scripts that run <c>mise install</c> and mise itself in the package file, as a mise toolchain has). A
    /// <paramref name="note"/> or a <paramref name="stage"/> becomes a package item in <c>hermitcrab.yaml</c>. Every file
    /// is worked out and checked before any is written. A package any of the repo's files lists already is refused,
    /// saying which file. One package is <see cref="AddPackagesAsync"/> with one addition.
    /// </summary>
    /// <param name="package">What the search found.</param>
    /// <param name="destination">One of <see cref="PackageDestinationsAsync"/>'s.</param>
    /// <param name="note">Why it's there, for the detail pane; nothing goes in the spec without one or a stage.</param>
    /// <param name="version">mise only: the version to ask for; <c>latest</c> when empty.</param>
    /// <param name="stage">brew and WinGet only: the numbered setup stage that installs it, before the ordinary apply.</param>
    /// <param name="ct">Cancels the reads; once writing starts it finishes.</param>
    public Task<SetupResult> AddPackageAsync(PackageHit package, PackageDestination destination, string? note = null, string? version = null, int? stage = null, CancellationToken ct = default) =>
        AddPackagesAsync([new PackageAddition(package, destination) { Note = note, Version = version, Stage = stage }], ct);

    /// <summary>Why <paramref name="package"/> can't be added to <paramref name="destination"/>, or null when it can:
    /// a name that isn't written like a package's, a WinGet package the configuration can't take
    /// (<see cref="WingetRefusal"/>), or one the repo lists already (<see cref="AlreadyListed"/>). What
    /// <see cref="AddPackagesAsync"/> checks first, for a screen to show before anything is written.</summary>
    public string? PackageRefusal(PackageHit package, PackageDestination destination) =>
        !package.Ref.IsWritable ? $"{package.Id} isn't written like a package name, so it isn't added to {destination.File}."
        : WingetRefusal(package.Ref) ?? AlreadyListed(package, destination);

    /// <summary>
    /// Add every one of <paramref name="additions"/> in one go, for any mix of package managers and files, by the rules
    /// <see cref="AddPackageAsync"/> has for one: each is checked (<see cref="PackageRefusal"/>, a mise version, a stage
    /// its item in <c>hermitcrab.yaml</c> already has otherwise), then every file is worked out and read back, each
    /// package's on top of the ones before it, then each staged package is checked against its file as the whole batch
    /// leaves it, and only then is anything written. So one that can't be added (refused, listed twice, a name its file
    /// has as another kind, a stage its file can't take) leaves every file as it was, and the result says which and why.
    /// Nothing is installed: the usual fix does that.
    /// </summary>
    /// <param name="additions">What to add, in the order it's written.</param>
    /// <param name="ct">Cancels the reads; once writing starts it finishes.</param>
    /// <param name="marks">Another OS's packages to mark as having no version for this one in the same go
    /// (<see cref="MarkNoCounterpartAsync"/>): written with the rest, or not at all.</param>
    public async Task<SetupResult> AddPackagesAsync(IReadOnlyList<PackageAddition> additions, CancellationToken ct = default, IReadOnlyList<ForeignPackage>? marks = null)
    {
        marks ??= [];
        if (additions.Count == 0)
        {
            return marks.Count > 0 ? await MarkNoCounterpartAsync(marks, ct).ConfigureAwait(false) : new SetupResult("There's nothing to add.");
        }

        var versions = new List<string>();
        foreach (var addition in additions)
        {
            // One the repo lists already, with its other OS's package, is only linked to it.
            if ((LinksOnly(addition) ? LinkRefusal(addition) : PackageRefusal(addition.Package, addition.Destination)) is { } refused)
            {
                return new SetupResult(refused);
            }

            var version = string.IsNullOrWhiteSpace(addition.Version) ? "latest" : addition.Version.Trim();
            if (addition.Package.Ref.Backend == PackageBackend.Mise && !MiseVersion().IsMatch(version))
            {
                return new SetupResult($"mise doesn't take {version} as a version: use latest, a number such as 22, or one with a prefix such as lts.");
            }

            versions.Add(version);
        }

        if (additions.GroupBy(a => (a.Package.Ref.Kind, a.Package.Id.ToLowerInvariant())).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return new SetupResult($"{twice.First().Package.Id} is in the list twice; add it once.");
        }

        // A recipe goes only on a package it's for, on every OS the package is for, or setup would check nothing there.
        foreach (var addition in additions.Where(a => a.Recipe is not null))
        {
            var recipe = RecipeCatalog.Find(addition.Recipe!.Value, Library);
            if (recipe is null || !RecipeMatch.Covers(recipe, addition.Package.Ref.Backend, addition.Package.Id, RecipeMatch.OsesOf(addition.Package.Ref, PackageOs(addition))))
            {
                return new SetupResult($"The {addition.Recipe} recipe isn't for {addition.Package.Id} on every OS it installs on, so nothing was added.");
            }
        }

        // The notes and stages, each item going into the spec as the ones before it left it.
        var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        string? spec = null;
        var notesLeftOut = new List<string>();
        var recipesLeftOut = new List<string>();
        var (withNotes, withStages, withRecipes) = (0, 0, 0);
        foreach (var addition in additions.Where(a => (!string.IsNullOrWhiteSpace(a.Note) || a.Stage is not null || a.Recipe is not null) && !LinksOnly(a)))
        {
            var (package, stage) = (addition.Package, addition.Stage);
            var id = package.Id;
            var hasNote = !string.IsNullOrWhiteSpace(addition.Note);
            var yaml = spec ?? await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n";
            if (SpecLoader.Parse(yaml, specPath).Spec?.Items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                // A note can be left out, but a stage decides when setup installs it.
                if (stage is not null && existing.Stage != stage)
                {
                    return new SetupResult($"{SpecLoader.FileName} already has an item called {id}. Set its stage there, or leave Stage empty here.");
                }

                if (hasNote)
                {
                    notesLeftOut.Add(id);
                }

                // The item it has gets the recipe when the recipe is for that item itself (its own backend, id and OSes, so
                // never a mise tool's or an id in another case), and it names none already: one it names stays.
                if (addition.Recipe is { } wanted)
                {
                    var subtype = existing.Backend == package.Ref.Backend && package.Ref.Kind is PackageSourceKind.BrewCask or PackageSourceKind.MasApp
                        ? package.Ref.BrewfileWord
                        : null;
                    if (existing.Kind != ItemKind.Package)
                    {
                        recipesLeftOut.Add($"{SpecLoader.FileName} already has an item called {existing.Id} that isn't a package, so the {wanted} recipe wasn't written on it.");
                    }
                    else if (existing.Recipe is { } named)
                    {
                        recipesLeftOut.Add($"{SpecLoader.FileName}'s item {existing.Id} names {named} already, so it keeps that one.");
                    }
                    else if (RecipeCatalog.Find(wanted, Library) is not { } recipe
                        || !RecipeMatch.Covers(recipe, existing.Backend ?? PackageBackend.Brew, existing.Id, RecipeMatch.OsesOf(existing, subtype)))
                    {
                        var backend = existing.Backend ?? PackageBackend.Brew;
                        var why = !string.Equals(existing.Id, id, StringComparison.Ordinal) ? $"its id is written {existing.Id}"
                            : backend != package.Ref.Backend ? $"it's a {RecipeMatch.BackendName(backend)} package"
                            : "it's for an OS the recipe has nothing for";
                        recipesLeftOut.Add($"{SpecLoader.FileName} already has an item called {existing.Id}, and the {wanted} recipe isn't for it ({why}), so that item is left as it is.");
                    }
                    else
                    {
                        IReadOnlyList<TargetOs> os = existing.Os.Count == 0 && package.Ref.Kind == PackageSourceKind.MasApp ? [TargetOs.MacOS] : existing.Os;
                        var keys = new List<(string Key, string? Value)> { ("recipe", wanted.ToString()) };
                        if (os.Count != existing.Os.Count)
                        {
                            keys.Insert(0, ("os", Counterparts.OsText(os)));
                        }

                        var (withRecipe, problem) = WithKeys(yaml, existing, keys, existing with { Recipe = wanted, Os = os });
                        if (problem is not null)
                        {
                            return new SetupResult(problem);
                        }

                        spec = withRecipe;
                        withRecipes++;
                    }
                }

                continue;
            }

            spec = WithPackage(yaml, id, package.Ref.Backend, addition.Note, stage, PackageOs(addition), addition.Recipe);
            if (SpecLoader.Parse(spec, specPath).Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
            {
                return new SetupResult(error.Message);
            }

            withNotes += hasNote ? 1 : 0;
            withStages += stage is not null ? 1 : 0;
            withRecipes += addition.Recipe is not null ? 1 : 0;
        }

        if (marks.Count > 0)
        {
            var (marked, unmarkable) = WithMarks(spec ?? await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n", marks, TargetOs);
            if (unmarkable is not null)
            {
                return new SetupResult(unmarkable);
            }

            spec = marked;
        }

        // Each package's own entry is the first thing its writer reports; anything after it, and mise itself in the
        // package file, is what it also needed. A file one package changes is what the next one reads (Pending).
        var writes = new List<(string Path, string Text)>();
        var extras = new List<string>();
        var miseSource = new Lazy<Task<string?>>(() => MiseConfigSourceAsync(ct));
        // mise tools last: each puts mise itself in the package file, and Homebrew's mise in the same list would then
        // find it there and add nothing.
        foreach (var i in Enumerable.Range(0, additions.Count).Where(i => !LinksOnly(additions[i])).OrderBy(i => additions[i].Package.Ref.Backend == PackageBackend.Mise))
        {
            var (package, destination) = (additions[i].Package, additions[i].Destination);
            var id = package.Id;
            var written = new List<string>();
            var also = new List<string>();
            var problem = package.Ref.Kind switch
            {
                PackageSourceKind.BrewFormula or PackageSourceKind.BrewCask or PackageSourceKind.MasApp =>
                    await AddBrewEntryAsync(package.Ref.BrewfileWord!, id, destination.File, writes, written, required: true, ct, package.Ref.BrewfileOptions, package.Ref.AppStoreId).ConfigureAwait(false),
                PackageSourceKind.Winget =>
                    await AddWingetPackageAsync(id, writes, written, required: true, ct, destination.File).ConfigureAwait(false),
                _ => await AddMiseToolAsync(id, versions[i], writes, written, ct, miseSource).ConfigureAwait(false)
                    ?? await AddToolPackageAsync(RuntimeCatalog.Tools["mise"], writes, also, ct).ConfigureAwait(false),
            };
            if (problem is not null)
            {
                return new SetupResult(problem);
            }

            if (written.Count == 0)
            {
                return new SetupResult($"{id} is already in {destination.File}.");
            }

            extras.AddRange(written.Skip(1).Concat(also));
        }

        // The links, on the Brewfile lines as the packages above leave them.
        var (linkProblem, links) = await LinkAsync(additions, writes, ct).ConfigureAwait(false);
        if (linkProblem is not null)
        {
            return new SetupResult(linkProblem);
        }

        // Against each file as the whole batch leaves it: a later package can make an earlier one's stage unreadable.
        foreach (var addition in additions.Where(a => a.Stage is not null && !LinksOnly(a)))
        {
            if (StageProblem(addition.Package.Ref, addition.Destination.File, writes) is { } unstaged)
            {
                return new SetupResult(unstaged);
            }
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        if (spec is not null)
        {
            await Context.Transport.WriteFileAsync(specPath, spec, ct).ConfigureAwait(false);
        }

        var added = Enumerable.Range(0, additions.Count).Where(i => !LinksOnly(additions[i])).ToList();
        var summary = LinkedSummary(added.Count == 0 ? ""
            : AddedSummary([.. added.Select(i => additions[i])], [.. added.Select(i => versions[i])], (withNotes, withStages, withRecipes), extras, notesLeftOut, TargetOs, recipesLeftOut), links);
        return new SetupResult(null, marks.Count == 0 ? summary
            : summary.Length == 0 ? MarkedSummary(marks, TargetOs)
            : $"{summary} {MarkedSummary(marks, TargetOs)}");
    }

    // "Added brew "ripgrep" to Brewfile." for one; "Added 3 packages: brew "ripgrep", cask "firefox" to Brewfile;
    // ripgrep = "latest" to mise's config." for several. Then what else was written, and whether f has anything to do.
    // Another OS's package (a pair's) is named apart: "Mozilla.Firefox is for Windows, so nothing installs it here."
    private static string AddedSummary(
        IReadOnlyList<PackageAddition> additions, IReadOnlyList<string> versions, (int Notes, int Stages, int Recipes) items, IReadOnlyList<string> also, IReadOnlyList<string> notesLeftOut,
        TargetOs os, IReadOnlyList<string> recipesLeftOut)
    {
        var otherOs = additions.Where(a => OtherOs(a.Package.Ref, os) is not null).ToList();
        var here = additions.Where(a => OtherOs(a.Package.Ref, os) is null).ToList();
        var summary = new StringBuilder(AddedHere(additions, versions, items, also, here));
        foreach (var group in otherOs.GroupBy(a => (Os: OtherOs(a.Package.Ref, os)!, a.Destination.Profile)))
        {
            var ids = group.Select(a => a.Package.Id).ToList();
            var machines = group.Key.Profile is { } profile ? $"{profile} machines on {group.Key.Os}" : group.Key.Os;
            summary.Append($" {Join(ids)} {(ids.Count == 1 ? "is" : "are")} for {machines}, so nothing installs {(ids.Count == 1 ? "it" : "them")} here.");
        }

        if (notesLeftOut.Count > 0)
        {
            summary.Append(notesLeftOut.Count == 1
                ? $" {SpecLoader.FileName} already has an item called {notesLeftOut[0]}, so the note wasn't added."
                : $" {SpecLoader.FileName} already has items called {string.Join(", ", notesLeftOut)}, so their notes weren't added.");
        }

        foreach (var why in recipesLeftOut)
        {
            summary.Append(' ').Append(why);
        }

        return summary.ToString();

        static string Join(IReadOnlyList<string> ids) => ids.Count == 1 ? ids[0] : $"{string.Join(", ", ids.Take(ids.Count - 1))} and {ids[^1]}";
    }

    // What was added and written, then whether what installs here is installed: the summary before its other OS's part.
    private static string AddedHere(
        IReadOnlyList<PackageAddition> additions, IReadOnlyList<string> versions, (int Notes, int Stages, int Recipes) items, IReadOnlyList<string> also, IReadOnlyList<PackageAddition> here)
    {
        var one = additions.Count == 1;
        var summary = new StringBuilder(one
            ? $"Added {PackageEntry(additions[0].Package.Ref, versions[0])} to {additions[0].Destination.File}"
            : $"Added {additions.Count} packages: " + string.Join("; ", additions.Select((a, i) => (a, Entry: PackageEntry(a.Package.Ref, versions[i])))
                .GroupBy(x => x.a.Destination.File)
                .Select(g => $"{string.Join(", ", g.Select(x => x.Entry))} to {g.Key}")));
        summary.Append(items is (0, 0, 0) ? "."
            : one ? $", with its {ItemParts(items.Notes > 0, items.Stages > 0, items.Recipes > 0)} in {SpecLoader.FileName}."
            : $", with {LibraryText.Join([.. new[] { Count(items.Notes, "note"), Count(items.Stages, "stage"), Count(items.Recipes, "recipe") }.OfType<string>()])} in {SpecLoader.FileName}.");
        if (also.Count > 0)
        {
            summary.Append($" Also wrote {string.Join(", ", also)}.");
        }

        if (here.Count == 0)
        {
            return summary.ToString();
        }

        var elsewhere = here.Where(a => !a.Destination.ThisMachine).Select(a => a.Destination.Profile).Distinct().ToList();
        if (here.Count == 1)
        {
            // "It" is the one package when it's the only one; beside another OS's, it's named.
            var it = one ? "It" : here[0].Package.Id;
            summary.Append(elsewhere.Count > 0
                ? $" Nothing is installed here: {(one ? "it's" : $"{it} is")} for {elsewhere[0]} machines, so here it shows as \"can't check here\"."
                : here[0].Package.Installed == true ? $" {it}{(one ? "'s" : " is")} installed here already." : $" {it} shows as missing until f installs it.");
        }
        else if (elsewhere.Count > 0 && here.All(a => !a.Destination.ThisMachine))
        {
            summary.Append($" Nothing is installed here: they're for {string.Join(" and ", elsewhere)} machines, so here they show as \"can't check here\".");
        }
        else
        {
            var installed = here.Count(a => a.Destination.ThisMachine && a.Package.Installed == true);
            var missing = here.Count(a => a.Destination.ThisMachine) - installed;
            summary.Append(missing == 0 ? " They're installed here already."
                : installed == 0 ? " They show as missing until f installs them."
                : $" {installed} {(installed == 1 ? "is" : "are")} installed here already; the rest show as missing until f installs them.");
            if (elsewhere.Count > 0)
            {
                summary.Append($" The ones for {string.Join(" and ", elsewhere)} machines aren't installed here.");
            }
        }

        return summary.ToString();
    }

    private static string? Count(int count, string what) => count switch
    {
        0 => null,
        1 => $"one {what}",
        _ => $"{count} {what}s",
    };

    private const string MiseConfigName = "mise's config";

    /// <summary>What a package's item in <c>hermitcrab.yaml</c> holds, in words: "note", "stage", "recipe", "note and
    /// stage", "note, stage and recipe"; "note" when it's none of them.</summary>
    public static string ItemParts(bool note, bool stage, bool recipe = false) =>
        LibraryText.Join([.. new[] { note ? "note" : null, stage ? "stage" : null, recipe ? "recipe" : null }.OfType<string>()]) is { Length: > 0 } parts ? parts : "note";


    // The os: an add writes on a package's item: a staged cask or App Store app is macOS's, since Homebrew runs on Linux
    // too but those don't install there, and setup would stop at the stage. So is an App Store app with a recipe, which
    // has nothing for Linux and would show as check failed there. Null for none.
    private static TargetOs? PackageOs(PackageAddition addition) => addition.Package.Ref.Kind switch
    {
        PackageSourceKind.MasApp when addition.Stage is not null || addition.Recipe is not null => TargetOs.MacOS,
        PackageSourceKind.BrewCask when addition.Stage is not null => TargetOs.MacOS,
        _ => null,
    };

    // Setup takes a stage's packages out of the whole file, which a conditional or multi-line Brewfile, or a WinGet
    // dependency, can stop. Found now rather than halfway through setting up a machine.
    private string? StageProblem(PackageRef package, string file, List<(string Path, string Text)> writes)
    {
        if (Pending(writes, BackendResults.Combine(Context.SourceDirectory, file, Context.Target)) is not { } text)
        {
            return null;
        }

        HashSet<string> ids = new([package.Id], StringComparer.OrdinalIgnoreCase);
        try
        {
            _ = package.Backend == PackageBackend.Brew ? PackageStage.Brew(text, ids) : PackageStage.Winget(text, ids);
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or YamlDotNet.Core.YamlException)
        {
            return $"{package.Id} can't have a stage in {file}: {ex.Message}";
        }
    }

    internal static string WithPackage(string yaml, string id, PackageBackend backend, string? note, int? stage = null, TargetOs? os = null, LibraryRef? recipe = null)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        text.Append($"\n  - id: {Quote(id)}\n    kind: package\n    backend: {backend.ToString().ToLowerInvariant()}");
        if (os is { } only)
        {
            text.Append($"\n    os: {only.ToString().ToLowerInvariant()}");
        }

        if (stage is { } number)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n    stage: {number}");
        }

        if (recipe is { } named)
        {
            text.Append($"\n    recipe: {named}");
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            text.Append($"\n    note: {Quote(note.Trim())}");
        }

        return text.Append('\n').ToString();
    }

    /// <summary>
    /// Add a toolchain: <paramref name="runtime"/> at <paramref name="version"/>, installed by <paramref name="via"/>, with
    /// everything that choice needs in the repo. That's the spec item, and then:
    /// <list type="bullet">
    /// <item>mise: the tool under <c>[tools]</c> in mise's config (in its source, a template's too), the scripts that run
    /// <c>mise install</c>, and mise in the package file;</item>
    /// <item>fnm: the scripts that run <c>fnm install</c>, and fnm in the package file;</item>
    /// <item>official: a WinGet resource on Windows, or the installer's script elsewhere. Official means something
    /// different on each OS, so the item is for this one.</item>
    /// </list>
    /// "The package file" is this OS's (the Brewfile, or the WinGet configuration on Windows), created when the repo has
    /// none, and the other OS's too when the repo has it. Every file is worked out and checked before any is written, and
    /// nothing already there is overwritten: a script the repo has is kept as it is. <c>installer</c> picks one of a
    /// choice's installers (<see cref="RuntimeInstall.Variant"/>), null for this OS's default; <c>fnmDefault</c> marks
    /// the toolchain fnm defaults to, where several apply.
    /// </summary>
    public async Task<SetupResult> AddToolchainAsync(
        string runtime, ToolchainInstaller via, string version, string? id = null, string? note = null,
        string? installer = null, bool fnmDefault = false, CancellationToken ct = default)
    {
        var os = Context.Target.Os;
        if (RuntimeCatalog.Find(runtime) is not { } known)
        {
            return new SetupResult($"{runtime} isn't a runtime HermitCrab knows.");
        }

        if (known.Installer(via, os, installer) is not { } install)
        {
            var here = known.Offered(os).Select(RuntimeCatalog.ViaName).ToList();
            return new SetupResult($"{RuntimeCatalog.Describe(via)}{(installer is null ? "" : $" ({installer})")} doesn't install {known.Name} on {RuntimeCatalog.DisplayOs(os)}"
                + (here.Count > 0 ? $"; here it's {string.Join(" or ", here)}." : "."));
        }

        // The spec names the installer only where it isn't the one this OS gets anyway.
        installer = ReferenceEquals(install, known.Installer(via, os)) ? null : install.Variant;

        version = version.Trim();
        if (version.Length == 0)
        {
            return new SetupResult($"Give it a version, such as {known.Versions.FirstOrDefault()}.");
        }

        if (!install.Takes(version))
        {
            var takes = install.Versions.Count == 1 ? install.Versions[0] : $"{string.Join(", ", install.Versions.SkipLast(1))} or {install.Versions[^1]}";
            return new SetupResult($"{install.Owner} has {known.Name} {takes} here, not {version}.");
        }

        id = string.IsNullOrWhiteSpace(id) ? known.Id : id.Trim();
        var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
        var yaml = await Context.Transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n";
        var spec = WithToolchain(yaml, id, known.Id, via, version, via == ToolchainInstaller.Official ? os : null, note, installer, fnmDefault && via == ToolchainInstaller.Fnm);
        if (SpecLoader.Parse(spec, specPath).Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return new SetupResult(error.Message);
        }

        var writes = new List<(string Path, string Text)>();
        var also = new List<string>();
        var problem = await ToolchainFilesAsync(known, install, via, version, writes, also, ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return new SetupResult(problem);
        }

        foreach (var (path, text) in writes)
        {
            await Context.Transport.WriteFileAsync(path, text, ct).ConfigureAwait(false);
        }

        await Context.Transport.WriteFileAsync(specPath, spec, ct).ConfigureAwait(false);
        var summary = new StringBuilder($"Added {id} to {SpecLoader.FileName}: {known.Name} {version} through {install.Owner}.");
        if (also.Count > 0)
        {
            summary.Append($" Also wrote {string.Join(", ", also)}.");
        }

        if (install.Shell is { } shell)
        {
            summary.Append($" Your shell needs {shell}");
        }

        if (install.Sudo)
        {
            summary.Append(" Its installer needs your password, so its fix is run in a terminal; the item says how.");
        }

        if (RuntimeCatalog.MsiFor(install) is not null)
        {
            summary.Append($" {char.ToUpperInvariant(install.Owner[0])}{install.Owner[1..]} comes from an MSI an administrator installs once: its script installs it when it runs elevated, asks through UAC from a terminal, and otherwise skips it, saying what an administrator runs, and the rest goes on.");
        }

        return new SetupResult(null, summary.ToString());
    }

    // What the repo needs for a toolchain's installer, into writes: mise's [tools] entry, the WinGet resource official
    // installs on Windows, or the installer's scripts; then the tool the installer runs (mise, fnm, the Python install
    // manager) in the package file when it isn't there. Adding a toolchain and changing one's installer both use it.
    private async Task<string?> ToolchainFilesAsync(
        Runtime known, RuntimeInstall install, ToolchainInstaller via, string version, List<(string Path, string Text)> writes, List<string> also, CancellationToken ct)
    {
        string? problem;
        switch (via)
        {
            case ToolchainInstaller.Mise:
                problem = await AddMiseToolAsync(known.MiseTool!, version, writes, also, ct).ConfigureAwait(false);
                break;
            case ToolchainInstaller.Official when install.WingetFor(version) is { } package:
                problem = await AddWingetPackageAsync(package, writes, also, required: true, ct).ConfigureAwait(false);
                break;
            default:
                problem = await AddScriptsAsync(ToolchainScripts.For(known, install), writes, also, ct).ConfigureAwait(false);
                break;
        }

        if (problem is null && install.NeedsTool is { } needs && RuntimeCatalog.Tools.TryGetValue(needs, out var tool))
        {
            problem = await AddToolPackageAsync(tool, writes, also, ct).ConfigureAwait(false);
        }

        return problem;
    }

    // The tool's [tools] entry, in the source chezmoi writes mise's config from. A config that's on this machine but not
    // in the repo is the user's own, and chezmoi would overwrite it with one that has only this tool, so that's refused.
    // A batch passes the source it asked chezmoi for once (source), and finds the config an earlier tool of it created
    // among the writes.
    private async Task<string?> AddMiseToolAsync(
        string tool, string version, List<(string Path, string Text)> writes, List<string> also, CancellationToken ct, Lazy<Task<string?>>? chezmoiSource = null)
    {
        var source = await (chezmoiSource?.Value ?? MiseConfigSourceAsync(ct)).ConfigureAwait(false);
        foreach (var candidate in MiseConfigSources.Where(_ => source is null))
        {
            var path = BackendResults.Combine(Context.SourceDirectory, candidate, Context.Target);
            if (Pending(writes, path) is not null || await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not null)
            {
                source = path;
            }
        }

        if (source is null)
        {
            if (await Context.Transport.ReadFileAsync(BackendResults.Combine(Context.Target.HomeDirectory, MiseConfigParser.TargetPath, Context.Target), ct).ConfigureAwait(false) is not null)
            {
                return $"~/{MiseConfigParser.TargetPath} is on this machine but not in the spec repo. Add it first (chezmoi add ~/{MiseConfigParser.TargetPath}), then the toolchain.";
            }

            writes.Add((BackendResults.Combine(Context.SourceDirectory, "dot_config/mise/config.toml", Context.Target), $"[tools]\n{tool} = \"{version}\"\n"));
            also.Add("mise's config");
        }
        else
        {
            if (source.Contains("encrypted_", StringComparison.Ordinal))
            {
                return $"mise's config is encrypted in the spec repo; add {tool} = \"{version}\" under [tools] with chezmoi edit ~/{MiseConfigParser.TargetPath}.";
            }

            var text = Pending(writes, source) ?? await Context.Transport.ReadFileAsync(source, ct).ConfigureAwait(false) ?? "";
            if (MiseConfigParser.ReadTools(text).Select(t => t.Entry).FirstOrDefault(e => string.Equals(e.Id, tool, StringComparison.OrdinalIgnoreCase)) is { } listed)
            {
                if (!listed.Requested.SequenceEqual([version]))
                {
                    return $"mise's config already has {tool}{(listed.Requested.Count > 0 ? $" at {string.Join(" and ", listed.Requested.Select(r => $"\"{r}\""))}" : "")}. Add the toolchain at that version, or change it there first.";
                }
            }
            else
            {
                var (updated, trouble) = WithMiseTool(text, tool, version);
                if (trouble is not null)
                {
                    return trouble;
                }

                Put(writes, source, updated!);
                also.Add($"{tool} in mise's config");
            }
        }

        return await AddScriptsAsync(
            [(RepoSetup.MiseScriptName + ".sh.tmpl", RepoSetup.MiseScript), (RepoSetup.MiseScriptName + ".ps1.tmpl", RepoSetup.MiseWindowsScript)],
            writes, also, ct).ConfigureAwait(false);
    }

    // The names `chezmoi add` gives mise's config in the source, for when chezmoi can't say which it is.
    private static readonly string[] MiseConfigSources =
        [.. from dir in new[] { "dot_config", "private_dot_config" }
            from mise in new[] { "mise", "private_mise" }
            from file in new[] { "config.toml", "config.toml.tmpl", "private_config.toml", "private_config.toml.tmpl" }
            select $"{dir}/{mise}/{file}"];

    /// <summary>mise's config with <paramref name="tool"/> under <c>[tools]</c>, right after its header, or in a new
    /// <c>[tools]</c> table at the end; read back to prove it's there once, at that version, and nothing else moved.</summary>
    internal static (string? Text, string? Problem) WithMiseTool(string config, string tool, string version)
    {
        var before = MiseConfigParser.ReadTools(config);
        var lines = config.Split('\n').ToList();
        var line = $"{(Regex.IsMatch(tool, "^[A-Za-z0-9_-]+$") ? tool : $"\"{tool}\"")} = \"{version}\"";
        var header = lines.FindIndex(l => l.Trim() == "[tools]");
        if (header >= 0)
        {
            lines.Insert(header + 1, line);
        }
        else
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            lines.AddRange(lines.Count == 0 ? ["[tools]", line, ""] : ["", "[tools]", line, ""]);
        }

        var text = string.Join('\n', lines);
        var after = MiseConfigParser.ReadTools(text);
        return after.Count == before.Count + 1 && after.Count(t => t.Entry.Id == tool && t.Entry.Requested.SequenceEqual([version])) == 1
            ? (text, null)
            : (null, $"Couldn't add {tool} to mise's config cleanly; add {line} under [tools] by hand.");
    }

    // fnm or mise itself, in this OS's package file and in the other OS's when the repo has one.
    private async Task<string?> AddToolPackageAsync(InstallTool tool, List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var windows = Context.Target.Os == TargetOs.Windows;
        if (tool.Brew is { } formula)
        {
            var problem = await AddBrewFormulaAsync(formula, writes, also, required: !windows, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return problem;
            }
        }

        return tool.Winget is { } package && !tool.WingetByScript ? await AddWingetPackageAsync(package, writes, also, required: windows, ct).ConfigureAwait(false) : null;
    }

    // A formula line at the end of the Brewfile; a new Brewfile, its install script and its ignore line when there's none
    // and this OS uses it (required), otherwise nothing.
    private Task<string?> AddBrewFormulaAsync(string formula, List<(string, string)> writes, List<string> also, bool required, CancellationToken ct) =>
        AddBrewEntryAsync("brew", formula, Workspace.BrewfileName, writes, also, required, ct);

    // A `brew`, `cask` or `mas` line at the end of the Brewfile or a profile's Brewfile.<profile>, unless that file lists
    // it already as that kind; options follow the name (an App Store app's `, id: 497799835`). A file the repo hasn't got
    // is created when it's needed (required), with what makes chezmoi run it: the install script and the ignore lines. A
    // profile's file needs no shared one beside it, since the install script runs only the files the repo has, unless
    // the repo's script is an older one that reads the shared file whatever: then it's refused, as
    // PackageDestinationsAsync doesn't offer it.
    private async Task<string?> AddBrewEntryAsync(
        string word, string name, string file, List<(string, string)> writes, List<string> also, bool required, CancellationToken ct, string options = "",
        long? appStoreId = null)
    {
        var entry = $"{word} \"{name}\"{options}";
        var label = file == Workspace.BrewfileName ? "the Brewfile" : file;
        if (file != Workspace.BrewfileName && await NeedsSharedFileAsync(PackageBackend.Brew, writes, ct).ConfigureAwait(false))
        {
            return NoSharedFile(name, file, Workspace.BrewfileName);
        }

        var path = BackendResults.Combine(Context.SourceDirectory, file, Context.Target);
        var text = Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (text is null)
        {
            if (!required)
            {
                return null;
            }

            writes.Add((path, entry + "\n"));
            also.Add(file == Workspace.BrewfileName ? $"a Brewfile with {name}" : $"{file} with {name}");
            await AddNewAsync(RepoSetup.PackageScriptName + ".sh.tmpl", RepoSetup.BrewScript, writes, ct).ConfigureAwait(false);
            await IgnoreAsync(Workspace.BrewfileName, writes, ct).ConfigureAwait(false);
            if (file != Workspace.BrewfileName)
            {
                await IgnoreAsync(Workspace.ProfileFilePatterns[0], writes, ct).ConfigureAwait(false);
            }

            return null;
        }

        var entries = BrewfileParser.Parse(text).Entries;
        var same = entries.FirstOrDefault(e => string.Equals(e.Id, name, StringComparison.OrdinalIgnoreCase) || e.Id.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));
        if (same is not null)
        {
            // One name is one item (BrewfileParser keeps the first), so a formula and a cask can't share one.
            return (same.Subtype ?? "brew") == word
                ? null
                : $"{label} has {same.Subtype} \"{same.Id}\" already, and HermitCrab keeps one item per name, so {entry} can't go beside it.";
        }

        // The App Store names an app as it likes, but Homebrew installs it by its number: one number is one app.
        if (appStoreId is { } number && entries.FirstOrDefault(e => e.Subtype == "mas" && e.AppStoreId == number) is { } app)
        {
            return $"{label} has this app already, as mas \"{app.Id}\", so {entry} isn't added beside it.";
        }

        var updated = (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + entry + "\n";
        var after = BrewfileParser.Parse(updated).Entries;
        if (after.Count != entries.Count + 1 || !after.Any(e => e.Id == name && (e.Subtype ?? "brew") == word))
        {
            return $"Couldn't add {name} to {label} cleanly; add {entry} by hand.";
        }

        Put(writes, path, updated);
        also.Add($"{name} in {label}");
        return null;
    }

    // A WinGetPackage resource at the end of the configuration's resources, indented as its others are; a new
    // configuration, its install script and its ignore line when there's none and it's needed (required). A profile's
    // configuration.<profile>.dsc.yaml works the same way, with or without the shared one, as a profile's Brewfile does.
    private async Task<string?> AddWingetPackageAsync(
        string package, List<(string, string)> writes, List<string> also, bool required, CancellationToken ct, string file = Workspace.WingetConfigurationName)
    {
        if (file != Workspace.WingetConfigurationName && await NeedsSharedFileAsync(PackageBackend.Winget, writes, ct).ConfigureAwait(false))
        {
            return NoSharedFile(package, file, Workspace.WingetConfigurationName);
        }

        var path = BackendResults.Combine(Context.SourceDirectory, file, Context.Target);
        var text = Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        if (text is null)
        {
            if (!required)
            {
                return null;
            }

            writes.Add((path, RepoSetup.WingetConfiguration([(package, "winget")])));
            also.Add($"a WinGet configuration with {package}{(file == Workspace.WingetConfigurationName ? "" : $" ({file})")}");
            await AddNewAsync(RepoSetup.PackageScriptName + ".ps1.tmpl", RepoSetup.WingetScript, writes, ct).ConfigureAwait(false);
            await IgnoreAsync(Workspace.WingetConfigurationName, writes, ct).ConfigureAwait(false);
            if (file != Workspace.WingetConfigurationName)
            {
                await IgnoreAsync(Workspace.ProfileFilePatterns[1], writes, ct).ConfigureAwait(false);
            }

            return null;
        }

        var before = WingetConfigurationParser.Parse(text);
        if (before.Packages.Any(p => string.Equals(p.PackageId, package, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        string updated;
        var lines = text.Split('\n').ToList();
        if (ResourcesKey(text) is (var key, YamlSequenceNode { Children.Count: 0 }) && EmptyResourcesKey().Match(lines[key]) is { Success: true } empty)
        {
            // `resources: []`, as removing the last package leaves it: a block list again, under its key, a level
            // deeper, in that line's ending.
            var (indent, cr) = (empty.Groups["indent"].Value + "  ", empty.Groups["cr"].Value);
            lines[key] = $"{empty.Groups["indent"].Value}resources:{empty.Groups["comment"].Value}{cr}";
            lines.InsertRange(key + 1, [$"{indent}- resource: Microsoft.WinGet.DSC/WinGetPackage{cr}", $"{indent}  id: {package}{cr}",
                $"{indent}  settings:{cr}", $"{indent}    id: {package}{cr}", $"{indent}    source: winget{cr}"]);
            updated = string.Join('\n', lines);
        }
        else
        {
            var first = lines.FirstOrDefault(l => l.TrimStart().StartsWith("- resource:", StringComparison.Ordinal));
            var indent = new string(' ', first is null ? 4 : first.TakeWhile(c => c == ' ').Count());
            updated = (text.EndsWith('\n') ? text : text + "\n")
                + $"{indent}- resource: Microsoft.WinGet.DSC/WinGetPackage\n{indent}  id: {package}\n{indent}  settings:\n{indent}    id: {package}\n{indent}    source: winget\n";
        }

        var after = WingetConfigurationParser.Parse(updated);
        if (after.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || after.Packages.Count != before.Packages.Count + 1
            || !after.Packages.Any(p => p.PackageId == package && p.ResourceId == package))
        {
            return $"Couldn't add {package} to {file} cleanly; add a WinGetPackage resource for it by hand.";
        }

        Put(writes, path, updated);
        also.Add($"{package} in {file}");
        return null;
    }

    private async Task<string?> AddScriptsAsync(IReadOnlyList<(string Path, string Text)> scripts, List<(string, string)> writes, List<string> also, CancellationToken ct)
    {
        var added = 0;
        foreach (var (path, text) in scripts)
        {
            added += await AddNewAsync(path, text, writes, ct).ConfigureAwait(false) ? 1 : 0;
        }

        if (added > 0)
        {
            also.Add(added == 1 ? "the chezmoi script that installs it" : "the chezmoi scripts that install it");
        }

        return null;
    }

    // A file only when the repo doesn't have it already, with LF line endings: it's one of HermitCrab's templates.
    internal async Task<bool> AddNewAsync(string relative, string text, List<(string, string)> writes, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, relative, Context.Target);
        if (Pending(writes, path) is not null || await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) is not null)
        {
            return false;
        }

        writes.Add((path, RepoSetup.Lf(text)));
        return true;
    }

    // A new package file must be in .chezmoiignore, or chezmoi copies it into the home directory as a dotfile.
    private async Task IgnoreAsync(string name, List<(string, string)> writes, CancellationToken ct)
    {
        var path = BackendResults.Combine(Context.SourceDirectory, ".chezmoiignore", Context.Target);
        var text = Pending(writes, path) ?? await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false) ?? "";
        if (!text.Split('\n').Any(l => l.Trim() == name))
        {
            Put(writes, path, (text.Length == 0 || text.EndsWith('\n') ? text : text + "\n") + name + "\n");
        }
    }

    private static string? Pending(List<(string Path, string Text)> writes, string path) =>
        writes.LastOrDefault(w => w.Path == path).Text;

    private static void Put(List<(string Path, string Text)> writes, string path, string text)
    {
        writes.RemoveAll(w => w.Path == path);
        writes.Add((path, text));
    }

    internal static string WithToolchain(
        string yaml, string id, string runtime, ToolchainInstaller via, string version, TargetOs? os, string? note, string? installer = null, bool fnmDefault = false)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        text.Append($"\n  - id: {Quote(id)}\n    kind: toolchain\n    runtime: {runtime}\n    via: {RuntimeCatalog.ViaName(via)}\n    version: {Quote(version)}");
        if (installer is not null)
        {
            text.Append($"\n    installer: {installer}");
        }

        if (fnmDefault)
        {
            text.Append("\n    default: true");
        }

        if (os is { } only)
        {
            text.Append($"\n    os: {only.ToString().ToLowerInvariant()}");
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            text.Append($"\n    note: {Quote(note.Trim())}");
        }

        return text.Append('\n').ToString();
    }

    private static string ScriptPath(string id, TargetOs os) =>
        $".chezmoiscripts/run_onchange_{NotScriptName().Replace(id, "-")}.{(os == TargetOs.Windows ? "ps1" : "sh")}.tmpl";

    /// <summary>A chezmoi script that runs <paramref name="command"/> on <paramref name="os"/> and renders empty, which
    /// chezmoi skips, everywhere else. chezmoi starts a <c>.ps1</c> with Windows PowerShell, so it hands itself to
    /// <c>pwsh</c> when that's installed, the same preference the setting's check has.</summary>
    internal static string SetScript(string command, TargetOs os)
    {
        // The script is a template, and a command may hold braces of its own.
        command = command.Replace("{{", "{{ \"{{\" }}", StringComparison.Ordinal);
        return RepoSetup.Lf(os == TargetOs.Windows
            ? $$$"""
                {{ if eq .chezmoi.os "windows" -}}
                $ErrorActionPreference = 'Stop'
                if ($PSVersionTable.PSEdition -ne 'Core' -and (Get-Command pwsh -ErrorAction SilentlyContinue)) {
                    & pwsh -NoProfile -File $PSCommandPath
                    exit $LASTEXITCODE
                }
                {{{command}}}
                exit $LASTEXITCODE
                {{ end -}}

                """
            : $$$"""
                {{ if eq .chezmoi.os "{{{(os == TargetOs.MacOS ? "darwin" : "linux")}}}" -}}
                #!/bin/sh
                set -e
                {{{command}}}
                {{ end -}}

                """);
    }

    internal static string WithItem(string yaml, ItemKind kind, string id, string? note, string? check, TargetOs? os = null, string? apply = null, string? tweak = null,
        int? stage = null, string? launch = null)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        text.Append($"\n  - id: {Quote(id)}\n    kind: {kind.ToString().ToLowerInvariant()}");
        if (os is { } only)
        {
            text.Append($"\n    os: {only.ToString().ToLowerInvariant()}");
        }

        if (stage is { } number)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n    stage: {number}\n    setup-wait: true");
        }

        if (kind == ItemKind.Setting)
        {
            text.Append($"\n    check: {Quote(check!.Trim())}");
        }

        if (stage is not null && !string.IsNullOrWhiteSpace(launch))
        {
            text.Append($"\n    setup-launch: {Quote(launch.Trim())}");
        }

        if (apply is not null)
        {
            text.Append($"\n    apply: {Quote(apply)}");
        }

        if (tweak is not null)
        {
            text.Append($"\n    tweak: {Quote(tweak)}");
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            text.Append($"\n    note: {Quote(note.Trim())}");
        }

        return text.Append('\n').ToString();
    }

    // The path in single quotes, which take a backslash as it is, so it reads as it's typed: 'C:\Data\Documents'.
    internal static string WithFolder(string yaml, string id, string folder, string path, string? note)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        text.Append($"\n  - id: {Quote(id)}\n    kind: folder\n    folder: {folder}\n    path: '{path.Replace("'", "''")}'");
        if (!string.IsNullOrWhiteSpace(note))
        {
            text.Append($"\n    note: {Quote(note.Trim())}");
        }

        return text.Append('\n').ToString();
    }

    private static string Quote(string value) => $"\"{value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";

    [GeneratedRegex(@"^items:\s*\[\s*\]\s*$", RegexOptions.Multiline)]
    private static partial Regex EmptyItems();

    [GeneratedRegex(@"[^A-Za-z0-9_-]")]
    private static partial Regex NotScriptName();

    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.-]*$")]
    private static partial Regex RepoName();

    // What mise's [tools] takes: latest, 22, 3.14.1, lts, prefix:1.2, ref:main, sub-1:latest. It goes inside quotes in TOML.
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:+@/-]*$")]
    private static partial Regex MiseVersion();

    private Task<Processes.CliResult> GhAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? extra = null) =>
        ToolLocator.RunAsync(Context.Transport, ToolLocator.Gh(Context.Target),
            exe => new CommandRequest(exe, arguments) { Timeout = timeout, Environment = GitHub.With(NoPrompts, extra) }, ct);

    private Task<Processes.CliResult> GitAsync(IReadOnlyList<string> arguments, CancellationToken ct, TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? extra = null) =>
        Context.Transport.RunAsync(new CommandRequest("git", ["-C", Context.SourceDirectory, .. arguments])
        {
            Timeout = timeout ?? GitTimeout,
            Environment = GitHub.With(NoPrompts, extra),
        }, ct);
}
