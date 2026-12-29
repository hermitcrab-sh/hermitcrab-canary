using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Transport;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;

namespace HermitCrab.Engine.Tests;

/// <summary>Turning profiles on from Settings: worked out first with nothing changed, then the config backed up, the
/// template written, and chezmoi's question answered for this machine; put back as it was when chezmoi fails.</summary>
[TestClass]
public sealed class EnableProfilesTests
{
    private const string Config = "/Users/tester/.config/chezmoi/chezmoi.toml";
    private const string Template = "/repo/.chezmoi.toml.tmpl";
    private const string Entry = "profile = {{ $profile | quote }}";
    private static readonly string Question = Profiles.QuestionLine("standard");

    private static RepoActions Build(FakeTransport transport) =>
        new(new Workspace(new CheckContext(transport, transport.Target, "/repo", new FleetState("t")), Array.Empty<CatalogItem>(), []));

    private static async Task<(EnableProfilesPlan Plan, SetupResult Result)> Enable(FakeTransport transport, string profile = "standard")
    {
        var actions = Build(transport);
        var plan = await actions.PlanEnableProfilesAsync(profile);
        return (plan, await actions.EnableProfilesAsync(plan));
    }

    private static IEnumerable<CommandRequest> Inits(FakeTransport transport) => transport.Calls.Where(c => c.Arguments.Contains("init"));

    [TestMethod]
    public async Task A_template_without_the_question_gets_it_and_this_machine_answers_it()
    {
        const string template = "[data]\n    email = \"me@example.com\"\n";
        var transport = new FakeTransport().WithFile(Template, template).WithFile(Config, "generated\n").WithChezmoiProfiles();

        var (plan, result) = await Enable(transport);

        plan.Changes.Should().Equal("+ " + Question.TrimEnd('\n'), "+     " + Entry);
        plan.Command.Should().Be("chezmoi init --promptChoice \"Which profile is this machine=standard\"");
        result.Summary.Should().Be($"Profiles are on: this machine is the standard profile, and .chezmoi.toml.tmpl asks each machine which it is. Save the repo to keep it. Your chezmoi config as it was is backed up at {Config}.before-hermitcrab.");
        transport.Files[Template].Should().Be(Question + "[data]\n    " + Entry + "\n    email = \"me@example.com\"\n");
        transport.Files[$"{Config}.before-hermitcrab"].Should().Be("generated\n");
        Inits(transport).Single().Arguments.Should().Equal("--source", "/repo", "--no-tty", "init", "--promptChoice", "Which profile is this machine=standard");
        transport.Calls.Should().NotContain(c => c.Executable == "git" || c.Arguments.Contains("apply"), "nothing is committed or installed");
    }

    [TestMethod]
    public async Task Working_it_out_changes_nothing()
    {
        var transport = new FakeTransport().WithFile(Template, "[data]\n").WithFile(Config, "x\n").WithChezmoiProfiles();

        var plan = await Build(transport).PlanEnableProfilesAsync("standard");

        plan.Problem.Should().BeNull();
        transport.Files.Should().HaveCount(2);
        transport.Files[Template].Should().Be("[data]\n");
        Inits(transport).Should().BeEmpty();
    }

    /// <summary>No template: one is made from chezmoi's config, so the next init writes every setting back. The config is
    /// backed up before anything else touches it.</summary>
    [TestMethod]
    public async Task No_template_makes_one_from_a_toml_config_backed_up_first()
    {
        const string config = "[diff]\n    pager = \"delta\"\n\n[data]\n    email = \"me@example.com\"\n";
        var transport = new FakeTransport().WithFile(Config, config).WithChezmoiProfiles();

        var (plan, result) = await Enable(transport, " work ");

        plan.Before.Should().BeNull();
        plan.HasConfig.Should().BeTrue();
        plan.MachineValues.Should().Equal("email = \"me@example.com\"");
        plan.Changes.Should().Equal("+ " + Profiles.QuestionLine("work").TrimEnd('\n'), "+     " + Entry);
        result.Ok.Should().BeTrue(result.Problem);
        transport.Files[Template].Should().Be(Profiles.QuestionLine("work") + "[diff]\n    pager = \"delta\"\n\n[data]\n    " + Entry + "\n    email = \"me@example.com\"\n");
        transport.Files[$"{Config}.before-hermitcrab"].Should().Be(config);
        result.Summary.Should().Contain("this machine is the work profile").And.EndWith($"backed up at {Config}.before-hermitcrab.");
    }

