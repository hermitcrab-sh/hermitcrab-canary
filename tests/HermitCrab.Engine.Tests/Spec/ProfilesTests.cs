using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Spec;

/// <summary>Where a repo's profiles and a machine's profile come from: the config template's question, and chezmoi's data.</summary>
[TestClass]
public sealed class ProfilesTests
{
    [TestMethod]
    public void HermitCrabs_own_template_is_read_back_as_the_question_it_asks()
    {
        var prompt = Profiles.ParsePrompt(Profiles.Template(["standard", "minimal-dev"]), ".chezmoi.toml.tmpl");

        prompt.Should().Be(new ProfilePrompt(".chezmoi.toml.tmpl", "Which profile is this machine", prompt!.Choices));
        prompt.Choices.Should().Equal("standard", "minimal-dev");
    }

    /// <summary>A hand-written template often keeps the list in a variable.</summary>
    [TestMethod]
    public void The_choices_may_be_a_variable_set_to_a_list()
    {
        const string template = """
            {{- $profiles := list "work" "home" -}}
            {{- $profile := promptChoiceOnce . "profile" "Is this the \"work\" or home Mac" $profiles -}}
            [data]
              profile = {{ $profile | quote }}
            """;

        var prompt = Profiles.ParsePrompt(template, ".chezmoi.toml.tmpl")!;

        prompt.Prompt.Should().Be("Is this the \"work\" or home Mac");
        prompt.Choices.Should().Equal("work", "home");
    }

    [TestMethod]
    public void A_template_that_asks_no_profile_question_has_no_profiles()
    {
        Profiles.ParsePrompt("""{{ $email := promptStringOnce . "email" "Email" }}""", ".chezmoi.toml.tmpl").Should().BeNull();
        Profiles.ParsePrompt("""{{ promptChoiceOnce . "shell" "Which shell" (list "zsh" "fish") }}""", ".chezmoi.toml.tmpl").Should().BeNull();
    }

    [TestMethod]
    public async Task The_question_is_found_in_whichever_config_template_the_repo_has()
    {
        var transport = new FakeTransport().WithFile("/repo/.chezmoi.yaml.tmpl", """
            {{ $p := promptChoiceOnce . "profile" "Profile" (list "a" "b") }}
            data:
              profile: {{ $p }}
            """);

        var prompt = await Profiles.ReadPromptAsync(transport, transport.Target, "/repo");

        prompt!.Template.Should().Be(".chezmoi.yaml.tmpl");
        prompt.Choices.Should().Equal("a", "b");
        (await Profiles.ReadPromptAsync(new FakeTransport(), transport.Target, "/repo")).Should().BeNull();
    }

    [TestMethod]
    public async Task The_machines_profile_is_what_chezmoi_data_says()
    {
        var transport = new FakeTransport().Expect(c => c.Arguments.Contains("data"), Results.Ok("""{"chezmoi":{"os":"darwin"},"profile":"minimal-dev"}"""));

        var machine = await Profiles.ReadMachineProfileAsync(transport, transport.Target, "/repo");

        machine.Should().Be(new MachineProfile("minimal-dev"));
        transport.Calls.Single().Arguments.Should().Equal("--source", "/repo", "--no-tty", "data", "--format=json");
    }

    [TestMethod]
    public void No_profile_in_the_data_is_no_profile_and_broken_output_says_so()
    {
        Profiles.ParseData("""{"chezmoi":{}}""").Should().Be(new MachineProfile(null));
        Profiles.ParseData("""{"profile":""}""").Should().Be(new MachineProfile(null));
        Profiles.ParseData("not json").Problem.Should().Be("chezmoi data didn't print JSON.");
    }

    [TestMethod]
    public void A_profile_names_files_so_only_plain_names_go()
    {
        Profiles.IsValidName("minimal-dev").Should().BeTrue();
        Profiles.IsValidName("work_2.0").Should().BeTrue();
        Profiles.IsValidName("../etc").Should().BeFalse();
        Profiles.IsValidName(".hidden").Should().BeFalse();
        Profiles.IsValidName("two words").Should().BeFalse();
        Profiles.IsValidName("").Should().BeFalse();
    }

