using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Fleet;

[TestClass]
public sealed class FleetFileTests
{
    private static ItemResult Result(string id, ItemState state) =>
        new(new CatalogItem(new SpecItem(id, ItemKind.Manual), null), state, "");

    [TestMethod]
    public void Hostnames_become_stable_file_names()
    {
        FleetFile.NormalizeHost("Sams-MacBook-Pro").Should().Be("sams-macbook-pro");
        FleetFile.NormalizeHost("DESKTOP-ABC123").Should().Be("desktop-abc123");
        FleetFile.NormalizeHost("Sam's Mac mini").Should().Be("sam-s-mac-mini");
        FleetFile.NormalizeHost("  ").Should().Be("unknown-host");
    }

    [TestMethod]
    public void The_path_uses_the_targets_own_separator()
    {
        var mac = new FakeTransport().Target with { Hostname = "Sams-MacBook-Pro" };
        var windows = mac with { Os = TargetOs.Windows, Hostname = "DESKTOP-ABC123" };

        FleetFile.PathFor("/Users/sam/.local/share/chezmoi/", mac).Should().Be("/Users/sam/.local/share/chezmoi/fleet/sams-macbook-pro.yaml");
        FleetFile.PathFor(@"C:\Users\sam\.local\share\chezmoi", windows).Should().Be(@"C:\Users\sam\.local\share\chezmoi\fleet\desktop-abc123.yaml");
    }

    [TestMethod]
    public void Writes_sorted_lf_only_yaml_that_reads_back_the_same()
    {
        var state = new FleetState("test-mac")
            .Tick("zz-last", new DateOnly(2026, 10, 2))
            .Tick("1password-signin", new DateOnly(2026, 10, 1))
            .WithResults([Result("ghostty", ItemState.Missing), Result("caps-to-escape", ItemState.CantCheckHere)],
                new DateTimeOffset(2026, 10, 22, 9, 30, 15, TimeSpan.FromHours(-4)));

        var yaml = FleetFile.Serialize(state);

        yaml.Should().Be("""
            # Where this machine stands against hermitcrab.yaml. Written by HermitCrab.
            # Tick a manual step by giving it a date under `manual`.
            host: test-mac
            manual:
              1password-signin: 2026-10-01
              zz-last: 2026-10-02
            checked: 2026-10-22T13:30:15Z
            results:
              caps-to-escape: cant-check-here
              ghostty: missing

            """.Replace("\r\n", "\n"));

        var back = FleetFile.Parse(yaml, "test-mac");
        back.Diagnostics.Should().BeEmpty();
        back.State!.SameAs(state).Should().BeTrue();
        back.State.CheckedAt.Should().Be(state.CheckedAt);
        back.State.Manual["1password-signin"].On.Should().Be(new DateOnly(2026, 10, 1));
    }

    [TestMethod]
    public void An_empty_state_writes_only_the_host()
    {
        FleetFile.Serialize(new FleetState("box")).Should().EndWith("host: box\n");
    }

    [TestMethod]
    public void Hand_edits_are_read_leniently_with_warnings()
    {
        var result = FleetFile.Parse("""
            host: test-mac
            manual:
              1password-signin: done
              screenshots-folder: someday
            results:
              ghostty: broken
            colour: blue
            """, "test-mac");

        result.State!.IsTicked("1password-signin").Should().BeTrue();
        result.State.Manual["1password-signin"].On.Should().BeNull();
        result.State.IsTicked("screenshots-folder").Should().BeFalse();
        result.State.Results.Should().BeEmpty();
        result.Diagnostics.Select(d => d.ToString()).Should().Equal(
            "4:23: warning: Manual step `screenshots-folder` is `someday`; tick it with a date (2026-10-22) or `done`.",
            "6:12: warning: Result for `ghostty` is `broken`, which isn't a state; ignoring it.",
            "7:1: warning: Unknown key `colour` in the fleet file; it will be dropped the next time HermitCrab writes it.");
    }

