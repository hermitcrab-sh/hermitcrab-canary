namespace HermitCrab.Engine.Catalog;

/// <summary>Reads the output of <c>chezmoi managed --include=files,symlinks</c>: one target path per line,
/// relative to the destination (home) directory.</summary>
public static class ChezmoiManagedParser
{
    public static NativeSource Parse(string output)
    {
        var entries = output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(DotfilePaths.Normalize)
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Select(path => new NativeEntry(path))
            .ToList();

        return new NativeSource(NativeSourceKind.Chezmoi, "chezmoi", entries);
    }
}

/// <summary>One spelling for a dotfile path, so the spec's <c>~/.zshrc</c> meets chezmoi's <c>.zshrc</c>.</summary>
internal static class DotfilePaths
{
    /// <summary>Relative to home, forward slashes, no leading <c>~/</c> or <c>./</c>.</summary>
    public static string Normalize(string path)
    {
        var p = path.Trim().Replace('\\', '/');
        if (p.StartsWith("~/", StringComparison.Ordinal))
        {
            p = p[2..];
        }

        while (p.StartsWith("./", StringComparison.Ordinal))
        {
            p = p[2..];
        }

        return p.TrimEnd('/');
    }
}
