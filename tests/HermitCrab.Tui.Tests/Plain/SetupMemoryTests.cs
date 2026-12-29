using HermitCrab.Tui.Plain;

namespace HermitCrab.Tui.Tests.Plain;

/// <summary>What setup keeps as asked once, in a real file beside where the preferences would be.</summary>
[TestClass]
public sealed class SetupMemoryTests
{
    [TestMethod]
    public void A_question_kept_is_there_at_the_next_start_and_kept_once()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hermitcrab-memory-{Guid.NewGuid():N}");
        try
        {
            var path = Path.Combine(folder, SetupMemory.FileName);
            new SetupMemory(path).Has("github").Should().BeFalse("nothing is kept yet, and the folder isn't there");

            new SetupMemory(path).Add("github");
            new SetupMemory(path).Add("github");
            new SetupMemory(path).Add("winget-configure");

            var next = new SetupMemory(path);
            next.Has("github").Should().BeTrue();
            next.Has("winget-configure").Should().BeTrue();
            next.Has("git").Should().BeFalse("a whole line, not a prefix");
            File.ReadAllText(path).Should().Be("github\nwinget-configure\n");
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [TestMethod]
    public void A_file_that_cant_be_written_keeps_nothing_and_throws_nothing()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"hermitcrab-memory-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(folder, "a file where the folder would be");
            var memory = new SetupMemory(Path.Combine(folder, SetupMemory.FileName));

            memory.Add("github");

            memory.Has("github").Should().BeFalse();
        }
        finally
        {
            File.Delete(folder);
        }
    }
}
