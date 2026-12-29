using System.Text.RegularExpressions;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Toolchains;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Spec;

public enum DiagnosticSeverity
{
    /// <summary>The spec can't be used until this is fixed.</summary>
    Error,

    /// <summary>The spec loads, but something in it probably isn't what was meant.</summary>
    Warning,
}

/// <summary>One problem found in a spec file, pinned to where it is.</summary>
public sealed record SpecDiagnostic(DiagnosticSeverity Severity, string Message, SourceLocation? Location)
{
    /// <inheritdoc/>
    public override string ToString() =>
        Location is { } at ? $"{at}: {Severity.ToString().ToLowerInvariant()}: {Message}"
        : $"{Severity.ToString().ToLowerInvariant()}: {Message}";
}

/// <summary>The outcome of loading a spec. <see cref="Spec"/> is null whenever any diagnostic is an error:
/// a half-understood spec would show items as missing that are really just misspelled.</summary>
/// <param name="Source">The path or name the YAML came from, for messages.</param>
/// <param name="Spec">The parsed spec, or null when there were errors.</param>
/// <param name="Diagnostics">Every error and warning, in file order within each item.</param>
public sealed record SpecLoadResult(string Source, MachineSpec? Spec, IReadOnlyList<SpecDiagnostic> Diagnostics)
{
    /// <summary>The spec parsed with no errors (warnings allowed).</summary>
    public bool Ok => Spec is not null;
}

/// <summary>
/// Reads <c>hermitcrab.yaml</c>. Walks YamlDotNet's node tree rather than deserializing into classes, so that
/// every problem carries a line and column, an unknown key (<c>ntoe:</c>) is reported instead of silently
/// dropped, and all problems are reported in one pass rather than the first one only.
/// </summary>
public static class SpecLoader
{
    /// <summary>The spec's file name, at the root of the chezmoi source repo.</summary>
    public const string FileName = "hermitcrab.yaml";

    /// <summary>Read and parse the spec at <paramref name="path"/> on <paramref name="transport"/>'s target.</summary>
    public static async Task<SpecLoadResult> LoadAsync(ITransport transport, string path, CancellationToken ct = default)
    {
        var yaml = await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        return yaml is null
            ? new SpecLoadResult(path, null, [new SpecDiagnostic(DiagnosticSeverity.Error, $"No spec file at {path}.", null)])
            : Parse(yaml, path);
    }

    /// <summary>Parse spec YAML. Never throws for bad input; everything wrong is a diagnostic.</summary>
    public static SpecLoadResult Parse(string yaml, string source = FileName)
    {
        var parser = new Parser();
        var spec = parser.Run(yaml);
        var diagnostics = parser.Diagnostics;
        return new SpecLoadResult(
            source,
            diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? null : spec,
            diagnostics);
    }

    private sealed class Parser
    {
        // Keys every item may carry, then the kinds that accept each remaining key. A key valid for another kind
        // gets its own message ("check only applies to setting items"), which is far more useful than
        // "unknown key" when someone retypes a setting into a wish and forgets to drop its check.
        private static readonly HashSet<string> CommonKeys = ["id", "kind", "os", "profiles", "note", "session"];

        private static readonly Dictionary<string, ItemKind[]> KindKeys = new()
        {
            ["check"] = [ItemKind.Setting],
            ["apply"] = [ItemKind.Setting],
            ["expected"] = [ItemKind.Setting],
            ["tweak"] = [ItemKind.Setting],
            ["backend"] = [ItemKind.Package],
            ["recipe"] = [ItemKind.Package],
            ["stage"] = [ItemKind.Package, ItemKind.Setting],
            ["sync-root"] = [ItemKind.Package, ItemKind.Setting],
            ["sync-first"] = [ItemKind.Package, ItemKind.Setting],
            ["setup-check"] = [ItemKind.Package],
            ["setup-launch"] = [ItemKind.Package, ItemKind.Setting],
            ["setup-wait"] = [ItemKind.Package, ItemKind.Setting],
            ["path"] = [ItemKind.Dotfile, ItemKind.Folder, ItemKind.Font],
            ["folder"] = [ItemKind.Folder],
            ["runtime"] = [ItemKind.Toolchain],
            ["via"] = [ItemKind.Toolchain],
            ["version"] = [ItemKind.Toolchain],
            ["installer"] = [ItemKind.Toolchain],
            ["default"] = [ItemKind.Toolchain],
        };

