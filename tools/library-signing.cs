#:project ../src/HermitCrab.Engine/HermitCrab.Engine.csproj
#:property PublishAot=false

// Makes the library signing key, signs the library, and checks a signed file (docs/releasing.md#library-updates).
// It signs and verifies with HermitCrab's own code (src/HermitCrab.Engine/Library/Updates/SignedLibrary.cs), against
// the keys in this checkout's LibraryKeys.cs, so what it accepts is what HermitCrab accepts.
//
// From the repository's root:
//   dotnet run --file tools/library-signing.cs -- create-key <private key path, outside any repository>
//   dotnet run --file tools/library-signing.cs -- public-key <private key path>
//   dotnet run --file tools/library-signing.cs -- sign <private key path> <library.json> <signed file> [--replace-untrusted]
//   dotnet run --file tools/library-signing.cs -- verify <signed file> [--newer-than <published signed file> [--replace-untrusted]]
//
// --replace-untrusted is for after a lost or leaked key is taken out of LibraryKeys.cs: the published file then no
// longer verifies, and this goes over it anyway, showing it as unverified (docs/releasing.md#if-the-key-leaks).
//
// It builds and runs the code in this checkout with the key open: sign only from a clean checkout of main you've read.
//
// The private key is written once, never over another file, readable only by you, and encrypted with a passphrase
// (PKCS#8, AES-256, PBKDF2 with SHA-256 over 600,000 rounds). The passphrase is read from the terminal without echo,
// or a line of standard input when it isn't a terminal.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Library;
using HermitCrab.Engine.Library.Updates;

return args switch
{
    ["create-key", var path] => CreateKey(path),
    ["public-key", var path] => PrintPublicKey(path),
    ["sign", var key, var library, var signed] => Sign(key, library, signed, replaceUntrusted: false),
    ["sign", var key, var library, var signed, LibrarySigning.ReplaceUntrusted] => Sign(key, library, signed, replaceUntrusted: true),
    ["verify", var signed] => Verify(signed, null, replaceUntrusted: false),
    ["verify", var signed, "--newer-than", var published] => Verify(signed, published, replaceUntrusted: false),
    ["verify", var signed, "--newer-than", var published, LibrarySigning.ReplaceUntrusted] => Verify(signed, published, replaceUntrusted: true),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("""
        usage: dotnet run --file tools/library-signing.cs -- <command>
          create-key <private key path>                       make a key pair; the private half goes to the path
          public-key <private key path>                       print the public half again, to paste into LibraryKeys.cs
          sign <private key path> <library.json> <signed file> [--replace-untrusted]
                                                              show what changed since <signed file>, then sign over it
          verify <signed file> [--newer-than <published file> [--replace-untrusted]]
                                                              check it against the keys in LibraryKeys.cs
        """);
    return 2;
}

