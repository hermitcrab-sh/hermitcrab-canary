using System.Reflection;

namespace HermitCrab.Cli;

/// <summary>HermitCrab's version, for <c>--version</c> and the banner.</summary>
internal static class AppVersion
{
    /// <summary>The csproj's <c>&lt;Version&gt;</c>, which shiprig bumps. The SDK appends "+&lt;commit&gt;" to the
    /// informational version, which is left off.</summary>
    public static string Current { get; } =
        (typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown").Split('+')[0];
}