        private static readonly Dictionary<string, ItemKind> Kinds = new()
        {
            ["package"] = ItemKind.Package,
            ["dotfile"] = ItemKind.Dotfile,
            ["setting"] = ItemKind.Setting,
            ["manual"] = ItemKind.Manual,
            ["wish"] = ItemKind.Wish,
            ["toolchain"] = ItemKind.Toolchain,
            ["folder"] = ItemKind.Folder,
            ["font"] = ItemKind.Font,
        };

        private static readonly Dictionary<string, ToolchainInstaller> Installers =
            Enum.GetValues<ToolchainInstaller>().ToDictionary(RuntimeCatalog.ViaName);

        // The version lands in a chezmoi script's shell commands, so it's kept to what a version is written with.
        private static readonly Regex VersionText = new(@"^[A-Za-z0-9][A-Za-z0-9._-]*$");

        // An unquoted 3.10 is a number to YAML, and chezmoi's templates read the spec as YAML: they'd install 3.1.
        private static readonly Regex Decimal = new(@"^[0-9]+\.[0-9]+$");

        private static readonly Dictionary<string, TargetOs> OsNames = new()
        {
            ["macos"] = TargetOs.MacOS,
            ["windows"] = TargetOs.Windows,
            ["linux"] = TargetOs.Linux,
        };

        private static readonly Dictionary<string, PackageBackend> Backends = new()
        {
            ["brew"] = PackageBackend.Brew,
            ["winget"] = PackageBackend.Winget,
            ["mise"] = PackageBackend.Mise,
        };

        private static readonly Dictionary<string, SessionRequirement> Sessions = new()
        {
            ["any"] = SessionRequirement.Any,
            ["local"] = SessionRequirement.Local,
        };

        private readonly Dictionary<string, SourceLocation> _ids = new(StringComparer.Ordinal);

        public List<SpecDiagnostic> Diagnostics { get; } = [];

        public MachineSpec Run(string yaml)
        {
            var stream = new YamlStream();
            try
            {
                stream.Load(new StringReader(yaml));
            }
            catch (YamlException ex)
            {
                // YamlDotNet wraps the useful part ("Duplicate key", "did not find expected key") with its own
                // position prefix; the location is reported separately, so keep only the innermost message.
                Error(Innermost(ex).Message, At(ex.Start));
                return new MachineSpec([]);
            }

            if (stream.Documents.Count == 0 || IsNull(stream.Documents[0].RootNode))
            {
                return new MachineSpec([]);
            }

            if (stream.Documents.Count > 1)
            {
                Error("A spec is one YAML document; remove the extra `---` documents.", At(stream.Documents[1].RootNode));
            }

            if (stream.Documents[0].RootNode is not YamlMappingNode root)
            {
                Error("The spec must be a mapping with an `items` list.", At(stream.Documents[0].RootNode));
                return new MachineSpec([]);
            }

            var items = new List<SpecItem>();
            foreach (var (keyNode, value) in root.Children)
            {
                var key = (keyNode as YamlScalarNode)?.Value;
                if (key != "items")
                {
                    Error($"Unknown top-level key `{key}`; the spec has only `items`.", At(keyNode));
                    continue;
                }

                if (IsNull(value))
                {
                    continue;
                }

                if (value is not YamlSequenceNode list)
                {
                    Error("`items` must be a list.", At(value));
                    continue;
                }

                foreach (var node in list)
                {
                    if (ParseItem(node) is { } item)
                    {
                        items.Add(item);
                    }
                }
            }

            CheckFnmDefaults(items);
            CheckOfficialGo(items);
            CheckFolders(items);
            CheckFonts(items);
            return new MachineSpec(items);
        }

