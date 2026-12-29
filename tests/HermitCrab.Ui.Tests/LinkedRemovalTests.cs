using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

/// <summary>Removing a package linked to another OS's: the question names the one that would stay, y takes out only this
/// OS's, b both, and no is still the default.</summary>
[TestClass]
public sealed class LinkedRemovalTests
{
    private static readonly KeyPress Enter = KeyPress.Named(KeyName.Enter);
    private static readonly KeyPress Delete = KeyPress.Named(KeyName.Delete);

    private static readonly CatalogItem AwsCli = StatusRig.Catalog(new SpecItem("awscli", ItemKind.Package) { Backend = PackageBackend.Brew }) with
    {
        Native = new NativeEntry("awscli") { Subtype = "brew" },
        Linked = new CatalogItem(new SpecItem("Amazon.AWSCLI", ItemKind.Package) { Backend = PackageBackend.Winget },
            new NativeEntry("Amazon.AWSCLI") { Subtype = "WinGetPackage", File = "configuration.dsc.yaml" }),
    };

    private sealed record Rig(ShellViewModel Shell, List<string> Removed, List<string> RemovedBoth)
    {
        public async Task Press(params KeyPress[] keys)
        {
            foreach (var key in keys)
            {
                await Shell.HandleKeyAsync(key);
            }
        }
    }

    private static Rig Build(bool both = true)
    {
        var status = StatusRig.Build(items: [StatusRig.Git, AwsCli]);
        List<string> removed = [];
        List<string> removedBoth = [];
        var shell = new ShellViewModel(status.Status, () => { })
        {
            RemoveItem = i =>
            {
                removed.Add(i.Id);
                return Task.CompletedTask;
            },
            RemoveLinked = both
                ? i =>
                {
                    removedBoth.Add(i.Id);
                    return Task.CompletedTask;
                }
                : null,
        };
        status.Status.Select(status.Status.Find("awscli")!);
        return new Rig(shell, removed, removedBoth);
    }

    [TestMethod]
    public async Task The_question_names_the_package_that_stays_y_takes_only_this_oses_and_b_both()
    {
        var rig = Build();

        await rig.Press(Delete);

        var question = rig.Shell.Question!;
        question.Title.Should().Be("Remove awscli from your spec?");
        question.What.Should().Be("It's linked to Amazon.AWSCLI, for Windows: y keeps it, unlinked.");
        question.Footer.Should().Be("Only the spec changes, uncommitted until you save it.");
        question.Details.Should().Contain("y keeps Amazon.AWSCLI in configuration.dsc.yaml, without the link.");
        (question.Yes, question.Both).Should().Be(("only awscli", "both"));

        await rig.Press(Enter);
        (rig.Removed.Count + rig.RemovedBoth.Count).Should().Be(0, "↵ is still no");

        await rig.Press(Delete, KeyPress.Of('b'));
        rig.RemovedBoth.Should().Equal("awscli");
        rig.Removed.Should().BeEmpty();

        await rig.Press(Delete, KeyPress.Of('y'));
        rig.Removed.Should().Equal("awscli");
        rig.RemovedBoth.Should().Equal("awscli");
    }

    [TestMethod]
    public async Task An_unlinked_package_is_asked_about_as_before_with_no_second_answer()
    {
        var rig = Build();
        rig.Shell.Status.Select(rig.Shell.Status.Find("git")!);

        await rig.Press(Delete);

        rig.Shell.Question!.Both.Should().BeNull();
        rig.Shell.Question.What.Should().Be("It stays installed on this Mac.");
        await rig.Press(KeyPress.Of('b'));
        rig.Shell.Question.Should().NotBeNull("b answers nothing here");
    }
}
