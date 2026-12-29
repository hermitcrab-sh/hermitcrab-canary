#:project ../../src/HermitCrab.Engine/HermitCrab.Engine.csproj
#:property PublishAot=false
// Drives a settings-library tweak through the engine on a real Mac (a leased VM, never a workstation): `add` writes the
// setting into a spec repo as the add screen does, with the chezmoi script that saves the old value before setting it;
// `chezmoi apply` then runs that script; `undo` plans and runs the undo the TUI hands the terminal over for once a person
// has said yes (Cli/UndoCommand.cs), printing the plan first.
// Usage: tweak-undo add|undo SOURCE_DIR TWEAK_ID      (tests/e2e/mac-tweak-undo.sh runs the whole round)
using HermitCrab.Engine;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Fleet;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;

if (args is not [("add" or "undo") and var verb, var source, var id])
{
    Console.Error.WriteLine("usage: tweak-undo add|undo SOURCE_DIR TWEAK_ID");
    return 2;
}

var transport = new LocalTransport();
var target = await transport.DescribeAsync();
if (TweakCatalog.For(target.Os).SingleOrDefault(t => t.Id == id) is not { } tweak)
{
    Console.Error.WriteLine($"No tweak {id} for {target.Os}.");
    return 2;
}

if (verb == "add")
{
    var actions = new RepoActions(new Workspace(new CheckContext(transport, target, source, new FleetState(target.Hostname)), [], []));
    var added = await actions.AddItemAsync(ItemKind.Setting, tweak.Id, tweak.Description, tweak.Check, tweak.Set, tweak: tweak.Id);
    Console.WriteLine(added.Problem ?? added.Summary);
    return added.Problem is null ? 0 : 1;
}

var item = new CatalogItem(new SpecItem(tweak.Id, ItemKind.Setting) { Check = tweak.Check, Tweak = tweak.Id }, null) { InSpec = true };
if (await SettingUndo.PlanAsync(transport, target, item) is not { } plan)
{
    Console.Error.WriteLine($"No undo for {id}.");
    return 1;
}

Console.WriteLine(plan.What);
foreach (var note in plan.Notes)
{
    Console.WriteLine($"  {note}");
}

foreach (var command in plan.Shown)
{
    Console.WriteLine($"  $ {command.Display}");
}

var outcome = await Undoer.RunAsync(transport, plan, confirmedByPerson: true);
Console.WriteLine(outcome.Summary);
return outcome.Ok ? 0 : 1;
