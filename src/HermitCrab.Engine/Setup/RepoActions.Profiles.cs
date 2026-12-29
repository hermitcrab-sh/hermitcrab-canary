using System.Text.Json;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Setup;

/// <summary>What turning profiles on would write, worked out without changing anything, or why it can't be done.</summary>
/// <param name="Profile">This machine's profile, the question's one choice.</param>
/// <param name="Template">The config template it writes, such as <c>.chezmoi.toml.tmpl</c>.</param>
/// <param name="Before">The template as it is; null when the repo has none, and it's made from chezmoi's config.</param>
/// <param name="After">The template as it will be.</param>
/// <param name="ConfigFile">chezmoi's config file, which <c>chezmoi init</c> writes again from the template.</param>
/// <param name="HasConfig">The config file exists, so it's backed up first.</param>
/// <param name="Changes">Each line added (<c>+ </c>) or replaced (<c>- </c>) in the template, against what it's made from.</param>
/// <param name="Answers">The flags that answer the template's other questions with this machine's values.</param>
/// <param name="MachineValues">Lines copied from chezmoi's config that hold this machine's values, which become every
/// machine's.</param>
/// <param name="Problem">Why it can't be done; nothing else is set then.</param>
public sealed record EnableProfilesPlan(
    string Profile, string Template, string? Before, string After, string ConfigFile, bool HasConfig,
    IReadOnlyList<string> Changes, IReadOnlyList<string> Answers, IReadOnlyList<string> MachineValues, string? Problem = null)
{
    public static EnableProfilesPlan Refused(string profile, string problem) => new(profile, "", null, "", "", false, [], [], [], problem);

    /// <summary>The init that answers the question, as it will run.</summary>
    public string Command => $"chezmoi init --promptChoice \"{Profiles.DefaultPrompt}={Profile}\"{string.Concat(Answers.Select((a, i) => i % 2 == 0 ? $" {a}" : $" \"{a}\""))}";
}

/// <summary>What moving the shared packages into one profile's files would write, worked out without changing anything,
/// or why it can't be done.</summary>
/// <param name="Profile">The profile they go to.</param>
/// <param name="Writes">Each file's new text, read back.</param>
/// <param name="Removed">The shared files left with nothing to install, which are deleted; <see cref="EditWrite.After"/>
/// is empty.</param>
/// <param name="Changes">What moves where, in a person's words.</param>
/// <param name="Packages">How many packages move.</param>
/// <param name="Problem">Why it can't be done; nothing else is set then.</param>
public sealed record MoveSharedPlan(
    string Profile, IReadOnlyList<EditWrite> Writes, IReadOnlyList<EditWrite> Removed, IReadOnlyList<string> Changes, int Packages, string? Problem = null)
{
    internal static MoveSharedPlan Refused(string profile, string problem) => new(profile, [], [], [], 0, problem);
}

