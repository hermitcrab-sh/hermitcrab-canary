using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HermitCrab.Engine.Library.Updates;

/// <summary>What signing would do: a refusal, or the library's numbers and what it replaces. <see cref="Heading"/> says
/// what the diff between <see cref="Previous"/> and the new library shows.</summary>
/// <param name="Refusal">Why nothing may be signed; null when it may.</param>
/// <param name="Heading">The line above the diff.</param>
/// <param name="Previous">The library published now (verified or not, as <see cref="Heading"/> says), or empty.</param>
/// <param name="Serial">The new library's serial.</param>
public sealed record SigningPlan(string? Refusal, string Heading = "", byte[]? Previous = null, long Serial = 0);

/// <summary>A signed file checked by <see cref="LibrarySigning.Verify"/>: the library, or the problem; and a note.</summary>
public sealed record SignedFileCheck(VerifiedLibrary? Library, string? Problem, string? Note = null);

/// <summary>
/// The decisions <c>tools/library-signing.cs</c> makes, here so they're tested (docs/releasing.md#library-updates). The
/// tool reads the files, asks the questions and writes the key and the signed file; everything it refuses, it refuses
/// because of something here.
/// </summary>
public static class LibrarySigning
{
    /// <summary>The flag that lets <c>sign</c> and <c>verify --newer-than</c> go over a published file no trusted key
    /// signed: what follows taking a lost or leaked key out of <see cref="LibraryKeys"/>.</summary>
    public const string ReplaceUntrusted = "--replace-untrusted";

    /// <summary>Where to write a new private key asked for at <paramref name="path"/>: its folder as the system sees it,
    /// every link followed (<c>/bin/pwd -P</c> there), so the key is made where it was checked; or why it can't be. Never
    /// over a file (or a link) that's there, and never inside a git repository, so it can't be committed. Only on a Mac
    /// or Linux, where the file can be made readable only by its owner.</summary>
    public static (string? Path, string? Problem) KeyPath(string path, bool onWindows)
    {
        if (onWindows)
        {
            return (null, "Make the key on the Mac: on Windows this tool can't make the key file readable only by you. Nothing was written.");
        }

        // Not Path.GetFullPath: it takes "link/.." away before the system follows the link.
        var given = Path.IsPathRooted(path) ? path : Path.Combine(Environment.CurrentDirectory, path);
        var (parent, name) = (Path.GetDirectoryName(given), Path.GetFileName(given));
        if (parent is null || name is "" or "." or "..")
        {
            return (null, $"{path} isn't a path to a new file. Nothing was written.");
        }

        if (!Directory.Exists(parent) || Physical(parent) is not { } folder)
        {
            return (null, $"{parent} doesn't exist. Make the folder first.");
        }

        // File.Exists is true for a link, even one that leads nowhere, so a link is never written through.
        var full = Path.Combine(folder, name);
        if (File.Exists(full) || Directory.Exists(full))
        {
            return (null, $"{full} already exists. Nothing was written: choose a new path.");
        }

        if (RepositoryHolding(folder) is { } repository)
        {
            var followed = folder == parent ? "" : $" (it's {full} once links are followed)";
            return (null, $"{given} is inside the git repository at {repository}{followed}. Keep the key outside every repository, so it can't be committed. Nothing was written.");
        }

        return (full, null);
    }

