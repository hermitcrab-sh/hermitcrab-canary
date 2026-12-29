using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests.Fixtures;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Catalog;

[TestClass]
public sealed class MiseConfigParserTests
{
    private static NativeEntry Tool(string config, string id) => MiseConfigParser.Parse(config).Entries.Single(e => e.Id == id);

    [TestMethod]
    public void Every_tools_form_mise_documents_becomes_one_entry_and_nothing_else_does()
    {
        var source = MiseConfigParser.Parse(Fixture.Read("mise/config.toml"));

        source.Kind.Should().Be(NativeSourceKind.MiseConfig);
        source.Entries.Select(e => e.Id).Should().Equal("node", "python", "go", "ripgrep", "npm:prettier", "usage", "cargo:eza");
        source.Entries.Select(e => e.Location!.Value.Line).Should().Equal(6, 7, 8, 9, 10, 11, 13);
    }

    [TestMethod]
    public void Each_entry_carries_the_versions_its_config_asks_for()
    {
        var config = Fixture.Read("mise/config.toml");

        Tool(config, "node").Requested.Should().Equal("22");
        Tool(config, "python").Requested.Should().Equal("3.14", "3.13");
        Tool(config, "go").Requested.Should().Equal(["1.25"], "a comment after the value isn't part of it");
        Tool(config, "ripgrep").Requested.Should().Equal("15");
        Tool(config, "cargo:eza").Requested.Should().Equal("0.23");
    }

    [TestMethod]
    public void A_tools_os_list_limits_it_to_those_oses()
    {
        var config = Fixture.Read("mise/config.toml");

        Tool(config, "ripgrep").Os.Should().Equal(TargetOs.Linux, TargetOs.MacOS);
        Tool(config, "cargo:eza").Os.Should().Equal(TargetOs.MacOS, TargetOs.Linux);
        Tool(config, "node").Os.Should().BeEmpty();
        Tool("[tools]\nx = { version = \"1\", os = [\"darwin/arm64\", \"win\"] }\n", "x").Os.Should().Equal(TargetOs.MacOS, TargetOs.Windows);
    }

    [TestMethod]
    public void A_prefix_ref_or_path_request_reads_as_mise_writes_it()
    {
        const string config = """
            [tools]
            go = { prefix = "1.21" }
            "aqua:cli/cli" = { ref = "main" }
            "lua" = { path = "/opt/lua" }
            """;

        Tool(config, "go").Requested.Should().Equal("prefix:1.21");
        Tool(config, "aqua:cli/cli").Requested.Should().Equal("ref:main");
        Tool(config, "lua").Requested.Should().Equal("path:/opt/lua");
    }

    [TestMethod]
    public void A_value_broken_over_lines_comments_and_dotted_keys_are_read_whole()
    {
        const string config = """
            [tools]
            python = [
              "3.14",  # the default
              "3.13",
            ]
            node.version = "22"
            'npm:pnpm' = 'latest'
            """;

        var tools = MiseConfigParser.ReadTools(config);

        tools.Select(t => t.Entry.Id).Should().Equal("python", "node", "npm:pnpm");
        tools[0].Entry.Requested.Should().Equal("3.14", "3.13");
        (tools[0].FirstLine, tools[0].EndLine).Should().Be((1, 5), "the array's lines all belong to it");
        tools[1].Entry.Requested.Should().Equal("22");
        tools[2].Entry.Requested.Should().Equal("latest");
    }

    [TestMethod]
    public void Only_the_tools_table_lists_tools()
    {
        const string config = """
            node = "1"
            [env]
            node = "2"
            [tools]
            go = "1.25"
            [[tasks.build]]
            rust = "3"
            [tools.alias]
            [tool_alias]
            zig = "4"
            """;

        MiseConfigParser.Parse(config).Entries.Select(e => e.Id).Should().Equal("go", "alias");
    }

    [TestMethod]
    public void In_a_templates_source_the_template_lines_are_not_tools()
    {
        const string source = """
            [tools]
            {{ if eq .profile "work" -}}
            terraform = "1.9"
            {{ end -}}
            node = "{{ .node }}"
            """;

        MiseConfigParser.Parse(source).Entries.Select(e => e.Id).Should().Equal("terraform", "node");
    }

    [TestMethod]
    public void A_tools_table_ends_before_the_blank_lines_and_comments_that_lead_into_the_next()
    {
        var config = "[tools.\"cargo:eza\"]\nversion = \"0.23\"\n\n# settings\n[settings]\n";

        var tool = MiseConfigParser.ReadTools(config).Single();

        (tool.FirstLine, tool.EndLine).Should().Be((0, 2));
        tool.Entry.Location.Should().Be(new SourceLocation(1, 1));
    }
}
