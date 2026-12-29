namespace HermitCrab.Engine.Library.Updates;

/// <summary>
/// The public keys a downloaded library must be signed with (docs/releasing.md#library-updates). Each is the base64
/// of a P-256 SubjectPublicKeyInfo, as <c>tools/library-signing.cs create-key</c> prints it. A file signed by any of
/// them is trusted, so a spare or replacement key can be added a release before it's needed.
///
/// The first is the one libraries are signed with; the second is the spare. With no keys at all, nothing would be
/// downloaded and no downloaded copy used.
/// </summary>
public static class LibraryKeys
{
    public static IReadOnlyList<string> Trusted { get; } =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEhqrV4f9rLGhSYJwswPqDp/tzzW/8Q3eq1aVqs4YS0ehBPnWSMYOpJp9RimPxHfKmwIj6QVYr+ZcTjlwHuVat9Q==",   // key dec2b895c0dabc9d, made 2026-12-27
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEb0IIyFRRO6WYSe37BeeNpZmOhOvWSGVcWqpGucGX2IrS7Lb0bgbNm9zki8ZRyjXcQqxujert9j2zd6mYqyl8Xw==",   // key 818efcd7721d4792, the spare, made 2026-12-27
    ];
}
