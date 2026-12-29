using System.Text.Json;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Spec;

/// <summary>The question a repo's chezmoi config template asks to learn a machine's profile.</summary>
/// <param name="Template">The template's file name, such as <c>.chezmoi.toml.tmpl</c>.</param>
/// <param name="Prompt">The question's text. chezmoi keys <c>--promptChoice</c> by it, not by the data key.</param>
/// <param name="Choices">The profiles it offers: the repo's profiles.</param>
public sealed record ProfilePrompt(string Template, string Prompt, IReadOnlyList<string> Choices);

/// <summary>This machine's profile as chezmoi has it, or why it couldn't be read.</summary>
/// <param name="Profile">The profile; null when chezmoi's config has none.</param>
/// <param name="Problem">Why chezmoi couldn't say, in its words.</param>
/// <param name="ConfigFile">The config file chezmoi reads and <c>init</c> writes (<c>.chezmoi.configFile</c>), whether or
/// not it exists yet.</param>
public sealed record MachineProfile(string? Profile, string? Problem = null, string? ConfigFile = null);

/// <summary>A question a config template asks once besides the profile's (<c>promptStringOnce . "email" "Email"</c>).</summary>
/// <param name="Kind">Which <c>prompt*Once</c>: String, Bool, Int, Choice or Multichoice.</param>
/// <param name="Key">The data key it saves its answer under, a path such as <c>git.email</c>.</param>
/// <param name="Prompt">The question's text, which chezmoi keys its answer flags by.</param>
public sealed record OnceQuestion(string Kind, string Key, string Prompt);

/// <summary>A config template with a profile added to its question, or why it wasn't.</summary>
/// <param name="Text">The whole template, changed only by the new choice; null when refused.</param>
/// <param name="Problem">Why it was refused, for a person.</param>
public sealed record ProfileTemplateEdit(string? Text, string? Problem);

/// <summary>
/// Profiles let one spec repo serve different kinds of machine. A machine's profile lives in chezmoi's data
/// (<c>.profile</c>), asked once at <c>chezmoi init</c> by <c>promptChoiceOnce . "profile" …</c> in the repo's config
/// template. Packages for one profile go in <c>Brewfile.&lt;profile&gt;</c> or <c>configuration.&lt;profile&gt;.dsc.yaml</c>
/// beside the shared file, and spec items name theirs with <c>profiles:</c>.
/// </summary>
public static partial class Profiles
{
    /// <summary>The chezmoi data key that holds the profile.</summary>
    public const string DataKey = "profile";

    /// <summary>The question HermitCrab's own template asks.</summary>
    public const string DefaultPrompt = "Which profile is this machine";

    public const string DefaultProfile = "standard";

    /// <summary>chezmoi's config templates, in the order it looks for them.</summary>
    public static readonly IReadOnlyList<string> TemplateNames =
        [".chezmoi.toml.tmpl", ".chezmoi.yaml.tmpl", ".chezmoi.yml.tmpl", ".chezmoi.json.tmpl", ".chezmoi.jsonc.tmpl"];

    public static string BrewfileName(string profile) => $"{Workspace.BrewfileName}.{profile}";

    public static string WingetConfigurationName(string profile) => $"configuration.{profile}.dsc.yaml";

    /// <summary>A profile names files, so it's letters, digits, dots, dashes and underscores, starting with a letter or digit.</summary>
    public static bool IsValidName(string name) => ValidName().IsMatch(name);

