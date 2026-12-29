using System.Globalization;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Fleet;

/// <summary>The outcome of reading a fleet file. <see cref="State"/> is null when the file is unreadable — the
/// caller must not then save over it, or a typo would erase every tick on the machine.</summary>
public sealed record FleetLoadResult(string Source, FleetState? State, IReadOnlyList<SpecDiagnostic> Diagnostics);

/// <summary>
/// Reads and writes <c>fleet/&lt;hostname&gt;.yaml</c>. The file is committed to Git, so the writer is built for
/// small diffs: keys sorted, one line per item, states rather than summaries, LF line endings on every OS, and
/// sections left out while empty.
/// </summary>
public static class FleetFile
{
    public const string DirectoryName = "fleet";

    public const string Extension = ".yaml";

    private const string DateFormat = "yyyy-MM-dd";
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>The file-name form of a hostname: lower-case, anything but letters, digits, <c>.</c>, <c>_</c>
    /// and <c>-</c> turned into <c>-</c>. Windows and macOS hostnames vary in case between tools.</summary>
    public static string NormalizeHost(string hostname)
    {
        var chars = hostname.Trim().ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')
            .ToArray();
        var name = new string(chars).Trim('-', '.');
        return name.Length > 0 ? name : "unknown-host";
    }

    /// <summary>A machine's fleet file relative to the spec repo, with forward slashes: <c>fleet/&lt;host&gt;.yaml</c>,
    /// for a host already in file-name form (<see cref="NormalizeHost"/>).</summary>
    public static string RepoPath(string host) => $"{DirectoryName}/{host}{Extension}";

    /// <summary>Where <paramref name="target"/>'s fleet file lives under the spec repo at <paramref name="repoRoot"/>.</summary>
    public static string PathFor(string repoRoot, TargetInfo target)
    {
        var separator = target.Os == TargetOs.Windows ? '\\' : '/';
        return $"{repoRoot.TrimEnd('/', '\\')}{separator}{DirectoryName}{separator}{NormalizeHost(target.Hostname)}{Extension}";
    }

    /// <summary>Read the target's fleet file; a machine that has none yet starts empty.</summary>
    public static async Task<FleetLoadResult> LoadAsync(ITransport transport, string repoRoot, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        var path = PathFor(repoRoot, target);
        var yaml = await transport.ReadFileAsync(path, ct).ConfigureAwait(false);
        var host = NormalizeHost(target.Hostname);
        return yaml is null ? new FleetLoadResult(path, new FleetState(host), []) : Parse(yaml, host, path);
    }

    public static async Task SaveAsync(ITransport transport, string repoRoot, FleetState state, CancellationToken ct = default)
    {
        var target = await transport.DescribeAsync(ct).ConfigureAwait(false);
        await transport.WriteFileAsync(PathFor(repoRoot, target), Serialize(state), ct).ConfigureAwait(false);
    }

