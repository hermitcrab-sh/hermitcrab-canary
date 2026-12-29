using System.Text.RegularExpressions;

namespace HermitCrab.Engine.Spec;

/// <summary>Starting profiles on a repo that has none: the profile question, and <c>profile</c> under <c>[data]</c>, put
/// into its chezmoi config template, or into a template made from this machine's chezmoi config.</summary>
public static partial class Profiles
{
    /// <summary>The line that asks the question, as <see cref="Template"/> writes it, with no whitespace trimmed after
    /// it: the template's own first line may be indented (YAML), and a blank line at the top of a config is harmless.</summary>
    public static string QuestionLine(string profile) =>
        $"{{{{- $profile := promptChoiceOnce . \"{DataKey}\" \"{DefaultPrompt}\" (list \"{profile}\") }}}}\n";

    /// <summary>The <c>profile</c> entry under <c>[data]</c> (TOML) or <c>data:</c> (YAML), without its indent.</summary>
    public static string DataLine(string fileName) =>
        IsYaml(fileName) ? "profile: {{ $profile | quote }}" : "profile = {{ $profile | quote }}";

    /// <summary>The config template chezmoi would read for a config file named <paramref name="configFile"/>
    /// (<c>chezmoi.toml</c> → <c>.chezmoi.toml.tmpl</c>), or null for a format HermitCrab doesn't edit (JSON).</summary>
    public static string? TemplateNameFor(string configFile) => Path.GetExtension(configFile).ToLowerInvariant() switch
    {
        ".toml" => ".chezmoi.toml.tmpl",
        ".yaml" or ".yml" => ".chezmoi.yaml.tmpl",
        _ => null,
    };

    /// <summary>Make <paramref name="template"/> ask which profile a machine is, offering only <paramref name="profile"/>,
    /// and keep the answer as <c>profile</c> in chezmoi's data. Two lines are added, the question at the top and the
    /// entry first under <c>[data]</c> (a <c>[data]</c> table at the end when it has none), and everything else stays
    /// byte for byte; a <c>profile</c> it sets to a plain string already is replaced by the answer. Refused, with the
    /// template unchanged, when the name can't be a profile, the template asks the question already, uses
    /// <c>$profile</c>, is JSON, or builds its data in a way this can't edit safely: inside a condition, inline, twice,
    /// or within a multi-line string.</summary>
    public static ProfileTemplateEdit AddQuestion(string template, string fileName, string profile)
    {
        if (NameProblem(profile, []) is { } bad)
        {
            return Refused(bad);
        }

        if (template.Contains("promptChoiceOnce . \"profile\"", StringComparison.Ordinal) || PromptCall().IsMatch(template))
        {
            return Refused($"{fileName} asks which profile a machine is already, so HermitCrab changed nothing.");
        }

        if (ProfileVariable().IsMatch(template))
        {
            return Refused($"{fileName} uses $profile already, so HermitCrab can't add its own without changing what it means. HermitCrab changed nothing; add the question by hand, as the docs show.");
        }

        if (!IsYaml(fileName) && !fileName.Contains(".toml", StringComparison.OrdinalIgnoreCase))
        {
            return Refused($"HermitCrab edits TOML and YAML config templates, not {fileName}, so it changed nothing. Add the question by hand, as the docs show.");
        }

        var data = IsYaml(fileName) ? YamlData(template, fileName) : TomlData(template, fileName);
        if (data.Problem is { } problem)
        {
            return Refused($"{problem} HermitCrab changed nothing; add the question by hand, as the docs show.");
        }

        var question = QuestionLine(profile);
        var text = question + data.Text;
        return ParsePrompt(text, fileName) is { } asked && asked.Prompt == DefaultPrompt && asked.Choices.SequenceEqual([profile])
            ? new ProfileTemplateEdit(text, null)
            : Refused($"HermitCrab couldn't add the profile question to {fileName} safely, so it changed nothing.");
    }

