---
title: "Setting up a clean machine"
navTitle: "Setting up a machine"
order: 6
description: "From nothing to set up: prerequisites, the repo, then one chezmoi apply."
---

Run `hermitcrab` on a machine with nothing on it, and it takes it the rest of the way: HermitCrab's own prerequisites,
the spec repo, then everything the repo describes, in one `chezmoi apply`. `hermitcrab setup REPO` does the same with no
TUI, for scripts and test VMs.

1. **Prerequisites**, in the plain terminal: the package manager, git and chezmoi; then, with no repo here yet, whether
   to keep your setup on GitHub.
2. **The repo**: clone it (with a profile), draft one from this machine, or point at a folder.
3. **The order**: package scripts become `before_` scripts.
4. **The shell's lines** go into the shell profile's chezmoi source.
5. **One `chezmoi apply`** of everything, with the terminal.
6. **Every item is checked again**, and the status screen opens.

## Optional Windows app cleanup

On a Windows desktop, expand **Windows cleanup** at the end of **Status → Items** with Enter or a click.
The header shows the saved mode, the number selected and how many are pending. **Pending** means selected
and installed in the scope shown. A checked **Absent** app stays in the profile for your other PCs.

Use the arrows or `j` and `k` to move, then press Space or click a checkbox. Enter on an app opens the
**Cleanup** tab at that app. The tab, Ctrl+P → **Windows app cleanup** and `:debloat` share the same
checklist. On narrow screens use `[` or `]` to switch tabs. Press `r` to check again, `c` to clear the
draft or `u` to discard edits after confirmation. Changing tabs and checking again keep your edits.

**Removing an app can delete its local data.** Press `p` to preview exact package families and Office product IDs,
scope, impact warnings and skipped apps. Review the list, then press `y` to apply it. Enter, Escape
or `n` cancels. This does not save the list. Checking status, ticking a manual step and Fix all never
remove these apps. The standalone `hermitcrab debloat` command still offers a category picker and asks
before each removal. It accepts an optional `--source DIR`.