public sealed partial class RepoActions
{
    /// <summary>Work out moving every package in the shared Brewfile and WinGet configuration into
    /// <paramref name="profile"/>'s files, changing nothing: for a repo whose packages went in the shared files (drafted
    /// before drafts used the profile's, or there before profiles were on), so that another profile stops getting them.
    /// Each is moved as the edit form's For moves one (<see cref="MoveBrewLine"/>, <see cref="MoveWingetResource"/>), its
    /// comment and link with it. A shared file left with nothing in it at all (comments and blank lines, an empty
    /// resources list) is deleted, unless an install script drafted before the shared file was optional, or any other
    /// script or template of the repo's, names it. Refused, with nothing changed, when the name isn't one of the repo's
    /// profiles, there's nothing shared, or any one package can't be moved as the edit form's For would refuse it (listed
    /// in a profile's file too, its profiles named in hermitcrab.yaml, its pair in another profile's file), or a shared
    /// file isn't plain enough to take apart line by line (a Brewfile condition, WinGet resources that depend on each
    /// other).</summary>
    public async Task<MoveSharedPlan> PlanMoveSharedPackagesAsync(string profile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (!workspace.RepoProfiles.Contains(profile, StringComparer.Ordinal) || !Profiles.IsValidName(profile))
        {
            return MoveSharedPlan.Refused(profile, $"{Profiles.Printable(profile)} isn't one of the repo's profiles ({string.Join(", ", workspace.RepoProfiles.Where(Profiles.IsValidName))}), so nothing changed.");
        }

        var texts = new Dictionary<PackageBackend, string>();
        foreach (var backend in new[] { PackageBackend.Brew, PackageBackend.Winget })
        {
            if (await Context.Transport.ReadFileAsync(RepoPath(SharedFile(backend)), ct).ConfigureAwait(false) is { } text)
            {
                texts[backend] = text;
            }
        }

        // A linked pair is one item, the other OS's package its Linked: each side is checked and moved, with its other side.
        var sides = workspace.AllItems
            .Where(i => i.Kind == ItemKind.Package)
            .SelectMany(i => new[] { (Side: i, Other: i.Linked), (Side: i.Linked, Other: (CatalogItem?)i) })
            .Where(p => p.Side is { Native: not null, Item.Backend: PackageBackend.Brew or PackageBackend.Winget })
            .Select(p => (Side: p.Side!, p.Other))
            .DistinctBy(p => (object)p.Side, ReferenceEqualityComparer.Instance)
            .ToList();

        // One a profile's file lists that the shared file lists too: the catalog has it in the profile's file, so it
        // wouldn't move, and its shared line would go on giving it to every profile.
        foreach (var (side, _) in sides.Where(p => p.Side.Native!.File is not null))
        {
            var backend = side.Item.Backend!.Value;
            if (texts.GetValueOrDefault(backend) is { } text && Lists(backend, text, side.Native!))
            {
                return MoveSharedPlan.Refused(profile, $"{EntryOf(side)} is in both {Label(SharedFile(backend))} and {side.Native!.File}, so it can't move with the rest; take it out of one first. Nothing changed.");
            }
        }

        // Every line of the shared files must be some item's own shared entry, or it would stay shared without a word: the
        // catalog can fold a shared line into an item it has in a profile's file (hermitcrab.yaml's docker as both
        // cask "docker" here and brew "some/tap/docker" there), or into another shared line of the same name.
        var claimed = workspace.AllItems.SelectMany(i => new[] { i, i.Linked }.OfType<CatalogItem>())
            .Where(i => i.Native is { File: null }).Select(i => i.Native!).ToList();
        foreach (var (backend, text) in texts)
        {
            var lines = backend == PackageBackend.Brew
                ? BrewfileParser.Declarations(text).Select(e => (e.Id, Word: e.Subtype ?? "brew"))
                : WingetConfigurationParser.Parse(text).Packages.Select(p => (Id: p.PackageId, Word: "winget"));
            foreach (var (id, word) in lines)
            {
                if (!claimed.Any(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase) && (backend == PackageBackend.Winget || (n.Subtype ?? "brew") == word)))
                {
                    var entry = backend == PackageBackend.Brew ? $"{word} \"{id}\"" : id;
                    return MoveSharedPlan.Refused(profile, $"{entry} in {Label(SharedFile(backend))} isn't a package of its own to HermitCrab (another line of the same name stands for it), so it wouldn't move and would stay shared. Nothing changed; move it by hand, or take one of the two lines out.");
                }
            }
        }

        var shared = sides.Where(p => p.Side.Native!.File is null).ToList();
        if (shared.Count == 0)
        {
            return MoveSharedPlan.Refused(profile, "No package is in the shared Brewfile or WinGet configuration, so there's nothing to move.");
        }

