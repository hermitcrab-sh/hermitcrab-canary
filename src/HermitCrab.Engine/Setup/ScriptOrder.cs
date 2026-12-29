using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

/// <summary>A package script to rename so chezmoi runs it first, by source path.</summary>
public sealed record ScriptRename(string From, string To);

/// <summary>
/// The order a whole <c>chezmoi apply</c> runs things in. chezmoi runs <c>run_before_</c> scripts first, then writes the
/// files and runs the other scripts together in the order of their target names, then runs <c>run_after_</c> scripts
/// (https://www.chezmoi.io/reference/application-order/). So the package scripts are <c>before_</c>: Homebrew and WinGet
/// install mise, fnm and the apps a setting configures before anything else runs. mise's and the toolchains' scripts are
/// <c>after_</c>, so mise's config is written when <c>mise install</c> reads it.
///
/// <para>Repos drafted before this named the package script <c>run_onchange_install-packages</c>, which ran among the
/// files: a setting's script that sorts before it (<c>caps-to-escape</c>) ran first, before its app was installed. Tested
/// with chezmoi v2.73.3, renaming one keeps its state, since chezmoi keys that by the target name, which has no
/// <c>before_</c> in it: nothing runs again because of the rename.</para>
/// </summary>
public static class ScriptOrder
{
    // What makes a script a package script, as the Fixer finds them.
    private static readonly string[] PackageMarkers = ["brew bundle", "winget configure"];

    /// <summary>The repo's package scripts that chezmoi doesn't run first, and what each would be renamed to. A script that
    /// also runs <c>mise install</c> is left: run first, it would read mise's config before chezmoi writes it.</summary>
    public static async Task<IReadOnlyList<ScriptRename>> FindAsync(ITransport transport, TargetInfo target, string sourceDirectory, CancellationToken ct = default)
    {
        var listing = await ToolLocator.RunAsync(transport, ToolLocator.Chezmoi(target), exe =>
            new CommandRequest(exe, ["--source", sourceDirectory, "--no-tty", "managed", "--include=scripts", "--path-style=source-relative"])
            {
                Timeout = TimeSpan.FromSeconds(60),
            }, ct).ConfigureAwait(false);
        if (!listing.Ok)
        {
            return [];
        }

        var renames = new List<ScriptRename>();
        foreach (var path in listing.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (ChezmoiScript.FromSourcePath(path) is null || Before(path) is not { } renamed)
            {
                continue;
            }

            var text = await transport.ReadFileAsync(BackendResults.Combine(sourceDirectory, path, target), ct).ConfigureAwait(false) ?? "";
            if (PackageMarkers.Any(m => text.Contains(m, StringComparison.Ordinal)) && !text.Contains("mise install", StringComparison.Ordinal))
            {
                renames.Add(new ScriptRename(path, renamed));
            }
        }

        return renames;
    }

    /// <summary>Rename each script in the source repo. One whose new name is already taken is left, and said.</summary>
    public static async Task<SetupResult> RenameAsync(ITransport transport, TargetInfo target, string sourceDirectory, IReadOnlyList<ScriptRename> renames, CancellationToken ct = default)
    {
        var done = new List<string>();
        var problems = new List<string>();
        foreach (var rename in renames)
        {
            var from = BackendResults.Combine(sourceDirectory, rename.From, target);
            var to = BackendResults.Combine(sourceDirectory, rename.To, target);
            if (await transport.ReadFileAsync(from, ct).ConfigureAwait(false) is not { } text)
            {
                problems.Add($"{rename.From} isn't there any more.");
                continue;
            }

            if (await transport.ReadFileAsync(to, ct).ConfigureAwait(false) is not null)
            {
                problems.Add($"{rename.From} wasn't renamed: {rename.To} is already there.");
                continue;
            }

            await transport.WriteFileAsync(to, text, ct).ConfigureAwait(false);
            await transport.DeleteFileAsync(from, ct).ConfigureAwait(false);
            done.Add(rename.To);
        }

        var summary = done.Count == 0 ? null : $"Renamed {string.Join(", ", done)}, so chezmoi installs packages first. Commit it when you save the repo.";
        return new SetupResult(problems.Count == 0 ? null : string.Join(' ', problems), summary);
    }

    /// <summary>The script's source path with <c>before_</c> in place of no attribute or <c>after_</c>; null when it's
    /// already <c>before_</c>, or isn't a script.</summary>
    internal static string? Before(string sourcePath)
    {
        var slash = sourcePath.LastIndexOf('/');
        var directory = sourcePath[..(slash + 1)];
        var name = sourcePath[(slash + 1)..];
        if (!name.StartsWith("run_", StringComparison.Ordinal))
        {
            return null;
        }

        var at = "run_".Length;
        foreach (var frequency in (string[])["onchange_", "once_"])
        {
            if (name.AsSpan(at).StartsWith(frequency, StringComparison.Ordinal))
            {
                at += frequency.Length;
                break;
            }
        }

        var rest = name[at..];
        return rest.StartsWith("before_", StringComparison.Ordinal) ? null
            : rest.StartsWith("after_", StringComparison.Ordinal) ? $"{directory}{name[..at]}before_{rest["after_".Length..]}"
            : $"{directory}{name[..at]}before_{rest}";
    }
}
