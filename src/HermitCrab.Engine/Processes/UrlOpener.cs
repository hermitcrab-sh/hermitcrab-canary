using System.Text;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Processes;

/// <summary>The command that opens a web page in the target's default browser: <c>open</c> on a Mac, <c>xdg-open</c> on
/// Linux, <c>cmd /c start</c> on Windows. Only http(s) URLs: anything else (<c>file:</c>, a path, a custom scheme) would be
/// handed to whatever program claims it.</summary>
public static class UrlOpener
{
    /// <summary>The command, or null when <paramref name="url"/> isn't an absolute http(s) URL. The URL is passed in its
    /// escaped form, so it has no spaces or quotes.</summary>
    public static CommandRequest? For(string url, TargetOs os)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            return null;
        }

        var text = uri.AbsoluteUri;
        return os switch
        {
            TargetOs.MacOS => CommandRequest.Of("open", text),
            // start is cmd's own, so cmd reads the line: its "" is the window title (start takes a first quoted argument
            // as one), and the URL's & | < > ( ) ^ % are escaped with ^ so cmd doesn't split the command at them or
            // expand %name% in it. Unquoted, the ^ escapes apply; AbsoluteUri has no space, so .NET doesn't quote it.
            TargetOs.Windows => CommandRequest.Of("cmd", "/c", "start", "", ForCmd(text)),
            _ => CommandRequest.Of("xdg-open", text),
        };
    }

    /// <summary>Open <paramref name="url"/> in the target's browser and say how that went, in a line. Over SSH the browser
    /// would open on the far machine, not where the person is, so the address is given instead.</summary>
    public static async Task<string> OpenAsync(ITransport transport, TargetInfo target, string url, CancellationToken ct = default)
    {
        if (For(url, target.Os) is not { } open)
        {
            return $"{url} isn't a web address, so it wasn't opened.";
        }

        if (target.Session == SessionKind.Ssh)
        {
            return $"Over SSH there's no browser here to open it; its page is {url}";
        }

        var run = await transport.RunAsync(open, ct).ConfigureAwait(false);
        return run.Ok ? $"Opened {url}" : $"Couldn't open {url}: {run.Message("no output").Split('\n')[0].Trim()}";
    }

    private static string ForCmd(string text)
    {
        var escaped = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (c is '&' or '|' or '<' or '>' or '(' or ')' or '^' or '%')
            {
                escaped.Append('^');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }
}
