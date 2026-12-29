using System.Text;
using System.Text.RegularExpressions;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fonts;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    // What a Windows path can't hold, so a Windows machine couldn't check the repo out.
    private const string NotInFileNames = "<>:\"|?*\\/";

    /// <summary>
    /// Copy a font into the repo's <c>fonts/</c>, with the scripts that install it on each OS and the
    /// <c>.chezmoiignore</c> line the folder needs. <paramref name="path"/> is on this machine, and is one of:
    /// <list type="bullet">
    /// <item>a font file, which becomes <c>fonts/&lt;file&gt;</c>;</item>
    /// <item>a folder, as a font's download unpacks to, which becomes <c>fonts/&lt;folder&gt;</c> with every font file in
    /// it, however deep, and nothing else;</item>
    /// <item>the files a <c>*</c> in its last part matches (<c>~/Library/Fonts/JetBrainsMono*</c>, a family among other
    /// fonts), which become a folder named for what's before the <c>*</c>.</item>
    /// </list>
    /// The font where it was isn't touched, and nothing is committed. A note goes in <c>hermitcrab.yaml</c>; without one the
    /// spec has no entry, as <c>fonts/</c> is the list. Everything is checked before anything is written.
    /// </summary>
    public async Task<SetupResult> AddFontAsync(string path, string? note = null, CancellationToken ct = default)
    {
        var transport = Context.Transport;
        var from = PastedPath(path);
        if (from.Length == 0)
        {
            return new SetupResult("Give it the path of a font file, or of a folder of them.");
        }

        var last = RepoFonts.FileName(from);
        string name;
        List<(string From, string Name)> files;
        var single = false;
        if (last.Contains('*'))
        {
            var folder = from[..^last.Length].TrimEnd('/', '\\');
            if (folder.Length == 0 || folder.Contains('*') || await transport.ListDirectoryAsync(folder, ct).ConfigureAwait(false) is not { } names)
            {
                return new SetupResult($"There's no folder {(folder.Length == 0 ? from : folder)}. A * goes only in the last part of the path.");
            }

            name = last[..last.IndexOf('*')].TrimEnd(' ', '-', '_', '.');
            if (name.Length == 0)
            {
                return new SetupResult("Start the name with the font's own, such as JetBrainsMono*: it names the font in the repo.");
            }

            var pattern = new Regex($"^{Regex.Escape(last).Replace("\\*", ".*")}$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            files = [.. names.Where(n => RepoFonts.IsFontFile(n) && pattern.IsMatch(n)).Order(StringComparer.Ordinal)
                .Select(n => (BackendResults.Combine(folder, n, Context.Target), n))];
        }
        else
        {
            name = last;
            var kind = await transport.GetPathKindAsync(from, ct).ConfigureAwait(false);
            if (kind == PathKind.None)
            {
                return new SetupResult($"There's nothing at {from}.");
            }

            single = kind != PathKind.Directory;
            files = !single
                ? [.. (await RepoFonts.FilesUnderAsync(transport, Context.Target, from, ct).ConfigureAwait(false))
                    .Select(f => (BackendResults.Combine(from, f, Context.Target), RepoFonts.FileName(f)))]
                : RepoFonts.IsFontFile(name) ? [(from, name)] : [];
        }

        if (files.Count == 0)
        {
            return new SetupResult($"{from} {(single ? "isn't a font file" : "has no font files")}: HermitCrab installs .ttf, .otf and .ttc.");
        }

        if (files.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return new SetupResult($"{from} has {twice.Key} more than once ({string.Join(" and ", twice.Select(f => f.From))}), and they'd be installed as one file. Give the path of the folder you want.");
        }

        if (files.Select(f => f.Name).Prepend(name).FirstOrDefault(n => !IsPortableName(n)) is { } unusable)
        {
            return new SetupResult($"{unusable} isn't a name every OS can have in the repo. Rename it first.");
        }

        var item = $"{RepoFonts.DirectoryName}/{name}";
        var inRepo = await RepoFonts.ReadAsync(transport, Context.Target, Context.SourceDirectory, ct).ConfigureAwait(false);
        var destination = BackendResults.Combine(Context.SourceDirectory, item, Context.Target);
        if (await transport.GetPathKindAsync(destination, ct).ConfigureAwait(false) != PathKind.None)
        {
            return new SetupResult($"The repo already has {item}. Remove it first to replace it.");
        }

        var adding = files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (inRepo?.Entries.SelectMany(e => e.Files).FirstOrDefault(f => adding.Contains(RepoFonts.FileName(f))) is { } clash)
        {
            return new SetupResult($"The repo already has {clash}, and two files of that name would be installed as one.");
        }

        var writes = new List<(string Path, string Text)>();
        await IgnoreAsync(RepoFonts.IgnorePattern, writes, ct).ConfigureAwait(false);
        foreach (var os in RepoFonts.Oses)
        {
            await AddNewAsync(RepoFonts.SourcePath(os), RepoFonts.Script(os), writes, ct).ConfigureAwait(false);
        }

        (string Path, string Text)? entry = null;
        if (!string.IsNullOrWhiteSpace(note))
        {
            var specPath = BackendResults.Combine(Context.SourceDirectory, SpecLoader.FileName, Context.Target);
            var yaml = await transport.ReadFileAsync(specPath, ct).ConfigureAwait(false) ?? "items: []\n";
            var updated = WithFont(yaml, FontId(name), item, note);
            if (SpecLoader.Parse(updated, specPath).Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
            {
                return new SetupResult(error.Message);
            }

            entry = (specPath, updated);
        }

        // The files that make it safe go first (.chezmoiignore above all), then the fonts, then the spec's entry, so it never
        // names a font that isn't there. A copy that fails takes back the fonts already copied: a half-copied one would be
        // installed as if it were whole.
        try
        {
            foreach (var (to, text) in writes)
            {
                await transport.WriteFileAsync(to, text, ct).ConfigureAwait(false);
            }

            foreach (var file in files)
            {
                await transport.CopyFileAsync(file.From, single ? destination : BackendResults.Combine(destination, file.Name, Context.Target), ct).ConfigureAwait(false);
            }

            if (entry is { } spec)
            {
                await transport.WriteFileAsync(spec.Path, spec.Text, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            await DeleteFontAsync(destination).ConfigureAwait(false);
            return new SetupResult($"Couldn't copy {name} into the repo: {e.Message}");
        }

        return new SetupResult(null,
            $"Added {item}{(files.Count == 1 ? "" : $" ({files.Count} files)")} to the repo. f installs it here; other Macs and Windows PCs get it from chezmoi apply.");
    }

    // An id for a font's spec entry that no item has: jetbrains-mono-font.
    private string FontId(string font)
    {
        var id = $"{NotInId().Replace(font, "-").Trim('-').ToLowerInvariant()}-font".TrimStart('-');
        var unique = id;
        for (var n = 2; SpecIds.Contains(unique); n++)
        {
            unique = $"{id}-{n}";
        }

        return unique;
    }

    // An edit of a font changes its note. Most have no spec entry, as fonts/ is the list, so a first note makes one.
    private string? PlanFont(ItemEditor editor, ItemEdit edit, string spec, EditWork work)
    {
        if (editor.Item.InSpec)
        {
            return PlanSpecOnly(editor, edit, spec, work);
        }

        var note = edit.Note.Trim();
        if (note.Length == 0)
        {
            return null;
        }

        if (SpecLoader.Parse(spec).Spec is not { } before)
        {
            return $"{SpecLoader.FileName} has errors, so nothing in it can be edited safely; fix it first.";
        }

        var path = editor.Item.Id;
        var id = FontId(RepoFonts.FileName(path));
        var (added, problem) = WithNewEntry(spec, id, [("kind", "font"), ("path", Quote(path)), ("note", Quote(note))]);
        problem ??= ReadBackSpec(added!, before, id, new SpecItem(id, ItemKind.Font) { Path = path, Os = RepoFonts.Oses, Note = note }, added: true);
        if (problem is not null)
        {
            return problem;
        }

        Put(work.Writes, RepoPath(SpecLoader.FileName), added!);
        work.Change(SpecLoader.FileName, "note");
        work.Id = id;
        return null;
    }

    // A path as a person gives it: dragged onto a terminal (quoted, or with its spaces escaped on a Mac), or from ~.
    private string PastedPath(string path)
    {
        var text = path.Trim();
        if (text.Length > 1 && text[0] is '\'' or '"' && text[^1] == text[0])
        {
            text = text[1..^1];
        }
        else if (Context.Target.Os != TargetOs.Windows)
        {
            text = Escaped().Replace(text, "$1");
        }

        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
        {
            text = BackendResults.Combine(Context.Target.HomeDirectory, text[1..].TrimStart('/', '\\'), Context.Target);
        }

        return text.TrimEnd('/', '\\');
    }

    private static bool IsPortableName(string name) =>
        !name.StartsWith('.') && !name.EndsWith('.') && !name.EndsWith(' ') && !name.Any(c => char.IsControl(c) || NotInFileNames.Contains(c));

    // A font out of the repo: its folder, or its one file. Null when that worked, else why not.
    private async Task<string?> DeleteFontAsync(string path)
    {
        try
        {
            switch (await Context.Transport.GetPathKindAsync(path, CancellationToken.None).ConfigureAwait(false))
            {
                case PathKind.Directory:
                    await Context.Transport.DeleteDirectoryAsync(path, recursive: true, CancellationToken.None).ConfigureAwait(false);
                    break;
                case PathKind.File or PathKind.Link:
                    await Context.Transport.DeleteFileAsync(path, CancellationToken.None).ConfigureAwait(false);
                    break;
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    internal static string WithFont(string yaml, string id, string path, string note)
    {
        var text = new StringBuilder(EmptyItems().Replace(yaml, "items:\n").TrimEnd());
        if (!Regex.IsMatch(text.ToString(), @"^items:", RegexOptions.Multiline))
        {
            text.Append("\nitems:");
        }

        return text.Append($"\n  - id: {Quote(id)}\n    kind: font\n    path: {Quote(path)}\n    note: {Quote(note.Trim())}\n").ToString();
    }

    [GeneratedRegex(@"\\(.)")]
    private static partial Regex Escaped();

    [GeneratedRegex(@"[^A-Za-z0-9]+")]
    private static partial Regex NotInId();
}
