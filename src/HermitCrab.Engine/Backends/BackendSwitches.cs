using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Backends;

/// <summary>The tools Settings › Backends can turn off, and which items each one checks.</summary>
public static class BackendSwitches
{
    public const string Chezmoi = "chezmoi";

    /// <summary>The tool that checks <paramref name="item"/>, or null for one no switch applies to: settings run
    /// their own check command, manual steps and wishes have no tool, and a toolchain has one only when its choice
    /// lives in mise's config or the WinGet configuration.</summary>
    public static string? NameFor(CatalogItem item) => item.Kind switch
    {
        ItemKind.Dotfile => Chezmoi,
        ItemKind.Package or ItemKind.Toolchain => item.Item.Backend?.ToString().ToLowerInvariant(),
        _ => null,
    };

    /// <summary>A <see cref="ItemState.CantCheckHere"/> result when <paramref name="item"/>'s tool is turned off, else
    /// null. Not a failure: the user chose it, and the fleet file keeps the last real result.</summary>
    public static ItemResult? TurnedOff(CatalogItem item, CheckContext context) =>
        NameFor(item) is { } name && context.DisabledBackends.Contains(name)
            ? new ItemResult(item, ItemState.CantCheckHere, $"{name} is turned off in Settings › Backends.")
            : null;
}