        // What the edit form's For refuses for one package, it refuses for all of them: listed in any profile's file as
        // well (that profile would go on getting it from its own), its profiles named in hermitcrab.yaml, its pair split.
        var spec = await Context.Transport.ReadFileAsync(RepoPath(SpecLoader.FileName), ct).ConfigureAwait(false) ?? "";
        // Each package file read once, not once per package: the transport may be another machine.
        var read = new Dictionary<string, Task<string?>>(StringComparer.Ordinal);
        Task<string?> ReadOnce(string path) => read.TryGetValue(path, out var text) ? text : read[path] = Context.Transport.ReadFileAsync(path, ct);
        foreach (var (side, other) in shared)
        {
            var backend = side.Item.Backend!.Value;
            if ((await ListingFilesAsync(backend, side.Native!, ReadOnce).ConfigureAwait(false))
                .FirstOrDefault(f => f != SharedFile(backend)) is { } alsoIn)
            {
                return MoveSharedPlan.Refused(profile, $"{EntryOf(side)} is in both {Label(SharedFile(backend))} and {alsoIn}, so it can't move with the rest; take it out of one first. Nothing changed.");
            }

            if (SpecEntry(spec, side.Id) is { Profiles.Count: > 0 } entry && !entry.Profiles.SequenceEqual([profile]))
            {
                return MoveSharedPlan.Refused(profile, $"{SpecLoader.FileName} names {side.Id}'s profiles itself (profiles: [{string.Join(", ", entry.Profiles)}]), so it doesn't move with the rest; change them there first. Nothing changed.");
            }

            if (other?.Native is { File: { } otherFile } otherNative && otherNative.Profile != profile)
            {
                return MoveSharedPlan.Refused(profile, $"{side.Id} is linked to {other.Id}, which is in {otherFile}, so moving it to {profile}'s file would split the pair. Nothing changed; move them with the edit form's For.");
            }
        }

        foreach (var backend in shared.Select(p => p.Side.Item.Backend!.Value).Distinct())
        {
            if (texts.GetValueOrDefault(backend) is { } text && NotPlain(backend, text) is { } why)
            {
                return MoveSharedPlan.Refused(profile, why);
            }
        }

        var work = new EditWork(profile);
        foreach (var (item, _) in shared)
        {
            var file = item.Item.Backend == PackageBackend.Brew ? Profiles.BrewfileName(profile) : Profiles.WingetConfigurationName(profile);
            if (await MoveAsync(item, file, work, ct).ConfigureAwait(false) is { } problem)
            {
                return MoveSharedPlan.Refused(profile, $"{problem} Nothing changed.");
            }
        }

        var changes = new List<string>();
        var removed = new List<EditWrite>();
        foreach (var backend in new[] { PackageBackend.Brew, PackageBackend.Winget })
        {
            var count = shared.Count(p => p.Side.Item.Backend == backend);
            if (count == 0)
            {
                continue;
            }

            var from = SharedFile(backend);
            var path = RepoPath(from);
            var to = backend == PackageBackend.Brew ? Profiles.BrewfileName(profile) : Profiles.WingetConfigurationName(profile);
            string? kept = null;
            var emptied = false;
            if (Pending(work.Writes, path) is { } left && Empty(backend, left))
            {
                kept = await ScriptReadsSharedFileAsync(backend, work.Writes, ct).ConfigureAwait(false) ? "an install script HermitCrab drafted earlier reads it"
                    : await ScriptsNamingAsync(from, ct).ConfigureAwait(false) is not { } naming ? "git couldn't say whether one of the repo's scripts reads it"
                    : naming.Count > 0 ? $"{naming[0]} names it"
                    : null;
                emptied = kept is null;
            }

            if (emptied)
            {
                work.Writes.RemoveAll(w => w.Path == path);
                removed.Add(new EditWrite(from, path, await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false), ""));
            }