    /// <summary>cubic on #13: the question is keyed by its decoded text, so Go's escapes are decoded as Go does.</summary>
    [TestMethod]
    public void Go_escapes_in_the_question_and_choices_are_decoded()
    {
        var prompt = Profiles.ParsePrompt("""{{ promptChoiceOnce . "profile" "Pick\u0020one\tnow \x41\101 \\ \"x\"" (list "min\u002ddev" "std") }}""", ".chezmoi.toml.tmpl")!;

        prompt.Prompt.Should().Be("Pick one\tnow AA \\ \"x\"");
        prompt.Choices.Should().Equal("min-dev", "std");
    }

    /// <summary>Baz on #13: a profile from chezmoi's config is shown with control and format characters replaced.</summary>
    [TestMethod]
    public void A_profile_is_shown_without_control_or_format_characters()
    {
        Profiles.Printable("work\u001b[2J\u202eevil\u200b").Should().Be("work?[2J?evil?");
        Profiles.Printable("minimal-dev").Should().Be("minimal-dev");
    }

    [TestMethod]
    public void Chezmoi_data_also_says_where_its_config_file_is()
    {
        Profiles.ParseData("""{"chezmoi":{"configFile":"/h/.config/chezmoi/chezmoi.toml"},"profile":"std"}""")
            .Should().Be(new MachineProfile("std", null, "/h/.config/chezmoi/chezmoi.toml"));
    }

    // ── Adding a profile ─────────────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public void Adding_a_profile_appends_it_to_the_inline_list_and_changes_nothing_else()
    {
        var template = Profiles.Template(["standard", "minimal-dev"]).Replace("\n", "\r\n");

        var edit = Profiles.AddChoice(template, ".chezmoi.toml.tmpl", "work");

        edit.Problem.Should().BeNull();
        edit.Text.Should().Be(template.Replace("(list \"standard\" \"minimal-dev\")", "(list \"standard\" \"minimal-dev\" \"work\")"),
            "only the new choice goes in; the line endings and the rest stay byte for byte");
        Profiles.ParsePrompt(edit.Text!, ".chezmoi.toml.tmpl")!.Choices.Should().Equal("standard", "minimal-dev", "work");
    }

    [TestMethod]
    public void Adding_a_profile_to_a_list_in_a_variable_edits_that_list()
    {
        const string template = """
            {{- $profiles := list "work"   "home"
            -}}
            {{- $profile := promptChoiceOnce . "profile" "Work or home" $profiles -}}
            """;

        var edit = Profiles.AddChoice(template, ".chezmoi.toml.tmpl", "kiosk");

        edit.Text.Should().Be(template.Replace("\"home\"", "\"home\" \"kiosk\""));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("-work")]
    [DataRow("my work")]
    [DataRow("work\"")]
    [DataRow("../work")]
    [DataRow("a,b")]
    public void A_name_that_cant_name_a_file_is_refused(string name)
    {
        var edit = Profiles.AddChoice(Profiles.Template(["standard"]), ".chezmoi.toml.tmpl", name);

        edit.Text.Should().BeNull();
        edit.Problem.Should().Contain("can't be a profile");
    }

    [TestMethod]
    public void A_profile_the_list_has_already_is_refused_in_any_case()
    {
        var template = Profiles.Template(["standard", "work"]);

        Profiles.AddChoice(template, ".chezmoi.toml.tmpl", "work").Should().Be(new ProfileTemplateEdit(null, "work is one of the repo's profiles already."));
        Profiles.AddChoice(template, ".chezmoi.toml.tmpl", "Work").Problem.Should().Contain("would be the same file");
    }

    [TestMethod]
    public void A_template_without_the_question_is_refused_as_there_is_no_list()
    {
        var edit = Profiles.AddChoice("""{{ $email := promptStringOnce . "email" "Email" }}""", ".chezmoi.toml.tmpl", "work");

        edit.Should().Be(new ProfileTemplateEdit(null, ".chezmoi.toml.tmpl doesn't ask which profile a machine is, so there's no list to add work to."));
    }

