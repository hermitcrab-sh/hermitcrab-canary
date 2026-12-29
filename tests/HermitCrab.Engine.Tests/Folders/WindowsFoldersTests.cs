using HermitCrab.Engine.Folders;

namespace HermitCrab.Engine.Tests.Folders;

/// <summary>The Windows path helpers the spec loader and the Add screen share.</summary>
[TestClass]
public sealed class WindowsFoldersTests
{
    [TestMethod]
    [DataRow(@"C:\Data\Documents", @"C:\Data")]
    [DataRow(@"C:/Data/Documents/", @"C:\Data")]
    [DataRow(@"C:\Documents", @"C:\")]
    [DataRow(@"\\server\share\Documents", @"\\server\share")]
    [DataRow(@"C:\", null)]
    [DataRow(@"\\server\share", null)]
    [DataRow(@"\\server\share\", null)]
    public void Parent_is_the_folder_a_path_is_in(string path, string? parent)
    {
        WindowsFolders.Parent(path).Should().Be(parent);
    }

    [TestMethod]
    [DataRow(@"C:\Data\Dropbox", true)]
    [DataRow(@"C:\Data\dropbox\", true)]
    [DataRow(@"C:\Data\Dropbox (Personal)", true)]
    [DataRow(@"C:\Data\Dropbox (Acme Inc)", true)]
    [DataRow(@"C:\Data\DropboxBackup", false)]
    [DataRow(@"C:\Data\Dropbox old", false)]
    [DataRow(@"C:\Data", false)]
    [DataRow(@"C:\Dropbox\Files", false)]
    public void Only_a_path_ending_in_dropbox_is_where_dropbox_would_be(string path, bool ends)
    {
        WindowsFolders.EndsInDropbox(path).Should().Be(ends);
    }

    [TestMethod]
    [DataRow("C:\\Data\\Doc\tuments")]
    [DataRow("C:\\Data\\Doc\u0001uments")]
    [DataRow("\\\\server\tx\\share\\Documents")]
    public void A_path_with_a_control_character_isnt_one_windows_can_use(string path)
    {
        WindowsFolders.IsValidPath(path).Should().BeFalse();
    }
}
