#:project ../../src/HermitCrab.Engine/HermitCrab.Engine.csproj
// Writes every toolchain install script the engine drafts (what Add item writes for a toolchain) into a chezmoi source
// directory, so an e2e repo carries the real scripts rather than copies of them. Each script reads hermitcrab.yaml when
// chezmoi renders it and renders empty where the spec has no toolchain for it. With --packages it also writes the
// package scripts (Brewfile, WinGet configuration) and mise's install scripts, as a new repo gets them; those are
// internal to the engine, so they're read by reflection.
// Usage: dotnet run tests/e2e/write-toolchain-scripts.cs -- SOURCE_DIR [--packages]
using System.Reflection;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Toolchains;

if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--packages"))
{
    Console.Error.WriteLine("usage: dotnet run tests/e2e/write-toolchain-scripts.cs -- SOURCE_DIR [--packages]");
    return 2;
}

void Write(string path, string text)
{
    var full = Path.Combine(args[0], path);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllText(full, text);
    Console.WriteLine(path);
}

foreach (var runtime in RuntimeCatalog.All)
{
    foreach (var install in runtime.Installs)
    {
        foreach (var (path, text) in ToolchainScripts.For(runtime, install))
        {
            Write(path, text);
        }
    }
}

if (args.Length == 2)
{
    string Internal(string name) =>
        (string)typeof(RepoSetup).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
    Write(RepoSetup.PackageScriptName + ".sh.tmpl", Internal("BrewScript"));
    Write(RepoSetup.PackageScriptName + ".ps1.tmpl", Internal("WingetScript"));
    Write(Internal("MiseScriptName") + ".sh.tmpl", Internal("MiseScript"));
    Write(Internal("MiseScriptName") + ".ps1.tmpl", Internal("MiseWindowsScript"));
}

return 0;