HC uses the [Win11Debloat catalog by Raphire](https://github.com/Raphire/Win11Debloat) and Windows PowerShell's
Appx commands. It checks for exact package names and removes only the selected package family for the current
account. Other accounts and apps provisioned for new users stay unchanged. HC skips packages Windows marks
as non-removable. Some upstream names are partial and won't match. Edge and OneDrive are excluded.
Higher-risk entries such as Microsoft Store and Terminal require manual confirmation.

### Microsoft 365, OneNote and Copilot

- **Copilot (standalone)** removes only [Microsoft.Copilot](https://learn.microsoft.com/en-us/windows/client-management/manage-windows-copilot)
  for the current account. Microsoft 365 Copilot (the hub) and OneNote for Windows 10 are separate Appx choices.
- **Microsoft 365 suite** removes the entire Click-to-Run suite, including Word, Excel, Outlook and bundled
  OneNote where installed. HC matches the consumer/OEM product `O365HomePremRetail`, `O365BusinessRetail`,
  `O365ProPlusRetail` and the Business and ProPlus `EEANoTeamsRetail` variants.
- **OneNote desktop** targets [standalone OneNote](https://learn.microsoft.com/en-us/microsoft-365-apps/deploy/deployment-guide-onenote)
  (`OneNoteFreeRetail`). If OneNote is bundled only, removing the suite covers it.

**Both desktop choices affect all accounts and all installed languages, including English.** One choice covers
the language entries in Installed Apps. Sync notebooks and close Office apps first. HC never forces them closed.
Run HC as administrator for desktop removal. It does not request elevation. Discovery reads Click-to-Run product
IDs locally. Only at removal does HC download the Office Deployment Tool from Microsoft's Office CDN, verify its
Microsoft signature, recheck the IDs and [remove just those products](https://learn.microsoft.com/en-us/microsoft-365-apps/deploy/office-deployment-tool-configuration-options#remove-element).
Visio, Project, perpetual Office and unknown products are excluded. If the IDs change, refresh and preview again.
If inventory is unavailable, HC skips desktop products and can still clean up Appx apps.

### Saving and automating cleanup

1. Press `s` to save for review only, or `a` to enable automatic removal of eligible apps during setup on
   **every Windows machine using this profile**, including unattended setup. With both scopes selected,
   `y` automates eligible Appx apps only and `b` includes Office for all accounts. With only Office eligible,
   `y` confirms all-account automation. Neither save action removes apps now.
2. HC writes `windows-cleanup.work.txt` for the work profile, or `windows-cleanup.txt` in a repo without
   profiles. The file appears in Spec.
3. Sync the repo as usual. A new machine gets the choices and mode together. There is no separate approval file,
   machine preference or extra command-line flag.

The first line sets the mode. Use `mode=review` for review only. With `mode=automatic` only eligible Appx
families can run automatically, even if desktop choices are saved. For example,
this profile removes Weather during successful Windows desktop setup, including with `--yes`.

```text
mode=automatic
Microsoft.BingWeather_8wekyb3d8bbwe
```

Explicitly enabling Office automation saves `mode=automatic-all-accounts`. This example selects all three.
Keep only the lines you want. HC resolves the desktop choices against each PC's own installed products.

```text
mode=automatic-all-accounts
Microsoft.Copilot_8wekyb3d8bbwe
office:microsoft-365
office:onenote
```

Signed library updates can add apps to Cleanup. If a package name is new to your installed version of HC,
it requires interactive review even when your profile enables automatic cleanup. This also applies to a new
edition of an app you already selected. Updates keep the manual-only restrictions and warnings built into HC.

**Review changes to the file before using the repo.** Automatic setup skips missing and manual-only apps and
keeps them in the profile for later. It runs even when setup has nothing else to apply. Machines can have
different catalog versions. If a saved package name is missing from this machine's catalog, setup names it,
skips it and continues with the other apps. Cleanup shows the skipped count and lists the names in the Log.
A malformed family, a known app with the wrong publisher, an unknown Office choice or an invalid mode stops cleanup before any removals.

Missing administrator rights for selected, installed desktop
products or unavailable inventory for automatic Office removal count as failures. Failed removals are
reported by app and return exit code 1. Changes already made by setup stay in place.

With review mode, interactive setup offers the picker and unattended setup skips cleanup. To turn automation off,
open Cleanup and save for review with `s`. Clear with `c` and save with `s` to remove the visible choices.
Saving keeps skipped families for machines that recognize them.
These changes follow the profile too. Cleanup does not run over SSH or outside a Windows desktop session.

## Using 1Password

**Already set up?** Run `hermitcrab 1password` at any time, even without a repo. In the TUI, open Settings (`,`)
and press ↵ on its **1Password** row, which shows whether the desktop app and `op` are installed and op's version.
It says "access not checked": opening Settings never asks 1Password anything, so it can't make 1Password ask for
your approval. `:1password` and Ctrl+P › **Set up 1Password** do the same. These actions check access and help you
sign in without applying dotfiles. The same choice is on Welcome.

When a chezmoi template needs 1Password and chezmoi can't use it, the dotfiles that couldn't be checked say so, and
↵ on one offers **Set up 1Password** (`p`). Over SSH or on Linux, the Settings row says why HermitCrab can't set it up
there.

On a local macOS or Windows desktop, interactive machine setup and Welcome look for 1Password template functions,
`op://` references and common `op` commands in chezmoi templates and scripts. Listing the app in a Brewfile
alone doesn't trigger setup. If the first clone stops at a 1Password template, HermitCrab can finish
`chezmoi init` in the local checkout after checking access.

Detection is a text search. It can miss dynamic references or match a template for another profile.
Use `hermitcrab setup REPO --1password` to check access before cloning. Automatic detection is skipped
with `--yes` or without a terminal, and `--1password` needs an interactive run.

HermitCrab checks the current CLI account first with `op vault list` and discards the output. If that succeeds,
HermitCrab skips its sign-in questions. When `op account list` says the CLI has no account at all (a new Mac, before
the desktop app's CLI integration is on), the vault check is skipped: `op` would stop to ask whether to add one, and
HermitCrab's check can't answer it. 1Password itself may ask for system authentication during the check.
If access isn't available, follow the prompts.

1. Review the installation plan for any missing tools. HermitCrab asks before installing the app and CLI through
   Homebrew or WinGet. It checks the standard app locations and looks for version 2 of `op` on PATH.
   On Windows it also recognizes the 1Password MSIX package registered for your user account.
2. Open 1Password when prompted, sign in or unlock it, and enable **Integrate with 1Password CLI** in
   **Settings > Developer**. Follow [1Password's setup instructions](https://developer.1password.com/docs/cli/get-started/)
   for system authentication and choosing an account.
3. Confirm the retry and approve the request in 1Password if prompted.

You can retry or stop. The check doesn't verify access to individual secrets. [chezmoi](https://www.chezmoi.io/user-guide/password-managers/1password/) resolves
the secrets in your templates and may ask for approval again. Only use a trusted repo. Rendered diffs can contain secrets.

## The exception: HermitCrab's prerequisites

HermitCrab can't do anything without chezmoi and git, or without the package manager its package scripts call. So, the one
exception to it never installing anything, it installs those, each with its own official installer, after showing what's
missing and the exact commands, and asking once:

| OS | Package manager | git | chezmoi |
| --- | --- | --- | --- |
| macOS | Homebrew's `install.sh` (https://brew.sh), after `sudo -v` | The Xcode Command Line Tools, which Homebrew's installer installs; `brew install git` if Homebrew is already there without them | `brew install chezmoi` |
| Windows | WinGet: can't be installed from here, so HermitCrab says how (App Installer from the Store; Microsoft's `Repair-WinGetPackageManager` PowerShell where there's no Store) | `winget install --id Git.Git -e --source winget …` | `winget install --id twpayne.chezmoi -e --source winget …` |
| Linux | The distribution's own; Homebrew only when the repo's Brewfile has something for Linux (below) | The distribution's package manager, named from `/etc/os-release` (`apt-get`, `dnf`, `pacman`, `zypper`, `apk`), with `sudo` | chezmoi's installer, `sh -c "$(curl -fsLS get.chezmoi.io)" -- -b "$HOME/.local/bin"` (or wget) |

How it's run:

- **Where:** before the TUI starts, in the plain terminal. `hermitcrab` with nothing to install says nothing and opens the
  TUI. Otherwise it waits for ↵ once it's done, so you read how it went, and why when an install failed, before the TUI
  covers it.
- **What you see**: a small banner (a crab, the name, the
  version `--version` gives and a welcome), then a checklist, one line per prerequisite with its mark, its state and why
  HermitCrab needs it, then one question naming what will be installed and saying the Mac asks for the password once.
  While they install, the checklist is drawn again in place with a live line: the latest line the current installer
  printed, cut to the terminal's width, and the log's path. At the end it says they're all ready and what happens next.
- **The log:** the output of every installer that runs collected (all but `sudo` and Linux's `sudo sh -c '…'`, below,
  which have the terminal) goes to `~/Library/Logs/hermitcrab/setup-<time>.log` on macOS,
  `%LOCALAPPDATA%\HermitCrab\Logs\` on Windows, and `$XDG_STATE_HOME/hermitcrab/logs` (`~/.local/state`) on Linux,
  not to the screen. When one of those fails, its last 15 lines are shown, with the log's path. When the log can't be
  written (the folder can't be made), the install goes on without one, and the failure tail is still shown.
- **The terminal:** colour only when the output is a terminal and `NO_COLOR` isn't set (24-bit for `COLORTERM=truecolor`
  or `24bit`, and in Windows Terminal; xterm's 256 only when `TERM` contains `256color`; otherwise none), every colour a token from the Nocturne theme; ASCII marks and an ASCII crab without a UTF-8 locale; and with no
  terminal (piped, `TERM=dumb`) no escapes at all, each change a line of its own. What setup says and asks is wrapped
  between words at the terminal's width, with a column to spare, so a long question never breaks inside a word; a line
  that fits is left exactly as it is, and piped, every line is. A command or a shell profile's line is never wrapped, so
  it pastes as the one line it is.
- **Passwords:** `sudo -v` runs with the terminal (nothing is redirected), so it asks for
  the password once, there. The installers after it run with their output collected, but they keep
  the terminal as their controlling terminal, so what they run through `sudo` uses the password `sudo -v` took, and a
  prompt they write to `/dev/tty` still reaches you. On a Mac Homebrew's installer runs with `NONINTERACTIVE=1`: you've
  already confirmed the plan, so it doesn't ask again, and its `sudo -n` uses that password (read in Homebrew's
  `install.sh`, 2026-11-10). It also installs the Command Line Tools headlessly, through `softwareupdate`. On Linux the
  distribution's `sudo sh -c '…'` keeps the terminal, since it asks for the password itself.
- **Git on a Mac** is checked with `xcode-select -p` before `git` is run: without the Command Line Tools, `/usr/bin/git` is
  a stub that opens Apple's install dialog.
- **Afterwards** each is detected again, and what was installed goes on this process's PATH, so chezmoi and the scripts it
  runs find it: Homebrew's prefix (`/opt/homebrew/bin` and `sbin`, what `brew shellenv` adds) and `~/.local/bin` first; on
  Windows the PATH is read back from the registry, where installers write it. A command that failed is named with what
  it said; without git and chezmoi, setup stops there.

**Homebrew on Linux** is installed only when the repo's Brewfile, or this machine's profile's, has something Linux
installs: a formula (or a `vscode` or `whalebrew` entry) that the spec doesn't keep to other OSes or profiles. Casks and
Mac App Store apps count as macOS-only, so a Brewfile of only those installs nothing (Homebrew's Cask Cookbook does allow a
cask marked `depends_on :linux`; HermitCrab doesn't look inside casks). Only the repo says this, so it's planned once the
repo is here, at the start of setting the machine up, and asked about the same way:

- **Its requirements first,** as https://docs.brew.sh/Homebrew-on-Linux#requirements lists them, each found by its
  command (`gcc`, `make`, `curl`, `file`, `git`, `ps`), installed with the docs' command for the distribution:
  `apt-get install build-essential procps curl file git` on Debian and Ubuntu, `dnf group install development-tools` and
  `dnf install procps-ng curl file` on Fedora (`'Development Tools'` on CentOS Stream and RHEL), `pacman -S base-devel
  procps-ng curl file git` on Arch; with `sudo`, unless HermitCrab runs as root. Another distribution is explained, and
  Homebrew waits for it.
- **Then Homebrew's installer**, as on a Mac (`sudo -v`, then `NONINTERACTIVE=1`): it needs sudo to create
  `/home/linuxbrew/.linuxbrew`. As root, it runs only in a container (Docker, Kubernetes, CI); elsewhere it stops with
  "Don't run this as root!" (read in its `install.sh`, 2026-11-10), so run setup as your own user.

Without Homebrew the Brewfile's packages are left, and the check says why.

**Optional 1Password setup** is available on macOS and Windows during and after onboarding. When a repo uses
1Password or you request setup, HermitCrab checks CLI access before offering sign-in. With your approval it can
install missing tools through Homebrew (`1password` and `1password-cli` casks) or WinGet (`AgileBits.1Password`
and `AgileBits.1Password.CLI`). This requires a local desktop and an interactive terminal. If access remains
unverified, interactive setup stops before applying the repo. `hermitcrab 1password` checks access independently.

**Two other optional prerequisites** are offered only to a person, never with `--yes` or without a terminal (which ask nothing
new). WinGet's is asked about once per machine, and GitHub's until you're signed in or say no. A no, a failure or a
cancelled sign-in never stops setup:
`PrerequisitePlan.CanSetUp` is still git and chezmoi.

- **WinGet's configuration feature, on Windows.** Every WinGet package's check runs `winget configure test`, which needs
  it. HermitCrab asks `winget configure list --disable-interactivity`, which needs no file and, while the feature is off,
  fails at once with `APPINSTALLER_CLI_ERROR_PACKAGE_IS_STUB` (`0x8A150069`, "Extended features are not enabled"): App
  Installer is still its stub package (`VerifyIsFullPackage` in winget-cli's `MSStoreInstallerHandler.cpp`, read
  2026-12-26). Then the checklist offers to turn it on with `winget configure --enable`, beside the other prerequisites,
  and the question says it can take several minutes: it updates App Installer from the Microsoft Store. It can end with
  "operation aborted" (`0x80004004`) when the update closes winget itself, with the feature on all the same, so how it went
  is judged by asking again, not by its exit code (`InstallCommand.JudgedByDetecting`). A no, or a feature still off
  afterwards, is kept, so it isn't offered at every start; the WinGet packages' own check then says what to run. A winget
  that answers neither way (one too old to have the feature) is offered nothing.
- **The GitHub CLI, to keep your setup on GitHub** ([Keeping the setup on GitHub](#keeping-the-setup-on-github)), through
  the OS's package manager, shown with its command as the others are: `brew install gh` on a Mac; `winget install --id
  GitHub.cli -e --source winget …` on Windows; on Linux the distribution's own package (`gh` through `apt-get`, `dnf` or
  `zypper`, `github-cli` through `pacman` or `apk`), with `sudo` unless HermitCrab runs as root. Other distributions need
  GitHub's own package repository (https://github.com/cli/cli#installation), which HermitCrab leaves to you.

What's been answered is kept in `first-run.txt` beside the TUI's `preferences.json`, a line per question and nothing else,
so `HERMITCRAB_PREFS_DIR` moves it too.

Everything after this goes through chezmoi, as always.

## Keeping the setup on GitHub

A spec repo is only any use on the next machine if that machine can clone it. So when there's no spec repo here yet (none
at chezmoi's source, or at `--source`), `hermitcrab` and `hermitcrab setup` ask, in the plain terminal after the
prerequisites, whether to keep the setup on GitHub. Only a no is kept: a sign-in that's cancelled, whose code expires or
whose GitHub CLI didn't install is offered again at the next start, while there's still no spec repo, so a new machine
can't be left unable to clone a private repo. On yes, HermitCrab installs the GitHub CLI if it isn't here (above),
then runs gh's own sign-in with the terminal:

```
gh auth login --hostname github.com --git-protocol https --web
```

gh shows a one-time code and opens github.com/login/device in the browser, where you type it (or on any other device).
Its output is yours to read and goes nowhere else: it isn't collected, so neither the setup log nor the checklist has
the code, and HermitCrab never reads, prints or keeps a token. gh keeps it, and gives it to git itself. Ctrl+C stops only
the sign-in, and setup carries on without GitHub.

Someone who said no, or isn't signed in, is offered it again where it's needed:

- **When a clone fails.** GitHub answers a private repo and one that doesn't exist alike, so when a github.com repo over
  HTTPS doesn't clone and gh isn't signed in, HermitCrab says it may be private. On the welcome screen, `tab` runs the
  sign-in in a terminal and comes back to the welcome screen with what you typed still in the field, for `↵` to try
  again. `hermitcrab setup REPO` asks whether to sign in and clones again on yes; with `--yes` or without a terminal it
  asks nothing and says what to run instead.
- **At the save step.** `tab`, while it asks for a URL, runs the same sign-in and comes back to the save step, which
  can then create a private repo there.

Both ask first before installing the GitHub CLI.

**Nothing writes `~/.gitconfig`.** `gh auth login` offers to set itself up as git's credential helper, which is
`gh auth setup-git`: `git config --global` for `credential.https://github.com.helper`. On a machine whose spec repo
manages `~/.gitconfig`, that file would then be one "here before chezmoi managed it", which setup asks before replacing
and which stops `setup --yes`. So HermitCrab gives the helper to its own commands through their environment, for that
one command and written nowhere: `GIT_CONFIG_COUNT`, with github.com's helpers emptied first (so Git Credential Manager
or the macOS keychain doesn't answer instead), then `!gh auth git-credential` (`GitHub.HelperEnvironment`; git 2.31 and
later). The sign-in gets it too, and gh, finding its own helper there, skips the question and writes nothing (`IsOurs` in
cli/cli's `gitcredentials/helper_config.go`, read 2026-12-26). The commands that get it are those that reach github.com
over HTTPS: the welcome screen's clone (`chezmoi init`, which uses the system git when there is one), the save step's
push, and its `gh repo create --push`. They get it only while gh is signed in, so a machine using another helper keeps
it. That's how **a private repo clones on the next machine with no prompt**, once it's signed in. Your own shell's `git`
isn't changed: run `gh auth setup-git` yourself, or put the helper in the `.gitconfig` your repo manages.

**Your name and email for git.** Every commit carries them, and on a clean machine git has neither. When the save step's
commit finds one missing (`git config --get`, from any config git reads), it asks for it first, filled in from the
GitHub account when gh is signed in: the account's name (or its login), and its public email or, when the account keeps
its email private, GitHub's noreply address (`ID+login@users.noreply.github.com`), which still links the commits to it.
One git already has is never asked for or replaced. They're kept in the spec repo's own `.git/config` (`git config
--local`), not in `~/.gitconfig`, for the same reason as the helper.

## Where commands run

Homebrew's casks, the `.pkg` toolchain installers and uninstallers ask for a password or a question, and a TUI's own
screen can't take that prompt (the installer would wait for ever). So everything that can ask runs with a terminal of
its own: **Set up this machine** (`S`, `:setup`, or the What's next panel's first line on a machine that's never been
checked or has items not right), the Enter menu's **Fix** / **Fix (install)**, **Uninstall…**, **Undo…** and **Install mise**.

**In the terminal pane.** By default they run in a pseudo-terminal drawn in a pane over the body, its 16 colours drawn from the theme. It runs the command exactly as handing the terminal over (below) would, so the plans, their output, `stopping at the first that fails`
and the never-automatic gates are the same: an uninstall or undo runs only with the person's yes. While it runs:

- **Every key goes to it**, raw: Alt, the function keys and Esc at once, a paste as a paste, and a password typed into
  `sudo`'s prompt (nothing is drawn; `sudo` turns echo off). ⇧PgUp/⇧PgDn and the mouse wheel scroll back through its
  output.
- **`^]` stops it** (the caption's `^] stop` too). It asks first. On macOS and Linux `y` sends SIGTERM to the command and
  everything it started, then SIGKILL to whatever of them is still running after three seconds; on Windows it stops the
  command at once. Any other key keeps it running and isn't passed on.
- **When it exits** the caption shows its exit code (green for 0), and the output stays until ↵ or esc closes the pane.
  Then HermitCrab carries on as it did after a handoff: a fix checks its items again and the status line says how it went;
  the rest read the spec again and open on the outcome, an uninstall or undo then offering to take the item out of the
  spec, and Install mise on Settings.

**Handing the terminal over** is the fallback: for the Spec view's `e`, which needs the whole terminal; when the
pseudo-terminal can't start (on an OS where it isn't supported); and for everything when
`HERMITCRAB_NO_PANE=1` is set, for troubleshooting. The TUI, which runs as a child of a small host process, writes its request and exits; the host runs it in the plain terminal, showing the plan and
asking where it asks, waits for ↵ and starts the TUI again. Its keys can't be stolen by the TUI's reader: the process that
ran the TUI has exited.

The Spec view's `e` opens the file in `$VISUAL`, else `$EDITOR`, else `vi` or `nano` (Notepad on Windows), and when the
editor exits the TUI starts again on the Spec view at that file, with the spec read again. With no editor at all the TUI
stays put and says where the file is.

## The order

chezmoi runs `run_before_` scripts first, then writes the files and runs the other scripts together, in the order of their
target names, then runs `run_after_` scripts (https://www.chezmoi.io/reference/application-order/). So:

- **Package scripts are `before_`** (`run_onchange_before_install-packages`): Homebrew and WinGet install mise, fnm and the
  apps before any file is written or setting applied.
- **mise's and the toolchains' scripts are `after_`**, so mise's config is on disk when `mise install` reads it, and fnm
  is installed when its script runs.
- Dotfiles (the shell profile with its new lines among them) and settings come in between.

Repos drafted before this named the package script `run_onchange_install-packages`, among the files. Recorded with chezmoi
v2.73.3: a setting's script that sorts before it (`caps-to-escape`) ran **before** the packages were installed. Setup
finds every package script (one that runs `brew bundle` or `winget configure`) that isn't `before_` and offers to rename
it; `--yes` renames. chezmoi keys a `run_onchange_` script's state by its target name, which has no `before_` in it, so
the rename runs nothing again (also recorded with v2.73.3). A script that runs `mise install` too is left alone, since run
first it would read mise's config before chezmoi writes it.

## The shell's lines

mise and fnm need a line in the shell profile, or what they install isn't on PATH there; so does Homebrew where its prefix
isn't on PATH already (`/opt/homebrew` on Apple silicon, `/home/linuxbrew/.linuxbrew`). Setup works out which the repo
needs here (mise's tools or a toolchain through mise, a toolchain through fnm, a Brewfile), finds the login shell's
profile (`~/.zshrc`, `~/.bashrc`, or PowerShell's `Documents\PowerShell\Microsoft.PowerShell_profile.ps1`), and leaves out a
line the profile already has (`mise activate`, `fnm env`, `brew shellenv`). Each line is its tool's documented one behind a
test that the tool is there, so a profile shared with machines that lack it stays harmless:

```sh
[ -x /opt/homebrew/bin/brew ] && eval "$(/opt/homebrew/bin/brew shellenv)"
command -v mise >/dev/null 2>&1 && eval "$(mise activate zsh)"
command -v fnm >/dev/null 2>&1 && eval "$(fnm env --use-on-cd --shell zsh)"
```

Where they go depends on the profile:

| The profile | What setup does |
| --- | --- |
| chezmoi manages it | Asks, then adds the lines to the end of its source file (a template's too); the apply writes them. `--yes` adds them. |
| It's here, but chezmoi doesn't manage it | Asks whether to start managing it: `chezmoi add`, which copies it into the repo as it is (say no if it holds a token), then the lines. `--yes` alone never does that; `--manage-shell-profile` does. Otherwise the lines are shown, to add by hand. |
| There isn't one | Asks whether to start one in the repo with just the lines; every machine applying the repo gets it. As above for `--yes`. |
| Encrypted, `modify_`, `symlink_` or `create_` | Shows the lines: a line can't just be added to those. |
| Another shell (fish) | Shows the lines in zsh's form and says to set it up as the tools' docs say. |

The lines are added before the apply, so the same `chezmoi apply` writes the profile with everything else.

## Applying everything

Setup checks every item, then shows the plan: what's where, and each script it will run again (a drifted or missing item's
script has its state cleared first, as a fix does). After one confirmation, `chezmoi apply` runs over the whole source
with the terminal, which also runs every script chezmoi hasn't run yet: on a new machine, all of them. Then every item is
checked again and the fleet file records it, and the status shows what's done and what's left: manual steps, and anything
that failed, with why.

**Files changed on this machine are never replaced unasked.** Setup is offered on machines that aren't clean too, so the
apply has no `--force` (unlike `hermitcrab fix`, whose confirmation names each file it overwrites). Recorded with chezmoi
v2.73.3, a plain apply treats two kinds of file differently:

| The file | `chezmoi status` | A plain `chezmoi apply` | What setup does |
| --- | --- | --- | --- |
| chezmoi wrote it, and it was changed since | `MM` | Asks (diff, overwrite, skip…) in a terminal; without one, fails at the question and leaves it | In a terminal, lets chezmoi ask: the apply runs without `--no-tty` so it can |
| It was here before chezmoi managed it (a `~/.zshrc` from before setup) | ` M`, with no `entryState` record | Replaces it **without asking** | Names it and asks first; a no applies nothing |

With `--yes`, or without a terminal, either kind stops the setup before anything is applied, naming the files (exit 1),
since nobody is there to choose. `--overwrite-local-changes` replaces them with the repo's version (`chezmoi apply
--force`). To keep yours instead, `chezmoi add` or `chezmoi merge` them into the repo first. If `chezmoi status` itself
fails, setup applies nothing, as it can't tell what would be lost.

`hermitcrab setup` exits 0 when everything is set up apart from manual steps, items that don't apply to this machine, and
items that wait on a person this session can't stand in for: official Python on Windows in a session that isn't elevated,
whose install manager an administrator installs once (`NeedsPerson`; see Toolchains). The closing summary names each of the
last kind with what that person runs, so exit 0 never hides one. One that's also drifted by another install of its runtime
(Homebrew's Python, say) still fails setup: removing that is a different job, which setup counts as left anywhere. It exits
1 when anything else is left, a prerequisite is missing, the apply failed, a file changed here would be replaced, or you
said no, and 2 when the repo can't be got
or loaded. Without a terminal and without `--yes`, it asks nothing and changes nothing.

