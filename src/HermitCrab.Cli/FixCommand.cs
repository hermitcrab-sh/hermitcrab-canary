using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Fix;
using HermitCrab.Engine.Status;
using HermitCrab.Engine.Transport;
using HermitCrab.Tui.Host;

namespace HermitCrab.Cli;

/// <summary>
/// <c>hermitcrab fix</c>: check, show what chezmoi will do, ask, apply, and check again. Nothing is changed
/// without a yes, and with <c>--dry-run</c> nothing is changed at all.
/// </summary>
internal static class FixCommand
{
    public static async Task<int> RunAsync(ITransport transport, Options options)
    {
        if (options.Error is { } error || options.Json || options.Verbose || options.All == options.Ids.Count > 0)
        {
            Console.Error.WriteLine(options.Error ?? "fix takes item ids or --all (not both), plus --source, --dry-run and --yes.");
            return 2;
        }

        var workspace = await StatusCommand.LoadAsync(transport, options.Source);
        if (workspace is null)
        {
            return 2;
        }

        var checker = Checker.Default();
        var results = await checker.CheckAllAsync(workspace.Items, workspace.Context);

        var unknown = options.Ids.Where(id => !results.Any(r => r.Id == id)).ToList();
        if (unknown.Count > 0)
        {
            Console.Error.WriteLine($"No item named {string.Join(", ", unknown)}.");
            return 2;
        }

        var selected = options.All ? results : [.. results.Where(r => options.Ids.Contains(r.Id))];
        var unanswered = Fixer.Unanswered(selected);
        foreach (var settled in selected.Where(r => !options.All && !r.State.IsFixable() && !unanswered.Contains(r)))
        {
            Console.WriteLine($"{settled.Id} is {settled.State.Label()}: there's nothing for a fix to do. {settled.Summary}");
        }

        var fixer = new Fixer();
        var plan = await fixer.PlanAsync(selected, workspace.Context);
        foreach (var refused in plan.Refused)
        {
            Console.WriteLine($"{refused.Id}: {refused.Summary}");
        }

        // A refused item and a check that gave no answer aren't fixed, so the run exits 1 (Fixer.ExitCode). A check that gave
        // no answer is named with its reason, last. A refusal was shown with its reason before the plan, so it's named again,
        // briefly, only when chezmoi's output or a diff may have pushed that out of sight.
        int Finish(bool succeeded, bool spaced, bool remind)
        {
            IReadOnlyList<ItemResult> notFixed = remind ? plan.Refused : [];
            if (spaced && notFixed.Count + unanswered.Count > 0)
            {
                Console.WriteLine();
            }

            foreach (var refused in notFixed)
            {
                Console.WriteLine($"{refused.Id} is still {refused.State.Label()}: this fix can't do it (the reason is above).");
            }

            foreach (var failed in unanswered)
            {
                Console.WriteLine($"{failed.Id} is {failed.State.Label()}: a fix can't tell what it needs. {failed.Summary}");
            }

            return Fixer.ExitCode(plan, unanswered, succeeded);
        }

        if (plan.IsEmpty)
        {
            if (plan.Refused.Count == 0 && unanswered.Count == 0)
            {
                Console.WriteLine("Nothing to fix.");
            }

            return Finish(succeeded: true, spaced: false, remind: false);
        }

        Console.WriteLine();
        Console.WriteLine("chezmoi apply will:");
        foreach (var action in plan.Actions)
        {
            Console.WriteLine($"  {action.Description}  (fixes {string.Join(", ", action.Items.Select(i => i.Id))})");
        }

        var preview = await fixer.PreviewAsync(plan, workspace.Context);
        if (preview.Length > 0)
        {
            Console.WriteLine();
            Console.WriteLine(preview.TrimEnd());
        }

        if (options.DryRun)
        {
            return Finish(succeeded: true, spaced: true, remind: preview.Length > 0);
        }

        if (!options.Yes && !Confirm())
        {
            Console.WriteLine("Nothing changed.");
            return Finish(succeeded: false, spaced: false, remind: false);
        }

        var outcome = await fixer.ApplyAsync(plan, workspace.Context);
        if (outcome.Output.Length > 0)
        {
            Console.WriteLine(outcome.Output);
        }

        Console.WriteLine(outcome.Summary);

        // Check the fixed items again: chezmoi succeeding isn't the same as the machine now matching.
        var fixedItems = plan.Actions.SelectMany(a => a.Items).Distinct().ToList();
        var after = await checker.CheckAllAsync(fixedItems, workspace.Context);
        Console.WriteLine();
        foreach (var result in after)
        {
            Console.WriteLine($"  {result.Id}: {result.State.Label()}. {result.Summary}");
        }

        var recheckedIds = after.Select(r => r.Id).ToHashSet();
        await workspace.RecordAsync([.. results.Where(r => !recheckedIds.Contains(r.Id)), .. after], DateTimeOffset.UtcNow);

        return Finish(outcome.Ok && after.All(r => r.State == ItemState.Ok), spaced: true, remind: true);
    }

