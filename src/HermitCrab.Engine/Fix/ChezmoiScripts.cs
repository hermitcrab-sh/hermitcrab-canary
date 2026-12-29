using System.Text.Json;

namespace HermitCrab.Engine.Fix;

/// <summary>How often chezmoi runs a script, from its source name.</summary>
public enum ScriptRun
{
    /// <summary><c>run_</c>: every apply. Nothing to clear before re-running it.</summary>
    Always,

    /// <summary><c>run_onchange_</c>: when its contents change. Tracked in <c>entryState</c>.</summary>
    OnChange,

    /// <summary><c>run_once_</c>: once per contents. Tracked in <c>scriptState</c>.</summary>
    Once,
}

/// <summary>One chezmoi script.</summary>
/// <param name="SourcePath">Its path in the source repo, as <c>chezmoi managed --path-style=source-relative</c>
/// prints it: <c>.chezmoiscripts/run_onchange_after_install-packages.sh.tmpl</c>.</param>
/// <param name="TargetName">The name chezmoi tracks it by: <c>.chezmoiscripts/install-packages.sh</c>.</param>
/// <param name="Run">How often chezmoi runs it, which decides where its state lives.</param>
public sealed record ChezmoiScript(string SourcePath, string TargetName, ScriptRun Run)
{
    /// <summary>A <c>before_</c> script: a whole apply runs it before it writes any file.</summary>
    public bool Before { get; init; }

    /// <summary>Read a script's run kind and target name from its source path. Null when the file isn't a script.</summary>
    public static ChezmoiScript? FromSourcePath(string sourcePath)
    {
        var path = sourcePath.Trim().Replace('\\', '/');
        var slash = path.LastIndexOf('/');
        var directory = slash < 0 ? "" : path[..(slash + 1)];
        var name = path[(slash + 1)..];

        if (!name.StartsWith("run_", StringComparison.Ordinal))
        {
            return null;
        }

        name = name["run_".Length..];
        var run = ScriptRun.Always;
        if (Strip(ref name, "onchange_"))
        {
            run = ScriptRun.OnChange;
        }
        else if (Strip(ref name, "once_"))
        {
            run = ScriptRun.Once;
        }

        var before = Strip(ref name, "before_");
        _ = before || Strip(ref name, "after_");
        if (name.EndsWith(".tmpl", StringComparison.Ordinal))
        {
            name = name[..^".tmpl".Length];
        }

        return new ChezmoiScript(path, TargetDirectory(directory) + name, run) { Before = before };
    }

    private static bool Strip(ref string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        name = name[prefix.Length..];
        return true;
    }

    // Source directory names carry chezmoi attributes (dot_config, private_dot_ssh, exact_…); the target name
    // drops them. `.chezmoiscripts` is literal: scripts there run without a target directory being created.
    private static string TargetDirectory(string directory)
    {
        var segments = directory.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(segment =>
        {
            foreach (var attribute in (string[])["exact_", "private_", "readonly_", "empty_", "external_", "remove_"])
            {
                while (segment.StartsWith(attribute, StringComparison.Ordinal))
                {
                    segment = segment[attribute.Length..];
                }
            }

            return segment.StartsWith("dot_", StringComparison.Ordinal) ? "." + segment["dot_".Length..] : segment;
        });

        var joined = string.Join('/', segments);
        return joined.Length == 0 ? "" : joined + "/";
    }
}

/// <summary>The parts of <c>chezmoi state dump --format=json</c> a fix needs: which state entries record each
/// script as having run.</summary>
public sealed record ChezmoiState(IReadOnlyList<string> EntryKeys, IReadOnlyList<(string Key, string Name)> Scripts)
{
    public static ChezmoiState? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var entries = root.TryGetProperty("entryState", out var entryState) && entryState.ValueKind == JsonValueKind.Object
                ? entryState.EnumerateObject().Select(p => p.Name).ToList()
                : [];

            var scripts = new List<(string, string)>();
            if (root.TryGetProperty("scriptState", out var scriptState) && scriptState.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in scriptState.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.Object
                        && entry.Value.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                    {
                        scripts.Add((entry.Name, n));
                    }
                }
            }

            return new ChezmoiState(entries, scripts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The state entries to delete so chezmoi runs <paramref name="script"/> again on the next apply.
    /// <c>entryState</c> keys are absolute target paths whose form chezmoi chooses (forward slashes on every OS),
    /// so they're matched by their ending rather than built.</summary>
    public IReadOnlyList<(string Bucket, string Key)> ToClear(ChezmoiScript script) => script.Run switch
    {
        ScriptRun.OnChange => [.. EntryKeys
            .Where(k => k.Replace('\\', '/').EndsWith("/" + script.TargetName, StringComparison.OrdinalIgnoreCase))
            .Select(k => ("entryState", k))],
        ScriptRun.Once => [.. Scripts
            .Where(s => string.Equals(s.Name, script.TargetName, StringComparison.OrdinalIgnoreCase))
            .Select(s => ("scriptState", s.Key))],
        _ => [],
    };
}
