using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Tests;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Views.Startup;
using HermitCrab.Ui.Setup;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>The Add form editing an item (<see cref="AddItemViewModel.ForEdit"/>), rendered by Consolonia: filled in with
/// what the item has, titled for it, the kinds gone, and everything inside the box at 80 and 120 columns and in the
/// compact layout's width. Asserted on text and where it is, not on colour.</summary>
[TestClass]
public sealed class AddItemEditViewTests
{
    private const string WingetHead = "properties:\n  configurationVersion: 0.2.0\n  resources:\n";
    private const string AwsCli = "    - resource: Microsoft.WinGet.DSC/WinGetPackage\n      id: Amazon.AWSCLI\n      settings:\n        id: Amazon.AWSCLI\n        version: \"2.22.0\"\n        source: winget\n";

    private static async Task<AddItemViewModel> Form(string id, string spec, (string File, string Text)[] files, IReadOnlyList<string>? profiles = null, string? miseConfig = null)
    {
        var sources = new List<NativeSource>();
        foreach (var (file, text) in files)
        {
            if (file.StartsWith("Brewfile", StringComparison.Ordinal))
            {
                var parsed = BrewfileParser.Parse(text, file);
                sources.Add(file.Contains('.') ? parsed.ForProfile(file[(file.IndexOf('.') + 1)..]) : parsed);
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

        var items = ItemCatalog.Build(SpecLoader.Parse(spec).Spec!, sources, null, TargetOs.MacOS).Items;
        var rig = StatusRig.Build(items: items, repoProfiles: profiles);
        rig.Transport.WithFile("/repo/hermitcrab.yaml", spec)
            .Expect(c => c.Arguments.Contains("source-path"), miseConfig is null ? Results.Fail("not managed") : Results.Ok("/repo/dot_config/mise/config.toml\n"));
        foreach (var (file, text) in files)
        {
            rig.Transport.WithFile("/repo/" + file, text);
        }

        var actions = new RepoActions(rig.Workspace);
        var form = AddItemViewModel.ForEdit(actions, await actions.BeginEditAsync(items.Single(i => i.Id == id)), _ => { });
        form.PlanDelay = TimeSpan.Zero;
        return form;
    }

    private static Task<XamlHost.OpenWindow> Show(AddItemViewModel form, ushort columns, ushort rows) => XamlHost.OpenContent(() =>
    {
        var view = new AddItemView();
        view.Show(form);
        return view;
    }, form, columns, rows);

    // The text is on screen and ends inside the terminal: nothing runs off the box's right edge.
    private static (int X, int Y) Inside(Screen screen, string text, int columns)
    {
        var at = screen.Find(text);
        at.Should().NotBeNull($"`{text}` shows");
        (at!.Value.X + text.Length).Should().BeLessThanOrEqualTo(columns, $"`{text}` fits");
        return at.Value;
    }

    [TestMethod]
    [DataRow((ushort)80)]
    [DataRow((ushort)120)]
    public async Task A_linked_package_opens_filled_in_with_its_own_rows_inside_the_box(ushort columns)
    {
        var form = await Form("awscli", "items:\n  - id: awscli\n    kind: package\n    backend: brew\n    note: \"AWS on the command line\"\n    stage: 5\n",
            [("Brewfile", "brew \"awscli\" # winget: Amazon.AWSCLI\n"), ("configuration.dsc.yaml", WingetHead + AwsCli)], profiles: ["work"]);
        await using var window = await Show(form, columns, 30);

        var screen = await window.WaitFor("Nothing changed yet.");
        screen = await window.Settled();

        Inside(screen, "Edit awscli", columns);
        Inside(screen, "Package · brew \"awscli\", linked to Amazon.AWSCLI", columns);
        Inside(screen, "←→ choose · tab move · ↵ save · esc cancel", columns);
        var every = Inside(screen, "(•) every machine (Brewfile)", columns);
        Inside(screen, "( ) work machines (Brewfile.work)", columns).Y.Should().Be(every.Y + 1);
        Inside(screen, "(•) macOS and Linux", columns);
        Inside(screen, "( ) Linux only", columns);
        Inside(screen, "Amazon.AWSCLI", columns);
        Inside(screen, "Windows version (Amazon.AWSCLI)", columns);
        Inside(screen, "2.22.0", columns);
        Inside(screen, "AWS on the command line", columns);
        Inside(screen, "Setup stage", columns).Y.Should().BeLessThan(29, "the last row fits the box's height");
        screen.Find("( ) Toolchain").Should().BeNull("an edit doesn't change the kind");
        screen.Find("Id: a short name").Should().BeNull("a package's id is its name");
        screen.Find("Package").Should().NotBeNull();

        await XamlHost.Ui(() => form.Note = "AWS");
        screen = await window.WaitFor("↵ saves hermitcrab.yaml: note, Amazon.AWSCLI's note.");
        Inside(screen, "↵ saves hermitcrab.yaml: note, Amazon.AWSCLI's note.", columns);
    }

    /// <summary>The compact layout's width: the box takes the terminal, the installer facts go under the list, and the
    /// toolchain's fields still fit.</summary>
    [TestMethod]
    public async Task A_toolchain_edit_fits_the_compact_layouts_width()
    {
        const string spec = "items:\n  - id: dotnet-10\n    kind: toolchain\n    runtime: dotnet\n    via: mise\n    version: \"10\"\n";
        const string config = "[tools]\ndotnet = \"10\"\n";
        var form = await Form("dotnet-10", spec, [("dot_config/mise/config.toml", config)], miseConfig: config);
        await using var window = await Show(form, 58, 36);

        var screen = await window.WaitFor("Nothing changed yet.");
        screen = await window.Settled();

        Inside(screen, "Edit dotnet-10", 58);
        Inside(screen, "Toolchain · dotnet-10, .NET SDK", 58);
        Inside(screen, "tab move · ↵ save · esc cancel", 58);
        Inside(screen, "(•) mise", 58);
        Inside(screen, "dotnet-10", 58);
        screen.Find("( ) Node.js").Should().BeNull("the runtime is what it is");

        await XamlHost.Ui(() => form.Version = "11");
        screen = await window.WaitFor("dotnet-11");
        Inside(screen, "↵ saves hermitcrab.yaml: id dotnet-11, version 11;", 58);
    }
}