    // The folder with every link followed, as the system resolves it; null when pwd couldn't run there.
    private static string? Physical(string folder)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("/bin/pwd", "-P") { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false };
            using var pwd = System.Diagnostics.Process.Start(psi)!;
            var output = pwd.StandardOutput.ReadToEnd();
            pwd.WaitForExit();
            return pwd.ExitCode == 0 && output.EndsWith('\n') ? output[..^1] : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }

    /// <summary>What signing <paramref name="library"/> over <paramref name="published"/> (the committed signed file, or
    /// null for none) would mean. HermitCrab must read all of the library, leaving nothing out, and it must keep every
    /// setting and recipe version <paramref name="builtIn"/> has, and a published file that verifies has, as they are:
    /// installed copies may use them. A published file must verify against <paramref name="trustedKeys"/>, and the new
    /// serial be higher than its; with <paramref name="replaceUntrusted"/>, a published file that doesn't verify is shown
    /// as unverified instead, and neither its serial nor its versions hold the new library to anything.</summary>
    public static SigningPlan Plan(byte[] library, byte[]? published, IReadOnlyList<string> trustedKeys, bool replaceUntrusted, LibraryFile builtIn)
    {
        if (SignedLibrary.ReadNumbers(library) is not ({ } format, { } serial))
        {
            return new("The library isn't a JSON object with a whole-number format and serial at its top level. Nothing was signed.");
        }

        if (library.Length > SignedLibrary.MaxSize - 200)
        {
            return new($"The library is {library.Length} bytes, too close to the {SignedLibrary.MaxSize}-byte cap HermitCrab downloads. Nothing was signed.");
        }

        var parsed = LibraryFile.Parse(library);
        if (parsed.Library is not { } next)
        {
            return new($"HermitCrab would refuse this library. {parsed.Refused} Nothing was signed.");
        }

        if (next.Skipped.Count > 0)
        {
            return new($"HermitCrab would leave part of this library out: {string.Join(" ", next.Skipped)} Nothing was signed.");
        }

        if (VersionProblem(next, builtIn, "the library built into HermitCrab") is { } changedBuiltIn)
        {
            return new(changedBuiltIn);
        }

        if (published is null)
        {
            return new(null, $"There's no published library yet. All of it (serial {serial}, format {format}):", [], serial);
        }

        var check = SignedLibrary.Open(published, trustedKeys);
        if (check.Library is { } old)
        {
            if (serial <= old.Serial)
            {
                return new($"The library has serial {serial}, and the published library has {old.Serial}. Raise the serial: HermitCrab takes only a higher one. Nothing was signed.");
            }

            if (LibraryFile.Parse(old.Library).Library is not { } before)
            {
                return new("The published library verifies, but HermitCrab can't read it, so there's no telling which versions it has. Nothing was signed.");
            }

            return VersionProblem(next, before, "the published library") is { } changedPublished
                ? new(changedPublished)
                : new(null, $"What changed since the published library (serial {old.Serial} → {serial}, format {format}):", old.Library, serial);
        }

        if (!replaceUntrusted)
        {
            return new($"The library published now doesn't verify: {check.Reason}. If that's because its key was taken out of LibraryKeys.cs (lost or leaked), sign again with {ReplaceUntrusted}; otherwise find out why first. Nothing was signed.");
        }

        var unverified = Unverified(published);
        var claimed = SignedLibrary.ReadNumbers(unverified).Serial is { } c ? $"serial {c}" : "no serial that can be read";
        return new(null,
            $"The library published now isn't signed by a key this checkout trusts ({check.Reason}). It claims {claimed}, UNVERIFIED: nothing below is known to be what was published. What changed since it (→ serial {serial}, format {format}):",
            unverified, serial);
    }

    // A version, once out, stays as it is: a repo pins it, and a HermitCrab that has it keeps it. A change is a new version.
    private static string? VersionProblem(LibraryFile next, LibraryFile before, string where)
    {
        var problem =
            Changed(before.Settings, next.Settings, s => s.Ref, s => JsonSerializer.Serialize(s, LibraryJsonContext.Default.Tweak), "setting")
            ?? Changed(before.Recipes, next.Recipes, r => r.Ref, r => JsonSerializer.Serialize(r, LibraryJsonContext.Default.Recipe), "recipe");
        return problem is null
            ? null
            : $"The library {problem} that {where} has. A version never changes or goes once it's out: give the change a new version. Nothing was signed.";

        static string? Changed<T>(IReadOnlyList<T> had, IReadOnlyList<T> has, Func<T, LibraryRef> key, Func<T, string> text, string kind)
        {
            foreach (var entry in had)
            {
                var now = has.FirstOrDefault(n => key(n) == key(entry));
                if (now is null)
                {
                    return $"leaves out {kind} {key(entry)}";
                }

                if (text(now) != text(entry))
                {
                    return $"changes {kind} {key(entry)}";
                }
            }

            return null;
        }
    }

    /// <summary>Why <paramref name="key"/> mustn't sign: it isn't one of <paramref name="trustedKeys"/>, so no HermitCrab
    /// built from this checkout would accept what it signs. Null when it may.</summary>
    public static string? KeyProblem(ECDsa key, IReadOnlyList<string> trustedKeys)
    {
        var publicKey = SignedLibrary.PublicKey(key);
        return trustedKeys.Contains(publicKey)
            ? null
            : $"That key ({SignedLibrary.KeyId(publicKey) ?? "not a P-256 key"}) isn't in src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs, so no HermitCrab would accept what it signs. Nothing was signed.";
    }

    /// <summary>Sign <paramref name="library"/>, and check the result as HermitCrab will before handing it back.</summary>
    public static (byte[]? File, SignedFileCheck Check) Sign(ECDsa key, byte[] library, IReadOnlyList<string> trustedKeys)
    {
        var signed = SignedLibrary.Sign(key, library);
        var check = SignedLibrary.Open(signed, trustedKeys);
        return check.Library is { } verified && verified.Library.AsSpan().SequenceEqual(library)
            ? (signed, new(verified, null))
            : (null, new(null, $"The file just signed doesn't verify: {check.Reason}. Nothing was written."));
    }

    /// <summary><c>verify</c>: <paramref name="file"/> against <paramref name="trustedKeys"/> and, given the published
    /// file, a serial higher than its. A published file that doesn't verify fails it too, unless
    /// <paramref name="replaceUntrusted"/>: then there's no serial to compare, and the note says so.</summary>
    public static SignedFileCheck Verify(byte[] file, byte[]? published, IReadOnlyList<string> trustedKeys, bool replaceUntrusted)
    {
        var check = SignedLibrary.Open(file, trustedKeys);
        if (check.Library is not { } library)
        {
            return new(null, $"it doesn't verify: {check.Reason}");
        }

        if (published is null)
        {
            return new(library, null);
        }

        var old = SignedLibrary.Open(published, trustedKeys);
        return old.Library switch
        {
            { } previous when library.Serial <= previous.Serial =>
                new(null, $"its serial, {library.Serial}, is no higher than the published library's {previous.Serial}; HermitCrab would refuse it"),
            { } => new(library, null),
            null when replaceUntrusted =>
                new(library, null, $"The published library doesn't verify ({old.Reason}); with {ReplaceUntrusted}, it's replaced without comparing serials."),
            null => new(null, $"the published library doesn't verify ({old.Reason}), so there's no serial to compare. If its key was taken out of LibraryKeys.cs, run again with {ReplaceUntrusted}"),
        };
    }

    // What follows the header line, unchecked, or the whole file when it has no header.
    private static byte[] Unverified(byte[] file)
    {
        var magic = Encoding.ASCII.GetBytes(SignedLibrary.Magic);
        var end = Array.IndexOf(file, (byte)'\n');
        return file.AsSpan().StartsWith(magic) && end >= 0 ? file[(end + 1)..] : file;
    }

    private static string? RepositoryHolding(string folder)
    {
        for (var at = new DirectoryInfo(folder); at is not null; at = at.Parent)
        {
            var git = Path.Combine(at.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return at.FullName;
            }
        }

        return null;
    }
}