    [TestMethod]
    public void A_corrupt_file_has_no_state_so_nobody_saves_over_its_ticks()
    {
        var result = FleetFile.Parse("manual:\n  a: 2026-10-01\n bad: [\n", "test-mac");

        result.State.Should().BeNull();
        result.Diagnostics.Should().ContainSingle().Which.Severity.Should().Be(DiagnosticSeverity.Error);
    }

    [TestMethod]
    public async Task Loads_an_absent_file_as_empty_and_saves_beside_the_spec()
    {
        var transport = new FakeTransport();
        transport.Target = transport.Target with { Hostname = "Test-Mac" };

        var loaded = await FleetFile.LoadAsync(transport, "/repo");
        loaded.State!.Host.Should().Be("test-mac");
        loaded.State.Manual.Should().BeEmpty();

        await FleetFile.SaveAsync(transport, "/repo", loaded.State.Tick("a", new DateOnly(2026, 10, 22)));

        transport.Files.Should().ContainKey("/repo/fleet/test-mac.yaml");
        (await FleetFile.LoadAsync(transport, "/repo")).State!.IsTicked("a").Should().BeTrue();
    }

    [TestMethod]
    public void What_was_left_out_here_is_written_by_kind_sorted_and_reads_back_the_same()
    {
        var state = new FleetState("test-mac").LeaveOut("formula:wget").LeaveOut("cask:zoom").LeaveOut("cask:firefox").LeaveOut("mise:node");

        var yaml = FleetFile.Serialize(state);

        yaml.Should().EndWith("""
            host: test-mac
            left-out:
              cask:
              - firefox
              - zoom
              formula:
              - wget
              mise:
              - node

            """.Replace("\r\n", "\n"));
        var back = FleetFile.Parse(yaml, "test-mac");
        back.Diagnostics.Should().BeEmpty();
        back.State!.LeftOut.Should().BeEquivalentTo(["cask:firefox", "cask:zoom", "formula:wget", "mise:node"]);
        back.State.SameAs(state).Should().BeTrue();
        back.State.SameAs(state.BringBack("cask:zoom")).Should().BeFalse();
        FleetFile.Serialize(state.BringBack("cask:zoom").BringBack("cask:firefox").BringBack("formula:wget").BringBack("mise:node"))
            .Should().EndWith("host: test-mac\n", "nothing left out writes no key");
    }

    /// <summary>An older HermitCrab doesn't know <c>left-out</c>: any key it doesn't know, a mapping of lists included, is a
    /// warning there, and the rest of the file loads.</summary>
    [TestMethod]
    public void A_key_this_version_doesnt_know_shaped_like_left_out_is_a_warning_and_the_rest_loads()
    {
        var result = FleetFile.Parse("""
            host: test-mac
            manual:
              signin: 2026-10-01
            left-later:
              cask:
              - firefox
            """, "test-mac");

        result.State!.IsTicked("signin").Should().BeTrue();
        result.Diagnostics.Should().ContainSingle().Which.Severity.Should().Be(DiagnosticSeverity.Warning);
    }

    [TestMethod]
    public void A_left_out_list_in_another_shape_is_a_warning()
    {
        var result = FleetFile.Parse("host: test-mac\nleft-out:\n  cask: firefox\n  formula:\n  - wget\n", "test-mac");

        result.State!.LeftOut.Should().BeEquivalentTo(["formula:wget"]);
        result.Diagnostics.Select(d => d.Message).Should().Equal("`left-out` lists each kind with its names; ignoring what isn't.");
        FleetFile.Parse("host: test-mac\nleft-out:\n", "test-mac").Diagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public void SameAs_ignores_only_the_timestamp()
    {
        var a = new FleetState("box").WithResults([Result("x", ItemState.Ok)], DateTimeOffset.UnixEpoch);
        var b = a.WithResults([Result("x", ItemState.Ok)], DateTimeOffset.UtcNow);
        var c = a.WithResults([Result("x", ItemState.Drifted)], DateTimeOffset.UtcNow);

        a.SameAs(b).Should().BeTrue();
        a.SameAs(c).Should().BeFalse();
        a.SameAs(a.Tick("m", new DateOnly(2026, 1, 1))).Should().BeFalse();
    }
}