        // fnm has one default Node per machine. Each kind of machine the spec describes (an OS, and a profile its items
        // name or none) that two or more fnm toolchains apply to needs exactly one of them marked `default: true`.
        private void CheckFnmDefaults(List<SpecItem> items)
        {
            var fnm = items.Where(i => i is { Kind: ItemKind.Toolchain, Via: ToolchainInstaller.Fnm }).ToList();
            if (fnm.Count < 2)
            {
                return;
            }

            var profiles = fnm.SelectMany(i => i.Profiles).Distinct(StringComparer.Ordinal).Cast<string?>().Prepend(null).ToList();
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var os in Enum.GetValues<TargetOs>())
            {
                foreach (var profile in profiles)
                {
                    foreach (var group in fnm.Where(i => i.AppliesTo(os) && i.AppliesToProfile(profile)).GroupBy(i => i.Runtime, StringComparer.Ordinal))
                    {
                        var applying = group.ToList();
                        var marked = applying.Where(i => i.Default).ToList();
                        if (applying.Count < 2 || marked.Count == 1 || !reported.Add(string.Join(",", applying.Select(i => i.Id))))
                        {
                            continue;
                        }

                        var machine = $"a {OsDisplay(os)} machine{(profile is null ? profiles.Count > 1 ? " with no profile" : "" : $" of the {profile} profile")}";
                        Error(marked.Count == 0
                            ? $"Toolchains {Names(applying.Select(i => $"`{i.Id}`"), "and")} all install {RuntimeCatalog.Find(group.Key)?.Name} through fnm on {machine}, and fnm has one default: mark one of them `default: true`."
                            : $"Toolchains {Names(marked.Select(i => $"`{i.Id}`"), "and")} are each `default: true` on {machine}, and fnm has one default: keep it on one.",
                            applying[0].Location);
                    }
                }
            }
        }

        private void CheckOfficialGo(List<SpecItem> items)
        {
            var go = items.Where(i => i is { Kind: ItemKind.Toolchain, Runtime: "go", Via: ToolchainInstaller.Official }).ToList();
            for (var later = 1; later < go.Count; later++)
            {
                var item = go[later];
                if (go.Take(later).FirstOrDefault(i => i.Version != item.Version && ProfilesOverlap(i, item)
                    && Enum.GetValues<TargetOs>().Any(os => i.AppliesTo(os) && item.AppliesTo(os))) is { } first)
                {
                    Error($"Items `{first.Id}` and `{item.Id}` request different versions of the same system Go installation. Choose one version per machine or use mise.", item.Location);
                }
            }
        }

        // A folder has one place per machine: two items for it that both apply to a machine of some profile (or of none)
        // would each move it back to its own, every apply.
        private void CheckFolders(List<SpecItem> items)
        {
            foreach (var group in items.Where(i => i.Kind == ItemKind.Folder).GroupBy(i => i.Folder, StringComparer.Ordinal))
            {
                var folders = group.ToList();
                for (var later = 1; later < folders.Count; later++)
                {
                    if (folders.Take(later).FirstOrDefault(earlier => ProfilesOverlap(earlier, folders[later])) is { } first)
                    {
                        Error($"Items `{first.Id}` and `{folders[later].Id}` both put {WindowsFolders.Display(group.Key)} somewhere, on the same machines: "
                            + "give each its own `profiles`, or keep one.", folders[later].Location);
                    }
                }
            }
        }

        // One entry says where a font goes; a second for the same one would be read by the script and not by the catalog.
        private void CheckFonts(List<SpecItem> items)
        {
            foreach (var group in items.Where(i => i.Kind == ItemKind.Font).GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                var fonts = group.ToList();
                Error($"Items `{fonts[0].Id}` and `{fonts[1].Id}` are both {fonts[0].Path}: keep one, with every profile it's for in its `profiles`.", fonts[1].Location);
            }
        }

        private static bool ProfilesOverlap(SpecItem a, SpecItem b) =>
            a.Profiles.Count == 0 || b.Profiles.Count == 0 || a.Profiles.Intersect(b.Profiles, StringComparer.Ordinal).Any();

        private static string OsDisplay(TargetOs os) => RuntimeCatalog.DisplayOs(os);

        // A Homebrew package's id is its name in the Brewfile, and a Mac App Store app's there (`mas "1Password for Safari"`)
        // can have spaces inside it. Nothing else's can.
        private static bool IsAppName(string id, Dictionary<string, (YamlNode Key, YamlNode Value)> fields) =>
            fields.TryGetValue("kind", out var kind) && kind.Value is YamlScalarNode { Value: "package" }
            && fields.TryGetValue("backend", out var backend) && backend.Value is YamlScalarNode { Value: "brew" }
            && id.Trim() == id && !id.Any(char.IsControl);