    [TestMethod]
    public async Task An_earlier_backup_is_never_overwritten()
    {
        var transport = new FakeTransport().WithFile(Config, "[diff]\n").WithFile($"{Config}.before-hermitcrab", "older\n").WithChezmoiProfiles();

        var (_, result) = await Enable(transport);

        transport.Files[$"{Config}.before-hermitcrab"].Should().Be("older\n");
        transport.Files[$"{Config}.before-hermitcrab-2"].Should().Be("[diff]\n");
        result.Summary.Should().EndWith($"{Config}.before-hermitcrab-2.");
    }

    [TestMethod]
    public async Task No_template_and_no_config_writes_hermitcrabs_own_template_and_backs_up_nothing()
    {
        var transport = new FakeTransport().WithChezmoiProfiles();

        var (plan, result) = await Enable(transport);

        plan.HasConfig.Should().BeFalse();
        result.Summary.Should().NotContain("backed up");
        transport.Files.Keys.Should().Equal(Template);
        transport.Files[Template].Should().Be(Profiles.Template(["standard"]));
    }

    [TestMethod]
    public async Task A_json_config_is_refused_and_nothing_changes()
    {
        var transport = new FakeTransport().WithFile("/Users/tester/.config/chezmoi/chezmoi.json", "{}").WithChezmoiProfiles(configFile: "/Users/tester/.config/chezmoi/chezmoi.json");

        var (plan, result) = await Enable(transport);

        plan.Problem.Should().Be("chezmoi's config, /Users/tester/.config/chezmoi/chezmoi.json, isn't TOML or YAML, and HermitCrab only makes a template from those. Nothing changed; add the question by hand, as the docs show.");
        result.Problem.Should().Be(plan.Problem);
        transport.Files.Keys.Should().Equal("/Users/tester/.config/chezmoi/chezmoi.json");
        Inits(transport).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_config_with_a_secret_isnt_copied_into_the_repo()
    {
        var transport = new FakeTransport().WithFile(Config, "[data]\n    githubToken = \"ghp_x\"\n").WithChezmoiProfiles();

        var (plan, _) = await Enable(transport);

        plan.Problem.Should().Contain("looks like a secret (githubToken)");
        transport.Files.Keys.Should().Equal(Config);
    }

    [TestMethod]
    public async Task A_template_that_cant_be_edited_safely_is_refused_and_nothing_changes()
    {
        const string template = "{{ if .work }}\n[data]\n    work = true\n{{ end }}\n";
        var transport = new FakeTransport().WithFile(Template, template).WithFile(Config, "x\n").WithChezmoiProfiles();

        var (plan, result) = await Enable(transport);

        plan.Problem.Should().StartWith(".chezmoi.toml.tmpl sets its data inside a template condition or loop").And.EndWith("HermitCrab changed nothing; add the question by hand, as the docs show.");
        result.Ok.Should().BeFalse();
        transport.Files[Template].Should().Be(template);
        transport.Files.Keys.Should().NotContain(k => k.Contains("before-hermitcrab"));
        Inits(transport).Should().BeEmpty();
    }

    [TestMethod]
    public async Task A_repo_with_profiles_already_is_refused()
    {
        var transport = new FakeTransport().WithFile(Template, Profiles.Template(["standard"])).WithChezmoiProfiles();

        (await Build(transport).PlanEnableProfilesAsync("work")).Problem.Should().Be("The repo has profiles already: .chezmoi.toml.tmpl asks which a machine is. Nothing changed.");
    }

    [TestMethod]
    [DataRow("my work")]
    [DataRow("a,b")]
    [DataRow("")]
    public async Task A_bad_name_is_refused_before_chezmoi_is_asked(string name)
    {
        var transport = new FakeTransport().WithChezmoiProfiles();

        (await Build(transport).PlanEnableProfilesAsync(name)).Problem.Should().Contain("can't be a profile");
        transport.Calls.Should().BeEmpty();
    }

    /// <summary>The template's other questions are answered with this machine's values on the init, as switching does.</summary>
    [TestMethod]
    public async Task The_templates_other_questions_are_answered_with_this_machines_values()
    {
        const string template = "{{- $email := promptStringOnce . \"email\" \"Email address\" -}}\n[data]\n    email = {{ $email | quote }}\n";
        var transport = new FakeTransport().WithFile(Template, template);
        transport.Expect(c => c.Arguments.Contains("init"), Results.Ok())
            .Expect(c => c.Arguments.Contains("data"), c => Results.Ok(Inits(transport).Any()
                ? $"{{\"chezmoi\":{{\"configFile\":\"{Config}\"}},\"email\":\"me@example.com\",\"profile\":\"standard\"}}"
                : $"{{\"chezmoi\":{{\"configFile\":\"{Config}\"}},\"email\":\"me@example.com\"}}"));

        var (plan, result) = await Enable(transport);

        result.Ok.Should().BeTrue(result.Problem);
        plan.Command.Should().Be("chezmoi init --promptChoice \"Which profile is this machine=standard\" --promptString \"Email address=me@example.com\"");
        Inits(transport).Single().Arguments.Should().Equal("--source", "/repo", "--no-tty", "init",
            "--promptChoice", "Which profile is this machine=standard", "--promptString", "Email address=me@example.com");
    }

    [TestMethod]
    public async Task Another_question_that_cant_be_answered_is_refused_before_anything_changes()
    {
        const string template = "{{- $email := promptStringOnce . \"email\" \"Email address\" -}}\n[data]\n";
        var transport = new FakeTransport().WithFile(Template, template).WithChezmoiProfiles();

        var (plan, _) = await Enable(transport);

        plan.Problem.Should().StartWith("Turning profiles on has chezmoi init run the template, and HermitCrab can't answer \"Email address\"");
        transport.Files[Template].Should().Be(template);
        Inits(transport).Should().BeEmpty();
    }

    /// <summary>chezmoi fails: the template and the config go back as they were, and the backup stays.</summary>
    [TestMethod]
    public async Task When_chezmoi_fails_the_template_and_config_are_put_back()
    {
        var transport = new FakeTransport().WithFile(Config, "[diff]\n    pager = \"delta\"\n");
        transport.Expect(c => c.Arguments.Contains("init"), c =>
            {
                transport.WriteFileAsync(Config, "half-written\n").Wait();
                return Results.Fail("chezmoi: toml: expected newline");
            })
            .Expect(c => c.Arguments.Contains("data"), Results.Ok($"{{\"chezmoi\":{{\"configFile\":\"{Config}\"}}}}"));

        var (_, result) = await Enable(transport);

        result.Problem.Should().StartWith("chezmoi: toml: expected newline").And.Contain("HermitCrab put .chezmoi.toml.tmpl and chezmoi's config back as they were.");
        transport.Files.Should().NotContainKey(Template);
        transport.Files[Config].Should().Be("[diff]\n    pager = \"delta\"\n");
        transport.Files[$"{Config}.before-hermitcrab"].Should().Be("[diff]\n    pager = \"delta\"\n");
    }

    /// <summary>Riley: cancelled, or a transport that throws, puts things back as a failure does.</summary>
    [TestMethod]
    public async Task When_chezmoi_throws_the_template_and_config_are_put_back_and_it_still_throws()
    {
        var transport = new FakeTransport().WithFile(Config, "[diff]\n").WithFile(Template, "[data]\n");
        transport.Expect(c => c.Arguments.Contains("init"), _ => throw new OperationCanceledException())
            .Expect(c => c.Arguments.Contains("data"), Results.Ok($"{{\"chezmoi\":{{\"configFile\":\"{Config}\"}}}}"));
        var actions = Build(transport);
        var plan = await actions.PlanEnableProfilesAsync("standard");

        var enabling = () => actions.EnableProfilesAsync(plan);

        await enabling.Should().ThrowAsync<OperationCanceledException>();
        transport.Files[Template].Should().Be("[data]\n");
        transport.Files[Config].Should().Be("[diff]\n");
    }

    [TestMethod]
    public async Task When_chezmoi_fails_an_edited_template_gets_its_old_text_back()
    {
        var transport = new FakeTransport().WithFile(Template, "[data]\n")
            .Expect(c => c.Arguments.Contains("init"), Results.Fail("boom"))
            .Expect(c => c.Arguments.Contains("data"), Results.Ok($"{{\"chezmoi\":{{\"configFile\":\"{Config}\"}}}}"));

        await Enable(transport);

        transport.Files[Template].Should().Be("[data]\n");
        transport.Files.Should().NotContainKey(Config, "there was none, so the one init left is taken away");
    }

    [TestMethod]
    public async Task A_template_changed_since_the_question_is_left_alone()
    {
        var transport = new FakeTransport().WithFile(Template, "[data]\n").WithChezmoiProfiles();
        var actions = Build(transport);
        var plan = await actions.PlanEnableProfilesAsync("standard");
        await transport.WriteFileAsync(Template, "[data]\n    email = \"x\"\n");

        var result = await actions.EnableProfilesAsync(plan);

        result.Problem.Should().Be("The repo's chezmoi config template changed since HermitCrab asked, so it changed nothing. Try again.");
        transport.Files[Template].Should().Be("[data]\n    email = \"x\"\n");
        Inits(transport).Should().BeEmpty();
    }
}