    /// <summary>A config template made from this machine's chezmoi config, <paramref name="config"/>, so the next
    /// <c>chezmoi init</c> writes the same config back with the profile added: the text kept as it is, every <c>{{</c> and
    /// <c>}}</c> in it written so the template prints them rather than runs them (chezmoi's own settings, such as a merge
    /// command's arguments, can hold them), and then <see cref="AddQuestion"/>. With no config yet, HermitCrab's own
    /// template.</summary>
    public static ProfileTemplateEdit TemplateFromConfig(string? config, string templateName, string profile)
    {
        if (config is null)
        {
            return NameProblem(profile, []) is { } bad ? Refused(bad) : new ProfileTemplateEdit(Template([profile]), null);
        }

        return AddQuestion(Delimiters().Replace(config, m => m.Value == "{{" ? "{{ \"{{\" }}" : "{{ \"}}\" }}"), templateName, profile);
    }

    /// <summary>Lines of <paramref name="config"/> whose values are this machine's (its host name, its home folder, an email
    /// address): copied into the repo's template, they become every machine's.</summary>
    public static IReadOnlyList<string> MachineValues(string config, string? hostname, string? homeDirectory) =>
        [.. config.Split('\n').Select(l => l.Trim()).Where(l => !l.StartsWith('#') && Assignment().Match(l) is { Success: true } m
            && (Email().IsMatch(m.Groups["value"].Value)
                || (hostname is { Length: >= 3 } host && m.Groups["value"].Value.Contains(host, StringComparison.OrdinalIgnoreCase))
                || (homeDirectory is { Length: > 1 } home && m.Groups["value"].Value.Contains(home, StringComparison.Ordinal))))];

    /// <summary>The keys of <paramref name="config"/> that look like they hold a secret (a token, a password): the repo is
    /// pushed, so HermitCrab won't copy them into it. A true, false or number is a setting, such as chezmoi's own
    /// <c>[age] passphrase = true</c>, not a secret.</summary>
    public static IReadOnlyList<string> SecretKeys(string config) =>
        [.. config.Split('\n').Select(l => l.Trim()).Where(l => !l.StartsWith('#'))
            .Select(l => Assignment().Match(l)).Where(m => m.Success && SecretName().IsMatch(m.Groups["key"].Value) && !Setting().IsMatch(m.Groups["value"].Value))
            .Select(m => m.Groups["key"].Value.Trim('"', '\''))];