        private SpecItem? ParseItem(YamlNode node)
        {
            if (node is not YamlMappingNode map)
            {
                Error("Each item must be a mapping with at least `id` and `kind`.", At(node));
                return null;
            }

            var fields = new Dictionary<string, (YamlNode Key, YamlNode Value)>(StringComparer.Ordinal);
            foreach (var (keyNode, value) in map.Children)
            {
                if (keyNode is YamlScalarNode { Value: { } key })
                {
                    fields[key] = (keyNode, value);
                }
                else
                {
                    Error("Item keys must be plain names.", At(keyNode));
                }
            }

            var errorsBefore = ErrorCount;
            var id = RequiredScalar(fields, "id", map, null);
            var label = id is null ? "Item" : $"Item `{id}`";

            if (id is not null)
            {
                if (id.Any(char.IsWhiteSpace) && !IsAppName(id, fields))
                {
                    Error($"{label}: `id` can't contain spaces.", At(fields["id"].Value));
                }
                else if (_ids.TryGetValue(id, out var first))
                {
                    Error($"{label}: duplicate id; it is already used on line {first.Line}.", At(fields["id"].Value));
                }
                else
                {
                    _ids[id] = At(map);
                }
            }

            ItemKind? kind = null;
            if (RequiredScalar(fields, "kind", map, label) is { } kindName)
            {
                kind = Lookup(Kinds, kindName, fields["kind"].Value, $"{label}: `kind`");
            }

            foreach (var (key, (keyNode, _)) in fields)
            {
                if (CommonKeys.Contains(key))
                {
                    continue;
                }

                if (!KindKeys.TryGetValue(key, out var owners))
                {
                    Error($"{label}: unknown key `{key}`.", At(keyNode));
                }
                else if (kind is { } k && !owners.Contains(k))
                {
                    Error($"{label}: `{key}` only applies to {Names(owners.Select(Name), "and")} items, not {Name(k)}.", At(keyNode));
                }
            }

            var os = ParseOs(fields, label);
            var profiles = ParseProfiles(fields, label);
            var note = OptionalScalar(fields, "note", label);
            var setupCheck = OptionalScalar(fields, "setup-check", label);
            var setupLaunch = OptionalScalar(fields, "setup-launch", label);
            var setupWait = OptionalScalar(fields, "setup-wait", label);
            if (fields.TryGetValue("setup-wait", out var wait) && setupWait is not ("true" or "false"))
            {
                Error($"{label}: `setup-wait` is true or false.", At(wait.Value));
            }

            var syncRoot = OptionalScalar(fields, "sync-root", label)?.Replace('\\', '/');
            var selections = new List<string>();
            if (fields.ContainsKey("sync-root") || fields.ContainsKey("sync-first"))
            {
                if (syncRoot is null || !ValidRoot(syncRoot))
                {
                    Error($"{label}: `sync-root` must name an absolute folder or one under ~/.", At(map));
                }

                if (!fields.TryGetValue("sync-first", out var paths) || paths.Value is not YamlSequenceNode { Children.Count: > 0 } list)
                {
                    Error($"{label}: `sync-first` needs a non-empty list of relative paths.", At(map));
                }
                else
                {
                    foreach (var selection in list)
                    {
                        if (selection is not YamlScalarNode { Value: { } pathText } || IsNull(selection) || !ValidRelative(pathText.Replace('\\', '/')))
                        {
                            Error($"{label}: each `sync-first` entry must be a literal path under the sync root.", At(selection));
                            continue;
                        }

                        var relative = pathText.Replace('\\', '/');
                        if (!selections.Contains(relative, StringComparer.Ordinal))
                        {
                            selections.Add(relative);
                        }
                    }
                }

                if (setupWait == "false")
                {
                    Error($"{label}: `sync-first` requires waiting for setup.", At(map));
                }

                setupWait = "true";
            }

            int? stage = null;
            if (fields.TryGetValue("stage", out var stageField))
            {
                if (stageField.Value is YamlScalarNode { Value: { } number }
                    && int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
                    && value > 0)
                {
                    stage = value;
                }
                else
                {
                    Error($"{label}: `stage` must be a positive integer.", At(stageField.Value));
                }
            }

            // Well formed is all a spec can be held to: whether this HermitCrab's library has the recipe, and has it for the
            // package on the machine checking it, is that item's to report, so a newer recipe never stops a spec loading.
            LibraryRef? recipe = null;
            if (OptionalScalar(fields, "recipe", label) is { } recipeText)
            {
                recipe = LibraryRef.Parse(recipeText);
                if (recipe is null)
                {
                    Error($"{label}: `recipe` is a recipe's name and the version it's pinned to, such as `tailscale@1`.", At(fields["recipe"].Value));
                }
            }

            if (kind == ItemKind.Package && !fields.ContainsKey("recipe") && (fields.ContainsKey("setup-check") || fields.ContainsKey("setup-launch")
                || (setupWait == "true" && selections.Count == 0)))
            {
                if (string.IsNullOrWhiteSpace(setupCheck))
                {
                    Error($"{label}: package setup needs a `setup-check` command.", At(map));
                }
            }

            if (fields.ContainsKey("setup-check") && string.IsNullOrWhiteSpace(setupCheck) && fields.ContainsKey("recipe"))
            {
                Error($"{label}: `setup-check` needs a command; leave it out to use the recipe's.", At(map));
            }

            if (fields.ContainsKey("setup-launch") && string.IsNullOrWhiteSpace(setupLaunch))
            {
                Error($"{label}: `setup-launch` needs a command.", At(map));
            }

            var check = OptionalScalar(fields, "check", label);
            var apply = OptionalScalar(fields, "apply", label);
            var expected = OptionalScalar(fields, "expected", label);
            // A bare id is version 1: what the add screen wrote before settings had versions.
            var tweakText = OptionalScalar(fields, "tweak", label);
            var tweak = LibraryRef.Parse(tweakText, bareIsFirst: true);
            if (tweakText is not null && tweak is null)
            {
                Error($"{label}: `tweak` is a settings-library id, optionally with its version, such as `dock-autohide@2`.", At(fields["tweak"].Value));
            }

            var path = OptionalScalar(fields, "path", label);

            PackageBackend? backend = null;
            if (OptionalScalar(fields, "backend", label) is { } backendName)
            {
                backend = Lookup(Backends, backendName, fields["backend"].Value, $"{label}: `backend`");
            }

            var session = SessionRequirement.Any;
            if (OptionalScalar(fields, "session", label) is { } sessionName)
            {
                session = Lookup(Sessions, sessionName, fields["session"].Value, $"{label}: `session`") ?? session;
            }

            var (runtime, via, version, installer, fnmDefault) = kind == ItemKind.Toolchain
                ? ParseToolchain(fields, map, label, os)
                : (null, null, null, null, false);

            var folder = kind == ItemKind.Folder ? ParseFolder(fields, map, label, path, ref os) : null;
            if (kind == ItemKind.Font)
            {
                if (os.Any(o => !RepoFonts.Oses.Contains(o)))
                {
                    Error($"{label}: fonts are installed on macOS and Windows only; leave out `os`, or make it one of those.", At(fields["os"].Value));
                }

                os = os.Count == 0 ? [.. RepoFonts.Oses] : os;
            }

            switch (kind)
            {
                case ItemKind.Setting when check is null:
                    Error($"{label}: a setting needs a `check` command, or it can't be checked at all.", At(map));
                    break;
                case ItemKind.Setting when (stage is not null || setupLaunch is not null || setupWait is not null)
                    && (setupWait != "true" || apply is not null || string.IsNullOrWhiteSpace(check)):
                    Error($"{label}: a setup checkpoint needs `setup-wait: true`, a `check` and no `apply`.", At(map));
                    break;
                case ItemKind.Setting when apply is null && setupWait != "true" && !MachineSetting.IsChoice(tweak?.Id, tweak?.Version ?? 1, check)
                    && !(tweak is { } pin && os is [var only] && TweakCatalog.ByHandFor(new SpecItem(id ?? "", ItemKind.Setting)
                        { Check = check, Tweak = pin.Id, TweakVersion = pin.Version }, only) is not null):
                    Warning($"{label}: no `apply` script, so HermitCrab can check this setting but not fix it.", At(map));
                    break;
                case ItemKind.Package when backend is null && !fields.ContainsKey("backend"):
                    Error($"{label}: a package needs a `backend` (brew, winget or mise) saying which file lists it.", At(map));
                    break;
                case ItemKind.Package when stage is not null && backend == PackageBackend.Mise:
                    Error($"{label}: numbered install stages support brew and winget packages.", At(map));
                    break;
                case ItemKind.Dotfile when path is null:
                    Error($"{label}: a dotfile needs the `path` chezmoi manages, such as ~/.zshrc.", At(map));
                    break;
                case ItemKind.Font when path is null:
                    Error($"{label}: a font needs its `path` in the repo, such as {RepoFonts.DirectoryName}/JetBrains Mono.", At(map));
                    break;
                case ItemKind.Font when !RepoFonts.IsItemPath(path):
                    Error($"{label}: a font's `path` is a folder or a font file directly in {RepoFonts.DirectoryName}/, such as {RepoFonts.DirectoryName}/JetBrains Mono.", At(fields["path"].Value));
                    break;
            }

            if (ErrorCount > errorsBefore || id is null || kind is null)
            {
                return null;
            }

            return new SpecItem(id, kind.Value)
            {
                Os = os,
                Profiles = profiles,
                Note = note,
                Stage = stage,
                SetupCheck = kind == ItemKind.Setting && setupWait == "true" ? check : setupCheck,
                SetupLaunch = setupLaunch,
                SetupWait = setupWait == "true",
                SyncRoot = syncRoot,
                SyncFirst = selections,
                Check = check,
                Apply = apply,
                Expected = expected,
                Tweak = tweak?.Id,
                TweakVersion = tweak?.Version ?? 1,
                Recipe = recipe,
                Backend = backend,
                Path = path,
                Session = session,
                Location = At(map),
                Folder = folder,
                Runtime = runtime,
                Installer = installer,
                Default = fnmDefault,
                Via = via,
                Version = version,
            };
        }

