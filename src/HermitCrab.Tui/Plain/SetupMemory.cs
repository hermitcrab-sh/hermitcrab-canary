namespace HermitCrab.Tui.Plain;

/// <summary>
/// The questions setup asks a person once per machine and then never at a start again (whether to keep the setup on
/// GitHub, whether to turn on WinGet's configuration): a line each in <c>first-run.txt</c>, beside the TUI's
/// <c>preferences.json</c>, so <c>HERMITCRAB_PREFS_DIR</c> moves it too. Nothing secret, just the question's name. A file
/// that can't be read or written keeps nothing: the question is asked again at the next start, which is all that's lost.
/// </summary>
public sealed class SetupMemory(string path)
{
    public const string FileName = "first-run.txt";

    public string Path { get; } = path;

    public bool Has(string question)
    {
        try
        {
            return File.Exists(Path) && File.ReadLines(Path).Any(l => l.Trim() == question);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Add(string question)
    {
        if (Has(question))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.AppendAllText(Path, question + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
