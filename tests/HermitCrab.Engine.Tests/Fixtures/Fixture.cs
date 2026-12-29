namespace HermitCrab.Engine.Tests.Fixtures;

/// <summary>Real tool output, copied beside the test assembly.</summary>
internal static class Fixture
{
    public static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", relativePath)).Replace("\r\n", "\n");
}