        // A folder the catalog knows and an absolute Windows path for it. Folders are Windows' own, so the item is Windows
        // only: an `os` that names another OS is a mistake, and none means Windows.
        private string? ParseFolder(
            Dictionary<string, (YamlNode Key, YamlNode Value)> fields, YamlNode item, string label, string? path, ref List<TargetOs> os)
        {
            var name = OptionalScalar(fields, "folder", label);
            if (name is null)
            {
                Error($"{label}: a folder item needs `folder`, which folder: {Names(WindowsFolders.Names)}.", At(item));
            }
            else if (!WindowsFolders.Names.Contains(name, StringComparer.Ordinal))
            {
                Error($"{label}: `folder` is `{name}`; expected one of: {string.Join(", ", WindowsFolders.Names)}.", At(fields["folder"].Value));
                name = null;
            }

            if (path is null)
            {
                Error($"{label}: a folder item needs the `path` it goes to, such as C:\\Data\\{WindowsFolders.Display(name ?? "documents")}.", At(item));
            }
            else if (!WindowsFolders.IsValidPath(path))
            {
                Error($"{label}: `path` must be a whole Windows path, such as C:\\Data\\{WindowsFolders.Display(name ?? "documents")}, without \" < > | ? *, or a control character such as a tab.", At(fields["path"].Value));
            }
            else if (name == WindowsFolders.Dropbox && !WindowsFolders.EndsInDropbox(path))
            {
                Warning($"{label}: Dropbox names its folder itself (Dropbox, inside the folder you choose), so a path that doesn't end in Dropbox is never what it finds.", At(fields["path"].Value));
            }

            if (os.Any(o => o != TargetOs.Windows))
            {
                Error($"{label}: folder items are for Windows only; leave out `os`, or make it [windows].", At(fields["os"].Value));
            }

            os = [TargetOs.Windows];
            return name;
        }

