using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Processes;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Tests;

/// <summary>A tool's output on its way to a terminal.</summary>
[TestClass]
public sealed class ToolTextTests
{
    [TestMethod]
    [DataRow("\u001b[31mfailed\u001b[0m", "failed")]
    [DataRow("a\u001b]0;pwned\u0007b", "ab")]
    [DataRow("a\u001b]8;;https://x\u001b\\link\u001b]8;;\u001b\\b", "alinkb")]
    [DataRow("a\u001bcb", "ab")]
    public void Escape_sequences_are_removed(string raw, string shown) => ToolText.Printable(raw).Should().Be(shown);

    [TestMethod]
    [DataRow("bell\u0007", "bell?")]
    [DataRow("nul\0x", "nul?x")]
    [DataRow("c1\u009b2J", "c1?2J")]
    [DataRow("evil‮txt.exe", "evil?txt.exe")]
    [DataRow("zero\u200Bwidth", "zero?width")]
    public void Other_control_and_format_characters_become_question_marks(string raw, string shown) =>
        ToolText.Printable(raw).Should().Be(shown);

    [TestMethod]
    public void Line_breaks_stay_tabs_are_spaces_and_carriage_returns_go()
    {
        ToolText.Printable("one\r\ntwo\tthree\rfour").Should().Be("one\ntwo threefour");
    }

    /// <summary>A line or paragraph separator ends a line as \n does, so no pattern reaches past one.</summary>
    [TestMethod]
    public void Unicode_line_separators_are_line_breaks()
    {
        ToolText.Printable("one\u2028two\u2029three").Should().Be("one\ntwo\nthree");
        ToolText.IsPrintable("one\u2028two").Should().BeFalse();
        ToolText.Clean("Authorization: Bearer abc12345\u2028next line").Should().Be("Authorization: Bearer [redacted]\nnext line");
        ToolText.Clean("auth: Basic\u202912345678 files checked").Should().Be("auth: Basic\n12345678 files checked");
    }

    [TestMethod]
    [DataRow("fatal: could not read from https://jc:s3cret@github.com/x/y.git", "fatal: could not read from https://***@github.com/x/y.git")]
    [DataRow("using ghp_abcdefghijklmnopqrstuvwxyz0123456789", "using [redacted]")]
    [DataRow("github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuv rejected", "[redacted] rejected")]
    [DataRow("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.abc.def", "Authorization: Bearer [redacted]")]
    [DataRow("export API_KEY=sk-live-123456", "export API_KEY=[redacted]")]
    [DataRow("password: \"hunter2 two\" next", "password: [redacted] next")]
    [DataRow("?token=abc123&user=x", "?token=[redacted]&user=x")]
    [DataRow("GET https://api.example.com/v1?access_token=abc123&page=2", "GET https://api.example.com/v1?access_token=[redacted]&page=2")]
    [DataRow("https://b.blob.core.windows.net/c/f?sv=2024&sig=Zm9vYmFy%3D&se=1", "https://b.blob.core.windows.net/c/f?sv=2024&sig=[redacted]&se=1")]
    [DataRow("https://s3.amazonaws.com/b/k?X-Amz-Credential=AK%2F2026&X-Amz-Signature=deadbeef", "https://s3.amazonaws.com/b/k?X-Amz-Credential=[redacted]&X-Amz-Signature=[redacted]")]
    [DataRow("key ASIAABCDEFGHIJKLMNOP leaked", "key [redacted] leaked")]
    [DataRow("Authorization: Basic dXNlcjpw", "Authorization: Basic [redacted]")]
    [DataRow("sent Bearer abc12345", "sent Bearer [redacted]")]
    [DataRow("sent bearer abc12345", "sent bearer [redacted]")]
    [DataRow("header: Basic dXNlcjpwYXNzMQ==", "header: Basic [redacted]")]
    [DataRow("Authorization: Digest username=\"jc\", nonce=\"abc123\", response=\"6629fae49393a053\"", "Authorization: Digest [redacted]")]
    [DataRow("authorization: AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/2026/us-east-1/s3/aws4_request, SignedHeaders=host, Signature=fe5f80f77d5f", "authorization: AWS4-HMAC-SHA256 [redacted]")]
    [DataRow("Proxy-Authorization: dXNlcjpw", "Proxy-Authorization: [redacted]")]
    [DataRow("Authorization: [abc12345]", "Authorization: [redacted]")]
    [DataRow("Authorization: Bearer [abcdefghij]", "Authorization: Bearer [redacted]")]
    [DataRow("Authorization: token ghp_abcdefghijklmnopqrstuvwxyz0123456789", "Authorization: token [redacted]")]
    [DataRow("sent Bearer\u00A0abc12345", "sent Bearer [redacted]")]
    [DataRow("Authorization:\u00A0Bearer\u00A0dXNlcjpw", "Authorization:\u00A0Bearer\u00A0[redacted]")]
    public void Credentials_are_hidden(string raw, string shown) => ToolText.Clean(raw).Should().Be(shown);

