using HermitCrab.Engine.Spec;

namespace HermitCrab.Engine.Tests.Spec;

/// <summary>Turning profiles on: the question and <c>profile</c> under <c>[data]</c> added to a config template that
/// doesn't ask it, leaving the rest byte for byte, or a template made from this machine's chezmoi config; and every
/// template it can't edit safely refused, unchanged.</summary>
[TestClass]
public sealed class ProfilesEnableTests
{
    private const string Toml = ".chezmoi.toml.tmpl";
    private const string Yaml = ".chezmoi.yaml.tmpl";
    private const string Entry = "profile = {{ $profile | quote }}";
    private static readonly string Question = Profiles.QuestionLine("standard");

    [TestMethod]
    public void The_question_line_is_one_hermitcrab_reads_back_with_one_profile()
    {
        Question.Should().Be("{{- $profile := promptChoiceOnce . \"profile\" \"Which profile is this machine\" (list \"standard\") }}\n");
        Profiles.ParsePrompt(Question, Toml)!.Choices.Should().Equal("standard");
    }

    [TestMethod]
    public void A_toml_template_without_data_gets_a_data_table_at_the_end()
    {
        const string template = "[diff]\n    pager = \"less\"\n";

        var edit = Profiles.AddQuestion(template, Toml, "standard");

        edit.Problem.Should().BeNull();
        edit.Text.Should().Be(Question + template + "\n[data]\n    " + Entry + "\n");
    }

    [TestMethod]
    public void A_toml_template_with_no_newline_at_the_end_keeps_its_last_line_whole()
    {
        Profiles.AddQuestion("[diff]\npager = \"less\"", Toml, "standard").Text
            .Should().Be(Question + "[diff]\npager = \"less\"\n\n[data]\n    " + Entry + "\n");
    }

    [TestMethod]
    public void A_toml_template_with_data_gets_the_entry_first_in_it_at_its_indent()
    {
        const string head = "{{- $email := promptStringOnce . \"email\" \"Email address\" -}}\n[data] # mine\n";
        const string rest = "  email = {{ $email | quote }}\n\n[diff]\n  pager = \"less\"\n";

        var edit = Profiles.AddQuestion(head + rest, Toml, "standard");

        edit.Text.Should().Be(Question + head + "  " + Entry + "\n" + rest);
        Profiles.ParsePrompt(edit.Text!, Toml)!.Prompt.Should().Be(Profiles.DefaultPrompt);
        Profiles.OtherQuestions(edit.Text!).Should().ContainSingle(q => q.Key == "email");
    }

    [TestMethod]
    public void An_empty_data_table_gets_the_entry_indented_as_hermitcrabs_own()
    {
        Profiles.AddQuestion("[data]\n[git]\n", Toml, "standard").Text.Should().Be(Question + "[data]\n    " + Entry + "\n[git]\n");
    }

    [TestMethod]
    public void A_data_table_as_the_last_line_with_no_newline_still_gets_the_entry()
    {
        Profiles.AddQuestion("[data]", Toml, "standard").Text.Should().Be(Question + "[data]\n    " + Entry + "\n");
    }

    [TestMethod]
    public void Windows_line_endings_are_kept()
    {
        const string template = "[data]\r\n    email = \"a\"\r\n";

        Profiles.AddQuestion(template, Toml, "standard").Text.Should().Be(Question + "[data]\r\n    " + Entry + "\n    email = \"a\"\r\n");
    }

    [TestMethod]
    public void A_data_sub_table_alone_gets_its_parent_table_just_before_it()
    {
        const string template = "[diff]\npager = \"less\"\n\n[data.git]\nemail = \"a\"\n";

        Profiles.AddQuestion(template, Toml, "standard").Text
            .Should().Be(Question + "[diff]\npager = \"less\"\n\n[data]\n    " + Entry + "\n\n[data.git]\nemail = \"a\"\n");
    }

    /// <summary>A profile set by hand (the advice before profiles could be turned on) becomes the answer's.</summary>
    [TestMethod]
    public void A_plain_profile_already_in_data_is_replaced_by_the_answer()
    {
        Profiles.AddQuestion("[data]\n  profile = \"work\" # by hand\n  email = \"a\"\n", Toml, "work").Text
            .Should().Be(Profiles.QuestionLine("work") + "[data]\n  " + Entry + "\n  email = \"a\"\n");
    }