        // A runtime the catalog knows, an installer it offers for that runtime, and a version a script can be given.
        private (string? Runtime, ToolchainInstaller? Via, string? Version, string? Installer, bool Default) ParseToolchain(
            Dictionary<string, (YamlNode Key, YamlNode Value)> fields, YamlNode item, string label, IReadOnlyList<TargetOs> oses)
        {
            var runtimeName = OptionalScalar(fields, "runtime", label);
            var viaName = OptionalScalar(fields, "via", label);
            var version = OptionalScalar(fields, "version", label);
            var runtime = RuntimeCatalog.Find(runtimeName);

            if (runtimeName is null)
            {
                Error($"{label}: a toolchain needs a `runtime`: {Names(RuntimeCatalog.All.Select(r => r.Id))}.", At(item));
            }
            else if (runtime is null)
            {
                Error($"{label}: `runtime` is `{runtimeName}`; expected one of: {string.Join(", ", RuntimeCatalog.All.Select(r => r.Id))}.", At(fields["runtime"].Value));
            }

            ToolchainInstaller? via = null;
            if (viaName is null)
            {
                Error($"{label}: a toolchain needs `via`, who installs it: {Names(Installers.Keys)}.", At(item));
            }
            else if (Lookup(Installers, viaName, fields["via"].Value, $"{label}: `via`") is { } chosen)
            {
                via = chosen;
                if (runtime is not null && !runtime.Offers(chosen))
                {
                    var offered = Enum.GetValues<ToolchainInstaller>().Where(runtime.Offers).Select(RuntimeCatalog.ViaName);
                    Error($"{label}: {viaName} doesn't install {runtime.Name}; choose {Names(offered, "or")}.", At(fields["via"].Value));
                }
            }

            if (version is null)
            {
                Error($"{label}: a toolchain needs a `version`, such as \"{runtime?.Versions.FirstOrDefault() ?? "24"}\".", At(item));
            }
            else if (fields["version"].Value is YamlScalarNode { Style: ScalarStyle.Plain or ScalarStyle.Any } && Decimal.IsMatch(version))
            {
                Error($"{label}: write the version in quotes, `version: \"{version}\"`. Unquoted, YAML reads it as a number, which turns 3.10 into 3.1.", At(fields["version"].Value));
            }
            else if (!VersionText.IsMatch(version))
            {
                Error($"{label}: `{version}` can't be a version: use letters, digits, dots, dashes and underscores.", At(fields["version"].Value));
            }
            else if (runtime?.Id == "go" && via == ToolchainInstaller.Official && !Regex.IsMatch(version, @"^[0-9]+\.[0-9]+(\.[0-9]+)?$"))
            {
                Error($"{label}: for official Go, give a release line or an exact version, such as `\"1.27\"` or `\"1.27.1\"`.", At(fields["version"].Value));
            }

            // Which of the choice's installers, where it has more than one: a name the catalog gives one of them.
            var installer = OptionalScalar(fields, "installer", label);
            if (installer is not null && runtime is not null && via is { } v)
            {
                var variants = runtime.Variants(v);
                if (variants.Count == 0)
                {
                    Error($"{label}: {runtime.Name} through {RuntimeCatalog.Describe(v)} has no `installer` to choose; leave it out.", At(fields["installer"].Value));
                }
                else if (!variants.Contains(installer, StringComparer.Ordinal))
                {
                    Error($"{label}: `installer` is `{installer}`; {runtime.Name} through {RuntimeCatalog.Describe(v)} can be {Names(variants)}.", At(fields["installer"].Value));
                }
            }

            // An OS the item names must be one its choice is offered on there; where it isn't, say what is.
            if (runtime is not null && via is { } chosenVia && (installer is null || runtime.Variants(chosenVia).Contains(installer, StringComparer.Ordinal)))
            {
                foreach (var os in oses.Where(os => runtime.Installer(chosenVia, os, installer) is null))
                {
                    var there = runtime.Offered(os).Select(RuntimeCatalog.ViaName).ToList();
                    Error($"{label}: {runtime.Name} through {RuntimeCatalog.Describe(chosenVia)}{(installer is null ? "" : $" ({installer})")} isn't offered on {OsDisplay(os)}; there it's {Names(there)}.",
                        At(fields.TryGetValue("os", out var osField) ? osField.Value : item));
                }
            }

            var fnmDefault = false;
            if (fields.TryGetValue("default", out var defaultField) && !IsNull(defaultField.Value))
            {
                if (defaultField.Value is not YamlScalarNode { Value: "true" or "false" } flag)
                {
                    Error($"{label}: `default` is true or false.", At(defaultField.Value));
                }
                else if (via is not ToolchainInstaller.Fnm)
                {
                    Error($"{label}: `default` is only for fnm toolchains, which share fnm's one default Node.", At(defaultField.Key));
                }
                else
                {
                    fnmDefault = flag.Value == "true";
                }
            }

            return (runtime?.Id, via, version, installer, fnmDefault);
        }