    /// <summary>A question HermitCrab can't read (its list built some other way) or one it can't tell apart (asked twice,
    /// a variable set twice) is left for the person to edit.</summary>
    [TestMethod]
    [DataRow("""{{ $p := promptChoiceOnce . "profile" "Which" (concat (list "a") (list "b")) }}""", "can't read the profile question")]
    [DataRow("""{{ if eq .chezmoi.os "darwin" }}{{ $p := promptChoiceOnce . "profile" "Which" (list "a") }}{{ else }}{{ $p := promptChoiceOnce . "profile" "Which" (list "b") }}{{ end }}""", "more than once")]
    [DataRow("""{{ $l := list "a" }}{{ if .x }}{{ $l = list "b" }}{{ end }}{{ $p := promptChoiceOnce . "profile" "Which" $l }}""", "can't tell which list")]
    [DataRow("""{{ $p := promptChoiceOnce . "profile" "Which" $missing }}""", "can't tell which list")]
    public void A_question_that_cant_be_edited_safely_is_refused(string template, string why)
    {
        var edit = Profiles.AddChoice(template, ".chezmoi.toml.tmpl", "work");

        edit.Text.Should().BeNull();
        edit.Problem.Should().Contain(why);
    }

    [TestMethod]
    public void Switching_names_the_profile_only_items_that_stop_and_start_being_checked()
    {
        CatalogItem Item(string id, params string[] profiles) => new(new SpecItem(id, ItemKind.Package) { Profiles = profiles }, null);
        CatalogItem[] items =
        [
            Item("git"),
            Item("slack", "standard"),
            Item("docker", "minimal-dev"),
            Item("both", "standard", "minimal-dev"),
            new(new SpecItem("winget-only", ItemKind.Package) { Profiles = ["minimal-dev"], Os = [TargetOs.Windows] }, null),
        ];

        var (stops, starts) = Profiles.Switching(items, TargetOs.MacOS, "standard", "minimal-dev");

        stops.Should().Equal("slack");
        starts.Should().Equal("docker");
        Profiles.Switching(items, TargetOs.MacOS, null, "standard").Starts.Should().Equal("slack", "both");
    }

    // ── The template's other questions, for chezmoi init --prompt ───────────────────────────────────────

    private const string WithOthers = """
        {{- $email := promptStringOnce . "git.email" "Email address" -}}
        {{- $work := promptBoolOnce . "work" "Is this a work machine" -}}
        {{- $cores := promptIntOnce . "cores" "How many cores" -}}
        {{- $profile := promptChoiceOnce . "profile" "Which profile is this machine" (list "standard" "minimal-dev") -}}
        """;

    [TestMethod]
    public void The_other_questions_are_every_once_question_but_the_profiles()
    {
        Profiles.OtherQuestions(WithOthers).Should().Equal(
            new OnceQuestion("String", "git.email", "Email address"),
            new OnceQuestion("Bool", "work", "Is this a work machine"),
            new OnceQuestion("Int", "cores", "How many cores"));
        Profiles.OtherQuestions(Profiles.Template(["standard"])).Should().BeEmpty();
    }

    [TestMethod]
    public void The_other_questions_are_answered_with_this_machines_values_keyed_by_their_text()
    {
        var (arguments, problem) = Profiles.AnswersFor(Profiles.OtherQuestions(WithOthers),
            """{"git":{"email":"me@example.com"},"work":true,"cores":8,"profile":"standard"}""");

        problem.Should().BeNull();
        arguments.Should().Equal("--promptString", "Email address=me@example.com", "--promptBool", "Is this a work machine=true", "--promptInt", "How many cores=8");
    }

    /// <summary>Each is refused rather than guessed: chezmoi would ask it with no terminal, or read a comma as the next answer.</summary>
    [TestMethod]
    [DataRow("""{"work":true,"cores":8}""", "git.email")]
    [DataRow("""{"git":{"email":"a,b@example.com"},"work":true,"cores":8}""", "git.email")]
    [DataRow("""{"git":{"email":"me@example.com"},"work":"yes","cores":8}""", "work")]
    public void An_other_question_that_cant_be_answered_is_refused(string data, string key)
    {
        var (arguments, problem) = Profiles.AnswersFor(Profiles.OtherQuestions(WithOthers), data);

        arguments.Should().BeEmpty();
        problem.Should().Contain($"this machine's {key}").And.Contain("chezmoi init --prompt in a terminal");
    }

    [TestMethod]
    public void A_multiple_choice_or_a_question_with_a_comma_is_refused()
    {
        Profiles.AnswersFor([new OnceQuestion("Multichoice", "langs", "Languages")], """{"langs":"go"}""").Problem.Should().NotBeNull();
        Profiles.AnswersFor([new OnceQuestion("String", "name", "Name, please")], """{"name":"me"}""").Problem.Should().NotBeNull();
    }
}