            changes.Add($"{count} package(s) from {from} to {to}{(emptied ? $", and {from} is deleted, with nothing left in it" : kept is not null ? $", and {from} stays, with no packages, as {kept}" : "")}");
        }

        var writes = new List<EditWrite>();
        foreach (var (path, text) in work.Writes)
        {
            var before = await Context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false);
            if (before != text)
            {
                writes.Add(new EditWrite(Name(path), path, before, text));
            }
        }

        // What else the move writes, which the yes covers too: the install script a repo without one gets, and the
        // profiles' files in .chezmoiignore.
        var packageFiles = new[] { PackageBackend.Brew, PackageBackend.Winget }
            .SelectMany(b => new[] { SharedFile(b), b == PackageBackend.Brew ? Profiles.BrewfileName(profile) : Profiles.WingetConfigurationName(profile) })
            .ToHashSet(StringComparer.Ordinal);
        foreach (var write in writes.Where(w => !packageFiles.Contains(w.File)))
        {
            changes.Add(write.File.EndsWith(".sh.tmpl", StringComparison.Ordinal) && write.Before is null
                    ? $"{write.File} is new: the chezmoi script that, at each Mac or Linux machine's next apply, installs the shared Brewfile and that machine's profile's"
                : write.File.EndsWith(".ps1.tmpl", StringComparison.Ordinal) && write.Before is null
                    ? $"{write.File} is new: the chezmoi script that, at each Windows machine's next apply, installs the shared WinGet configuration and that machine's profile's"
                : write.File == ".chezmoiignore"
                    ? ".chezmoiignore lists the profiles' package files, so chezmoi doesn't copy them into the home directory"
                : $"{write.File} is {(write.Before is null ? "new" : "changed")}");
        }

        return new MoveSharedPlan(profile, writes, removed, changes, shared.Count);
    }

    /// <summary>Move the shared packages as <paramref name="plan"/> says: every file or none, and none when one changed
    /// on disk since it was worked out. Left uncommitted, as every spec edit is; nothing is installed or uninstalled.</summary>
    public async Task<SetupResult> MoveSharedPackagesAsync(MoveSharedPlan plan, CancellationToken ct = default)
    {
        if (plan.Problem is { } refused)
        {
            return new SetupResult(refused);
        }

        foreach (var file in plan.Writes.Concat(plan.Removed))
        {
            if (await Context.Transport.ReadFileAsync(file.Path, ct).ConfigureAwait(false) != file.Before)
            {
                return new SetupResult($"{file.File} changed since HermitCrab worked out the move, so nothing was written. Try again.");
            }
        }

        var changed = new List<(string Path, string? Text)>();
        try
        {
            foreach (var write in plan.Writes)
            {
                changed.Add((write.Path, write.Before));
                await Context.Transport.WriteFileAsync(write.Path, write.After, ct).ConfigureAwait(false);
            }

            foreach (var gone in plan.Removed)
            {
                changed.Add((gone.Path, gone.Before));
                await Context.Transport.DeleteFileAsync(gone.Path, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await RestoreAsync(changed).ConfigureAwait(false);
            return new SetupResult($"Couldn't move the shared packages ({e.Message}), so every file is as it was.");
        }

        return new SetupResult(null, $"Moved {plan.Packages} shared package(s) into the {plan.Profile} profile: {string.Join("; ", plan.Changes)}. Save the repo to keep it. Nothing was installed or uninstalled.");
    }

    // Whether a shared file lists the package `native` names, as it's written in its own file.
    private static bool Lists(PackageBackend backend, string text, NativeEntry native) => backend == PackageBackend.Brew
        ? BrewfileParser.Declarations(text).Any(e => SameBrewPackage(e, native))
        : WingetConfigurationParser.Parse(text).Packages.Any(p => string.Equals(p.PackageId, native.Id, StringComparison.OrdinalIgnoreCase));

    // Why a shared file can't be taken apart one package at a time without changing which machines get what: a Brewfile
    // line that isn't blank, a comment, or one whole declaration (a condition such as `if OS.mac?` and its `end`,
    // `cask_args`, a `uv` or `cargo` line, a declaration broken over lines), or WinGet resources that depend on others.
    private static string? NotPlain(PackageBackend backend, string text)
    {
        if (backend == PackageBackend.Winget)
        {
            // Beside its resources: assertions (a minimum OS version, say) or parameters gate the whole file, and its
            // packages would leave them behind.
            var beside = WingetProperties(text)?.FirstOrDefault(k => k is not ("configurationVersion" or "resources"));
            return text.Contains("dependsOn", StringComparison.Ordinal)
                ? $"{Workspace.WingetConfigurationName} has resources that depend on others (dependsOn), which moving its packages one by one would break. Nothing changed; move them by hand."
                : beside is not null
                    ? $"{Workspace.WingetConfigurationName} has {beside} beside its resources, which the moved packages would leave behind. Nothing changed; move them by hand."
                : null;
        }

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r').Trim();
            if (line.Length == 0 || line.StartsWith('#')
                || BrewfileParser.Word(line) is "brew" or "cask" or "mas" or "vscode" or "whalebrew" or "tap" && !line.EndsWith(',') && !line.EndsWith('\\'))
            {
                continue;
            }

            var shown = line.Length > 60 ? line[..57] + "…" : line;
            return $"Line {i + 1} of the Brewfile, \"{shown}\", isn't a plain brew, cask, mas, vscode, whalebrew or tap line, so moving its packages out one by one could change which machines get them. Nothing changed; move them by hand.";
        }

        return null;
    }

    // Nothing at all left in a shared file after the move: comments and blank lines, or a WinGet configuration with no
    // resources and nothing else. A tap, a uv line, a setting resource or assertions still do something.
    private static bool Empty(PackageBackend backend, string text)
    {
        if (backend == PackageBackend.Brew)
        {
            return text.Split('\n').All(l => l.Trim() is { Length: 0 } or ['#', ..]);
        }

        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return false;
        }

        return stream.Documents.Count == 1 && stream.Documents[0].RootNode is YamlMappingNode root
            && root.Children.All(r => r.Key is YamlScalarNode { Value: "properties" } && r.Value is YamlMappingNode properties
                && properties.Children.All(p => p.Key is YamlScalarNode { Value: "configurationVersion" }
                    || p.Key is YamlScalarNode { Value: "resources" } && p.Value is YamlSequenceNode { Children.Count: 0 } or YamlScalarNode { Value: null or "" }));
    }

    // The keys under a WinGet configuration's `properties`; null when the YAML doesn't load or has none.
    private static IReadOnlyList<string>? WingetProperties(string yaml)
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

        return stream.Documents.Count > 0 && stream.Documents[0].RootNode is YamlMappingNode root
            && root.Children.TryGetValue(new YamlScalarNode("properties"), out var properties) && properties is YamlMappingNode map
            ? [.. map.Children.Keys.Select(k => (k as YamlScalarNode)?.Value ?? "")]
            : null;
    }

    // The repo's scripts and templates that name a shared file, other than HermitCrab's own install scripts (whose
    // reading it is ScriptReadsSharedFileAsync's) and .chezmoiignore: chezmoi can't render one that includes the file once
    // it's gone. Null when git can't say.
    private async Task<IReadOnlyList<string>?> ScriptsNamingAsync(string shared, CancellationToken ct)
    {
        // Not followed by a dot: Brewfile, but not Brewfile.work, a profile's file.
        var run = await GitAsync(["grep", "--no-index", "--exclude-standard", "-l", "-I", "-E", "-e", shared.Replace(".", "\\.", StringComparison.Ordinal) + "([^.]|$)", "--",
            "*.tmpl", ".chezmoitemplates/*", "*/.chezmoitemplates/*", ".chezmoiscripts/*", "*/.chezmoiscripts/*", "run_*", "*/run_*", "*.sh", "*.ps1"], ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!run.Ok)
        {
            // git grep exits 1, saying nothing, when nothing matches.
            return run.ExitCode == 1 && run.Stderr.Trim().Length == 0 ? [] : null;
        }

        var own = PackageScriptNames.SelectMany(n => new[] { n + ".sh.tmpl", n + ".ps1.tmpl" }).ToHashSet(StringComparer.Ordinal);
        return [.. run.Stdout.Split('\n').Select(l => l.Trim().Replace('\\', '/'))
            .Where(l => l.Length > 0 && !own.Contains(l) && !l.StartsWith(".chezmoiignore", StringComparison.Ordinal))];
    }

    /// <summary>Offer <paramref name="profile"/> as another of the repo's profiles: added to the list in its chezmoi config
    /// template's profile question (<see cref="Profiles.AddChoice"/>), and nothing else. Left uncommitted, as every spec
    /// edit is until it's saved; no <c>Brewfile.&lt;profile&gt;</c> is made until a package is added for it. A repo whose
    /// template doesn't ask the question is refused: turning profiles on is <see cref="EnableProfilesAsync"/>, which asks
    /// first.</summary>
    public async Task<SetupResult> AddProfileAsync(string profile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (await Profiles.ReadTemplateAsync(Context.Transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false) is { } template)
        {
            var edit = Profiles.AddChoice(template.Text, template.Name, profile);
            if (edit.Problem is { } problem)
            {
                return new SetupResult(problem);
            }

            await Context.Transport.WriteFileAsync(BackendResults.Combine(Context.SourceDirectory, template.Name, Context.Target), edit.Text!, ct).ConfigureAwait(false);
            return new SetupResult(null, $"Added the {profile} profile to {template.Name}. Save the repo to keep it; {Profiles.BrewfileName(profile)} is made when you add a package for it.");
        }

        return new SetupResult($"The repo has no chezmoi config template asking which profile a machine is, so there's no list to add {Profiles.Printable(profile)} to. Turn profiles on first, with Settings' \"Enable profiles\".");
    }

    /// <summary>Work out what turning profiles on, with this machine as <paramref name="profile"/>, would write, changing
    /// nothing: the profile question and <c>profile</c> under <c>[data]</c> added to the repo's config template
    /// (<see cref="Profiles.AddQuestion"/>), or, when it has none, a template made from this machine's chezmoi config
    /// (<see cref="Profiles.TemplateFromConfig"/>) so the next <c>chezmoi init</c> keeps every setting in it. Refused when
    /// the repo has profiles already, the name can't be one, the template or config can't be edited safely, the config
    /// holds what looks like a secret (the repo is pushed), or one of the template's other questions can't be answered
    /// with this machine's value.</summary>
    public async Task<EnableProfilesPlan> PlanEnableProfilesAsync(string profile, CancellationToken ct = default)
    {
        profile = profile.Trim();
        if (Profiles.NameProblem(profile, []) is { } bad)
        {
            return EnableProfilesPlan.Refused(profile, $"{bad} Nothing changed.");
        }

        var transport = Context.Transport;
        var template = await Profiles.ReadTemplateAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        if (template is { } has && Profiles.ParsePrompt(has.Text, has.Name) is not null)
        {
            return EnableProfilesPlan.Refused(profile, $"The repo has profiles already: {has.Name} asks which a machine is. Nothing changed.");
        }

        var (json, problem) = await Profiles.ReadDataAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        if (json is null || Profiles.ParseData(json) is not { ConfigFile: { } configFile, Problem: null })
        {
            return EnableProfilesPlan.Refused(profile, $"chezmoi couldn't say where its config is, so nothing changed: {problem ?? "chezmoi data didn't name it."}");
        }

        var config = await transport.ReadFileAsync(configFile, ct).ConfigureAwait(false);
        string name;
        ProfileTemplateEdit edit;
        IReadOnlyList<string> machineValues = [];
        if (template is { } existing)
        {
            name = existing.Name;
            edit = Profiles.AddQuestion(existing.Text, name, profile);
        }
        else if (config is null)
        {
            name = Profiles.TemplateNames[0];
            edit = Profiles.TemplateFromConfig(null, name, profile);
        }
        else if (Profiles.TemplateNameFor(configFile) is not { } fromConfig)
        {
            return EnableProfilesPlan.Refused(profile, $"chezmoi's config, {configFile}, isn't TOML or YAML, and HermitCrab only makes a template from those. Nothing changed; add the question by hand, as the docs show.");
        }
        else if (Profiles.SecretKeys(config) is { Count: > 0 } secrets)
        {
            return EnableProfilesPlan.Refused(profile, $"chezmoi's config, {configFile}, has what looks like a secret ({string.Join(", ", secrets.Select(Profiles.Printable))}), and turning profiles on copies it into the repo, which is pushed. Nothing changed; move it out of the config first (a password manager template, say).");
        }
        else
        {
            name = fromConfig;
            edit = Profiles.TemplateFromConfig(config, name, profile);
            machineValues = Profiles.MachineValues(config, Chezmoi(json, "hostname"), Chezmoi(json, "homeDir"));
        }

        if (edit.Problem is { } cant)
        {
            return EnableProfilesPlan.Refused(profile, cant);
        }

        var questions = Profiles.OtherQuestions(edit.Text!);
        var (answers, unanswered) = questions.Count == 0 ? ([], null) : Profiles.AnswersFor(questions, json, enabling: true);
        if (unanswered is not null)
        {
            return EnableProfilesPlan.Refused(profile, unanswered);
        }

        return new EnableProfilesPlan(profile, name, template?.Text, edit.Text!, configFile, config is not null,
            Profiles.LineChanges(template?.Text ?? config ?? "", edit.Text!), answers, machineValues);
    }

    /// <summary>Turn profiles on as <paramref name="plan"/> says: back up chezmoi's config, write the template, and answer
    /// its question for this machine with <c>chezmoi init</c>, as the welcome screen does. If chezmoi fails, the template
    /// and the config are put back as they were. Nothing is installed or committed: the template is a spec edit, left for
    /// the person to save.</summary>
    public async Task<SetupResult> EnableProfilesAsync(EnableProfilesPlan plan, CancellationToken ct = default)
    {
        if (plan.Problem is { } refused)
        {
            return new SetupResult(refused);
        }

        var transport = Context.Transport;
        var now = await Profiles.ReadTemplateAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        if (now?.Text != plan.Before || (now is { } changed && changed.Name != plan.Template))
        {
            return new SetupResult("The repo's chezmoi config template changed since HermitCrab asked, so it changed nothing. Try again.");
        }

        // Before anything touches it: init writes the config again from the template.
        var backup = plan.HasConfig ? await RepoSetup.BackUpConfigAsync(transport, plan.ConfigFile, ct).ConfigureAwait(false) : null;
        var kept = backup is null ? "" : $" Your chezmoi config as it was is backed up at {backup}.";
        var path = BackendResults.Combine(Context.SourceDirectory, plan.Template, Context.Target);
        SetupResult chosen;
        try
        {
            await transport.WriteFileAsync(path, plan.After, ct).ConfigureAwait(false);
            chosen = await RepoSetup.ChooseProfileAsync(transport, Context.Target, Context.SourceDirectory, plan.Profile, ct, plan.Answers).ConfigureAwait(false);
        }
        catch
        {
            // Cancelled, or the transport failed: put back what was written all the same.
            await PutBackAsync(plan, path, backup, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (chosen.Ok)
        {
            return new SetupResult(null, $"Profiles are on: this machine is the {plan.Profile} profile, and {plan.Template} asks each machine which it is. Save the repo to keep it.{kept}");
        }

        await PutBackAsync(plan, path, backup, ct).ConfigureAwait(false);
        return new SetupResult($"{chosen.Problem} HermitCrab put {plan.Template} and chezmoi's config back as they were.{kept}");
    }

    /// <summary>The template and chezmoi's config as they were before <see cref="EnableProfilesAsync"/>.</summary>
    private async Task PutBackAsync(EnableProfilesPlan plan, string path, string? backup, CancellationToken ct)
    {
        var transport = Context.Transport;
        if (plan.Before is { } before)
        {
            await transport.WriteFileAsync(path, before, ct).ConfigureAwait(false);
        }
        else
        {
            await transport.DeleteFileAsync(path, ct).ConfigureAwait(false);
        }

        if (backup is not null && await transport.ReadFileAsync(backup, ct).ConfigureAwait(false) is { } config)
        {
            await transport.WriteFileAsync(plan.ConfigFile, config, ct).ConfigureAwait(false);
        }
        else if (!plan.HasConfig && await transport.ReadFileAsync(plan.ConfigFile, ct).ConfigureAwait(false) is not null)
        {
            await transport.DeleteFileAsync(plan.ConfigFile, ct).ConfigureAwait(false);
        }
    }

    private static string? Chezmoi(string json, string key)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("chezmoi", out var chezmoi) && chezmoi.ValueKind == JsonValueKind.Object
                && chezmoi.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
