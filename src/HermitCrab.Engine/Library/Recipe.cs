using System.Text.Json.Serialization;

namespace HermitCrab.Engine.Library;

/// <summary>How to tell that an app is set up after it's installed, and how to open it so a person can finish: what a
/// package item's <c>recipe:</c> names instead of its own <c>setup-check</c> and <c>setup-launch</c>.</summary>
/// <param name="Id">Its name in a spec: <c>tailscale</c>.</param>
/// <param name="Version">From 1. A published version never changes; a change is a new version.</param>
/// <param name="Title">The app, as a person names it.</param>
/// <param name="Description">What counts as set up, in a sentence.</param>
/// <param name="Packages">Each package it's for, on one OS, with what to run there.</param>
public sealed record Recipe(string Id, int Version, string Title, string Description, IReadOnlyList<RecipePackage> Packages)
{
    [JsonIgnore]
    public LibraryRef Ref => new(Id, Version);
}

/// <summary>One package a recipe is for, and the setup commands for it on that OS.</summary>
/// <param name="Os"><c>macos</c>, <c>windows</c> or <c>linux</c>.</param>
/// <param name="Backend"><c>brew</c>, <c>winget</c> or <c>mise</c>: the file that lists the package.</param>
/// <param name="Id">The package's id in that file: <c>tailscale-app</c>, <c>Tailscale.Tailscale</c>.</param>
/// <param name="Check">The setup check, one line each: exit 0 when set up, 1 (printing what to do) when a person still has
/// work to do, as <c>setup-check</c>.</param>
/// <param name="Launch">What opens the app, one line each, as <c>setup-launch</c>; null for nothing to open.</param>
/// <param name="Instructions">What a person does to finish, shown when the check says nothing itself.</param>
public sealed record RecipePackage(string Os, string Backend, string Id, IReadOnlyList<string> Check,
    IReadOnlyList<string>? Launch = null, string? Instructions = null)
{
    [JsonIgnore]
    public string CheckCommand => string.Join('\n', Check);

    [JsonIgnore]
    public string? LaunchCommand => Launch is { Count: > 0 } lines ? string.Join('\n', lines) : null;
}