    [TestMethod]
    public void A_yaml_template_with_data_gets_the_entry_first_in_it()
    {
        const string template = "data:\n  email: \"a@example.com\"\n  {{- if .work }}\n  work: true\n  {{- end }}\ndiff:\n  pager: less\n";

        Profiles.AddQuestion(template, Yaml, "standard").Text
            .Should().Be(Question + "data:\n  profile: {{ $profile | quote }}\n  email: \"a@example.com\"\n  {{- if .work }}\n  work: true\n  {{- end }}\ndiff:\n  pager: less\n");
    }

    [TestMethod]
    public void A_yaml_template_without_data_gets_it_at_the_end()
    {
        Profiles.AddQuestion("diff:\n  pager: less\n", Yaml, "standard").Text
            .Should().Be(Question + "diff:\n  pager: less\ndata:\n    profile: {{ $profile | quote }}\n");
    }

    [TestMethod]
    [DataRow(Toml, "{{ if eq .chezmoi.os \"darwin\" }}\n[data]\n    mac = true\n{{ end }}\n", "inside a template condition")]
    [DataRow(Toml, "{{ range .machines }}\n[data]\n{{ end }}\n", "inside a template condition")]
    [DataRow(Toml, "data = { email = \"a\" }\n", "inline or as dotted keys")]
    [DataRow(Toml, "data.email = \"a\"\n", "inline or as dotted keys")]
    [DataRow(Toml, "[[data]]\nemail = \"a\"\n", "inline or as dotted keys")]
    [DataRow(Toml, "[data]\nemail = \"a\"\n[data]\nemail = \"b\"\n", "more than one [data] table")]
    [DataRow(Toml, "[data]\nprofile = {{ .chezmoi.hostname | quote }}\n", "sets profile in its data in a way HermitCrab can't replace safely")]
    [DataRow(Toml, "[data]\nprofile = \"a\"\nprofile = \"b\"\n", "can't replace safely")]
    [DataRow(Toml, "[x]\nnote = \"\"\"\n[data]\n\"\"\"\n", "inside a multi-line string")]
    [DataRow(Toml, "{{ $profile := \"work\" }}\n[data]\nprofile = {{ $profile | quote }}\n", "uses $profile already")]
    [DataRow(Toml, "{{- $p := promptChoiceOnce . \"profile\" \"Which\" (list \"a\") -}}\n", "asks which profile a machine is already")]
    [DataRow(".chezmoi.json.tmpl", "{ \"data\": {} }\n", "edits TOML and YAML config templates, not .chezmoi.json.tmpl")]
    [DataRow(Yaml, "data: { email: a }\n", "inline or with an anchor")]
    [DataRow(Yaml, "data: &d\n  email: a\n", "inline or with an anchor")]
    [DataRow(Yaml, "{ \"data\": {} }\n", "isn't a single block-style YAML document")]
    [DataRow(Yaml, "diff:\n  pager: less\n---\ndata:\n  a: b\n", "isn't a single block-style YAML document")]
    [DataRow(Yaml, "{{ if .work }}\ndata:\n  a: b\n{{ end }}\n", "inside a template condition")]
    [DataRow(Yaml, "data:\n  profile: {{ .x }}\n", "can't replace safely")]
    public void A_template_that_cant_be_edited_safely_is_refused(string name, string template, string why)
    {
        var edit = Profiles.AddQuestion(template, name, "standard");

        edit.Text.Should().BeNull();
        edit.Problem.Should().Contain(why);
    }

    /// <summary>A comment or an else in the template isn't a condition the data is inside.</summary>
    [TestMethod]
    public void Comments_and_closed_conditions_before_data_are_fine()
    {
        const string template = "{{/* if this were a condition */}}\n{{ if .x }}a = 1{{ else }}a = 2{{ end }}\n[data]\n";

        Profiles.AddQuestion(template, Toml, "standard").Problem.Should().BeNull();
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("my work")]
    [DataRow("-work")]
    [DataRow("a,b")]
    [DataRow("../x")]
    public void A_name_that_cant_be_a_profile_is_refused(string name)
    {
        Profiles.AddQuestion("[data]\n", Toml, name).Problem.Should().Contain("can't be a profile");
        Profiles.TemplateFromConfig("[data]\n", Toml, name).Problem.Should().Contain("can't be a profile");
        Profiles.TemplateFromConfig(null, Toml, name).Problem.Should().Contain("can't be a profile");
    }

