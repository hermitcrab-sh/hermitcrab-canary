using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HermitCrab.Engine.Library.Updates;

/// <summary>What the library HermitCrab was built with says about itself: its serial, and the formats this
/// HermitCrab reads. A downloaded library is used only when it's newer and in one of those formats.</summary>
public sealed record LibraryBaseline(long Serial, IReadOnlyCollection<int> Formats);

/// <summary>A library whose signature checked out against a trusted key. <see cref="Library"/> is exactly the bytes
/// that were signed; nothing else from the file is kept.</summary>
public sealed record VerifiedLibrary(byte[] Library, int Format, long Serial, string KeyId);

/// <summary>Why a file was refused: <see cref="NotNewer"/> is an ordinary state of affairs (a release caught up, or
/// the same file again); the rest mean the file is wrong.</summary>
public enum LibraryRefusal
{
    TooLarge,
    NotSignedFile,
    NoTrustedKeys,
    BadSignature,
    BadContents,
    UnknownFormat,
    NotNewer,
}

/// <summary>A verified library, or why the file was refused: <see cref="Reason"/> finishes the sentence "it was
/// refused because …", in plain words.</summary>
public sealed record LibraryCheck(VerifiedLibrary? Library, LibraryRefusal? Refusal = null, string? Reason = null)
{
    internal static LibraryCheck Refused(LibraryRefusal refusal, string reason) => new(null, refusal, reason);
}

/// <summary>
/// The published library file: one line naming the format and carrying the signature, then the library's exact bytes.
///
/// <code>
/// hermitcrab-library-signed 1 &lt;base64 of the 64-byte ECDSA P-256 signature, r then s&gt;\n
/// &lt;the library, byte for byte&gt;
/// </code>
///
/// The signature is ECDSA P-256 over SHA-256 of <see cref="Context"/> followed by the library's bytes, so it can't be
/// lifted onto anything else the same key signs. The library and its signature travel as one file, so a download
/// never pairs a library with another version's signature. The library is plain text after the first line, so the
/// committed file shows its changes in a diff.
///
/// The signature is checked before anything in the library is read. Only then are its two top-level integers,
/// <c>format</c> and <c>serial</c>, looked at; the rest is the library's own business.
/// </summary>
public static class SignedLibrary
{
    /// <summary>The largest file accepted, downloaded or cached. The library is far smaller.</summary>
    public const int MaxSize = 4 * 1024 * 1024;

    /// <summary>Why a file over <see cref="MaxSize"/> is refused.</summary>
    public static string TooLargeReason => $"it's larger than {MaxSize / (1024 * 1024)} MB";

    /// <summary>What every signed file starts with, the signature after it.</summary>
    public const string Magic = "hermitcrab-library-signed 1 ";

    /// <summary>What the signature covers ahead of the library's bytes: the purpose, so the signature means only this.</summary>
    public static ReadOnlySpan<byte> Context => "HermitCrab library, signed file format 1\0"u8;

    private const int SignatureSize = 64;

    // Base64 of 64 bytes: 86 characters, then "==".
    private const int SignatureTextSize = 88;

    private static int HeaderSize => Magic.Length + SignatureTextSize + 1;

    /// <summary>The DER of a P-256 public key's SubjectPublicKeyInfo, up to the key's 64 bytes: the algorithm
    /// (id-ecPublicKey), the curve (prime256v1) and an uncompressed point. Every trusted key has exactly this
    /// prefix and length, so no other curve or encoding gets as far as the platform's parser.</summary>
    private static ReadOnlySpan<byte> P256KeyPrefix =>
    [
        0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01, 0x06, 0x08, 0x2a,
        0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04,
    ];

    private const int P256KeySize = 91;

