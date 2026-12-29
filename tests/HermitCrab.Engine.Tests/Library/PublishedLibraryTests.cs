using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Library;

namespace HermitCrab.Engine.Tests.Library;

/// <summary>The guard on the library: a published version of an entry never changes and never goes away, because specs
/// pin them (<c>recipe: tailscale@1</c>). <c>published.lock</c> records every published version; see the library's README.</summary>
[TestClass]
public sealed class PublishedLibraryTests
{
    private static readonly string[] Kinds = ["settings", "recipes"];

    [TestMethod]
    public void Every_published_version_is_unchanged_and_every_entry_is_published()
    {
        var problems = Problems(BuiltInBytes(), File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "published.lock")));

        problems.Should().BeEmpty("a published version never changes or goes away; a new one gets its line at the end of published.lock");
    }

    [TestMethod]
    public void Editing_or_removing_a_published_entry_fails_the_guard_and_a_new_one_says_what_to_add()
    {
        var lockText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "published.lock"));
        var json = Encoding.UTF8.GetString(BuiltInBytes());

        var edited = json.Replace("\"title\": \"Tailscale\"", "\"title\": \"Tailscale VPN\"", StringComparison.Ordinal);
        edited.Should().NotBe(json);
        Problems(Encoding.UTF8.GetBytes(edited), lockText).Should().ContainSingle(p => p.Contains("recipes tailscale@1 has changed", StringComparison.Ordinal));

        var removed = Regex.Replace(json, @"(""id"": ""tailscale"",\s+""version"": )1", "${1}2");
        removed.Should().NotBe(json);
        var problems = Problems(Encoding.UTF8.GetBytes(removed), lockText);
        problems.Should().Contain(p => p.Contains("recipes tailscale@1 is published and missing", StringComparison.Ordinal));
        problems.Should().Contain(p => p.StartsWith("not published yet: add this line to published.lock: recipes tailscale@2 ", StringComparison.Ordinal));
    }

    [TestMethod]
    public void The_hash_is_of_the_same_text_update_tweaks_hashes()
    {
        // Python's json.dumps(entry, sort_keys=True, separators=(",", ":"), ensure_ascii=True).
        using var document = JsonDocument.Parse("""{"b": "é\n\"<&'\u007f\\", "a": [1, true, null, {"z": 1, "y": "😀"}]}""");

        Canonical(document.RootElement).Should().Be("""{"a":[1,true,null,{"y":"\ud83d\ude00","z":1}],"b":"\u00e9\n\"<&'\u007f\\"}""");
    }

    internal static byte[] BuiltInBytes()
    {
        using var stream = typeof(LibraryFile).Assembly.GetManifestResourceStream("HermitCrab.Engine.Library.library.json")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static List<string> Problems(byte[] library, string lockText)
    {
        var locked = lockText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#'))
            .Select(line => line.Split(' '))
            .ToDictionary(parts => (parts[0], parts[1]), parts => parts[2]);
        var problems = new List<string>();
        var present = new HashSet<(string, string)>();
        using var document = JsonDocument.Parse(library);
        foreach (var kind in Kinds)
        {
            foreach (var entry in document.RootElement.GetProperty(kind).EnumerateArray())
            {
                var key = (kind, string.Create(CultureInfo.InvariantCulture, $"{entry.GetProperty("id").GetString()}@{entry.GetProperty("version").GetInt32()}"));
                var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(Canonical(entry))));
                present.Add(key);
                if (!locked.TryGetValue(key, out var publishedDigest))
                {
                    problems.Add($"not published yet: add this line to published.lock: {key.Item1} {key.Item2} {digest}");
                }
                else if (publishedDigest != digest)
                {
                    problems.Add($"{key.Item1} {key.Item2} has changed since it was published. Put it back and add a new version.");
                }
            }
        }

        problems.AddRange(locked.Keys.Where(k => !present.Contains(k)).Select(k => $"{k.Item1} {k.Item2} is published and missing. Put it back."));
        return problems;
    }

    // Sorted keys, no spaces, and every character outside printable ASCII escaped, as Python's ensure_ascii does.
    internal static string Canonical(JsonElement element)
    {
        var text = new StringBuilder();
        Write(element, text);
        return text.ToString();
    }

    private static void Write(JsonElement element, StringBuilder text)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                text.Append('{');
                var first = true;
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    text.Append(first ? "" : ",");
                    first = false;
                    Quote(property.Name, text);
                    text.Append(':');
                    Write(property.Value, text);
                }

                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    text.Append(index++ == 0 ? "" : ",");
                    Write(item, text);
                }

                text.Append(']');
                break;
            case JsonValueKind.String:
                Quote(element.GetString()!, text);
                break;
            default:
                text.Append(element.GetRawText());
                break;
        }
    }

    private static void Quote(string value, StringBuilder text)
    {
        text.Append('"');
        foreach (var c in value)
        {
            text.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                '\b' => "\\b",
                '\f' => "\\f",
                >= ' ' and <= '~' => c.ToString(),
                _ => string.Create(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}"),
            });
        }

        text.Append('"');
    }
}
