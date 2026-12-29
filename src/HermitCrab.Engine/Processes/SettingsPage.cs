using System.Text.RegularExpressions;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Processes;

/// <summary>A page of Windows Settings, by its <c>ms-settings:</c> address. The address comes from the settings library, so
/// only a bare one is taken: with no quotes, spaces, parameters or shell characters, it can't be anything but a page.</summary>
public static partial class SettingsPage
{
    public static bool IsValid(string? page) => page is not null && Address().IsMatch(page);

    /// <summary>The PowerShell command setup offers to run.</summary>
    public static string Command(string page) =>
        IsValid(page) ? $"Start-Process '{page}'" : throw new ArgumentException("Not a Windows Settings page.", nameof(page));

    /// <summary>Open <paramref name="page"/> on the target and say how that went, in a line. Over SSH it would open where
    /// nobody is looking, so the person is told to open it there.</summary>
    public static async Task<string> OpenAsync(ITransport transport, TargetInfo target, string page, CancellationToken ct = default)
    {
        if (target.Os != TargetOs.Windows || !IsValid(page))
        {
            return "That isn't a Windows Settings page, so it wasn't opened.";
        }

        if (target.Session == SessionKind.Ssh)
        {
            return "Over SSH there's no desktop here to open Settings on. Open it on the PC itself.";
        }

        var run = await transport.RunAsync(CommandRequest.Of("cmd", "/c", "start", "", page), ct).ConfigureAwait(false);
        return run.Ok ? "Opened Windows Settings. Press r on the item once you've chosen."
            : $"Couldn't open Windows Settings: {run.Message("no output").Split('\n')[0].Trim()}";
    }

    [GeneratedRegex(@"\Ams-settings:[a-z0-9-]+\z")]
    private static partial Regex Address();
}
