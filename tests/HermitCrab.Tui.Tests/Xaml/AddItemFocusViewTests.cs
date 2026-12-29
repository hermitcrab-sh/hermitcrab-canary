using Avalonia.Controls;
using Avalonia.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Shell;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The Add form opened already filled in, through ShellWindow's own keys at 120×36: letters typed at once land in
/// its first field, with no Tab first. A first field that isn't a text box takes no letters, and Tab still moves on to
/// one that does.</summary>
[TestClass]
public sealed class AddItemFocusViewTests
{
    private const string WingetHead = "properties:\n  configurationVersion: 0.2.0\n  resources:\n";
    private const string AwsCli = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        source: winget\n";

    private static async Task<(AddItemViewModel Form, XamlHost.OpenWindow Window)> OpenEdit(TargetOs os, string id, string spec, (string File, string Text)[] files,
        string? miseConfig = null)
    {
        var sources = new List<NativeSource>();
        foreach (var (file, text) in files)
        {
            if (file.StartsWith("Brewfile", StringComparison.Ordinal))
            {
                sources.Add(BrewfileParser.Parse(text, file));
            }
            else if (file.EndsWith(".dsc.yaml", StringComparison.Ordinal))
            {
                sources.Add(WingetConfigurationParser.Parse(text).ToNativeSource(file));
            }
        }

        if (miseConfig is not null)
        {
            sources.Add(MiseConfigParser.Parse(miseConfig));
        }

        var items = ItemCatalog.Build(SpecLoader.Parse(spec).Spec!, sources, null, os).Items;
        var rig = StatusRig.Build(items: items, os: os);
        var join = os == TargetOs.Windows ? "/repo\\" : "/repo/";
        rig.Transport.WithFile(join + "hermitcrab.yaml", spec)
            .Expect(c => c.Arguments.Contains("source-path"), miseConfig is null ? Results.Fail("not managed") : Results.Ok("/repo/dot_config/mise/config.toml\n"));
        foreach (var (file, text) in files)
        {
            rig.Transport.WithFile(join + file, text);
        }

        var actions = new RepoActions(rig.Workspace);
        var form = AddItemViewModel.ForEdit(actions, await actions.BeginEditAsync(items.Single(i => i.Id == id)), _ => { });
        form.PlanDelay = TimeSpan.Zero;
        var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 120, 36);
        await XamlHost.Ui(() => ((ShellWindow)window.Window).ShowAddItem(form));
        await window.WaitFor("Nothing changed yet.");
        return (form, window);
    }

    private static Task Type(XamlHost.OpenWindow window, string text) => XamlHost.Ui(() =>
    {
        foreach (var c in text)
        {
            window.Console.Type(c);
        }
    });

    private static string? Value(AddItemViewModel form) => form.Focus switch
    {
        AddItemField.Link => form.Link,
        AddItemField.Note => form.Note,
        AddItemField.FolderPath => form.FolderPath,
        AddItemField.Version => form.Version,
        AddItemField.Check => form.Check,
        AddItemField.Id => form.Id,
        _ => null,
    };

    /// <summary>The case seen on Windows: a WinGet package, written on one line, whose first field is Linked to.</summary>
    [TestMethod]
    public async Task A_winget_packages_edit_takes_typing_in_linked_to_at_once()
    {
        var (form, window) = await OpenEdit(TargetOs.Windows, "Amazon.AWSCLI",
            "items:\n  - { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows, stage: 10 }\n", [("configuration.dsc.yaml", WingetHead + AwsCli)]);
        await using var _ = window;
        form.Focus.Should().Be(AddItemField.Link, "Linked to is the form's first field");

        await Type(window, "awscli");

        await window.WaitFor(_ => XamlHost.Ui(() => form.Link).Result == "awscli", "the letters in Linked to");
        (await XamlHost.Ui(() => TopLevel.GetTopLevel(window.Window)!.FocusManager!.GetFocusedElement())).Should().BeOfType<TextBox>();
    }

    [TestMethod]
    [DataRow("setting", "items:\n  - id: caps\n    kind: setting\n    check: \"true\"\n    apply: .chezmoiscripts/run_onchange_caps.sh\n")]
    [DataRow("manual", "items:\n  - id: signin\n    kind: manual\n")]
    [DataRow("wish", "items:\n  - id: someday\n    kind: wish\n")]
    [DataRow("folder", "items:\n  - id: documents\n    kind: folder\n    folder: documents\n    path: 'D:\\Docs'\n")]
    public async Task Each_kinds_first_text_field_takes_typing_at_once(string kind, string spec)
    {
        var os = kind == "folder" ? TargetOs.Windows : TargetOs.MacOS;
        var id = SpecLoader.Parse(spec).Spec!.Items[0].Id;
        var (form, window) = await OpenEdit(os, id, spec, []);
        await using var _ = window;
        var before = Value(form);
        before.Should().NotBeNull($"a {kind}'s first field is a text box");

        await Type(window, "zq");

        await window.WaitFor(_ => XamlHost.Ui(() => Value(form)).Result == before + "zq", $"the letters in the {kind}'s first field");
    }

    /// <summary>"Add to the setup" from Not in setup: the form opens, then fills in the package, on its note.</summary>
    [TestMethod]
    public async Task An_add_from_not_in_setup_takes_typing_in_its_note_at_once()
    {
        var rig = StatusRig.Build();
        rig.Transport.WithFile("/repo/hermitcrab.yaml", "items: []\n").WithFile("/repo/Brewfile", "brew \"git\"\n");
        await rig.Status.CheckAsync();
        var form = new AddItemViewModel(new RepoActions(rig.Workspace), _ => { }, () => new Engine.Search.PackageSearch([], rig.Workspace.Items)) { SearchDelay = TimeSpan.Zero };
        await using var window = await XamlHost.Open(new ShellViewModel(rig.Status, () => { }), 120, 36);

        await (await XamlHost.Ui(() =>
        {
            ((ShellWindow)window.Window).ShowAddItem(form);
            return form.AddInstalledAsync(new InstalledPackage(new Engine.Search.PackageRef(Engine.Search.PackageSourceKind.BrewFormula, "ripgrep")));
        }));
        await window.WaitFor("Writes brew \"ripgrep\" to Brewfile");
        form.Focus.Should().Be(AddItemField.Note);

        await Type(window, "zq");

        await window.WaitFor(_ => XamlHost.Ui(() => form.Note).Result == "zq", "the letters in the note");
    }

    /// <summary>A mise toolchain opens on its installer, a choice: letters do nothing there, and Tab moves to the
    /// version, which takes them.</summary>
    [TestMethod]
    public async Task A_first_field_that_isnt_a_text_box_takes_no_letters_and_tab_moves_on()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: mise\n    version: \"10\"\n";
        const string config = "[tools]\ndotnet = \"10\"\n";
        var (form, window) = await OpenEdit(TargetOs.MacOS, "dotnet-10", spec, [("dot_config/mise/config.toml", config)], miseConfig: config);
        await using var _ = window;
        form.IsTyping.Should().BeFalse("the toolchain's edit opens on its installer");

        await Type(window, "zq");
        await window.Settled();
        form.Version.Should().Be("10");
        form.Note.Should().BeEmpty();

        await XamlHost.Ui(() => window.Console.Press(Key.Tab));
        await window.WaitFor(_ => XamlHost.Ui(() => form.IsTyping).Result, "a text field");
        var before = Value(form);
        await Type(window, "1");
        await window.WaitFor(_ => XamlHost.Ui(() => Value(form)).Result == before + "1", "the letter in the next field");
    }
}
