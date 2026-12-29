using System.Security.Cryptography;
using System.Text;
using HermitCrab.Engine.Library.Updates;

namespace HermitCrab.Engine.Tests.Library.Updates;

/// <summary>The signed library file: what verifies, and the many ways a file is refused. Every key is made here and
/// thrown away.</summary>
[TestClass]
public sealed class SignedLibraryTests
{
    internal static readonly LibraryBaseline BuiltIn = new(Serial: 10, Formats: [1]);

    internal static byte[] LibraryJson(long serial, int format = 1, string rest = "\"entries\":[]") =>
        Encoding.UTF8.GetBytes($"{{\"format\":{format},\"serial\":{serial},{rest}}}\n");

    internal static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    [TestMethod]
    public void A_file_signed_with_a_trusted_key_opens_to_exactly_the_bytes_signed()
    {
        using var key = NewKey();
        var library = LibraryJson(11);

        var check = SignedLibrary.Accept(SignedLibrary.Sign(key, library), [SignedLibrary.PublicKey(key)], BuiltIn, lastAccepted: null);

        check.Refusal.Should().BeNull(check.Reason);
        check.Library!.Library.Should().Equal(library);
        check.Library.Format.Should().Be(1);
        check.Library.Serial.Should().Be(11);
        check.Library.KeyId.Should().Be(SignedLibrary.KeyId(SignedLibrary.PublicKey(key)));
    }

    [TestMethod]
    public void The_file_is_one_header_line_then_the_library_unchanged()
    {
        using var key = NewKey();
        var library = LibraryJson(11);

        var file = SignedLibrary.Sign(key, library);
        var text = Encoding.ASCII.GetString(file);

        text.Should().StartWith(SignedLibrary.Magic);
        text.IndexOf('\n').Should().Be(SignedLibrary.Magic.Length + 88);
        file.AsSpan(SignedLibrary.Magic.Length + 89).ToArray().Should().Equal(library);
    }

    [TestMethod]
    public void A_spare_key_in_the_list_is_trusted_as_much_as_the_first()
    {
        using var first = NewKey();
        using var spare = NewKey();

        var check = SignedLibrary.Accept(SignedLibrary.Sign(spare, LibraryJson(11)), [SignedLibrary.PublicKey(first), SignedLibrary.PublicKey(spare)], BuiltIn, null);

        check.Library.Should().NotBeNull(check.Reason);
    }

    [TestMethod]
    public void A_file_signed_with_another_key_is_refused()
    {
        using var trusted = NewKey();
        using var other = NewKey();

        var check = SignedLibrary.Accept(SignedLibrary.Sign(other, LibraryJson(11)), [SignedLibrary.PublicKey(trusted)], BuiltIn, null);

        check.Library.Should().BeNull();
        check.Refusal.Should().Be(LibraryRefusal.BadSignature);
        check.Reason.Should().Be("its signature doesn't match any key this HermitCrab trusts");
    }

    [TestMethod]
    public void With_no_trusted_keys_even_a_well_signed_file_is_refused()
    {
        using var key = NewKey();

        var check = SignedLibrary.Accept(SignedLibrary.Sign(key, LibraryJson(11)), [], BuiltIn, null);

        check.Refusal.Should().Be(LibraryRefusal.NoTrustedKeys);
    }

    /// <summary>Every single byte of the file, header and library alike, flipped one at a time: none of them opens.</summary>
    [TestMethod]
    public void Flipping_any_one_byte_is_refused()
    {
        using var key = NewKey();
        var file = SignedLibrary.Sign(key, LibraryJson(11));
        string[] keys = [SignedLibrary.PublicKey(key)];

        for (var at = 0; at < file.Length; at++)
        {
            var tampered = file.ToArray();
            tampered[at] ^= 0x01;
            SignedLibrary.Open(tampered, keys).Library.Should().BeNull($"byte {at} was flipped");
        }
    }

    [TestMethod]
    public void Every_truncation_is_refused()
    {
        using var key = NewKey();
        var file = SignedLibrary.Sign(key, LibraryJson(11));
        string[] keys = [SignedLibrary.PublicKey(key)];

        for (var length = 0; length < file.Length; length++)
        {
            SignedLibrary.Open(file.AsSpan(0, length), keys).Library.Should().BeNull($"it was cut to {length} bytes");
        }
    }

    [TestMethod]
    public void Bytes_added_after_the_library_are_refused()
    {
        using var key = NewKey();
        var file = SignedLibrary.Sign(key, LibraryJson(11));

        SignedLibrary.Open([.. file, (byte)' '], [SignedLibrary.PublicKey(key)]).Refusal.Should().Be(LibraryRefusal.BadSignature);
    }

