using System.Globalization;

namespace HermitCrab.Ui.Status;

/// <summary>
/// The <c>/</c> filter (design/README.md › Interactions › Filter): words that each item must match. A word is
/// text found in the id, or a <c>state:</c>, <c>kind:</c>, <c>backend:</c> or <c>stage:</c> token; a leading <c>-</c>
/// negates it. <c>-state:ok brew</c> is every brew item that isn't ok; <c>stage:10</c> is stage 10's items, and
/// <c>stage:none</c> those without a stage.
/// </summary>
public sealed class ItemFilter
{
    private readonly IReadOnlyList<(bool Negated, string Key, string Value)> _terms;

    private ItemFilter(string text, IReadOnlyList<(bool, string, string)> terms)
    {
        Text = text;
        _terms = terms;
    }

    public static ItemFilter None { get; } = new("", []);

    public string Text { get; }

    public bool IsEmpty => _terms.Count == 0;

    public static ItemFilter Parse(string text)
    {
        var terms = new List<(bool, string, string)>();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var negated = word.StartsWith('-') && word.Length > 1;
            var body = negated ? word[1..] : word;
            var colon = body.IndexOf(':');
            terms.Add(colon > 0 && Keys.Contains(body[..colon].ToLowerInvariant())
                ? (negated, body[..colon].ToLowerInvariant(), body[(colon + 1)..])
                : (negated, "", body));
        }

        return new ItemFilter(text, terms);
    }

    private static readonly string[] Keys = ["state", "kind", "backend", "stage"];

    public bool Matches(ItemViewModel item) => _terms.All(t => Term(item, t.Key, t.Value) != t.Negated);

    private static bool Term(ItemViewModel item, string key, string value) => key switch
    {
        // "can't check" matches state:cant, state:cantcheck and state:can't.
        "state" => item.Group is { } g && Squash(g.Label()).StartsWith(Squash(value), StringComparison.OrdinalIgnoreCase),
        "kind" => item.KindLabel.StartsWith(value, StringComparison.OrdinalIgnoreCase),
        // A linked package answers to either OS's backend and either id: backend:brew and awscli find Amazon.AWSCLI.
        "backend" => item.BackendLabel.Split(" + ").Any(b => b.StartsWith(value, StringComparison.OrdinalIgnoreCase)),
        // A whole number, not a prefix: stage:1 isn't stage 10. A linked package answers to either OS's stage.
        "stage" => value.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? item.Stage is null
            : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var stage)
                && (item.Item.Item.Stage == stage || item.Item.Linked?.Item.Stage == stage),
        _ => item.Id.Contains(value, StringComparison.OrdinalIgnoreCase) || item.Item.Linked?.Id.Contains(value, StringComparison.OrdinalIgnoreCase) == true,
    };

    /// <summary>The same words for a row that isn't an item ("not in setup"): text in its id, and the kind, backend and
    /// state it's given. Such a row has no stage, so only <c>stage:none</c> matches it.</summary>
    public bool Matches(string id, string kind, string backend, string state) => _terms.All(t => (t.Key switch
    {
        "state" => Squash(state).StartsWith(Squash(t.Value), StringComparison.OrdinalIgnoreCase),
        "kind" => kind.StartsWith(t.Value, StringComparison.OrdinalIgnoreCase),
        "backend" => backend.StartsWith(t.Value, StringComparison.OrdinalIgnoreCase),
        "stage" => t.Value.Equals("none", StringComparison.OrdinalIgnoreCase),
        _ => id.Contains(t.Value, StringComparison.OrdinalIgnoreCase),
    }) != t.Negated);

    private static string Squash(string text) => text.Replace(" ", "").Replace("'", "");
}
