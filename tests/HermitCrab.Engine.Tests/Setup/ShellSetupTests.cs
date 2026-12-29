using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Tests.Setup;

/// <summary>The lines a shell needs for mise's, fnm's and Homebrew's installs, added to the profile's chezmoi source.</summary>
[TestClass]
public sealed class ShellSetupTests
{
    private const string Source = "/repo";
    private const string Zshrc = "/Users/tester/.zshrc";

    private static readonly CatalogItem MiseTool = new(new SpecItem("ripgrep", ItemKind.Package) { Backend = PackageBackend.Mise }, null);
    private static readonly CatalogItem FnmNode = new(new SpecItem("node", ItemKind.Toolchain) { Runtime = "node", Via = ToolchainInstaller.Fnm, Version = "24" }, null);
    private static readonly CatalogItem BrewApp = new(new SpecItem("ghostty", ItemKind.Package) { Backend = PackageBackend.Brew }, null);

    private static FakeTransport Mac(string? managedAs = $"{Source}/dot_zshrc", string shell = "/bin/zsh")
    {
        var transport = new FakeTransport()
            .Expect("/bin/sh", ["-c"], Results.Ok(shell))
            .Expect("/opt/homebrew/bin/brew", ["--prefix"], Results.Ok("/opt/homebrew\n"))
            .Expect(c => c.Arguments.Contains("source-path"), _ => managedAs is null ? Results.Fail("chezmoi: /Users/tester/.zshrc: not managed") : Results.Ok(managedAs + "\n"));
        return transport;
    }