    [TestMethod]
    [DataRow("Error: No such keg: /opt/homebrew/Cellar/git")]
    [DataRow("chezmoi: ~/.zshrc: permission denied")]
    [DataRow("The check exited 1: not set")]
    [DataRow("winget configure test gave no verdicts: no output")]
    [DataRow("remote: Basic authentication failed")]
    [DataRow("Bearer token expired, sign in again")]
    [DataRow("WWW-Authenticate: Bearer authentication required")]
    [DataRow("Authorization: denied")]
    [DataRow("invalid token supplied by the server")]
    [DataRow("auth: Basic\n12345678 files checked")]
    public void Ordinary_messages_are_left_alone(string message) => ToolText.Clean(message).Should().Be(message);

    [TestMethod]
    public void A_line_is_the_first_with_anything_on_it_and_no_longer_than_the_limit()
    {
        ToolText.Line("\n  \nfirst\nsecond").Should().Be("first");

        var shown = ToolText.Line(new string('x', 500));

        shown.Should().HaveLength(ToolText.MaxLine).And.EndWith("…");
        ToolText.Line(new string('y', ToolText.MaxLine)).Should().Be(new string('y', ToolText.MaxLine), "exactly the limit isn't cut");
    }

    /// <summary>A character Printable would mark, inside a token, would split it past every pattern.</summary>
    [TestMethod]
    [DataRow("using ghp_abcdefghij\u200Bklmnopqrstuvwxyz0123456789", "using [redacted]")]
    [DataRow("https://jc:s3c\u0007ret@github.com/x", "https://***@github.com/x")]
    [DataRow("pass\u200Bword=hunter2", "password=[redacted]")]
    [DataRow("x\u200Bghp_abcdefghijklmnopqrstuvwxyz0123456789", "x[redacted]")]
    [DataRow("my\u0007password=hunter2", "mypassword=[redacted]")]
    [DataRow("x\u200BAuthorization: Bearer abc12345", "xAuthorization: Bearer [redacted]")]
    public void A_hidden_character_inside_a_credential_doesnt_save_it(string raw, string shown) => ToolText.Clean(raw).Should().Be(shown);

    /// <summary>`hermitcrab fix` prints these as they come; the TUI shows them too.</summary>
    [TestMethod]
    public void A_fix_outcome_cleans_chezmoi_output_however_it_is_built()
    {
        var outcome = new HermitCrab.Engine.Fix.FixOutcome(false, "chezmoi: \u001b[31mfailed\u001b[0m", "Pushing to https://jc:pw@github.com/x\n\u001b]0;pwned\u0007done");
        var changed = outcome with { Output = "token=abc123" };

        outcome.Summary.Should().Be("chezmoi: failed");
        outcome.Output.Should().Be("Pushing to https://***@github.com/x\ndone");
        changed.Output.Should().Be("token=[redacted]");
    }

    [TestMethod]
    public void A_cut_never_splits_a_surrogate_pair()
    {
        var text = new string('x', ToolText.MaxLine - 2) + "😀😀😀";

        var shown = ToolText.Line(text);

        shown.Should().EndWith("…").And.HaveLength(ToolText.MaxLine - 1);
        char.IsHighSurrogate(shown[^2]).Should().BeFalse("a lone half is invalid UTF-16");
        System.Text.Json.JsonSerializer.Serialize(shown).Should().NotContain("\\uFFFD");
    }

    [TestMethod]
    public void A_whole_backends_output_is_kept_once_and_cut_to_a_size_worth_reading()
    {
        var results = HermitCrab.Engine.Backends.BackendResults.AllFailed([Git, Git], "failed", new string('e', 100_000));

        results[0].Detail!.Length.Should().BeLessThanOrEqualTo(ToolText.MaxDetail);
        results[0].Detail.Should().EndWith("(cut)");
        results[1].Detail.Should().BeSameAs(results[0].Detail, "one copy, shared, rather than one per item");
    }

    [TestMethod]
    public void A_line_is_cleaned_before_it_is_cut_so_an_escape_cant_push_text_out()
    {
        ToolText.Line("\u001b[2J\u001b[Hfatal: https://u:p@host/r").Should().Be("fatal: https://***@host/r");
    }

    private static readonly CatalogItem Git = new(new SpecItem("git", ItemKind.Package), null);

    [TestMethod]
    public void A_result_cleans_its_summary_however_it_is_built()
    {
        var made = new ItemResult(Git, ItemState.CheckFailed, "\u001b[31mtoken=abcdef\u001b[0m");
        var changed = made with { Summary = "https://a:b@h/\u0007" };

        made.Summary.Should().Be("token=[redacted]");
        changed.Summary.Should().Be("https://***@h/", "a message takes control characters out rather than marking them");
    }

    [TestMethod]
    public void A_results_detail_is_made_printable_but_keeps_the_users_own_text()
    {
        var result = new ItemResult(Git, ItemState.Drifted, "x") { Detail = "-password=old\n+password=new\u001b[0m" };

        result.Detail.Should().Be("-password=old\n+password=new", "a diff of the user's file has to read as the file does");
    }

    [TestMethod]
    public void A_whole_backend_failure_hides_credentials_in_the_tools_output_too()
    {
        var results = HermitCrab.Engine.Backends.BackendResults.AllFailed([Git], "failed", "remote: https://jc:pw@github.com\n\u001b[1mfatal\u001b[0m");

        results.Single().Detail.Should().Be("remote: https://***@github.com\nfatal");
    }
}
