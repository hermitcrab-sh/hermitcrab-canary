using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace HermitCrab.Tui.Views.Overlays;

/// <summary>
/// A <see cref="TextBlock"/>'s text with the characters that match a query (as a subsequence, first match first)
/// lit: accent-300 and underlined (design 1a and 2a). The rest keeps the text block's own colour, so a row's
/// <c>id</c> class and the selected row's style still decide it. Attached rather than a subclass, so the
/// <c>TextBlock.id</c> styles still match it.
/// </summary>
public static class Highlight
{
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Text", typeof(Highlight));

    public static readonly AttachedProperty<string?> QueryProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Query", typeof(Highlight));

    static Highlight()
    {
        TextProperty.Changed.AddClassHandler<TextBlock>((block, _) => Build(block));
        QueryProperty.Changed.AddClassHandler<TextBlock>((block, _) => Build(block));
    }

    public static string? GetText(TextBlock block) => block.GetValue(TextProperty);

    public static void SetText(TextBlock block, string? value) => block.SetValue(TextProperty, value);

    public static string? GetQuery(TextBlock block) => block.GetValue(QueryProperty);

    public static void SetQuery(TextBlock block, string? value) => block.SetValue(QueryProperty, value);

    /// <summary><paramref name="text"/> cut into runs, each matched or not.</summary>
    public static IReadOnlyList<(string Text, bool Matched)> Runs(string text, string query)
    {
        var runs = new List<(string, bool)>();
        var q = 0;
        var start = 0;
        bool? matching = null;
        for (var i = 0; i < text.Length; i++)
        {
            var match = q < query.Length && char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(query[q]);
            if (match)
            {
                q++;
            }

            if (matching is { } was && was != match)
            {
                runs.Add((text[start..i], was));
                start = i;
            }

            matching = match;
        }

        if (matching is { } last)
        {
            runs.Add((text[start..], last));
        }

        return runs;
    }

    private static void Build(TextBlock block)
    {
        var inlines = block.Inlines ??= [];
        inlines.Clear();
        foreach (var (text, matched) in Runs(GetText(block) ?? "", GetQuery(block) ?? ""))
        {
            var run = new Run(text);
            if (matched)
            {
                run.TextDecorations = TextDecorations.Underline;
                run.Bind(TextElement.ForegroundProperty, block.GetResourceObservable("Hc.Accent300"));
            }

            inlines.Add(run);
        }
    }
}