    /// <summary>The config's text is kept, and what in it looks like a template action prints as itself: chezmoi's merge
    /// arguments are templates of their own.</summary>
    [TestMethod]
    public void A_template_from_a_toml_config_keeps_it_and_escapes_its_braces()
    {
        const string config = "sourceDir = \"/Users/tester/dotfiles\"\n\n[merge]\n    command = \"nvim\"\n    args = [\"-d\", \"{{ .Destination }}\"]\n";

        var edit = Profiles.TemplateFromConfig(config, Toml, "standard");

        edit.Text.Should().Be(Question + "sourceDir = \"/Users/tester/dotfiles\"\n\n[merge]\n    command = \"nvim\"\n    args = [\"-d\", \"{{ \"{{\" }} .Destination {{ \"}}\" }}\"]\n"
            + "\n[data]\n    " + Entry + "\n");
    }

    [TestMethod]
    public void A_template_from_a_yaml_config_adds_to_its_data()
    {
        Profiles.TemplateFromConfig("data:\n  email: a@example.com\n", Yaml, "work").Text
            .Should().Be(Profiles.QuestionLine("work") + "data:\n  profile: {{ $profile | quote }}\n  email: a@example.com\n");
    }

    [TestMethod]
    public void With_no_config_yet_the_template_is_hermitcrabs_own()
    {
        Profiles.TemplateFromConfig(null, Toml, "standard").Text.Should().Be(Profiles.Template(["standard"]));
    }

    [TestMethod]
    [DataRow("/Users/t/.config/chezmoi/chezmoi.toml", Toml)]
    [DataRow("/Users/t/.config/chezmoi/chezmoi.yaml", Yaml)]
    [DataRow("/Users/t/.config/chezmoi/chezmoi.yml", Yaml)]
    [DataRow("/Users/t/.config/chezmoi/chezmoi.json", null)]
    [DataRow("/Users/t/.config/chezmoi/chezmoi.jsonc", null)]
    public void The_template_is_named_for_the_configs_format(string config, string? template)
    {
        Profiles.TemplateNameFor(config).Should().Be(template);
    }

    [TestMethod]
    public void This_machines_values_in_the_config_are_found()
    {
        const string config = "sourceDir = \"/Users/tester/dotfiles\"\n[data]\n  email = \"me@example.com\"\n  host = \"Test-Mac\"\n  # mail = \"x@example.com\"\n  editor = \"nvim\"\n";

        Profiles.MachineValues(config, "test-mac", "/Users/tester")
            .Should().Equal("sourceDir = \"/Users/tester/dotfiles\"", "email = \"me@example.com\"", "host = \"Test-Mac\"");
        Profiles.MachineValues("editor = \"nvim\"\n", "test-mac", "/Users/tester").Should().BeEmpty();
    }

    [TestMethod]
    public void Keys_that_look_like_secrets_are_found()
    {
        const string config = "[data]\n  githubToken = \"ghp_x\"\n  email = \"a\"\n[bitwarden]\n  command = \"bw\"\n[x]\n  Password = \"p\"\n  # apiKey = \"old\"\n";

        Profiles.SecretKeys(config).Should().Equal("githubToken", "Password");
        Profiles.SecretKeys("[diff]\npager = \"less\"\n").Should().BeEmpty();
        Profiles.SecretKeys("[age]\n    passphrase = true\n    tokenCount = 3 # not a secret\n").Should().BeEmpty("chezmoi's own settings aren't secrets");
    }

    [TestMethod]
    public void The_changes_are_each_line_added_or_taken_out()
    {
        Profiles.LineChanges("[data]\n  profile = \"work\"\n  email = \"a\"\n", "Q\n[data]\n  profile = P\n  email = \"a\"\n")
            .Should().Equal("+ Q", "- " + "  profile = \"work\"", "+   profile = P");
        Profiles.LineChanges("", "a\nb\n").Should().Equal("+ a", "+ b");
    }
}
