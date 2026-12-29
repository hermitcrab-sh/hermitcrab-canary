using AwesomeAssertions;
using HermitCrab.Ui.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HermitCrab.Ui.Tests;

/// <summary><see cref="HermitCrabPreferences.PeekLibraryUpdates()"/>, read before every command, <c>--version</c> included:
/// it never throws, and settings it can't read turn updates off for the run, with a sentence.</summary>
[TestClass]
public sealed class PeekLibraryUpdatesTests
{
    private string _folder = null!;

    [TestInitialize]
    public void Before() => _folder = Directory.CreateTempSubdirectory("hermitcrab-peek-").FullName;

    [TestCleanup]
    public void After() => Directory.Delete(_folder, recursive: true);

    private (bool On, string? Note) Peek(string? preferences)
    {
        if (preferences is not null)
        {
            File.WriteAllText(Path.Combine(_folder, "preferences.json"), preferences);
        }

        return HermitCrabPreferences.PeekLibraryUpdates(() => _folder);
    }

    [TestMethod]
    public void With_no_preferences_file_updates_are_on_and_nothing_is_written()
    {
        Peek(null).Should().Be((true, (string?)null));
        Directory.GetFiles(_folder).Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("{\"status\":{\"libraryUpdates\":false}}", false)]
    [DataRow("{\"status\":{\"libraryUpdates\":true}}", true)]
    [DataRow("{\"status\":{}}", true)]
    [DataRow("", true)]
    public void Readable_preferences_say_what_they_say(string preferences, bool on)
    {
        Peek(preferences).Should().Be((on, (string?)null));
    }

    [TestMethod]
    [DataRow("{\"status\":null}")]
    [DataRow("{not json")]
    [DataRow("{\"status\":{\"libraryUpdates\":\"maybe\"}}")]
    public void Preferences_that_cannot_be_parsed_turn_updates_off_for_the_run_and_say_so(string preferences)
    {
        var (on, note) = Peek(preferences);

        on.Should().BeFalse("the person may have turned them off");
        note.Should().StartWith("Library updates are off for this run: HermitCrab couldn't read its settings (").And.EndWith("), and you may have turned them off.");
    }

    [TestMethod]
    public void A_location_pointer_that_cannot_be_read_turns_updates_off_without_throwing()
    {
        var pointer = Path.Combine(_folder, PreferencesLocation.BootstrapFileName);
        File.WriteAllText(pointer, "/elsewhere");

        var (on, note) = HermitCrabPreferences.PeekLibraryUpdates(() => PreferencesLocation.Resolve([], "HermitCrab", envVar: null, env: _ => null,
            platformDefault: _folder, readAllText: _ => throw new UnauthorizedAccessException("Access to the path is denied.")));

        on.Should().BeFalse();
        note.Should().Contain("Access to the path is denied.");
    }
}