    /// <summary>The Enter menu's install or fix for <paramref name="fix"/>'s items, with a terminal (the TUI's terminal pane,
    /// or the plain terminal it handed over): check them, show what chezmoi will do, apply it with the terminal, so an
    /// installer's password prompt reaches the person rather than the fix being refused, and check them again. The menu's
    /// <c>f</c> is the person's go-ahead, as it is in the TUI. Then wait for ↵ unless <paramref name="waitForEnter"/> is
    /// off (the pane waits itself). Returns what the status screen says first, and whether every item is now right.</summary>
    public static async Task<(string Lead, bool Fixed)> RunForTuiAsync(ITransport transport, HandoffFix fix, bool waitForEnter = true)
    {
        var workspace = await StatusCommand.LoadAsync(transport, fix.Source, quiet: true);
        if (workspace is null)
        {
            return ("Nothing was fixed: the spec repo couldn't be loaded.", false);
        }

        var items = workspace.Items.Where(i => fix.Items.Contains(i.Id)).ToList();
        if (items.Count == 0)
        {
            return ($"Nothing was fixed: no item named {string.Join(", ", fix.Items)}.", false);
        }

        Console.WriteLine();
        Console.WriteLine($"== Fixing {string.Join(", ", items.Select(i => i.Id))}");
        var checker = Checker.Default();
        var results = await checker.CheckAllAsync(items, workspace.Context);
        var fixer = new Fixer { WithTerminal = true };
        var plan = await fixer.PlanAsync([.. results.Where(r => r.State.IsFixable())], workspace.Context);
        foreach (var refused in plan.Refused)
        {
            Console.WriteLine($"{refused.Id}: {refused.Summary}");
        }

        string lead;
        var ok = false;
        if (plan.IsEmpty)
        {
            // Nothing to apply: say what the fresh check found, and call it fixed only when every item is right (an item
            // that couldn't be checked isn't).
            var notOk = results.Where(r => r.State != ItemState.Ok).ToList();
            lead = plan.Refused.FirstOrDefault()?.Summary ?? (notOk.Count == 0
                ? "Nothing to fix: it's already right."
                : string.Join(" ", notOk.Select(r => $"{r.Id}: {r.State.Label()}. {r.Summary}")));
            ok = plan.Refused.Count == 0 && notOk.Count == 0;
            Console.WriteLine(lead);
        }
        else
        {
            Console.WriteLine("chezmoi apply will:");
            foreach (var action in plan.Actions)
            {
                Console.WriteLine($"  {action.Description}");
            }

            Console.WriteLine();
            var outcome = await fixer.ApplyInTerminalAsync(plan, workspace.Context);
            Console.WriteLine();
            Console.WriteLine(outcome.Summary);

            // chezmoi succeeding isn't the machine matching: check the fixed items again. Not recorded here: the fleet file
            // takes a whole check's results at once, and the TUI checks these items again when it's back, and records that.
            var after = await checker.CheckAllAsync(items, workspace.Context);
            foreach (var result in after)
            {
                Console.WriteLine($"  {result.Id}: {result.State.Label()}. {result.Summary}");
            }

            ok = outcome.Ok && after.All(r => r.State == ItemState.Ok);
            lead = outcome.Ok ? $"{outcome.Summary} {string.Join(" ", after.Select(r => $"{r.Id}: {r.State.Label()}."))}" : outcome.Summary;
        }

        if (waitForEnter && !Console.IsInputRedirected)
        {
            Console.Write("Press ↵ to go back to HermitCrab.");
            Console.ReadLine();
        }

        return (lead, ok);
    }

    private static bool Confirm()
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Not applying without a terminal to confirm in; pass --yes to apply anyway.");
            return false;
        }

        Console.Write("Apply? [y/N] ");
        return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
    }
}