    [TestMethod]
    public void A_file_over_the_cap_is_refused_even_when_signed_and_one_at_the_cap_is_not()
    {
        using var key = NewKey();
        string[] keys = [SignedLibrary.PublicKey(key)];
        var header = SignedLibrary.Sign(key, []).Length;
        byte[] Padded(int total) => LibraryJson(11, rest: $"\"pad\":\"{new string('x', total - header - LibraryJson(11, rest: "\"pad\":\"\"").Length)}\"");

        var atCap = SignedLibrary.Sign(key, Padded(SignedLibrary.MaxSize));
        var overCap = SignedLibrary.Sign(key, Padded(SignedLibrary.MaxSize + 1));

        atCap.Length.Should().Be(SignedLibrary.MaxSize);
        SignedLibrary.Open(atCap, keys).Library.Should().NotBeNull();
        overCap.Length.Should().Be(SignedLibrary.MaxSize + 1);
        SignedLibrary.Open(overCap, keys).Refusal.Should().Be(LibraryRefusal.TooLarge);
    }

    /// <summary>The signature covers the context as well as the library, so the same key signing the bare bytes (for
    /// any other purpose) makes a signature that doesn't open here.</summary>
    [TestMethod]
    public void A_signature_over_the_library_without_the_context_is_refused()
    {
        using var key = NewKey();
        var library = LibraryJson(11);
        var bare = key.SignData(library, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var file = Encoding.ASCII.GetBytes($"{SignedLibrary.Magic}{Convert.ToBase64String(bare)}\n").Concat(library).ToArray();

        SignedLibrary.Open(file, [SignedLibrary.PublicKey(key)]).Refusal.Should().Be(LibraryRefusal.BadSignature);
    }

    [TestMethod]
    [DataRow("crlf")]
    [DataRow("space")]
    [DataRow("case")]
    [DataRow("der")]
    [DataRow("unsigned")]
    public void A_header_in_any_other_shape_is_not_a_signed_file(string shape)
    {
        using var key = NewKey();
        var library = LibraryJson(11);
        var file = SignedLibrary.Sign(key, library);
        var text = Encoding.ASCII.GetString(file, 0, SignedLibrary.Magic.Length + 88);
        var der = Convert.ToBase64String(key.SignData([.. SignedLibrary.Context, .. library], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        var header = shape switch
        {
            "crlf" => text + "\r\n",
            "space" => text + " \n",
            "case" => text.ToUpperInvariant() + "\n",
            "der" => SignedLibrary.Magic + der + "\n",
            _ => "",
        };

        var check = SignedLibrary.Open([.. Encoding.ASCII.GetBytes(header), .. library], [SignedLibrary.PublicKey(key)]);

        check.Library.Should().BeNull();
        check.Refusal.Should().BeOneOf(LibraryRefusal.NotSignedFile, LibraryRefusal.BadSignature);
    }

    [TestMethod]
    [DataRow("[1,2]")]
    [DataRow("{\"format\":1}")]
    [DataRow("{\"serial\":11}")]
    [DataRow("{\"format\":1.0,\"serial\":11}")]
    [DataRow("{\"format\":\"1\",\"serial\":11}")]
    [DataRow("{\"format\":1,\"serial\":-11}")]
    [DataRow("{\"format\":1,\"serial\":0}")]
    [DataRow("{\"format\":1,\"serial\":11,\"serial\":99}")]
    [DataRow("{\"format\":1,\"serial\":11} {}")]
    [DataRow("{\"format\":1,\"serial\":11")]
    [DataRow("{\"format\":1,/* c */\"serial\":11}")]
    [DataRow("not json")]
    public void A_signed_file_whose_format_or_serial_cannot_be_read_is_refused(string library)
    {
        using var key = NewKey();

        var check = SignedLibrary.Open(SignedLibrary.Sign(key, Encoding.UTF8.GetBytes(library)), [SignedLibrary.PublicKey(key)]);

        check.Refusal.Should().Be(LibraryRefusal.BadContents);
    }

    [TestMethod]
    public void Format_and_serial_are_found_after_other_entries_and_nested_ones_are_ignored()
    {
        using var key = NewKey();
        var library = "{\"entries\":[{\"serial\":1,\"format\":9}],\"x\":{\"serial\":2},\"serial\":12,\"format\":1}"u8.ToArray();

        var check = SignedLibrary.Open(SignedLibrary.Sign(key, library), [SignedLibrary.PublicKey(key)]);

        check.Library!.Serial.Should().Be(12);
        check.Library.Format.Should().Be(1);
    }

    [TestMethod]
    public void A_format_this_HermitCrab_does_not_read_is_refused()
    {
        using var key = NewKey();

        var check = SignedLibrary.Accept(SignedLibrary.Sign(key, LibraryJson(11, format: 2)), [SignedLibrary.PublicKey(key)], BuiltIn, null);

        check.Refusal.Should().Be(LibraryRefusal.UnknownFormat);
        check.Reason.Should().Be("it's in format 2, which this HermitCrab doesn't read; a newer HermitCrab will");
    }

    [TestMethod]
    [DataRow(9L, null)]
    [DataRow(10L, null)]
    [DataRow(11L, 11L)]
    [DataRow(11L, 12L)]
    public void A_serial_no_higher_than_the_built_in_or_the_last_accepted_is_refused(long serial, long? lastAccepted)
    {
        using var key = NewKey();

        var check = SignedLibrary.Accept(SignedLibrary.Sign(key, LibraryJson(serial)), [SignedLibrary.PublicKey(key)], BuiltIn, lastAccepted);

        check.Refusal.Should().Be(LibraryRefusal.NotNewer);
        check.Reason.Should().Contain($"its serial, {serial}, isn't higher than {Math.Max(10, lastAccepted ?? 0)}");
    }

    [TestMethod]
    public void A_serial_higher_than_both_is_accepted()
    {
        using var key = NewKey();

        SignedLibrary.Accept(SignedLibrary.Sign(key, LibraryJson(13)), [SignedLibrary.PublicKey(key)], BuiltIn, lastAccepted: 12).Library.Should().NotBeNull();
    }

    /// <summary>A trusted key that isn't a P-256 public key verifies nothing, and a broken entry in the list doesn't
    /// stop the good ones.</summary>
    [TestMethod]
    public void A_key_on_another_curve_or_a_malformed_key_verifies_nothing()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var key = NewKey();
        var library = LibraryJson(11);
        var p384Signature = p384.SignData([.. SignedLibrary.Context, .. library], HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var p384File = Encoding.ASCII.GetBytes($"{SignedLibrary.Magic}{Convert.ToBase64String(p384Signature)}\n").Concat(library).ToArray();
        var notOnCurve = Convert.FromBase64String(SignedLibrary.PublicKey(key));
        notOnCurve[^1] ^= 0x01;

        SignedLibrary.KeyId(Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo())).Should().BeNull();
        SignedLibrary.KeyId(Convert.ToBase64String(notOnCurve)).Should().BeNull("its point isn't on P-256");
        SignedLibrary.Open(p384File, [Convert.ToBase64String(p384.ExportSubjectPublicKeyInfo())]).Library.Should().BeNull();
        SignedLibrary.Open(SignedLibrary.Sign(key, library), ["not base64", "", Convert.ToBase64String(notOnCurve), SignedLibrary.PublicKey(key)])
            .Library.Should().NotBeNull("the good key further down the list still verifies");
    }

    /// <summary>The point is checked against the curve's equation, so every OS refuses the same keys: coordinates
    /// past the prime, and a point moved off the curve by one bit of x, are refused; real keys all pass.</summary>
    [TestMethod]
    public void A_key_is_trusted_only_when_its_point_is_on_the_curve()
    {
        for (var i = 0; i < 20; i++)
        {
            using var key = NewKey();
            SignedLibrary.KeyId(SignedLibrary.PublicKey(key)).Should().NotBeNull();
        }

        using var real = NewKey();
        var der = Convert.FromBase64String(SignedLibrary.PublicKey(real));
        var offCurve = der.ToArray();
        offCurve[27] ^= 0x01;   // the first byte of x
        var pastPrime = der.ToArray();
        pastPrime.AsSpan(27, 32).Fill(0xff);

        SignedLibrary.KeyId(Convert.ToBase64String(offCurve)).Should().BeNull();
        SignedLibrary.KeyId(Convert.ToBase64String(pastPrime)).Should().BeNull();
    }

    /// <summary>What ships: every key in the list is a P-256 public key whose point is on the curve, one the platform
    /// imports too, and none is listed twice.</summary>
    [TestMethod]
    public void The_shipped_keys_are_P256_public_keys()
    {
        LibraryKeys.Trusted.Should().NotBeEmpty("with no keys, no library update is ever used");
        foreach (var key in LibraryKeys.Trusted)
        {
            SignedLibrary.KeyId(key).Should().NotBeNull($"{key} should be a P-256 SubjectPublicKeyInfo, base64, with its point on the curve");
            using var imported = ECDsa.Create();
            imported.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out var read);
            read.Should().Be(91);
            imported.KeySize.Should().Be(256);
        }

        LibraryKeys.Trusted.Should().OnlyHaveUniqueItems();
    }
}
