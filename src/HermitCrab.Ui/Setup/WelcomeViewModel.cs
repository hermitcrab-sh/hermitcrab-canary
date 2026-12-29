using CommunityToolkit.Mvvm.ComponentModel;
using HermitCrab.Engine.Setup;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Transport;
using HermitCrab.Ui.Status;

namespace HermitCrab.Ui.Setup;

/// <summary>What the welcome screen can do.</summary>
public enum WelcomeAction
{
    Clone,
    Draft,
    UseFolder,
    OnePassword,
}

/// <summary>One choice on the welcome screen.</summary>
/// <param name="Placeholder">What its text field asks for; null when it has none.</param>
public sealed record WelcomeChoice(WelcomeAction Action, string Label, string Help, string? Placeholder)
{
    public bool NeedsText => Placeholder is not null;
}

/// <summary>
/// The first-run welcome's choices: clone a dotfiles repo, start one drafted from this machine, or use a folder
/// that's already here. <c>j</c>/<c>k</c> choose and <c>↵</c> goes, by way of the text field when the choice needs one.
/// Whatever goes wrong stays on this screen in the tool's own words, so the user can correct it and go again.
///
/// <para>Both ways of getting a repo say which profile this machine is: a new repo starts with the one typed into
/// its field (<c>standard</c> unless changed), and a clone of a repo with profiles offers them as a second list,
/// <see cref="ProfileChoices"/>, before chezmoi can finish. Its last entry, <see cref="NewProfile"/>, opens the field
/// for a name the repo doesn't have yet, which is added to its list (<see cref="RepoSetup.AddProfileAsync"/>).</para>
///
/// <para>GitHub answers a clone of a private repo as it does one that doesn't exist, so a github.com clone over HTTPS
/// that fails while gh isn't signed in offers the sign-in (<c>tab</c>): it may be private.</para>
/// </summary>
/// <param name="useFolder">Remember this folder as the spec repo.</param>
/// <param name="reload">Load the workspace again and show what's there now; takes what to tell the user and whether
/// to open the guide next.</param>
/// <param name="signIn">Sign in to GitHub with a terminal (installing the GitHub CLI first if it needs to), then come
/// back to this screen with the repo it takes in the clone's field (<see cref="ResumeCloneAsync"/>). Null when there's
/// no terminal to do it in.</param>
/// <param name="setUpOnePassword">Return to the host for optional setup before cloning.</param>
/// <param name="resumeInit">Finish a clone locally after checking 1Password, keeping the selected profile.</param>
/// <param name="lead">The host's result to show when returning to Welcome.</param>
public sealed partial class WelcomeViewModel(
    ITransport transport, TargetInfo target, string sourceDirectory, IUiDispatcher ui, Action<string> useFolder, Func<string?, bool, Task> reload,
    Action<string>? signIn = null, Action? setUpOnePassword = null, string? lead = null, Action<string, string?>? resumeInit = null) : ObservableObject
{
    private static readonly IReadOnlyList<WelcomeChoice> AllChoices =
    [
        new(WelcomeAction.Clone, "Clone my dotfiles repo",
            "Runs chezmoi init with your repo. It only clones: nothing in your home folder changes until you fix something.", "GitHub username or repo URL"),
        new(WelcomeAction.Draft, "Start a new repo from this machine",
            "Lists what's installed in a new repo: a Brewfile or WinGet configuration and a hermitcrab.yaml, with this machine as the profile you name, so other kinds of machine can join later. Nothing is installed or committed.",
            "Profile for this machine, such as standard"),
        new(WelcomeAction.UseFolder, "Use a folder that's already here",
            "A chezmoi source folder with a hermitcrab.yaml. It's saved as the Spec repo setting.", "Path to the folder"),
    ];

    /// <summary>What the status screen says after a clone: the repo is here, and setting the machine up is next.</summary>
    public const string SetUpNext = "S sets this machine up: one chezmoi apply for everything.";

    /// <summary>What the help says while the repo's profiles are offered.</summary>
    public const string ProfileHelp =
        "The repo has profiles. Which kind of machine is this? It decides which packages and items apply here; chezmoi keeps the answer in this machine's config.";

    /// <summary>The profile list's last entry: a profile the repo doesn't have yet. Never one of its names, which can't
    /// hold a space (<see cref="Profiles.IsValidName"/>).</summary>
    public const string NewProfile = "A new profile…";

    /// <summary>What the help says while <see cref="NewProfile"/> is highlighted or being named.</summary>
    public const string NewProfileHelp =
        "A kind of machine the repo doesn't have yet. Its name is added to the repo's profile question, left for you to save, and this machine starts with only what every profile has.";

    /// <summary>What the field asks for while naming a new profile.</summary>
    public const string NewProfilePlaceholder = "Name for the new profile, such as work-laptop";

    public IReadOnlyList<WelcomeChoice> Choices { get; } =
        setUpOnePassword is not null && OnePassword.Supported(target)
            ? [.. AllChoices, new(WelcomeAction.OnePassword, "Set up 1Password",
                "Optional. If your dotfiles use 1Password, do this before cloning. Install the app and CLI if needed, sign in and check access.", null)]
            : AllChoices;

    /// <summary>The cloned repo's profiles, while this machine's is being chosen; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosingProfile), nameof(IsChoosingAction), nameof(ShowsField), nameof(HelpText), nameof(Hint), nameof(Placeholder))]
    private IReadOnlyList<string> _profileChoices = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HelpText))]
    private string? _selectedProfile;

    public bool IsChoosingProfile => ProfileChoices.Count > 0;

    public bool IsChoosingAction => !IsChoosingProfile;

    private bool IsNewProfile => IsChoosingProfile && SelectedProfile == NewProfile;

    /// <summary>The highlighted choice's help, or the profile question's.</summary>
    public string HelpText => IsNewProfile ? NewProfileHelp : IsChoosingProfile ? ProfileHelp : Current.Help;

    /// <summary>What the field asks for: the highlighted choice's, or a new profile's name.</summary>
    public string? Placeholder => IsChoosingProfile ? NewProfilePlaceholder : Current.Placeholder;

    // What the clone said, kept for after the profile is chosen.
    private string? _cloned;

    // The repo whose clone failed while not signed in to GitHub, which tab signs in for; null when there's none.
    private string? _signInFor;

    // What signing in came back with, said in the hint while the clone's field waits.
    private string? _note;

    /// <summary>What's offered after a github.com clone failed while not signed in.</summary>
    public const string MaybePrivate = "If it's private, tab signs you in to GitHub first.";

    /// <summary><c>tab</c> signs in to GitHub, for the repo whose clone failed.</summary>
    public bool CanSignIn => signIn is not null && _signInFor is not null && !IsBusy && !IsChoosingProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsField), nameof(HelpText), nameof(Placeholder))]
    private WelcomeChoice? _selected = AllChoices[0];

    /// <summary>The text field, while <see cref="IsEditing"/>.</summary>
    [ObservableProperty]
    private string _field = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Hint), nameof(ShowsField))]
    private bool _isEditing;

    /// <summary>What's running, or null when nothing is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsIdle), nameof(ShowsHint))]
    private string? _step;

    /// <summary>Why the last attempt stopped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsHint))]
    private string? _problem;

    public bool IsBusy => Step is not null;

    public bool IsIdle => Step is null;

    public bool ShowsField => IsChoosingProfile ? IsEditing : Current.NeedsText;

    /// <summary>The hint shares its rows with what's running and what went wrong.</summary>
    public bool ShowsHint => IsIdle && Problem is null;

    public string Hint => IsEditing
        ? $"{(_note is null ? "" : _note + " ")}↵ go{(CanSignIn ? " · tab sign in to GitHub" : "")} · esc back"
        : IsChoosingProfile ? "j/k choose a profile · ↵ go · esc back" : lead is null ? "j/k choose · ↵ go" : $"{lead} j/k choose · ↵ go";

    private WelcomeChoice Current => Selected ?? Choices[0];

    public void Move(int delta)
    {
        if (IsChoosingProfile && !IsBusy && !IsEditing)
        {
            var at = Math.Max(0, ProfileChoices.ToList().IndexOf(SelectedProfile ?? ""));
            SelectedProfile = ProfileChoices[Math.Clamp(at + delta, 0, ProfileChoices.Count - 1)];
            Problem = null;
        }
        else if (!IsEditing && !IsBusy)
        {
            var at = Math.Max(0, Choices.ToList().IndexOf(Current));
            Selected = Choices[Math.Clamp(at + delta, 0, Choices.Count - 1)];
            Problem = null;
            _signInFor = null;
        }
    }

    /// <summary><c>tab</c>, after a github.com clone failed while not signed in: sign in to GitHub for it.</summary>
    public void SignIn()
    {
        if (CanSignIn)
        {
            Problem = null;
            signIn!(_signInFor!);
        }
    }

    /// <summary>Back from signing in to GitHub: the clone's field open again with <paramref name="repo"/> in it, and
    /// what the sign-in said (<paramref name="note"/>) in the hint; <c>tab</c> still signs in while it isn't.</summary>
    public async Task ResumeCloneAsync(string repo, string? note)
    {
        Selected = Choices.First(c => c.Action == WelcomeAction.Clone);
        ProfileChoices = [];
        Problem = null;
        _note = note;
        _signInFor = signIn is not null && (await GitHub.AccountAsync(transport, target)).Login is null ? repo : null;
        Field = repo;
        IsEditing = true;
        OnPropertyChanged(nameof(Hint));
    }

    /// <summary><c>↵</c>: go, or open the text field first when this choice needs one.</summary>
    public async Task ActivateAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsChoosingProfile)
        {
            if (IsEditing)
            {
                if (Field.Trim().Length == 0)
                {
                    Problem = "Type a name for the new profile, then ↵.";
                    return;
                }

                IsEditing = false;
                await SaveProfileAsync(Field.Trim(), isNew: true);
            }
            else if (IsNewProfile)
            {
                Field = "";
                Problem = null;
                IsEditing = true;
            }
            else
            {
                await SaveProfileAsync(SelectedProfile ?? ProfileChoices[0], isNew: false);
            }

            return;
        }

        if (Current.NeedsText && !IsEditing)
        {
            Field = Current.Action == WelcomeAction.Draft ? Profiles.DefaultProfile : "";
            Problem = null;
            _signInFor = null;
            IsEditing = true;
            return;
        }

        if (Current.NeedsText && Field.Trim().Length == 0)
        {
            Problem = $"{Current.Placeholder} first, then ↵.";
            return;
        }

        IsEditing = false;
        Problem = null;
        _note = null;
        _signInFor = null;
        await GoAsync();
    }

    /// <summary><c>esc</c>: leave the field, or the profiles. The clone stays; Clone again asks again. Naming a new
    /// profile, it goes back to the profiles.</summary>
    public void CancelEdit()
    {
        if (IsChoosingProfile && IsEditing)
        {
            IsEditing = false;
            Problem = null;
            return;
        }

        IsEditing = false;
        Problem = IsChoosingProfile ? "Cloned, but this machine has no profile yet. Clone again to choose one." : null;
        ProfileChoices = [];
        _note = null;
        _signInFor = null;
    }

    private async Task GoAsync()
    {
        var action = Current.Action;
        var text = Field.Trim();
        try
        {
            switch (action)
            {
                case WelcomeAction.OnePassword:
                    setUpOnePassword?.Invoke();
                    break;
                case WelcomeAction.UseFolder:
                    var folder = text.StartsWith('~') ? target.HomeDirectory.TrimEnd('/', '\\') + text[1..] : text;
                    Step = "Checking the folder…";
                    useFolder(folder);
                    if (!await PrepareOnePasswordAsync(folder))
                    {
                        await reload(null, false);
                    }
                    break;
                case WelcomeAction.Clone:
                    Step = $"Cloning {text}…";
                    var cloned = await RepoSetup.CloneAsync(transport, target, sourceDirectory, text);
                    if (cloned.NeedsProfile)
                    {
                        _cloned = cloned.Summary;
                        ProfileChoices = [.. cloned.ProfileChoices!, NewProfile];
                        SelectedProfile = ProfileChoices[0];
                        break;
                    }

                    if (cloned.NeedsOnePassword)
                    {
                        if (resumeInit is not null && OnePassword.Supported(target) && await RepoSetup.IsRepoAsync(transport, target, sourceDirectory))
                        {
                            resumeInit(sourceDirectory, null);
                        }
                        else
                        {
                            Problem = cloned.Problem;
                        }

                        break;
                    }

                    if (cloned.Ok && await PrepareOnePasswordAsync(sourceDirectory))
                    {
                        break;
                    }

                    if (!cloned.Ok && signIn is not null && GitHub.IsHttps(text)
                        && (await GitHub.AccountAsync(transport, target)).Login is null)
                    {
                        // GitHub says the same of a private repo as of one that isn't there: it may be either.
                        Problem = $"{cloned.Problem} {MaybePrivate}";
                        _signInFor = text;
                        break;
                    }

                    await FinishAsync(cloned with { Summary = $"{cloned.Summary} {SetUpNext}" }, guide: false);
                    break;
                default:
                    Step = "Starting…";
                    await FinishAsync(await RepoSetup.CreateFromMachineAsync(transport, target, sourceDirectory, s => ui.Post(() => Step = s), text), guide: true);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = ex.Message;
        }
        finally
        {
            Step = null;
        }
    }

    private async Task<bool> PrepareOnePasswordAsync(string source)
    {
        if (setUpOnePassword is null || !OnePassword.Supported(target) || !await OnePassword.UsedAsync(transport, source))
        {
            return false;
        }

        setUpOnePassword();
        return true;
    }

    /// <summary>Save <paramref name="profile"/> as this machine's: one of the repo's, or, when <paramref name="isNew"/>,
    /// one added to its list first. A new name that's refused waits in the field again, to be corrected.</summary>
    private async Task SaveProfileAsync(string profile, bool isNew)
    {
        Problem = null;
        Step = $"Saving this machine as the {Profiles.Printable(profile)} profile…";
        try
        {
            var chosen = isNew
                ? await RepoSetup.AddProfileAsync(transport, target, sourceDirectory, profile)
                : await RepoSetup.ChooseProfileAsync(transport, target, sourceDirectory, profile);
            if (chosen.NeedsOnePassword && resumeInit is not null && OnePassword.Supported(target))
            {
                resumeInit(sourceDirectory, profile);
                return;
            }

            if (chosen.Ok)
            {
                if (await PrepareOnePasswordAsync(sourceDirectory))
                {
                    return;
                }

                ProfileChoices = [];
                chosen = chosen with { Summary = $"{_cloned} {chosen.Summary} {SetUpNext}".Trim() };
            }

            await FinishAsync(chosen, guide: false);
            IsEditing = isNew && !chosen.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problem = ex.Message;
        }
        finally
        {
            Step = null;
        }
    }

    private async Task FinishAsync(SetupResult result, bool guide)
    {
        if (result.Ok)
        {
            await reload(result.Summary, guide);
        }
        else
        {
            Problem = result.Problem;
        }
    }
}