static int CreateKey(string path)
{
    // Where it was checked: the folder with every link followed.
    var (checkedPath, problem) = LibrarySigning.KeyPath(path, OperatingSystem.IsWindows());
    if (checkedPath is not { } full)
    {
        return Fail(problem!);
    }

    if (OperatingSystem.IsWindows())
    {
        return 1;   // KeyPath said why; this tells the analyzer too
    }

    Console.Error.WriteLine("Choose a passphrase for the key, at least 12 characters. Keep it somewhere other than the key's backup.");
    var passphrase = ReadPassphrase("Passphrase: ");
    if (passphrase.Length < 12)
    {
        return Fail("That's shorter than 12 characters. Nothing was written.");
    }

    if (ReadPassphrase("Again: ") != passphrase)
    {
        return Fail("The two passphrases differ. Nothing was written.");
    }

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pem = key.ExportEncryptedPkcs8PrivateKeyPem(passphrase, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    var options = new FileStreamOptions
    {
        Mode = FileMode.CreateNew,
        Access = FileAccess.Write,
        Share = FileShare.None,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
    };

    try
    {
        using var file = new FileStream(full, options);
        file.Write(Encoding.ASCII.GetBytes(pem));
        file.Flush(flushToDisk: true);
    }
    catch (IOException e)
    {
        return Fail($"Couldn't write {full}: {e.Message} Nothing was overwritten.");
    }

    if ((File.GetUnixFileMode(full) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
    {
        return Fail($"{full} was written, but others can read it ({File.GetUnixFileMode(full)}). Run chmod 600 on it.");
    }

    // Read back, as signing will.
    using var back = ECDsa.Create();
    back.ImportFromEncryptedPem(File.ReadAllText(full), passphrase);
    Console.WriteLine($"Wrote the private key to {full}, readable only by you.");
    Console.WriteLine("Back it up now (docs/releasing.md#library-updates). Then paste this line into the list in");
    Console.WriteLine("src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs, commit it, and release HermitCrab:");
    Console.WriteLine();
    Console.WriteLine(KeyLine(back));
    return 0;
}

static int PrintPublicKey(string path)
{
    if (LoadKey(path) is not { } key)
    {
        return 1;
    }

    using (key)
    {
        Console.WriteLine(KeyLine(key));
        Console.WriteLine(LibraryKeys.Trusted.Contains(SignedLibrary.PublicKey(key))
            ? "It's in LibraryKeys.cs already."
            : "It isn't in LibraryKeys.cs yet.");
        return 0;
    }
}

static int Sign(string keyPath, string libraryPath, string signedPath, bool replaceUntrusted)
{
    var library = File.ReadAllBytes(libraryPath);
    var plan = LibrarySigning.Plan(library, File.Exists(signedPath) ? File.ReadAllBytes(signedPath) : null, LibraryKeys.Trusted, replaceUntrusted,
        LibraryLoader.BuiltIn);
    if (plan.Refusal is { } refusal)
    {
        return Fail(refusal);
    }

    Console.WriteLine(plan.Heading);
    Console.WriteLine();
    if (ShowDiff(plan.Previous!, library) is { } diffProblem)
    {
        return Fail(diffProblem);
    }

    Console.WriteLine();
    Console.Write($"Every machine running HermitCrab with library updates on can download this. Sign serial {plan.Serial}? Type yes: ");
    if (Console.ReadLine()?.Trim() != "yes")
    {
        Console.WriteLine("Nothing was signed.");
        return 1;
    }

    if (LoadKey(keyPath) is not { } key)
    {
        return 1;
    }

    using (key)
    {
        if (LibrarySigning.KeyProblem(key, LibraryKeys.Trusted) is { } keyProblem)
        {
            return Fail(keyProblem);
        }

        var (signed, check) = LibrarySigning.Sign(key, library, LibraryKeys.Trusted);
        if (signed is null)
        {
            return Fail(check.Problem!);
        }

        var temp = $"{Path.GetFullPath(signedPath)}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(signedPath))!);
        File.WriteAllBytes(temp, signed);
        File.Move(temp, signedPath, overwrite: true);
        Console.WriteLine($"Signed library {plan.Serial} with key {check.Library!.KeyId} into {signedPath}.");
        Console.WriteLine("Commit it and push it to main: the Library workflow checks it again and publishes it.");
        return 0;
    }
}

static int Verify(string signedPath, string? publishedPath, bool replaceUntrusted)
{
    var check = LibrarySigning.Verify(File.ReadAllBytes(signedPath), publishedPath is null ? null : File.ReadAllBytes(publishedPath), LibraryKeys.Trusted, replaceUntrusted);
    if (check.Note is { } note)
    {
        Console.WriteLine(note);
    }

    if (check.Library is not { } library)
    {
        return Fail($"{signedPath}: {check.Problem}.");
    }

    Console.WriteLine($"{signedPath} verifies: format {library.Format}, serial {library.Serial}, signed by key {library.KeyId}.");
    return 0;
}

static ECDsa? LoadKey(string path)
{
    string pem;
    try
    {
        pem = File.ReadAllText(path);
    }
    catch (IOException e)
    {
        Fail($"Couldn't read {path}: {e.Message}");
        return null;
    }

    var key = ECDsa.Create();
    try
    {
        key.ImportFromEncryptedPem(pem, ReadPassphrase($"Passphrase for {path}: "));
    }
    catch (Exception e) when (e is CryptographicException or ArgumentException)
    {
        key.Dispose();
        Fail($"Couldn't open the key: the passphrase is wrong, or {path} isn't an encrypted private key.");
        return null;
    }

    if (key.KeySize != 256 || SignedLibrary.KeyId(SignedLibrary.PublicKey(key)) is null)
    {
        key.Dispose();
        Fail($"{path} isn't a P-256 key.");
        return null;
    }

    return key;
}

static string KeyLine(ECDsa key)
{
    var publicKey = SignedLibrary.PublicKey(key);
    return $"        \"{publicKey}\",   // key {SignedLibrary.KeyId(publicKey)}, made {DateTime.UtcNow:yyyy-MM-dd}";
}

// diff -u between the two, from temp files that are removed after.
static string? ShowDiff(byte[] before, byte[] after)
{
    var folder = Directory.CreateTempSubdirectory("library-signing-");
    try
    {
        var (a, b) = (Path.Combine(folder.FullName, "published"), Path.Combine(folder.FullName, "new"));
        File.WriteAllBytes(a, before);
        File.WriteAllBytes(b, after);
        using var diff = Process.Start(new ProcessStartInfo("diff", ["-u", "--label", "published", "--label", "to sign", a, b]) { UseShellExecute = false });
        if (diff is null)
        {
            return "Couldn't run diff to show what changed. Nothing was signed.";
        }

        diff.WaitForExit();
        return diff.ExitCode is 0 or 1 ? null : $"diff failed (exit {diff.ExitCode}). Nothing was signed.";
    }
    catch (System.ComponentModel.Win32Exception e)
    {
        return $"Couldn't run diff to show what changed ({e.Message}). Nothing was signed.";
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static string ReadPassphrase(string prompt)
{
    Console.Error.Write(prompt);
    if (Console.IsInputRedirected)
    {
        return Console.ReadLine() ?? "";
    }

    var typed = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.Error.WriteLine();
            return typed.ToString();
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            typed.Length = Math.Max(0, typed.Length - 1);
        }
        else if (!char.IsControl(key.KeyChar))
        {
            typed.Append(key.KeyChar);
        }
    }
}

static int Fail(string problem)
{
    Console.Error.WriteLine(problem);
    return 1;
}
