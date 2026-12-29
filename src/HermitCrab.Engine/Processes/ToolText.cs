using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace HermitCrab.Engine.Processes;

/// <summary>
/// Makes a tool's own output safe to put on a terminal. A tool prints what it likes: an escape sequence or a bidi
/// override in it would act on the terminal, and its errors can carry a token or a URL with a password in it.
/// <see cref="Printable"/> is for text that must stay as it was (a diff, a script); messages and the Log go through
/// <see cref="Clean"/>, and one-line summaries through <see cref="Line"/>, which also keeps them short.
/// </summary>
public static partial class ToolText
{
    /// <summary>The most a one-line summary shows; the whole text stays in the detail pane or the Log.</summary>
    public const int MaxLine = 200;

    public const string Redacted = "[redacted]";

    /// <summary>The most of a tool's output kept as a detail: enough to read, without one huge dump copied per item.</summary>
    public const int MaxDetail = 16 * 1024;

    /// <summary>Escape sequences go; any other control or format character becomes <c>?</c>. Line breaks stay (the
    /// Unicode line and paragraph separators become one), and a tab becomes a space.</summary>
    public static string Printable(string text)
    {
        text = EscapeSequence().Replace(text, "");
        var printable = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            printable.Append(c switch
            {
                '\n' or '\u2028' or '\u2029' => '\n',
                '\t' => ' ',
                '\r' => '\0',
                _ when char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format => '?',
                _ => c,
            });
        }

        return printable.Replace("\0", "").ToString();
    }

    /// <summary>Nothing <see cref="Printable"/> would change: no escape, control or format character but a line break,
    /// and no Unicode line or paragraph separator.</summary>
    public static bool IsPrintable(string text) =>
        !text.Any(c => c is '\u2028' or '\u2029' || (c != '\n' && (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)));

    /// <summary>Credentials hidden, then <see cref="Printable"/>: a URL's user name and password and its credential
    /// parameters (<c>access_token</c>, <c>sig</c>, <c>X-Amz-Signature</c>…), well-known token formats, an Authorization
    /// value, and the value of a <c>password=</c>, <c>token:</c> or the like. Control and format characters are taken
    /// out first rather than marked, so one hidden inside a token can't split it past the patterns, and the patterns
    /// don't need a word boundary before them, so one hidden in front can't join a token to the word before it. The
    /// Unicode line and paragraph separators become line breaks first, so every pattern stops at them.</summary>
    public static string Clean(string text)
    {
        text = EscapeSequence().Replace(text, "").Replace('\u2028', '\n').Replace('\u2029', '\n');
        text = string.Concat(text.Where(c => c is '\n' or '\t' || !(char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)));
        text = UrlUserInfo().Replace(text, "${scheme}***@");
        text = UrlCredentialParameter().Replace(text, $"${{name}}{Redacted}");
        text = KnownToken().Replace(text, Redacted);
        text = AuthorizationHeader().Replace(text, $"${{head}}{Redacted}");
        text = BareCredential().Replace(text, $"${{scheme}} {Redacted}");
        return Printable(SecretValue().Replace(text, $"${{key}}${{sep}}{Redacted}"));
    }

    /// <summary>A tool's output kept as a detail: <see cref="Clean"/>ed and cut to <see cref="MaxDetail"/>.</summary>
    public static string Detail(string text) => Cut(Clean(text), MaxDetail, "\n… (cut)");

    /// <summary>The first line with anything on it, <see cref="Clean"/>ed and cut to <see cref="MaxLine"/>.</summary>
    public static string Line(string text)
    {
        var line = Clean(text).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return Cut(line, MaxLine, "…");
    }

    // Never between the two halves of a surrogate pair: a lone half is invalid UTF-16, and JSON output refuses it.
    private static string Cut(string text, int max, string marker)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var keep = max - marker.Length;
        if (keep > 0 && char.IsHighSurrogate(text[keep - 1]))
        {
            keep--;
        }

        return string.Concat(text.AsSpan(0, Math.Max(0, keep)), marker);
    }

    // CSI (ESC [ … final), OSC (ESC ] … BEL or ESC \), and the two-character escapes such as ESC c, a full reset.
    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)?|\x1B[0-~]")]
    private static partial Regex EscapeSequence();

    [GeneratedRegex(@"(?<scheme>\b[a-zA-Z][a-zA-Z0-9+.-]*://)[^\s/@]+@")]
    private static partial Regex UrlUserInfo();

    // GitHub, GitLab, Slack and AWS access keys: shapes that are never anything else.
    [GeneratedRegex(@"(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_-]{20,}|xox[abprs]-[A-Za-z0-9-]{10,}|(?:AKIA|ASIA)[0-9A-Z]{16})\b")]
    private static partial Regex KnownToken();

    // A URL's query parameters that carry credentials: OAuth tokens, signed-URL signatures and AWS presigned fields.
    [GeneratedRegex(@"(?i)(?<name>[?&#](?:access_token|refresh_token|id_token|token|code|sig|signature|key|api_key|apikey|password|secret|client_secret|x-amz-signature|x-amz-credential|x-amz-security-token)=)[^&\s#]+")]
    private static partial Regex UrlCredentialParameter();

    // An Authorization (or Proxy-Authorization) header's whole value to the end of its line, whatever its scheme: a
    // Digest or AWS SigV4 value carries nonce=, response= or Signature= after the first comma. The scheme stays. Only
    // a value of 8 or more characters, or with a digit or an = in it, so "Authorization: denied" reads as it is. A
    // value that starts with a bracket is hidden too; one KnownToken already hid comes out the same. Any space but a
    // line break separates the parts, a no-break space included (Clean has made every line break a \n by then).
    [GeneratedRegex(@"(?im)(?<head>(?:proxy-)?authorization:[^\S\n]*(?:[A-Za-z][A-Za-z0-9-]*[^\S\n]+(?=\S))?)(?=\S{8,}|[^\n]*[0-9=])\S[^\n]*")]
    private static partial Regex AuthorizationHeader();

    // A Bearer or Basic credential outside a header, in any case: only one with a credential's shape, a digit in it
    // or base64 padding, so "Basic authentication failed" and "Bearer token expired" read as they are. On the same
    // line only, after any space but a line break: a line that ends in "Basic" says nothing about the next one.
    [GeneratedRegex(@"(?i)(?<scheme>bearer|basic)[^\S\n]+(?!\[redacted\])(?=[A-Za-z0-9._~+/=-]*(?:\d|=))[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex BareCredential();

    [GeneratedRegex(@"(?i)(?<key>password|passwd|pwd|token|secret|api[_-]?key|access[_-]?key|client[_-]?secret)(?<sep>\s*[=:]\s*)(?:""[^""]*""|'[^']*'|[^\s&;,""']+)")]
    private static partial Regex SecretValue();
}