    /// <summary>The signed file for <paramref name="library"/>, signed with <paramref name="key"/> (P-256).</summary>
    public static byte[] Sign(ECDsa key, ReadOnlySpan<byte> library)
    {
        if (key.KeySize != 256)
        {
            throw new ArgumentException("The signing key isn't a P-256 key.", nameof(key));
        }

        var signature = key.SignData(Message(library), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var header = Encoding.ASCII.GetBytes($"{Magic}{Convert.ToBase64String(signature)}\n");
        return [.. header, .. library];
    }

    /// <summary>The public half of <paramref name="key"/> as it goes in <see cref="LibraryKeys.Trusted"/>: base64 of
    /// its SubjectPublicKeyInfo.</summary>
    public static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    /// <summary>A short name for a trusted key, to say which one signed a file: the first 16 hex digits of the
    /// SHA-256 of its SubjectPublicKeyInfo. Null when <paramref name="publicKey"/> isn't a P-256 key.</summary>
    public static string? KeyId(string publicKey) =>
        DecodeKey(publicKey) is { } der ? Convert.ToHexStringLower(SHA256.HashData(der))[..16] : null;

    /// <summary>Check <paramref name="file"/>'s signature against <paramref name="trustedKeys"/>, then read its format
    /// and serial. Says nothing about whether they're acceptable here: that's <see cref="Accept"/>.</summary>
    public static LibraryCheck Open(ReadOnlySpan<byte> file, IReadOnlyList<string> trustedKeys)
    {
        if (file.Length > MaxSize)
        {
            return LibraryCheck.Refused(LibraryRefusal.TooLarge, TooLargeReason);
        }

        if (trustedKeys.Count == 0)
        {
            return LibraryCheck.Refused(LibraryRefusal.NoTrustedKeys, "this HermitCrab trusts no signing keys");
        }

        if (file.Length < HeaderSize || !file[..Magic.Length].SequenceEqual(Encoding.ASCII.GetBytes(Magic)) || file[HeaderSize - 1] != (byte)'\n'
            || DecodeSignature(file.Slice(Magic.Length, SignatureTextSize)) is not { } signature)
        {
            return LibraryCheck.Refused(LibraryRefusal.NotSignedFile, "it isn't a signed library file");
        }

        var library = file[HeaderSize..];
        var message = Message(library);
        string? signedBy = null;
        foreach (var trusted in trustedKeys)
        {
            if (DecodeKey(trusted) is not { } der)
            {
                continue;
            }

            using var key = ECDsa.Create();
            try
            {
                key.ImportSubjectPublicKeyInfo(der, out _);
            }
            catch (CryptographicException)
            {
                continue;   // not a point on the curve: it verifies nothing
            }

            if (key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                signedBy = Convert.ToHexStringLower(SHA256.HashData(der))[..16];
                break;
            }
        }

        if (signedBy is null)
        {
            return LibraryCheck.Refused(LibraryRefusal.BadSignature, "its signature doesn't match any key this HermitCrab trusts");
        }

        return ReadNumbers(library) is ({ } format, { } serial)
            ? new LibraryCheck(new VerifiedLibrary(library.ToArray(), format, serial, signedBy))
            : LibraryCheck.Refused(LibraryRefusal.BadContents, "it's signed, but isn't a JSON object with a whole-number format and serial");
    }

    /// <summary><see cref="Open"/>, then require a format this HermitCrab reads and a serial higher than both the
    /// built-in library's and <paramref name="lastAccepted"/>, so an older signed file can't be replayed.</summary>
    public static LibraryCheck Accept(ReadOnlySpan<byte> file, IReadOnlyList<string> trustedKeys, LibraryBaseline builtIn, long? lastAccepted) =>
        Admit(Open(file, trustedKeys), builtIn, lastAccepted);

    /// <summary>The second half of <see cref="Accept"/>, for a file <see cref="Open"/> has already checked.</summary>
    public static LibraryCheck Admit(LibraryCheck check, LibraryBaseline builtIn, long? lastAccepted)
    {
        if (check.Library is not { } library)
        {
            return check;
        }

        if (!builtIn.Formats.Contains(library.Format))
        {
            return LibraryCheck.Refused(LibraryRefusal.UnknownFormat, $"it's in format {library.Format}, which this HermitCrab doesn't read; a newer HermitCrab will");
        }

        var floor = Math.Max(builtIn.Serial, lastAccepted ?? long.MinValue);
        return library.Serial > floor
            ? check
            : LibraryCheck.Refused(LibraryRefusal.NotNewer, $"its serial, {library.Serial}, isn't higher than {floor}, the newest this HermitCrab already has");
    }

    /// <summary>The top-level <c>format</c> (a positive int) and <c>serial</c> (a positive long) of a JSON object, or
    /// nulls when it isn't one, either is missing, named twice or not a whole number, or anything follows the object.</summary>
    public static (int? Format, long? Serial) ReadNumbers(ReadOnlySpan<byte> json)
    {
        int? format = null;
        long? serial = null;
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 64 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return (null, null);
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isFormat = reader.ValueTextEquals("format"u8);
                var isSerial = reader.ValueTextEquals("serial"u8);
                reader.Read();
                if (isFormat)
                {
                    if (format is not null || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var f) || f <= 0)
                    {
                        return (null, null);
                    }

                    format = f;
                }
                else if (isSerial)
                {
                    if (serial is not null || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out var s) || s <= 0)
                    {
                        return (null, null);
                    }

                    serial = s;
                }
                else
                {
                    reader.Skip();
                }
            }

            // The object's end, then nothing: Read throws on anything after it.
            if (reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                return (null, null);
            }
        }
        catch (JsonException)
        {
            return (null, null);
        }

        return (format, serial);
    }

    private static byte[] Message(ReadOnlySpan<byte> library) => [.. Context, .. library];

    // Exactly 86 base64 characters and "==", in the one canonical spelling of 64 bytes.
    private static byte[]? DecodeSignature(ReadOnlySpan<byte> text)
    {
        foreach (var c in text[..^2])
        {
            if (!(c is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'/'))
            {
                return null;
            }
        }

        if (text[^2] != (byte)'=' || text[^1] != (byte)'=')
        {
            return null;
        }

        var ascii = Encoding.ASCII.GetString(text);
        var signature = Convert.FromBase64String(ascii);
        return signature.Length == SignatureSize && Convert.ToBase64String(signature) == ascii ? signature : null;
    }

    private static byte[]? DecodeKey(string publicKey)
    {
        var der = new byte[P256KeySize];
        return Convert.TryFromBase64String(publicKey.Trim(), der, out var written) && written == P256KeySize && der.AsSpan().StartsWith(P256KeyPrefix)
            && Convert.ToBase64String(der) == publicKey.Trim() && OnCurve(der.AsSpan(P256KeyPrefix.Length, 32), der.AsSpan(P256KeyPrefix.Length + 32, 32))
            ? der
            : null;
    }

    // P-256's prime and b (SEC 2, secp256r1); a is p - 3.
    private static readonly BigInteger P = Big("ffffffff00000001000000000000000000000000ffffffffffffffffffffffff");
    private static readonly BigInteger B = Big("5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b");

    private static BigInteger Big(string hex) => BigInteger.Parse("0" + hex, NumberStyles.HexNumber);

    /// <summary>The point (x, y) is on P-256: both below p, and y² = x³ − 3x + b (mod p). Checked here, not left to
    /// the platform's import, so every OS refuses the same keys. P-256's cofactor is 1, so every point on it is in the
    /// group.</summary>
    private static bool OnCurve(ReadOnlySpan<byte> xBytes, ReadOnlySpan<byte> yBytes)
    {
        var x = new BigInteger(xBytes, isUnsigned: true, isBigEndian: true);
        var y = new BigInteger(yBytes, isUnsigned: true, isBigEndian: true);
        if (x >= P || y >= P)
        {
            return false;
        }

        var right = (BigInteger.ModPow(x, 3, P) - 3 * x + B) % P;
        return BigInteger.ModPow(y, 2, P) == (right + P) % P;
    }
}