    public static FleetLoadResult Parse(string yaml, string host, string source = "fleet file")
    {
        var diagnostics = new List<SpecDiagnostic>();
        void Warn(string message, YamlNode node) =>
            diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Warning, message, At(node.Start)));

        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException ex)
        {
            diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error, Innermost(ex).Message, At(ex.Start)));
            return new FleetLoadResult(source, null, diagnostics);
        }

        var state = new FleetState(host);
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is YamlScalarNode { Value: null or "" })
        {
            return new FleetLoadResult(source, state, diagnostics);
        }

        if (stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error, "A fleet file must be a mapping.", At(stream.Documents[0].RootNode.Start)));
            return new FleetLoadResult(source, null, diagnostics);
        }

        var manual = new Dictionary<string, ManualTick>(StringComparer.Ordinal);
        var results = new Dictionary<string, RecordedResult>(StringComparer.Ordinal);
        var leftOut = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (keyNode, value) in root.Children)
        {
            switch ((keyNode as YamlScalarNode)?.Value)
            {
                case "host":
                    break; // informational; the file name is what identifies the machine

                case "checked" when value is YamlScalarNode { Value: { } text }:
                    if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                    {
                        state = state with { CheckedAt = at };
                    }
                    else
                    {
                        Warn($"`checked` is `{text}`, which isn't a timestamp; ignoring it.", value);
                    }

                    break;

                case "manual" when value is YamlMappingNode ticks:
                    foreach (var (idNode, tickNode) in ticks.Children)
                    {
                        if (idNode is not YamlScalarNode { Value: { Length: > 0 } id })
                        {
                            continue;
                        }

                        var tick = (tickNode as YamlScalarNode)?.Value;
                        if (DateOnly.TryParseExact(tick, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var on))
                        {
                            manual[id] = new ManualTick(on);
                        }
                        else if (tick is "done" or "true" or "yes")
                        {
                            manual[id] = new ManualTick(null);
                        }
                        else
                        {
                            Warn($"Manual step `{id}` is `{tick}`; tick it with a date (2026-10-22) or `done`.", tickNode);
                        }
                    }

                    break;

                case "results" when value is YamlMappingNode states:
                    foreach (var (idNode, stateNode) in states.Children)
                    {
                        if (idNode is YamlScalarNode { Value: { Length: > 0 } id }
                            && stateNode is YamlScalarNode { Value: { } key })
                        {
                            // "ok", or "ok 2026-09-30T09:14:00Z" for a result carried forward from an earlier check.
                            var parts = key.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            DateTimeOffset? when = null;
                            if (parts.Length == 2)
                            {
                                if (DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                                {
                                    when = parsed;
                                }
                                else
                                {
                                    Warn($"Result for `{id}` has `{parts[1]}` where a timestamp should be; ignoring the time.", stateNode);
                                }
                            }

                            if (parts.Length > 0 && ItemStates.FromKey(parts[0]) is { } s)
                            {
                                results[id] = new RecordedResult(s, when);
                            }
                            else
                            {
                                Warn($"Result for `{id}` is `{key}`, which isn't a state; ignoring it.", stateNode);
                            }
                        }
                    }

                    break;

                // What's left out of "not in setup" here: each kind (formula, cask, winget, mise) with its names.
                case LeftOutKey when value is YamlMappingNode kinds:
                    foreach (var (kindNode, namesNode) in kinds.Children)
                    {
                        if (kindNode is not YamlScalarNode { Value: { Length: > 0 } kind } || namesNode is not YamlSequenceNode names)
                        {
                            Warn($"`{LeftOutKey}` lists each kind with its names; ignoring what isn't.", kindNode);
                            continue;
                        }

                        foreach (var name in names.Children.OfType<YamlScalarNode>().Select(n => n.Value).Where(n => !string.IsNullOrEmpty(n)))
                        {
                            leftOut.Add($"{kind}:{name}");
                        }
                    }

                    break;

                case "manual" or "results" or "checked" or LeftOutKey when value is YamlScalarNode { Value: null or "" }:
                    break;

                case "manual" or "results" or "checked" or LeftOutKey:
                    Warn($"`{((YamlScalarNode)keyNode).Value}` isn't in the shape HermitCrab writes; ignoring it.", value);
                    break;

                case var key:
                    Warn($"Unknown key `{key}` in the fleet file; it will be dropped the next time HermitCrab writes it.", keyNode);
                    break;
            }
        }

        return new FleetLoadResult(source, state with { Manual = manual, Results = results, LeftOut = leftOut }, diagnostics);
    }

    public static string Serialize(FleetState state)
    {
        // The emitter has its own newline setting (Environment.NewLine by default) and ignores the writer's, so
        // LF has to be asked for here or a Windows box rewrites every line of the file in its first commit.
        var writer = new StringWriter();
        var emitter = new Emitter(writer, EmitterSettings.Default.WithNewLine("\n"));

        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart());
        emitter.Emit(new Comment($"Where this machine stands against {SpecLoader.FileName}. Written by HermitCrab.", false));
        emitter.Emit(new Comment("Tick a manual step by giving it a date under `manual`.", false));
        emitter.Emit(new MappingStart());

        Scalar(emitter, "host", state.Host);

        if (state.Manual.Count > 0)
        {
            emitter.Emit(new Scalar("manual"));
            emitter.Emit(new MappingStart());
            foreach (var (id, tick) in state.Manual.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Scalar(emitter, id, tick.On?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? "done");
            }

            emitter.Emit(new MappingEnd());
        }

        if (state.CheckedAt is { } at)
        {
            Scalar(emitter, "checked", at.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        }

        if (state.Results.Count > 0)
        {
            emitter.Emit(new Scalar("results"));
            emitter.Emit(new MappingStart());
            foreach (var (id, result) in state.Results.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                Scalar(emitter, id, result.At is { } when
                    ? $"{result.State.Key()} {when.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture)}"
                    : result.State.Key());
            }

            emitter.Emit(new MappingEnd());
        }

        if (state.LeftOut.Count > 0)
        {
            emitter.Emit(new Scalar(LeftOutKey));
            emitter.Emit(new MappingStart());
            foreach (var kind in state.LeftOut.Select(Split).GroupBy(k => k.Kind, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                emitter.Emit(new Scalar(kind.Key));
                emitter.Emit(new SequenceStart(null, null, true, SequenceStyle.Block));
                foreach (var name in kind.Select(k => k.Name).Order(StringComparer.Ordinal))
                {
                    emitter.Emit(new Scalar(name));
                }

                emitter.Emit(new SequenceEnd());
            }

            emitter.Emit(new MappingEnd());
        }

        emitter.Emit(new MappingEnd());
        emitter.Emit(new DocumentEnd(isImplicit: true));
        emitter.Emit(new StreamEnd());
        return writer.ToString();
    }

    /// <summary>The key for packages left out of "not in setup" on this machine. HermitCrab before it reads a file with
    /// it as a warning (an unknown key, dropped when it next writes the file), never an error.</summary>
    public const string LeftOutKey = "left-out";

    private static (string Kind, string Name) Split(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? (key[..colon], key[(colon + 1)..]) : ("other", key);
    }

    private static void Scalar(IEmitter emitter, string key, string value)
    {
        emitter.Emit(new Scalar(key));
        emitter.Emit(new Scalar(value));
    }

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
