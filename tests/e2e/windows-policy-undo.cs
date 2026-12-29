#:project ../../src/HermitCrab.Engine/HermitCrab.Engine.csproj
#:property PublishAot=false
// Run only on a disposable Windows VM as administrator. This writes real machine policies.
// dotnet run --file tests/e2e/windows-policy-undo.cs -- --disposable-vm
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

var transport = new LocalTransport();
var target = await transport.DescribeAsync();
if (args is not ["--disposable-vm"] || target.Os != TargetOs.Windows || target.IsElevated != true)
{
    throw new InvalidOperationException("Requires an elevated disposable Windows VM and --disposable-vm.");
}

await transport.WithTempDirectoryAsync(async home =>
{
    // The VM has no interactive desktop. Exercise the real registry writer and snapshot path with a test session.
    var desktop = target with { Session = SessionKind.Desktop, HomeDirectory = home };
    var context = new CheckContext(transport, desktop, home, new FleetState(target.Hostname));
    var actions = new RepoActions(new Workspace(context, [], []));
    var library = TweakCatalog.LibraryFor(TargetOs.Windows);
    foreach (var slot in new[] { "windows-widgets", "windows-clipboard-history", "windows-clipboard-sync" })
    {
        var pair = library.Where(t => t.MachineSlot == slot).ToArray();
        var blocked = pair.Single(t => t.Choice == "Blocked");
        var allowed = pair.Single(t => t.Choice == "Allowed");
        var snapshot = Path.Combine(SettingUndo.Folder(desktop), slot + ".machine");
        await Verify(slot);
        try
        {
            // A second administrator's first change must save and restore the explicit block.
            await Change(blocked, desktop, undo: false);
            await Verify(blocked.Id);
            var second = desktop with { HomeDirectory = Path.Combine(home, "second") };
            await Change(allowed, second, undo: false);
            await Verify(allowed.Id);
            await Change(allowed, second, undo: true);
            await Verify(blocked.Id);

            foreach (var choice in new[] { allowed, blocked })
            {
                await Change(choice, desktop, undo: false);
                await Verify(choice.Id);
                var check = await transport.RunAsync(ShellCommand.For(desktop, choice.Check));
                if (!check.Ok || await File.ReadAllTextAsync(snapshot) != "absent")
                {
                    throw new InvalidOperationException($"Check or first snapshot failed for {choice.Id}");
                }
            }
        }
        finally
        {
            if (File.Exists(snapshot))
            {
                await Change(blocked, desktop, undo: true);
            }
        }

        await Verify(slot);
        if (File.Exists(snapshot))
        {
            throw new InvalidOperationException($"Undo retained snapshot for {slot}");
        }

        Console.WriteLine($"PASS {slot} blocked, allowed, individual checks, picker, Undo to blocked and Undo to not configured");

        async Task Verify(string expected)
        {
            var current = await actions.CurrentChoicesAsync(default);
            if (current is null || !current.Contains(expected) || current.Count(id => id == slot || pair.Any(t => t.Id == id)) != 1)
            {
                throw new InvalidOperationException($"Expected only {expected} for {slot} on a fresh VM.");
            }
        }

        async Task Change(Tweak choice, TargetInfo session, bool undo)
        {
            var spec = new SpecItem(choice.Id, ItemKind.Setting) { Tweak = choice.Id, Check = choice.Check };
            var plan = await MachineSetting.PlanAsync(transport, session, spec, undo);
            if (plan.Execute is null) { throw new InvalidOperationException(plan.What); }
            var result = await plan.Execute();
            if (!result.Ok) { throw new InvalidOperationException(result.Problem); }
        }
    }

    return true;
});
