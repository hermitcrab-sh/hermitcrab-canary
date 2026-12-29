using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using HermitCrab.Engine.Setup;

namespace HermitCrab.Tui.Host;

/// <summary>
/// What the TUI runs with a terminal: exactly one of setting the machine up from a spec repo, one uninstall or one undo
/// a person picked and confirmed, a file to open in their editor, installing mise from the spec repo once a person said
/// yes in Settings, or installing or fixing items from the Enter menu. It normally runs in the TUI's terminal pane: the
/// TUI writes this to a file and runs <c>hermitcrab --run-in-pane</c> on it there (<see cref="PaneResultFile"/>). When
/// it can't (<see cref="TerminalRoute"/>), the TUI runs as a child of the host (<see cref="HandoffLoop"/>), writes this
/// to a file the host named and exits, so nothing of Consolonia's (its reader thread, blocked in <c>read()</c> on the
/// terminal) is left to take the keys the handoff needs.
/// </summary>
/// <param name="ConfirmedByPerson">Set only where a person said yes in the TUI; the host runs no uninstall or undo
/// without it.</param>
/// <param name="PaneDidntStart">Handed over because the terminal pane couldn't start, not on purpose (the editor, or
/// <c>HERMITCRAB_NO_PANE=1</c>): the TUI says so when it's back (<see cref="HandoffLoop.PaneDidntStartNote"/>).</param>
/// <param name="GitHubSignIn">Sign in to GitHub from the save step: the GitHub CLI's install, if it needs one, and its
/// sign-in, which both ask with the terminal.</param>
/// <param name="CloneAfterSignIn">With <paramref name="GitHubSignIn"/>, from the welcome screen after a clone failed: the
/// repo typed there, to come back to it in the clone's field rather than to the save step.</param>
/// <param name="OnePasswordSetup">Offer installation and check access before cloning on the welcome screen.</param>
public sealed record HandoffRequest(
    string? SetupSource = null,
    UninstallPlan? Uninstall = null,
    UndoPlan? Undo = null,
    EditRequest? Edit = null,
    string? MiseInstallSource = null,
    bool ConfirmedByPerson = false,
    HandoffFix? Fix = null,
    bool PaneDidntStart = false,
    bool GitHubSignIn = false,
    string? CloneAfterSignIn = null,
    bool OnePasswordSetup = false,
    string? ResumeInitSource = null,
    string? ResumeProfile = null)
{
    /// <summary>One thing asked for, as the TUI only ever writes.</summary>
    [JsonIgnore]
    internal bool IsOne => (ResumeInitSource is null || OnePasswordSetup) && (ResumeProfile is null || ResumeInitSource is not null)
        && (SetupSource is not null ? 1 : 0) + (Uninstall is not null ? 1 : 0) + (Undo is not null ? 1 : 0) + (Edit is not null ? 1 : 0)
        + (MiseInstallSource is not null ? 1 : 0) + (Fix is not null ? 1 : 0) + (GitHubSignIn ? 1 : 0) + (OnePasswordSetup ? 1 : 0) == 1;

    /// <summary>No null inside a plan's lists: the serializer's nullable checks stop at a collection's elements.</summary>
    [JsonIgnore]
    internal bool HasNoNullElements =>
        (Uninstall is null || (Whole(Uninstall.Commands) && Uninstall.Notes.All(n => n is not null)))
        && (Undo is null || (Whole(Undo.Commands) && Undo.Notes.All(n => n is not null) && (Undo.Restart is null || Whole([Undo.Restart]))))
        && (Fix is null || (Fix.Items.Count > 0 && Fix.Items.All(i => !string.IsNullOrEmpty(i))));

    private static bool Whole(IReadOnlyList<UninstallCommand> commands) =>
        commands.All(c => c is not null && c.Arguments.All(a => a is not null));
}

