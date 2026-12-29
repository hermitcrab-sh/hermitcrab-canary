using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;

namespace HermitCrab.Ui.Shell;

/// <summary>Switch this machine's profile from Settings: ↵ on its row picks one of the repo's profiles, and a yes has the
/// host answer chezmoi's question again and load the repo again. Nothing is installed: what the new profile has that this
/// machine doesn't shows as missing, for the person to fix as usual.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>Saves <c>profile</c> as this machine's, through <c>chezmoi init</c>, and loads the repo again. Null when
    /// the host can't. Only <see cref="AskSwitchProfile"/>'s yes calls it.</summary>
    public Func<string, Task>? SwitchProfile { get; set; }

    /// <summary>Works out what turning profiles on with this machine as the profile named would write, changing nothing.
    /// Null when the host can't.</summary>
    public Func<string, Task<EnableProfilesPlan>>? PlanEnableProfiles { get; set; }

    /// <summary>Turns profiles on as the plan says, and loads the repo again. Null when the host can't. Only
    /// <see cref="AskEnableProfilesAsync"/>'s yes calls it.</summary>
    public Func<EnableProfilesPlan, Task>? EnableProfiles { get; set; }

    /// <summary>Works out moving the shared packages into the profile named, changing nothing. Null when the host can't.</summary>
    public Func<string, Task<MoveSharedPlan>>? PlanMoveShared { get; set; }

    /// <summary>Moves them as the plan says, and loads the repo again. Null when the host can't. Only
    /// <see cref="AskMoveSharedAsync"/>'s yes calls it.</summary>
    public Func<MoveSharedPlan, Task>? MoveShared { get; set; }

    /// <summary>"Move shared packages to a profile" in Settings: what moves where, and a yes or no on it (no is the
    /// default). A refusal says why, and nothing changes.</summary>
    public async Task AskMoveSharedAsync(string profile)
    {
        if (PlanMoveShared is not { } planIt || MoveShared is not { } move || CleanupBlocksReload())
        {
            return;
        }

        var plan = await planIt(profile);
        if (plan.Problem is { } problem)
        {
            Status.Message = problem;
            return;
        }

        Ask(new Question($"Move {plan.Packages} shared package(s) into the {plan.Profile} profile?",
            "Other profiles stop getting them; only machines of this profile do.", "move", () => move(plan))
        {
            Footer = "Left uncommitted, for you to save. Installs and uninstalls nothing.",
            // Which files change, and any that's deleted, before the yes.
            ShowsDetails = true,
            Details =
            [
                .. plan.Changes,
                "A package every machine should have can go back with the edit form's For, or be added for every machine.",
            ],
        });
    }

    /// <summary>"Enable profiles" in Settings: what it would write, and a yes or no on it (no is the default). A refusal
    /// says why, and nothing changes.</summary>
    public async Task AskEnableProfilesAsync(string profile)
    {
        if (PlanEnableProfiles is not { } planIt || EnableProfiles is not { } enable || CleanupBlocksReload())
        {
            return;
        }

        var plan = await planIt(profile);
        if (plan.Problem is { } problem)
        {
            Status.Message = problem;   // each says nothing changed
            return;
        }

        var made = plan.Before is not null
            ? $"Adds the profile question to {plan.Template}."
            : plan.HasConfig
                ? $"Makes {plan.Template} from your chezmoi config, plus the profile question."
                : $"Makes {plan.Template}, asking the profile question.";
        Ask(new Question($"Enable profiles, with this machine as {plan.Profile}?", made, "enable", () => enable(plan))
        {
            Commands = [plan.Command],
            Footer = plan.HasConfig
                ? $"Backs up {plan.ConfigFile} first; chezmoi init writes it again. Installs nothing."
                : "chezmoi init writes chezmoi's config from it. Installs nothing.",
            Details =
            [
                plan.Before is not null ? $"{plan.Template}, each line added (+) or replaced (-); everything else stays as it is:" : $"{plan.Template}, against {(plan.HasConfig ? plan.ConfigFile : "nothing")}:",
                .. plan.Changes.Select(c => "  " + c),
                .. plan.MachineValues.Count > 0
                    ? ["These are this machine's values, and every machine that runs chezmoi init with the repo gets them; edit the template to ask for them or leave them out:", .. plan.MachineValues.Select(v => "  " + v)]
                    : Array.Empty<string>(),
                "The template is left uncommitted, for you to save. Then Add a profile offers more.",
            ],
        });
    }

    /// <summary>The repo's profiles, as the picker offers them: only names HermitCrab can save, as the welcome screen's.</summary>
    private IReadOnlyList<string> OfferedProfiles => [.. Status.RepoProfiles.Where(Profiles.IsValidName)];

    /// <summary>↵ on the profile row: the repo's profiles, this machine's marked, each with a digit.</summary>
    private void OpenProfilePicker()
    {
        if (Status.RepoProfiles.Count == 0)
        {
            Status.Message = "The repo's chezmoi config template doesn't ask for a profile, so there's nothing to answer: \"Enable profiles\" adds the question, or set profile under [data] in chezmoi's config (chezmoi edit-config).";
            return;
        }

        if (SwitchProfile is null)
        {
            Status.Message = "Run chezmoi init --prompt in a terminal to change this machine's profile.";
            return;
        }

        var offered = OfferedProfiles;
        if (offered.Count == 0)
        {
            Status.Message = "None of the repo's profiles is a name HermitCrab can use: letters, digits, dots, dashes and underscores.";
            return;
        }

        var actions = offered.Select((p, i) => new MenuAction(i < 9 ? $"{i + 1}" : "",
            p == Status.Profile ? $"{p} · this machine's" : p, () => Do(() => AskSwitchProfile(p)))).ToList();
        Menu = new ItemMenuViewModel(null, actions, "This machine's profile")
        {
            SelectedIndex = Math.Max(0, offered.ToList().IndexOf(Status.Profile ?? "")),
        };
        OnPropertyChanged(nameof(Menu));
        Open(Overlay.Menu);
    }

    /// <summary>Ask before making this machine <paramref name="profile"/>: which items for only some profiles stop being
    /// checked and which start. Only one of the repo's profiles: chezmoi saves any answer, so HermitCrab refuses the rest.</summary>
    public void AskSwitchProfile(string profile)
    {
        if (SwitchProfile is not { } save || CleanupBlocksReload())
        {
            return;
        }

        if (!Status.RepoProfiles.Contains(profile, StringComparer.Ordinal) || !Profiles.IsValidName(profile))
        {
            Status.Message = $"{Profiles.Printable(profile)} isn't one of the repo's profiles ({string.Join(", ", OfferedProfiles)}), so it can't be this machine's. Nothing changed.";
            return;
        }

        if (profile == Status.Profile)
        {
            Status.Message = $"This machine is the {profile} profile already.";
            return;
        }

        var (stops, starts) = Profiles.Switching(Status.Items.Select(i => i.Item), Status.Os, Status.Profile, profile);
        var what = (stops.Count, starts.Count) switch
        {
            (0, 0) => "No package or item is for only one of them, so the same are checked.",
            (0, _) => $"Starts checking {Names(starts)}.",
            (_, 0) => $"Stops checking {Names(stops)}.",
            _ => $"Stops checking {Names(stops)}; starts checking {Names(starts)}.",
        };
        Ask(new Question($"Make this machine the {profile} profile?", what, "switch", () => save(profile))
        {
            Footer = "Saved with chezmoi init, then the repo is read again. Installs nothing.",
            Details =
            [
                .. stops.Count > 0 ? [$"Stops checking: {string.Join(", ", stops)}"] : Array.Empty<string>(),
                .. starts.Count > 0 ? [$"Starts checking: {string.Join(", ", starts)}"] : Array.Empty<string>(),
                "What it starts checking that isn't on this machine shows as missing; f installs it, as usual.",
            ],
        });

        // Three names fit on the question's one line; the rest are behind i.
        static string Names(IReadOnlyList<string> ids) =>
            ids.Count <= 3 ? string.Join(", ", ids) : $"{string.Join(", ", ids.Take(2))} and {ids.Count - 2} more";
    }
}
