using Avalonia.Input;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Spec;
using HermitCrab.Ui.Shell;
using HermitCrab.Ui.Tests;

namespace HermitCrab.Tui.Tests.Xaml;

/// <summary>Holding an arrow on a list long enough to scroll: John saw the Items pane blank until it settled.</summary>
[TestClass]
public sealed class ItemsListScrollTests
{
    private static IReadOnlyList<CatalogItem> Packages(int count) =>
        [.. Enumerable.Range(0, count).Select(i => StatusRig.Catalog(new SpecItem($"package-{i:000}", ItemKind.Package) { Backend = PackageBackend.Brew }, $"package-{i:000}"))];

    [TestMethod]
    public async Task Holding_down_never_shows_an_empty_list()
    {
        var rig = StatusRig.Build(items: Packages(300), options: new HermitCrab.Ui.Status.StatusOptions(ShowOkExpanded: true));
        await rig.Status.CheckAsync();
        var shell = new ShellViewModel(rig.Status, () => { });
        await using var window = await XamlHost.Open(shell);
        await window.WaitFor("package-000");

        var frames = new List<Screen>();
        using var stop = new CancellationTokenSource();
        var sampling = Task.Run(async () =>
        {
            Screen? last = null;
            while (!stop.IsCancellationRequested)
            {
                var now = window.Console.Latest;
                if (now is not null && !ReferenceEquals(now, last))
                {
                    frames.Add(now);
                    last = now;
                }

                await Task.Delay(1);
            }
        });

        for (var i = 0; i < 120; i++)
        {
            await XamlHost.Ui(() => window.Console.Press(Key.Down, '\0'));
            await Task.Delay(30);   // a held key repeats about this fast
        }

        await window.Settled();
        stop.Cancel();
        await sampling;

        static bool Blank(Screen s) => s.Find("[3] Items") is not null && s.Find("package-") is null;
        var blank = frames.Count(Blank);
        window.Console.Latest!.Find("package-119").Should().NotBeNull("or it never scrolled, and proved nothing");
        blank.Should().Be(0, $"{frames.Count} frames while holding down; one blank one was:\n{frames.FirstOrDefault(Blank)?.Dump()}");
    }
}