        private static bool ValidRoot(string root)
        {
            var prefix = root.StartsWith("~/", StringComparison.Ordinal) ? 2
                : root.StartsWith('/') ? 1
                : root.Length >= 3 && char.IsAsciiLetter(root[0]) && root[1..3] == ":/" ? 3 : 0;
            return prefix != 0 && ValidRelative(root[prefix..]);
        }

        private static bool ValidRelative(string path) =>
            !path.StartsWith("~/", StringComparison.Ordinal) && !path.Any(char.IsControl)
            && path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) < 0
            && path.Split('/').All(part => !string.IsNullOrWhiteSpace(part) && !part.EndsWith('.') && !part.EndsWith(' '));

        private List<TargetOs> ParseOs(Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string label)
        {
            var result = new List<TargetOs>();
            if (!fields.TryGetValue("os", out var field) || IsNull(field.Value))
            {
                return result;
            }

            // A single OS may be written bare (`os: macos`) as well as in a list.
            IEnumerable<YamlNode> entries = field.Value switch
            {
                YamlSequenceNode list => list,
                YamlScalarNode scalar => [scalar],
                _ => [],
            };

            if (field.Value is YamlMappingNode)
            {
                Error($"{label}: `os` must be a list such as [macos, windows].", At(field.Value));
            }

            foreach (var entry in entries)
            {
                if (entry is not YamlScalarNode { Value: { } name })
                {
                    Error($"{label}: each `os` entry must be a name.", At(entry));
                }
                else if (Lookup(OsNames, name, entry, $"{label}: `os`") is { } os && !result.Contains(os))
                {
                    result.Add(os);
                }
            }

            return result;
        }

        // Like `os`: a list, or one name written bare. The names are the repo's own, so any valid one goes.
        private List<string> ParseProfiles(Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string label)
        {
            var result = new List<string>();
            if (!fields.TryGetValue("profiles", out var field) || IsNull(field.Value))
            {
                return result;
            }

            IEnumerable<YamlNode> entries = field.Value switch
            {
                YamlSequenceNode list => list,
                YamlScalarNode scalar => [scalar],
                _ => [],
            };

            if (field.Value is YamlMappingNode)
            {
                Error($"{label}: `profiles` must be a list such as [standard, minimal-dev].", At(field.Value));
            }

            foreach (var entry in entries)
            {
                if (entry is not YamlScalarNode { Value: { Length: > 0 } name })
                {
                    Error($"{label}: each `profiles` entry must be a name.", At(entry));
                }
                else if (!Profiles.IsValidName(name))
                {
                    Error($"{label}: `{name}` can't be a profile: use letters, digits, dots, dashes and underscores.", At(entry));
                }
                else if (!result.Contains(name))
                {
                    result.Add(name);
                }
            }

            return result;
        }

        private string? RequiredScalar(
            Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string key, YamlNode item, string? label)
        {
            if (!fields.ContainsKey(key) || IsNull(fields[key].Value))
            {
                Error(label is null ? $"Item has no `{key}`." : $"{label}: no `{key}`.", At(item));
                return null;
            }

            return OptionalScalar(fields, key, label ?? "Item");
        }

        private string? OptionalScalar(Dictionary<string, (YamlNode Key, YamlNode Value)> fields, string key, string label)
        {
            if (!fields.TryGetValue(key, out var field) || IsNull(field.Value))
            {
                return null;
            }

            if (field.Value is YamlScalarNode { Value: { } value })
            {
                return value;
            }

            Error($"{label}: `{key}` must be a single value, not a list or mapping.", At(field.Value));
            return null;
        }

        private T? Lookup<T>(Dictionary<string, T> table, string name, YamlNode node, string what) where T : struct
        {
            if (table.TryGetValue(name, out var value))
            {
                return value;
            }

            Error($"{what} is `{name}`; expected one of: {string.Join(", ", table.Keys)}.", At(node));
            return null;
        }

        private int ErrorCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);

        private void Error(string message, SourceLocation at) =>
            Diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error, message, at));

        private void Warning(string message, SourceLocation at) =>
            Diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Warning, message, at));

        private static string Name(ItemKind kind) => kind.ToString().ToLowerInvariant();

        // "node, python, dotnet, rust or go"
        private static string Names(IEnumerable<string> names, string last = "or")
        {
            var all = names.ToList();
            return all.Count <= 1 ? string.Join("", all) : $"{string.Join(", ", all[..^1])} {last} {all[^1]}";
        }

        // YAML's null: an empty value, `~` or `null`, written plain (a quoted "null" is the string).
        private static bool IsNull(YamlNode node) =>
            node is YamlScalarNode { Style: ScalarStyle.Plain or ScalarStyle.Any, Value: null or "" or "~" or "null" or "Null" or "NULL" };

        private static SourceLocation At(YamlNode node) => At(node.Start);

        private static SourceLocation At(Mark mark) => new((int)mark.Line, (int)mark.Column);

        private static Exception Innermost(Exception ex)
        {
            while (ex.InnerException is not null)
            {
                ex = ex.InnerException;
            }

            return ex;
        }
    }
}