    [TestMethod]
    public async Task A_managed_profile_gets_homebrews_then_mises_then_fnms_line_in_its_source()
    {
        var transport = Mac().WithFile($"{Source}/dot_zshrc", "export EDITOR=vim\n");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [BrewApp, MiseTool, FnmNode]);
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, Source, plan, manage: false);

        plan.State.Should().Be(ProfileState.Managed);
        plan.Lines.Select(l => l.Tool).Should().Equal("Homebrew", "mise", "fnm");
        result.Ok.Should().BeTrue();
        transport.Files[$"{Source}/dot_zshrc"].Should().Be(
            "export EDITOR=vim\n\n"
            + "# Homebrew, added by HermitCrab\n[ -x /opt/homebrew/bin/brew ] && eval \"$(/opt/homebrew/bin/brew shellenv)\"\n"
            + "# mise, added by HermitCrab\ncommand -v mise >/dev/null 2>&1 && eval \"$(mise activate zsh)\"\n"
            + "# fnm, added by HermitCrab\ncommand -v fnm >/dev/null 2>&1 && eval \"$(fnm env --use-on-cd --shell zsh)\"\n");
        transport.Files.Should().NotContainKey(Zshrc, "the profile is a dotfile: chezmoi writes it");
    }

    [TestMethod]
    public async Task A_line_the_profile_already_has_is_not_added_twice()
    {
        var transport = Mac().WithFile($"{Source}/dot_zshrc", "eval \"$(~/.local/bin/mise activate zsh)\"\n");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool, FnmNode]);

        plan.Lines.Select(l => l.Tool).Should().Equal("fnm");
    }

    [TestMethod]
    public async Task Nothing_that_needs_a_line_asks_nothing()
    {
        var transport = new FakeTransport().Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"));

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [new(new SpecItem("caps", ItemKind.Setting), null)]);

        plan.IsEmpty.Should().BeTrue();
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("source-path"));
    }

    [TestMethod]
    public async Task An_unmanaged_profile_is_left_alone_unless_the_user_agrees_and_the_lines_are_shown()
    {
        var transport = Mac(managedAs: null).WithFile(Zshrc, "export TOKEN=secret\n");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool]);
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, Source, plan, manage: false);

        plan.State.Should().Be(ProfileState.Unmanaged);
        result.Problem.Should().Contain("chezmoi doesn't manage ~/.zshrc").And.Contain("mise activate zsh");
        transport.Files.Keys.Should().Equal([Zshrc], "nothing was written");
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("add"));
    }

    [TestMethod]
    public async Task Agreeing_starts_managing_it_with_chezmoi_add_then_adds_the_line_to_the_new_source()
    {
        var added = false;
        var transport = new FakeTransport()
            .Expect("/bin/sh", ["-c"], Results.Ok("/bin/zsh"))
            .Expect(c => c.Arguments.Contains("add"), c => { added = true; return Results.Ok(); })
            .Expect(c => c.Arguments.Contains("source-path"), _ => added ? Results.Ok($"{Source}/private_dot_zshrc\n") : Results.Fail("not managed"))
            .WithFile(Zshrc, "export EDITOR=vim\n");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool]);
        transport.WithFile($"{Source}/private_dot_zshrc", "export EDITOR=vim\n");   // what chezmoi add copies
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, Source, plan, manage: true);

        result.Summary.Should().StartWith("chezmoi now manages ~/.zshrc");
        transport.Calls.Should().Contain(c => c.Arguments.SequenceEqual(new[] { "--source", Source, "--no-tty", "add", Zshrc }));
        transport.Files[$"{Source}/private_dot_zshrc"].Should().EndWith("eval \"$(mise activate zsh)\"\n");
    }

    [TestMethod]
    public async Task An_encrypted_profile_cant_take_a_line()
    {
        var transport = Mac(managedAs: $"{Source}/encrypted_dot_zshrc.age");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool]);
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, Source, plan, manage: true);

        plan.State.Should().Be(ProfileState.NotEditable);
        result.Problem.Should().Contain("by hand");
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Bash_gets_bashrc_and_bashs_lines()
    {
        var transport = Mac(managedAs: $"{Source}/dot_bashrc", shell: "/usr/bin/bash");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [FnmNode]);

        plan.Profile.Should().Be("~/.bashrc");
        plan.Text.Should().Contain("--shell bash");
    }

    [TestMethod]
    public async Task Fish_is_said_not_guessed()
    {
        var transport = Mac(shell: "/opt/homebrew/bin/fish");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool]);
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, Source, plan, manage: true);

        plan.State.Should().Be(ProfileState.UnknownShell);
        result.Problem.Should().StartWith("Your shell is fish");
        transport.Files.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Windows_gets_the_powershell_profiles_lines()
    {
        var transport = new FakeTransport
        {
            Target = new TargetInfo(TargetOs.Windows, "Windows 11", "x64", "winbox", "tester", @"C:\Users\tester", SessionKind.Desktop, "Fake."),
        }.Expect(c => c.Arguments.Contains("source-path"), Results.Fail("not managed"));

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, @"C:\repo", [MiseTool, FnmNode]);

        plan.Profile.Should().Be(@"~\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
        plan.State.Should().Be(ProfileState.Absent);
        plan.Lines.Select(l => l.Line).Should().Equal(
            "if (Get-Command mise -ErrorAction SilentlyContinue) { (&mise activate pwsh) | Out-String | Invoke-Expression }",
            "if (Get-Command fnm -ErrorAction SilentlyContinue) { fnm env --use-on-cd --shell powershell | Out-String | Invoke-Expression }");
    }

    // A Windows machine whose Documents Windows says is at `documents`, with `link` the junction its PowerShell folder is, if any.
    private static FakeTransport WindowsWithDocuments(string documents, string link = "", string? managedAs = null) => new FakeTransport
    {
        Target = new TargetInfo(TargetOs.Windows, "Windows 11", "x64", "winbox", "tester", @"C:\Users\tester", SessionKind.Desktop, "Fake."),
    }
        .Expect(c => c.Executable == "pwsh" && c.Arguments[^1].Contains("MyDocuments", StringComparison.Ordinal), Results.Ok($"{documents}\r\n{link}\r\n"))
        .Expect(c => c.Arguments.Contains("source-path"), _ => managedAs is null ? Results.Fail("not managed") : Results.Ok(managedAs + "\n"));

    [TestMethod]
    public async Task Documents_moved_inside_the_home_folder_puts_the_profile_there()
    {
        var transport = WindowsWithDocuments(@"C:\Users\tester\OneDrive\Documents");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, @"C:\repo", [MiseTool]);

        plan.Profile.Should().Be(@"~\OneDrive\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
        plan.Target.Should().Be(@"C:\Users\tester\OneDrive\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
        plan.Source.Should().Be(@"C:\repo\OneDrive\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
    }

    [TestMethod]
    public async Task Documents_outside_the_home_folder_keeps_chezmois_profile_under_home_when_its_powershell_folder_links_there()
    {
        var linked = WindowsWithDocuments(@"C:\Data\Documents", link: @"C:\Users\tester\Documents\PowerShell", managedAs: @"C:\repo\Documents\PowerShell\Microsoft.PowerShell_profile.ps1")
            .WithFile(@"C:\repo\Documents\PowerShell\Microsoft.PowerShell_profile.ps1", "Set-Alias g git\n");

        var plan = await ShellSetup.PlanAsync(linked, linked.Target, @"C:\repo", [MiseTool]);

        plan.State.Should().Be(ProfileState.Managed);
        plan.Target.Should().Be(@"C:\Users\tester\Documents\PowerShell\Microsoft.PowerShell_profile.ps1", "chezmoi writes it there, and PowerShell reads it through the junction");

        // Not linked yet, but the spec moves Documents there, and the folders script links it in the same apply.
        var moving = WindowsWithDocuments(@"C:\Data\Documents");
        var documents = new CatalogItem(new SpecItem("documents", ItemKind.Folder) { Folder = "documents", Path = @"C:\Data\Documents\", Os = [TargetOs.Windows] }, null);
        (await ShellSetup.PlanAsync(moving, moving.Target, @"C:\repo", [MiseTool, documents])).Profile
            .Should().Be(@"~\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
    }

    [TestMethod]
    public async Task A_powershell_folder_of_its_own_in_the_moved_documents_isnt_counted_as_linked_by_the_folder_item()
    {
        // The folders script leaves a real Documents\PowerShell alone, so PowerShell keeps reading it, not chezmoi's copy.
        var transport = WindowsWithDocuments(@"C:\Data\Documents", link: "<folder>");
        var documents = new CatalogItem(new SpecItem("documents", ItemKind.Folder) { Folder = "documents", Path = @"C:\Data\Documents", Os = [TargetOs.Windows] }, null);

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, @"C:\repo", [MiseTool, documents]);

        plan.State.Should().Be(ProfileState.OutsideHome);
        plan.Target.Should().Be(@"C:\Data\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
    }

    [TestMethod]
    public async Task Documents_outside_the_home_folder_with_nothing_linking_it_back_shows_the_lines_and_changes_nothing()
    {
        var transport = WindowsWithDocuments(@"D:\Documents");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, @"C:\repo", [MiseTool]);
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, @"C:\repo", plan, manage: true);

        plan.State.Should().Be(ProfileState.OutsideHome);
        plan.Profile.Should().Be(@"D:\Documents\PowerShell\Microsoft.PowerShell_profile.ps1");
        result.Problem.Should().StartWith(@"PowerShell reads its profile from D:\Documents\PowerShell\Microsoft.PowerShell_profile.ps1, outside your home folder, where chezmoi can't write.")
            .And.Contain("folder: documents").And.Contain("mise activate pwsh");
        transport.Files.Should().BeEmpty();
        transport.Calls.Should().NotContain(c => c.Arguments.Contains("source-path"), "chezmoi can't manage a file outside the home folder");
    }

    [TestMethod]
    public async Task Pwsh_as_the_login_shell_off_windows_keeps_its_profile_under_home_and_asks_windows_nothing()
    {
        var transport = Mac(managedAs: null, shell: "/usr/local/bin/pwsh");

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool]);

        plan.State.Should().Be(ProfileState.Absent);
        plan.Target.Should().Be("/Users/tester/Documents/PowerShell/Microsoft.PowerShell_profile.ps1");
        transport.Calls.Should().NotContain(c => c.Arguments.Any(a => a.Contains("MyDocuments", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task An_absent_profile_starts_in_the_repo_only_when_agreed()
    {
        var transport = Mac(managedAs: null);

        var plan = await ShellSetup.PlanAsync(transport, transport.Target, Source, [MiseTool]);
        var result = await ShellSetup.ApplyAsync(transport, transport.Target, Source, plan, manage: true);

        plan.State.Should().Be(ProfileState.Absent);
        transport.Files[$"{Source}/dot_zshrc"].Should().Be("# mise, added by HermitCrab\ncommand -v mise >/dev/null 2>&1 && eval \"$(mise activate zsh)\"\n");
        result.Summary.Should().StartWith("~/.zshrc is new in the repo");
    }
}