    /// <summary>A profile as it's safe to put on a terminal: chezmoi's config can hold anything, and a control or
    /// format character there (an escape sequence, a bidi override) would act on the terminal. Each becomes <c>?</c>.</summary>
    public static string Printable(string profile) =>
        string.Concat(profile.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '?' : c));

    /// <summary>HermitCrab's config template for a new repo: asks once which of <paramref name="profiles"/> this
    /// machine is, and keeps the answer in chezmoi's data.</summary>
    public static string Template(IReadOnlyList<string> profiles) =>
        "{{- /* Which kind of machine this is. chezmoi asks once, at chezmoi init, and keeps the answer in its config.\n" +
        "       HermitCrab checks Brewfile.<profile> beside the Brewfile, and the items whose profiles: name it.\n" +
        "       Add a name to the list to offer another profile. */ -}}\n" +
        $"{{{{- $profile := promptChoiceOnce . \"{DataKey}\" \"{DefaultPrompt}\" (list {string.Join(' ', profiles.Select(p => $"\"{p}\""))}) -}}}}\n" +
        "[data]\n" +
        "    profile = {{ $profile | quote }}\n";

    /// <summary>Find the profile question in a config template: <c>promptChoiceOnce . "profile" "&lt;prompt&gt;"</c>
    /// followed by <c>(list "a" "b")</c>, or by a variable set to one. Null when the template asks no such question.</summary>
    public static ProfilePrompt? ParsePrompt(string template, string fileName)
    {
        var call = PromptCall().Match(template);
        if (!call.Success)
        {
            return null;
        }

        var list = call.Groups["list"].Success ? call.Groups["list"].Value : null;
        if (call.Groups["var"].Success)
        {
            var assigned = Regex.Match(template, $@"{Regex.Escape(call.Groups["var"].Value)}\s*:?=\s*list\s+(?<list>(?:""(?:[^""\\]|\\.)*""\s*)+)");
            list = assigned.Success ? assigned.Groups["list"].Value : null;
        }

        var choices = list is null ? [] : Strings().Matches(list).Select(m => Unquote(m.Value)).Distinct(StringComparer.Ordinal).ToList();
        return choices.Count == 0 ? null : new ProfilePrompt(fileName, Unquote(call.Groups["prompt"].Value), choices);
    }

    /// <summary>Add <paramref name="profile"/> to the end of the profile question's list in <paramref name="template"/>,
    /// changing nothing else: the inline <c>(list …)</c>, or the <c>list</c> a variable it passes is set to. Refused, with
    /// the template unchanged, when the name can't be a profile or is one already (in any case, since it names a file),
    /// when the template doesn't ask the question, or asks it in a way this can't edit safely. The edit is read back, and
    /// anything but the same question with one more choice is refused.</summary>
    public static ProfileTemplateEdit AddChoice(string template, string fileName, string profile)
    {
        if (NameProblem(profile, []) is { } bad)
        {
            return Refused(bad);
        }

        var calls = PromptCall().Matches(template);
        if (calls.Count == 0)
        {
            return Refused(template.Contains("promptChoiceOnce . \"profile\"", StringComparison.Ordinal)
                ? $"HermitCrab can't read the profile question in {fileName} safely, so it changed nothing. Add {profile} to its list by hand."
                : $"{fileName} doesn't ask which profile a machine is, so there's no list to add {profile} to.");
        }

        if (calls.Count > 1)
        {
            return Refused($"{fileName} asks which profile a machine is more than once, so HermitCrab can't tell which list to add {profile} to. Add it by hand.");
        }

        var call = calls[0];
        var list = call.Groups["list"];
        if (call.Groups["var"].Success)
        {
            var assigned = Regex.Matches(template, $@"{Regex.Escape(call.Groups["var"].Value)}\s*:?=\s*list\s+(?<list>(?:""(?:[^""\\]|\\.)*""\s*)+)");
            if (assigned.Count != 1)
            {
                return Refused($"HermitCrab can't tell which list {call.Groups["var"].Value} is in {fileName}, so it changed nothing. Add {profile} to it by hand.");
            }

            list = assigned[0].Groups["list"];
        }

        var before = ParsePrompt(template, fileName);
        if (before is null)
        {
            return Refused($"HermitCrab can't read the profile question in {fileName} safely, so it changed nothing. Add {profile} to its list by hand.");
        }

        if (NameProblem(profile, before.Choices) is { } taken)
        {
            return Refused(taken);
        }

        // After the list's last string, so its spacing, line breaks and closing parenthesis stay as they were.
        var last = Strings().Matches(list.Value)[^1];
        var text = template.Insert(list.Index + last.Index + last.Length, $" \"{profile}\"");
        return ParsePrompt(text, fileName) is { } after && after.Prompt == before.Prompt && after.Choices.SequenceEqual([.. before.Choices, profile])
            ? new ProfileTemplateEdit(text, null)
            : Refused($"HermitCrab can't add {profile} to the profile question in {fileName} safely, so it changed nothing. Add it to the list by hand.");

        static ProfileTemplateEdit Refused(string problem) => new(null, problem);
    }

    /// <summary>Why <paramref name="name"/> can't be a new profile beside <paramref name="choices"/>, or null when it can:
    /// it must be a safe file name, and not one of them in any case, since a profile names a file.</summary>
    public static string? NameProblem(string name, IReadOnlyList<string> choices)
    {
        if (!IsValidName(name))
        {
            return $"{Printable(name)} can't be a profile: use letters, digits, dots, dashes and underscores, starting with a letter or digit.";
        }

        return choices.FirstOrDefault(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) switch
        {
            null => null,
            var taken when taken == name => $"{name} is one of the repo's profiles already.",
            var taken => $"{Printable(taken)} is one of the repo's profiles already, and a profile names a file: {name} would be the same file on a Mac or Windows.",
        };
    }

    /// <summary>What switching this machine from <paramref name="from"/> to <paramref name="to"/> changes: the items for
    /// only some profiles that are checked now and won't be, and the ones that will be. Items shared by every profile, or
    /// for another OS, don't change.</summary>
    public static (IReadOnlyList<string> Stops, IReadOnlyList<string> Starts) Switching(IEnumerable<CatalogItem> items, TargetOs os, string? from, string to)
    {
        var profileOnly = items.Where(i => i.Item.Profiles.Count > 0 && i.Item.AppliesTo(os)).ToList();
        return (
            [.. profileOnly.Where(i => i.Item.AppliesToProfile(from) && !i.Item.AppliesToProfile(to)).Select(i => i.Id).Distinct(StringComparer.Ordinal)],
            [.. profileOnly.Where(i => !i.Item.AppliesToProfile(from) && i.Item.AppliesToProfile(to)).Select(i => i.Id).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>The questions <paramref name="template"/> asks once other than the profile's. <c>chezmoi init --prompt</c>
    /// asks every one of them again, not only the profile's.</summary>
    public static IReadOnlyList<OnceQuestion> OtherQuestions(string template) =>
        [.. OnceCall().Matches(template)
            .Select(m => new OnceQuestion(m.Groups["kind"].Value, Unquote(m.Groups["key"].Value), Unquote(m.Groups["prompt"].Value)))
            .Where(q => q.Key != DataKey)];

    /// <summary>The flags that answer <paramref name="questions"/> with what this machine has already (<paramref name="data"/>,
    /// <c>chezmoi data --format=json</c>), so <c>chezmoi init --prompt</c> can ask the profile again with no terminal and
    /// change nothing else. A problem, and no flags, when one can't be answered that way: chezmoi has no value for it, it's a
    /// multiple choice, or its text or value has a comma or <c>=</c>, which chezmoi reads as the next answer.</summary>
    /// <param name="questions">The questions to answer.</param>
    /// <param name="data">This machine's <c>chezmoi data --format=json</c>.</param>
    /// <param name="enabling">For turning profiles on, which the problem then names, rather than changing the profile.</param>
    public static (IReadOnlyList<string> Arguments, string? Problem) AnswersFor(IReadOnlyList<OnceQuestion> questions, string data, bool enabling = false)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(data);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return ([], "chezmoi data didn't print JSON.");
        }

        var arguments = new List<string>();
        foreach (var question in questions)
        {
            var value = Lookup(root, question.Key) switch
            {
                { ValueKind: JsonValueKind.String } v when question.Kind is "String" or "Choice" => v.GetString(),
                { ValueKind: JsonValueKind.True or JsonValueKind.False } v when question.Kind == "Bool" => v.GetBoolean() ? "true" : "false",
                { ValueKind: JsonValueKind.Number } v when question.Kind == "Int" => v.GetRawText(),
                _ => null,
            };
            if (value is null || question.Prompt.Contains(',') || question.Prompt.Contains('=') || value.Contains(','))
            {
                return ([], enabling
                    ? $"Turning profiles on has chezmoi init run the template, and HermitCrab can't answer \"{Printable(question.Prompt)}\" for it with this machine's {Printable(question.Key)}. Nothing changed; add the profile question by hand, as the docs show."
                    : $"Changing the profile has chezmoi ask its questions again, and HermitCrab can't answer \"{Printable(question.Prompt)}\" for it with this machine's {Printable(question.Key)}. Run chezmoi init --prompt in a terminal to change the profile.");
            }

            arguments.Add($"--prompt{question.Kind}");
            arguments.Add($"{question.Prompt}={value}");
        }

        return (arguments, null);

        static JsonElement? Lookup(JsonElement at, string path)
        {
            foreach (var part in path.Split('.'))
            {
                if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(part, out at))
                {
                    return null;
                }
            }

            return at;
        }
    }

    /// <summary>The repo's chezmoi config template, the first of <see cref="TemplateNames"/> it has, as its name and text.</summary>
    public static async Task<(string Name, string Text)?> ReadTemplateAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        foreach (var name in TemplateNames)
        {
            if (await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, name, target), ct).ConfigureAwait(false) is { } text)
            {
                return (name, text);
            }
        }

        return null;
    }

    /// <summary>The repo's profile question, from whichever config template it has.</summary>
    public static async Task<ProfilePrompt?> ReadPromptAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default) =>
        await ReadTemplateAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false) is { } template ? ParsePrompt(template.Text, template.Name) : null;

    /// <summary><c>chezmoi data --format=json</c> as chezmoi prints it, or why it couldn't.</summary>
    public static async Task<(string? Json, string? Problem)> ReadDataAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        var run = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target),
            exe => new CommandRequest(exe, ["--source", sourceDirectory, "--no-tty", "data", "--format=json"]) { Timeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
        return run.Ok ? (run.Stdout, null) : (null, BackendResults.Why(run, "chezmoi"));
    }

    /// <summary>This machine's profile: <c>.profile</c> in <c>chezmoi data</c>, which is what templates see.</summary>
    public static async Task<MachineProfile> ReadMachineProfileAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        var (json, problem) = await ReadDataAsync(transport, target, sourceDirectory, ct).ConfigureAwait(false);
        return json is null ? new MachineProfile(null, problem) : ParseData(json);
    }

    internal static MachineProfile ParseData(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new MachineProfile(null);
            }

            var configFile = root.TryGetProperty("chezmoi", out var chezmoi) && chezmoi.ValueKind == JsonValueKind.Object
                && chezmoi.TryGetProperty("configFile", out var file) && file.ValueKind == JsonValueKind.String
                ? file.GetString()
                : null;
            var profile = root.TryGetProperty(DataKey, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } p
                ? p
                : null;
            return new MachineProfile(profile, null, configFile);
        }
        catch (JsonException)
        {
            return new MachineProfile(null, "chezmoi data didn't print JSON.");
        }
    }

    // A Go interpreted string literal, decoded as Go does: \n, \t, \x2d, \u002d and the rest, so the question is the
    // text chezmoi keys --promptChoice by.
    private static string Unquote(string quoted) => GoEscape().Replace(quoted[1..^1], m => m.Groups["c"].Value[0] switch
    {
        'n' => "\n",
        't' => "\t",
        'r' => "\r",
        'a' => "\a",
        'b' => "\b",
        'f' => "\f",
        'v' => "\v",
        'x' or 'u' or 'U' => char.ConvertFromUtf32(Convert.ToInt32(m.Groups["c"].Value[1..], 16)),
        >= '0' and <= '7' => ((char)Convert.ToInt32(m.Groups["c"].Value, 8)).ToString(),
        _ => m.Groups["c"].Value,
    });

    [GeneratedRegex(@"\\(?<c>x[0-9A-Fa-f]{2}|u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|[0-7]{3}|.)")]
    private static partial Regex GoEscape();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex ValidName();

    [GeneratedRegex(@"promptChoiceOnce\s+\.\s+""profile""\s+(?<prompt>""(?:[^""\\]|\\.)*"")\s+(?:\(\s*list\s+(?<list>(?:""(?:[^""\\]|\\.)*""\s*)+)\)|(?<var>\$[A-Za-z_][A-Za-z0-9_]*))")]
    private static partial Regex PromptCall();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""")]
    private static partial Regex Strings();

    [GeneratedRegex(@"prompt(?<kind>String|Bool|Int|Choice|Multichoice)Once\s+\.\s+(?<key>""(?:[^""\\]|\\.)*"")\s+(?<prompt>""(?:[^""\\]|\\.)*"")")]
    private static partial Regex OnceCall();
}
