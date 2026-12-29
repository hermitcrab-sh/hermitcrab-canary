using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

/// <summary><c>folder</c> items: which of Windows' folders (or Dropbox's) goes where.</summary>
[TestClass]
public sealed class FolderSpecTests
{
    private static SpecLoadResult Parse(string items) => SpecLoader.Parse("items:\n" + items);

    private static IEnumerable<string> Errors(SpecLoadResult result) =>
        result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message);

    [TestMethod]
    public void A_folder_item_names_the_folder_and_where_it_goes_and_is_for_windows_only()
    {
        var result = Parse("""
              - id: documents
                kind: folder
                folder: documents
                path: C:\Data\Documents
                note: My files live on C:\Data.
              - id: dropbox
                kind: folder
                folder: dropbox
                path: 'C:\Data\Dropbox'
                os: [windows]
            """);

        result.Diagnostics.Should().BeEmpty();
        var (documents, dropbox) = (result.Spec!.Items[0], result.Spec.Items[1]);
        documents.Kind.Should().Be(ItemKind.Folder);
        documents.Folder.Should().Be("documents");
        documents.Path.Should().Be(@"C:\Data\Documents", "a plain YAML scalar keeps its backslashes");
        documents.Os.Should().Equal([TargetOs.Windows], "a folder with no `os` is still only Windows'");
        dropbox.Folder.Should().Be("dropbox");
        dropbox.Path.Should().Be(@"C:\Data\Dropbox");
    }

    [TestMethod]
    public void A_folder_needs_a_known_folder_and_a_whole_windows_path()
    {
        Errors(Parse("  - id: f\n    kind: folder\n    path: C:\\Data\\X\n")).Should().Equal(
            "Item `f`: a folder item needs `folder`, which folder: desktop, documents, downloads, music, pictures, videos or dropbox.");
        Errors(Parse("  - id: f\n    kind: folder\n    folder: onedrive\n    path: C:\\Data\\X\n")).Should().Equal(
            "Item `f`: `folder` is `onedrive`; expected one of: desktop, documents, downloads, music, pictures, videos, dropbox.");
        Errors(Parse("  - id: f\n    kind: folder\n    folder: downloads\n")).Should().Equal(
            "Item `f`: a folder item needs the `path` it goes to, such as C:\\Data\\Downloads.");

        foreach (var bad in new[] { "Data\\Documents", "~/Documents", "%USERPROFILE%\\Documents", "C:\\Data\\Doc|uments", "C:Data" })
        {
            Errors(Parse($"  - id: f\n    kind: folder\n    folder: documents\n    path: '{bad}'\n")).Should().ContainSingle(bad)
                .Which.Should().StartWith("Item `f`: `path` must be a whole Windows path, such as C:\\Data\\Documents");
        }

        foreach (var good in new[] { "D:\\Documents", "C:/Data/Documents", "\\\\nas\\home\\Documents", "C:\\Data\\My Documents\\" })
        {
            Errors(Parse($"  - id: f\n    kind: folder\n    folder: documents\n    path: '{good}'\n")).Should().BeEmpty(good);
        }
    }

    [TestMethod]
    public void A_folder_for_another_os_is_an_error()
    {
        Errors(Parse("  - id: f\n    kind: folder\n    folder: documents\n    path: C:\\Data\\Documents\n    os: [macos, windows]\n"))
            .Should().Equal("Item `f`: folder items are for Windows only; leave out `os`, or make it [windows].");
    }

    [TestMethod]
    public void Path_is_for_dotfiles_and_folders_and_folder_only_for_folders()
    {
        Errors(Parse("  - id: s\n    kind: setting\n    check: 'true'\n    path: ~/.zshrc\n"))
            .Should().Equal("Item `s`: `path` only applies to dotfile, folder and font items, not setting.");
        Errors(Parse("  - id: d\n    kind: dotfile\n    path: ~/.zshrc\n    folder: documents\n"))
            .Should().Equal("Item `d`: `folder` only applies to folder items, not dotfile.");
    }

    [TestMethod]
    public void Two_items_putting_one_folder_on_the_same_machines_is_an_error_but_different_profiles_may()
    {
        const string Home = "  - id: home-docs\n    kind: folder\n    folder: documents\n    path: C:\\Data\\Documents\n";
        Errors(Parse(Home + "  - id: work-docs\n    kind: folder\n    folder: documents\n    path: D:\\Documents\n    profiles: [work]\n"))
            .Should().Equal("Items `home-docs` and `work-docs` both put Documents somewhere, on the same machines: give each its own `profiles`, or keep one.");

        Errors(Parse(Home.Replace("\n    path:", "\n    profiles: [home]\n    path:", StringComparison.Ordinal)
                + "  - id: work-docs\n    kind: folder\n    folder: documents\n    path: D:\\Documents\n    profiles: [work]\n"))
            .Should().BeEmpty();
        Errors(Parse(Home + "  - id: downloads\n    kind: folder\n    folder: downloads\n    path: C:\\Data\\Downloads\n"))
            .Should().BeEmpty("different folders don't clash");
    }

    [TestMethod]
    public void A_dropbox_path_that_doesnt_end_in_dropbox_is_a_warning()
    {
        var result = Parse("  - id: d\n    kind: folder\n    folder: dropbox\n    path: C:\\Data\n");

        result.Ok.Should().BeTrue();
        result.Diagnostics.Should().ContainSingle().Which.Message.Should().Contain("Dropbox names its folder itself");
        Parse("  - id: d\n    kind: folder\n    folder: dropbox\n    path: C:\\Data\\Dropbox (Personal)\n").Diagnostics.Should().BeEmpty();
    }
}
