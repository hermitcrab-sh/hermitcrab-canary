using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Tests;

/// <summary>What a fix streams into the Log is a tool's own output.</summary>
[TestClass]
public sealed class LogTextTests
{
    [TestMethod]
    public void A_line_from_a_tool_is_cleaned_before_it_reaches_the_log()
    {
        var log = new LogViewModel();

        log.Append("\u001b]0;title\u0007Pushing to https://jc:s3cret@github.com/x/y\r\n\u001b[32mdone\u001b[0m");

        log.Lines.Should().Equal("Pushing to https://***@github.com/x/y", "done");
    }

    /// <summary>A dry run's preview is the user's own files: printable, but read as it is, as the confirmation shows it.</summary>
    [TestMethod]
    public void A_dry_run_preview_is_made_printable_but_not_redacted()
    {
        var log = new LogViewModel();

        log.AppendPreview("-password=old\u001b[0m\n+password=new");
        log.Append("+password=new");

        log.Lines.Should().Equal("-password=old", "+password=new", "+password=[redacted]");
    }

    [TestMethod]
    public async Task A_checks_output_is_found_even_when_its_command_has_a_tab_in_it()
    {
        var check = StatusRig.Catalog(new HermitCrab.Engine.Spec.SpecItem("tabbed", HermitCrab.Engine.Spec.ItemKind.Setting) { Check = "printf 'a\tb'" });
        var rig = StatusRig.Build(items: [check]);
        rig.Backend.Answers["tabbed"] = (HermitCrab.Engine.Status.ItemState.Drifted, "The check exited 1.", "$ printf 'a\tb'\nnot set");
        await rig.Status.CheckAsync();

        rig.Status.Select(rig.Status.Items.Single(i => i.Id == "tabbed"));

        rig.Status.Detail.CheckOutput.Should().Be("not set", "the stored detail had its tab made a space, so the prefix must be too");
    }
}