    /// <summary>The lines <paramref name="after"/> adds to <paramref name="before"/> (<c>+ </c>) and takes out of it
    /// (<c>- </c>), in order: what a question shows as exactly what will be written.</summary>
    public static IReadOnlyList<string> LineChanges(string before, string after)
    {
        string[] a = before.Length == 0 ? [] : before.TrimEnd('\n').Split('\n');
        string[] b = after.TrimEnd('\n').Split('\n');

        // The longest common run of lines, then a walk through it.
        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var changes = new List<string>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                x++;
                y++;
            }
            else if (x < a.Length && (y == b.Length || common[x + 1, y] >= common[x, y + 1]))
            {
                changes.Add("- " + a[x++].TrimEnd('\r'));
            }
            else
            {
                changes.Add("+ " + b[y++].TrimEnd('\r'));
            }
        }

        return changes;
    }

    private static bool IsYaml(string fileName) =>
        fileName.Contains(".yaml", StringComparison.OrdinalIgnoreCase) || fileName.Contains(".yml", StringComparison.OrdinalIgnoreCase);

    private static ProfileTemplateEdit Refused(string problem) => new(null, problem);

    /// <summary>The template with <c>profile = …</c> first in its <c>[data]</c> table.</summary>
    private static ProfileTemplateEdit TomlData(string template, string fileName)
    {
        var entry = DataLine(fileName);
        var lines = Lines(template);
        if (lines.Any(l => Regex.IsMatch(l.Text, @"^\s*(data\s*=|data\s*\.|""data""|'data'|\[\[\s*data\b)")))
        {
            return Refused($"{fileName} sets its data inline or as dotted keys, and HermitCrab only adds to a [data] table.");
        }

        var headers = lines.Where(l => Regex.IsMatch(l.Text, @"^\s*\[\s*data\s*\]\s*(#.*)?$")).ToList();
        if (headers.Count > 1)
        {
            return Refused($"{fileName} has more than one [data] table, so HermitCrab can't tell which this machine gets.");
        }

        if (headers.Count == 0)
        {
            // A sub-table such as [data.git] is defined after [data] would be: the new table goes just before the first.
            if (lines.FirstOrDefault(l => Regex.IsMatch(l.Text, @"^\s*\[\s*data\s*\.")) is { } sub)
            {
                return Plain(template, sub.Start, fileName) ?? Insert(template, sub.Start, $"[data]\n    {entry}\n\n");
            }

            // At the end, a new table is valid TOML whatever came before, and outside every condition.
            var end = template.Length == 0 || template.EndsWith('\n') ? "" : "\n";
            return new ProfileTemplateEdit($"{template}{end}\n[data]\n    {entry}\n", null);
        }

        var header = headers[0];
        if (Plain(template, header.Start, fileName) is { } refused)
        {
            return refused;
        }

        var body = lines.SkipWhile(l => l != header).Skip(1).TakeWhile(l => !Regex.IsMatch(l.Text, @"^\s*\[")).ToList();
        var indent = body.FirstOrDefault(l => KeyLine().IsMatch(l.Text)) is { } key ? Regex.Match(key.Text, @"^\s*").Value : "    ";
        return WithEntry(template, header, body, indent, entry, @"^\s*profile\s*=", @"^\s*profile\s*=\s*""[^""\\]*""\s*(#.*)?$", fileName);
    }

    /// <summary>The template with <c>profile: …</c> first under its top-level <c>data:</c>.</summary>
    private static ProfileTemplateEdit YamlData(string template, string fileName)
    {
        var entry = DataLine(fileName);
        var lines = Lines(template);
        if (lines.Any(l => Regex.IsMatch(l.Text, @"^(---|\.\.\.)\s*$") && l.Start > 0) || lines.Any(l => Regex.IsMatch(l.Text, @"^\s*(\[|\{(?!\{))")))
        {
            return Refused($"{fileName} isn't a single block-style YAML document, so HermitCrab can't tell where its data is.");
        }

        var headers = lines.Where(l => Regex.IsMatch(l.Text, @"^[""']?data[""']?\s*:")).ToList();
        if (headers.Count > 1)
        {
            return Refused($"{fileName} has data: more than once, so HermitCrab can't tell which this machine gets.");
        }

        if (headers.Count == 0)
        {
            var end = template.Length == 0 || template.EndsWith('\n') ? "" : "\n";
            return new ProfileTemplateEdit($"{template}{end}data:\n    {entry}\n", null);
        }

        var header = headers[0];
        if (!Regex.IsMatch(header.Text, @"^data:\s*(#.*)?$"))
        {
            return Refused($"{fileName} writes data: inline or with an anchor, and HermitCrab only adds to a plain data: block.");
        }

        if (Plain(template, header.Start, fileName) is { } refused)
        {
            return refused;
        }

        // The block runs until the next line at the left margin; its first entry's indent is the block's.
        var body = lines.SkipWhile(l => l != header).Skip(1)
            .TakeWhile(l => l.Text.Trim().Length == 0 || l.Text.TrimStart().StartsWith('#') || char.IsWhiteSpace(l.Text[0])).ToList();
        var first = body.FirstOrDefault(l => l.Text.Trim().Length > 0 && !l.Text.TrimStart().StartsWith('#') && !l.Text.TrimStart().StartsWith("{{", StringComparison.Ordinal));
        var indent = first is null ? "    " : Regex.Match(first.Text, @"^\s*").Value;
        var children = body.Where(l => Regex.Match(l.Text, @"^\s*").Value == indent).ToList();
        return WithEntry(template, header, children, indent, entry, @"^\s*[""']?profile[""']?\s*:", @"^\s*profile:\s*(""[^""\\]*""|'[^']*'|[A-Za-z0-9_.-]+)\s*(#.*)?$", fileName);
    }

    /// <summary><paramref name="entry"/> on the line after <paramref name="header"/>; or, when the table has a profile
    /// already, in its place when it's a plain string, and refused when it's anything else.</summary>
    private static ProfileTemplateEdit WithEntry(string template, Line header, IReadOnlyList<Line> body, string indent, string entry, string anyProfile, string plainProfile, string fileName)
    {
        var existing = body.Where(l => Regex.IsMatch(l.Text, anyProfile)).ToList();
        if (existing.Count > 1 || existing.Any(l => !Regex.IsMatch(l.Text, plainProfile)))
        {
            return Refused($"{fileName} sets profile in its data in a way HermitCrab can't replace safely.");
        }

        if (existing.Count == 1)
        {
            var old = existing[0];
            var lead = Regex.Match(old.Text, @"^\s*").Value;
            return new ProfileTemplateEdit(template[..old.Start] + lead + entry + template[(old.Start + old.Text.Length)..], null);
        }

        var next = template.IndexOf('\n', header.Start);
        return Insert(template, next < 0 ? template.Length + 1 : next + 1, $"{indent}{entry}\n");
    }

    /// <summary>Refused when <paramref name="at"/> is inside a template condition, loop or <c>with</c> (the entry would only
    /// be there sometimes) or a multi-line string; null when it's plain text at the top level.</summary>
    private static ProfileTemplateEdit? Plain(string template, int at, string fileName)
    {
        var before = template[..at];
        var depth = 0;
        foreach (Match action in Action().Matches(before))
        {
            depth += action.Groups["open"].Success ? 1 : action.Groups["end"].Success ? -1 : 0;
        }

        if (depth != 0)
        {
            return Refused($"{fileName} sets its data inside a template condition or loop, so HermitCrab can't add to it for every machine.");
        }

        return (Regex.Matches(before, "\"\"\"").Count + Regex.Matches(before, "'''").Count) % 2 != 0
            ? Refused($"{fileName} has [data] inside a multi-line string, so HermitCrab can't tell where its data is.")
            : null;
    }

    private static ProfileTemplateEdit Insert(string template, int at, string text) =>
        at > template.Length ? new ProfileTemplateEdit(template + "\n" + text, null) : new ProfileTemplateEdit(template.Insert(at, text), null);

    private sealed record Line(int Start, string Text);

    private static List<Line> Lines(string text)
    {
        var lines = new List<Line>();
        for (var start = 0; start <= text.Length;)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0)
            {
                if (start < text.Length)
                {
                    lines.Add(new Line(start, text[start..]));
                }

                break;
            }

            lines.Add(new Line(start, text[start..end].TrimEnd('\r')));
            start = end + 1;
        }

        return lines;
    }

    [GeneratedRegex(@"\$profile\b")]
    private static partial Regex ProfileVariable();

    [GeneratedRegex(@"\{\{|\}\}")]
    private static partial Regex Delimiters();

    // A template action: {{ if }}, {{ range }}, {{ with }}, {{ define }} and {{ block }} open a body that {{ end }} closes.
    // Comments are skipped, so a word in one doesn't count.
    [GeneratedRegex(@"\{\{-?\s*(?:/\*.*?\*/|(?<open>(?:if|range|with|define|block)\b)|(?<end>end\b)|[^}]*)[^}]*-?\}\}", RegexOptions.Singleline)]
    private static partial Regex Action();

    [GeneratedRegex(@"^\s*[A-Za-z0-9_""'.-]+\s*[=:]")]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"^(?<key>[A-Za-z0-9_""'.-]+)\s*[=:]\s*(?<value>.+)$")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"token|passw|passphrase|secret|api_?key|private_?key|credential", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    [GeneratedRegex(@"^(true|false|[0-9.+-]+)\s*(#.*)?$")]
    private static partial Regex Setting();
}
