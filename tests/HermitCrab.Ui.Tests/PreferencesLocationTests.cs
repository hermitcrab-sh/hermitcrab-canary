using AwesomeAssertions;
using HermitCrab.Ui.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HermitCrab.Ui.Tests;

/// <summary>Where <see cref="PreferencesLocation.Resolve"/> finds the preferences directory from a <c>.location</c>
/// pointer at the platform default.</summary>
[TestClass]
public sealed class PreferencesLocationTests
{
    private static readonly string Default = Path.Combine(Path.GetTempPath(), "hc-prefs-default");
    private static readonly string Pointer = Path.Combine(Default, PreferencesLocation.BootstrapFileName);

    private static string ResolveWith(string pointerText) =>
        PreferencesLocation.Resolve([], "HermitCrab", envVar: null, env: _ => null, platformDefault: Default,
            fileExists: path => path == Pointer, readAllText: _ => pointerText);

    [TestMethod]
    public void An_Absolute_Pointer_Is_Followed()
    {
        var target = Path.Combine(Path.GetTempPath(), "hc-prefs-elsewhere");

        ResolveWith($"  {target}\n").Should().Be(target);
    }

    [TestMethod]
    public void A_Relative_Pointer_Falls_Back_To_The_Platform_Default()
        => ResolveWith("prefs-here").Should().Be(Default, "a relative path would depend on the directory the app started in");
}
