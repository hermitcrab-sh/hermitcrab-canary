using HermitCrab.Engine.Spec;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HermitCrab.Engine.Catalog;

/// <summary>One <c>WinGetPackage</c> resource in a WinGet configuration file.</summary>
/// <param name="ResourceId">The resource's own <c>id</c>: how <c>winget configure test</c> names it in its
/// output ("WinGetPackage [git]").</param>
/// <param name="PackageId">The package, <c>settings.id</c> (<c>Git.Git</c>).</param>
/// <param name="Version"><c>settings.version</c> when the configuration pins one.</param>
/// <param name="Location">Where the resource starts in the configuration file.</param>
public sealed record WingetPackageResource(string? ResourceId, string PackageId, string? Version, SourceLocation Location);

/// <summary>A parsed WinGet configuration file: its package resources, and what's wrong with it.</summary>
public sealed record WingetConfiguration(IReadOnlyList<WingetPackageResource> Packages, IReadOnlyList<SpecDiagnostic> Diagnostics)
{
    public NativeSource ToNativeSource(string name = "WinGet configuration") => new(
        NativeSourceKind.WingetConfiguration,
        name,
        [.. Packages
            .DistinctBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(p => new NativeEntry(p.PackageId) { Subtype = "WinGetPackage", Location = p.Location })]);
}

/// <summary>
/// Reads a WinGet configuration file (schema 0.2, <c>properties.resources</c>). Only
/// <c>…/WinGetPackage</c> resources are packages; any other resource is a setting WinGet applies, which
/// HermitCrab doesn't list as an item. The format is the one captured on a real box in tests/…/Fixtures/winget.
/// </summary>
public static class WingetConfigurationParser
{
    private const string PackageResourceSuffix = "/WinGetPackage";

    public static WingetConfiguration Parse(string yaml)
    {
        var packages = new List<WingetPackageResource>();
        var diagnostics = new List<SpecDiagnostic>();

        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException ex)
        {
            diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error, ex.Message, new SourceLocation((int)ex.Start.Line, (int)ex.Start.Column)));
            return new WingetConfiguration(packages, diagnostics);
        }

        var resources = stream.Documents.Count == 0 ? null
            : Child(stream.Documents[0].RootNode, "properties") is { } properties ? Child(properties, "resources") : null;

        if (resources is not YamlSequenceNode list)
        {
            diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error,
                "No `properties.resources` list; HermitCrab reads WinGet configuration schema 0.2.", null));
            return new WingetConfiguration(packages, diagnostics);
        }

        foreach (var resource in list)
        {
            var type = Scalar(Child(resource, "resource"));
            if (type is null || !type.EndsWith(PackageResourceSuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var at = new SourceLocation((int)resource.Start.Line, (int)resource.Start.Column);
            var settings = Child(resource, "settings");
            if (Scalar(Child(settings, "id")) is not { Length: > 0 } packageId)
            {
                diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Error, "A WinGetPackage resource has no `settings.id`.", at));
                continue;
            }

            var resourceId = Scalar(Child(resource, "id"));
            if (resourceId is null)
            {
                diagnostics.Add(new SpecDiagnostic(DiagnosticSeverity.Warning,
                    $"The WinGetPackage resource for `{packageId}` has no `id`, so HermitCrab can't match it in `winget configure test` output.", at));
            }

            packages.Add(new WingetPackageResource(resourceId, packageId, Scalar(Child(settings, "version")), at));
        }

        return new WingetConfiguration(packages, diagnostics);
    }

    private static YamlNode? Child(YamlNode? node, string key) =>
        node is YamlMappingNode map && map.Children.TryGetValue(new YamlScalarNode(key), out var value) ? value : null;

    private static string? Scalar(YamlNode? node) => node is YamlScalarNode { Value: { Length: > 0 } v } ? v.Trim() : null;
}
