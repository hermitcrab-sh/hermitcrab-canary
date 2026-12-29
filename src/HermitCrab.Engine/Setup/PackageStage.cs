using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Setup;

/// <summary>The ordinary installer applies a whole package file. Only give this apply the resources
/// in the current stage, in an isolated chezmoi source with its own script state.</summary>
internal static class PackageStage
{
    internal static async Task<FixOutcome> InstallAsync(CheckContext context, IEnumerable<ItemResult> items, bool terminal, CancellationToken ct)
    {
        if (context.DisabledBackends.Contains(BackendSwitches.Chezmoi))
        {
            return new FixOutcome(false, "Package stages require chezmoi.", "");
        }

        var windows = context.Target.Os == TargetOs.Windows;
        var files = items.GroupBy(r => r.Item.Native?.File ?? (windows ? Workspace.WingetConfigurationName : Workspace.BrewfileName));
        try
        {
            foreach (var file in files)
            {
                var path = BackendResults.Combine(context.SourceDirectory, file.Key, context.Target);
                var text = await context.Transport.ReadFileAsync(path, ct).ConfigureAwait(false)
                    ?? throw new InvalidDataException($"Missing package file {file.Key}.");
                var ids = file.Select(r => r.Item.Native?.Id ?? r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var subset = windows ? Winget(text, ids) : Brew(text, ids);
                var installed = await context.Transport.WithTempDirectoryAsync(async directory =>
                {
                    string At(string name) => BackendResults.Combine(directory, name, context.Target);
                    var source = At("source");
                    var input = At(windows ? Workspace.WingetConfigurationName : Workspace.BrewfileName);
                    var script = BackendResults.Combine(source, windows ? "run_install.ps1" : "run_install.sh", context.Target);
                    await context.Transport.WriteFileAsync(input, subset, ct).ConfigureAwait(false);
                    await context.Transport.WriteFileAsync(script, windows ? WinGetInstaller : BrewInstaller, ct).ConfigureAwait(false);
                    await context.Transport.WriteFileAsync(At("config.toml"), "", ct).ConfigureAwait(false);
                    string[] tty = terminal ? [] : ["--no-tty"];
                    return await ToolLocator.RunAsync(context.Transport, ToolLocator.Chezmoi(context.Target), exe =>
                        new CommandRequest(exe, ["--source", source, "--config", At("config.toml"), "--persistent-state", At("state.db"),
                            "--destination", directory, .. tty, "apply"])
                        {
                            Environment = new Dictionary<string, string> { ["HERMITCRAB_STAGE_FILE"] = input },
                            Interactive = true,
                            Timeout = Fixer.ApplyTimeout,
                        }, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                if (!installed.Ok)
                {
                    return new FixOutcome(false, $"Installing from {file.Key} failed. {BackendResults.Why(installed, "chezmoi")}", "");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or YamlException or NotSupportedException)
        {
            return new FixOutcome(false, $"Couldn't prepare the package stage: {ex.Message}", "");
        }

        return new FixOutcome(true, "Package stage finished.", "");
    }

    // A Brewfile is Ruby. Never lift a line out of a conditional or split a multi-line declaration.
    internal static string Brew(string source, HashSet<string> ids)
    {
        var lines = new List<string>();
        var entries = BrewfileParser.Declarations(source).ToDictionary(e => e.Location!.Value.Line);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var number = 0;
        foreach (var line in source.Split('\n'))
        {
            number++;
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.Contains(';') || trimmed.EndsWith(',') || trimmed.EndsWith('\\'))
            {
                throw new InvalidDataException($"Stages need one declaration per Brewfile line. Check line {number}.");
            }

            if (trimmed.StartsWith("tap ", StringComparison.Ordinal) || trimmed.StartsWith("cask_args ", StringComparison.Ordinal))
            {
                lines.Add(line);
            }
            else if (!entries.TryGetValue(number, out var entry))
            {
                throw new InvalidDataException($"Can't safely separate Brewfile line {number}. Use simple package declarations for stages.");
            }
            else if (ids.Contains(entry.Id))
            {
                found.Add(entry.Id);
                lines.Add(line);
            }
        }

        if (!found.SetEquals(ids))
        {
            throw new InvalidDataException("The staged packages no longer match the Brewfile.");
        }

        return string.Join('\n', lines) + "\n";
    }

    internal static string Winget(string source, HashSet<string> ids)
    {
        var packages = WingetConfigurationParser.Parse(source);
        var selected = packages.Packages.Where(p => ids.Contains(p.PackageId)).ToList();
        if (packages.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            || selected.Count != ids.Count || !ids.SetEquals(selected.Select(p => p.PackageId)))
        {
            throw new InvalidDataException("Each staged package needs one matching WinGet resource.");
        }

        var stream = new YamlStream();
        stream.Load(new StringReader(source));
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode["properties"]["resources"] is not YamlSequenceNode resources)
        {
            throw new InvalidDataException("Expected one WinGet configuration.");
        }

        var positions = selected.Select(p => p.Location).ToHashSet();
        var names = selected.Select(p => p.ResourceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var node in resources.Children.ToList())
        {
            if (!positions.Contains(new SourceLocation((int)node.Start.Line, (int)node.Start.Column)))
            {
                resources.Children.Remove(node);
            }
            else if (node is YamlMappingNode map && map.Children.TryGetValue(new YamlScalarNode("dependsOn"), out var dependencies)
                && (dependencies is not YamlSequenceNode list || list.Children.Any(d => d is not YamlScalarNode name || !names.Contains(name.Value))))
            {
                throw new InvalidDataException("A WinGet dependency is outside the install stage. Keep dependent resources together.");
            }
        }

        using var output = new StringWriter();
        stream.Save(output, assignAnchors: false);
        return output.ToString();
    }

    private const string BrewInstaller = """
        #!/bin/sh
        command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
        exec brew bundle --file="$HERMITCRAB_STAGE_FILE" --no-upgrade
        """;

    private const string WinGetInstaller = """
        winget configure -f $env:HERMITCRAB_STAGE_FILE --accept-configuration-agreements
        exit $LASTEXITCODE
        """;
}