/// <summary>Install or fix these items of the spec repo at <paramref name="Source"/> with a terminal: the Enter menu's
/// install or fix. With a terminal, an installer that needs a password is run rather than refused.</summary>
public sealed record HandoffFix(string Source, IReadOnlyList<string> Items);

/// <summary>Strict: a field the request types don't have, a missing one, or a null where none belongs fails the read
/// rather than being guessed at.</summary>
[JsonSourceGenerationOptions(
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(HandoffRequest))]
[JsonSerializable(typeof(TuiStart))]
internal sealed partial class HandoffJsonContext : JsonSerializerContext;

/// <summary>
/// The file a <see cref="HandoffRequest"/> travels in, from the TUI child to the host: in a folder of the host's own in
/// temp (0700 on Unix), created by the child only if it isn't there already (0600), and taken by the host, which reads it
/// once and deletes it.
/// </summary>
public static class HandoffFile
{
    /// <summary>A request is a plan for one item; anything near this size isn't one.</summary>
    internal const int MaxBytes = 256 * 1024;

    /// <summary>The file's name in the host's folder.</summary>
    public const string Name = "handoff.json";

    /// <summary>A new folder of this user's alone in temp, for the requests of one host.</summary>
    public static string CreateFolder() => Directory.CreateTempSubdirectory("hermitcrab-").FullName;

    /// <summary>Write <paramref name="request"/> to <paramref name="path"/>, which mustn't exist yet: a file or link put
    /// there by anything else is refused rather than written through.</summary>
    public static void Write(string path, HandoffRequest request) => WriteNew(path, request, HandoffJsonContext.Default.HandoffRequest);

    /// <summary>Write <paramref name="value"/> as JSON to a new file at <paramref name="path"/>, this user's alone (0600 on
    /// Unix): a file or link already there is refused rather than written through. The request's rule, and the result's.</summary>
    internal static void WriteNew<T>(string path, T value, JsonTypeInfo<T> type)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var file = new FileStream(path, options);
        JsonSerializer.Serialize(file, value, type);
    }

    /// <summary>Read the request at <paramref name="path"/> and delete it. Null with no error when there's none (the
    /// person quit); null with the reason when it's there but isn't one request the TUI could have written.</summary>
    public static (HandoffRequest? Request, string? Error) Take(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists && info.LinkTarget is null)
        {
            return (null, null);
        }

        try
        {
            if (info.LinkTarget is not null || info.Length > MaxBytes)
            {
                return (null, "it isn't a request HermitCrab's TUI writes");
            }

            return Parse(File.ReadAllBytes(path)) is { } request
                ? (request, null)
                : (null, "it isn't a request HermitCrab's TUI writes");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, ex.Message);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The request in <paramref name="json"/>, or null when it isn't exactly one well-formed request.</summary>
    internal static HandoffRequest? Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, HandoffJsonContext.Default.HandoffRequest) is { IsOne: true, HasNoNullElements: true } request ? request : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// What <c>hermitcrab --run-in-pane</c> found, from the command back to the TUI that ran it in its terminal pane: the
/// <see cref="TuiStart"/> the host would have started the TUI with after the same handoff (what to say first, the item to
/// offer removing from the spec, whether to open Settings). Beside the request, in the same folder, written once.
/// </summary>
public static class PaneResultFile
{
    /// <summary>The file's name in the request's folder.</summary>
    public const string Name = "result.json";

    /// <summary>Write <paramref name="start"/> to <paramref name="path"/>, which mustn't exist yet.</summary>
    public static void Write(string path, TuiStart start) => HandoffFile.WriteNew(path, start, HandoffJsonContext.Default.TuiStart);

    /// <summary>The result at <paramref name="path"/>, or null when the command left none (it was stopped, or failed before
    /// running anything) or it isn't one. A link or an oversized file isn't read.</summary>
    public static TuiStart? Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || info.Length > HandoffFile.MaxBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(path), HandoffJsonContext.Default.TuiStart);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
