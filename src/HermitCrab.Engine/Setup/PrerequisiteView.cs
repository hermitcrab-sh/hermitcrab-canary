namespace HermitCrab.Engine.Setup;

/// <summary>How the prerequisite step is shown: the plan before asking, the install as it goes, and how it ended. The
/// CLI's is a checklist with the installers' output in a log; <see cref="PrerequisiteLines"/> says it as lines through
/// <see cref="ISetupHost.Say"/>.</summary>
public interface IPrerequisiteView : IInstallProgress
{
    /// <summary>What's here and what isn't, before the question; <paramref name="title"/> heads it.</summary>
    void Plan(string title, PrerequisitePlan plan);

    /// <summary>The answer was no: nothing was installed.</summary>
    void Declined();

    /// <summary>The install is over: <paramref name="before"/> is what was planned, <paramref name="outcome"/> what's
    /// here now and what failed.</summary>
    void Finished(PrerequisitePlan before, PrerequisiteOutcome outcome);
}

/// <summary>The prerequisite step as plain lines, for a host with no view of its own: each item with its state and the
/// commands that install it, each command as it starts, and what failed.</summary>
public sealed class PrerequisiteLines(ISetupHost host) : IPrerequisiteView
{
    public void Plan(string title, PrerequisitePlan plan)
    {
        host.Say(title);
        foreach (var item in plan.Items)
        {
            host.Say(item.State switch
            {
                PrerequisiteState.Present => $"  ok       {item.Name}: {item.Detail}",
                PrerequisiteState.Missing => $"  {(item.Feature ? "turn on" : "install")}  {item.Name}: {item.Detail}",
                _ => $"  missing  {item.Name}: {item.Detail}",
            });
            foreach (var command in item.State == PrerequisiteState.Missing ? item.Install : [])
            {
                host.SayWhole($"             {command.Shown}");
            }
        }
    }

    public void Starting(Prerequisite item, InstallCommand command) => host.Say($"Installing {item.Name}: {command.Shown}");

    public void Output(string line)
    {
    }

    public void Ended(Prerequisite item, string? failure)
    {
    }

    public void Declined() => host.Say("Nothing was installed.");

    public void Finished(PrerequisitePlan before, PrerequisiteOutcome outcome)
    {
        foreach (var failure in outcome.Failures)
        {
            host.Say($"Failed: {failure}");
        }

        if (outcome.Failures.Count == 0)
        {
            host.Say($"Installed {string.Join(", ", before.ToInstall.Select(i => i.Name))}.");
        }
    }
}
