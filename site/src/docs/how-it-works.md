---
title: "How HermitCrab works"
navTitle: "How it works"
order: 1.5
description: "How HermitCrab checks your machine and uses chezmoi to fix drift."
---

**Each tool checks its own part of the machine.** HermitCrab uses `chezmoi apply` to fix drift in managed
packages, settings and dotfiles.

Optional Windows cleanup uses `Remove-AppxPackage` for the current account. Desktop Microsoft 365 and
standalone OneNote use Microsoft's Office Deployment Tool for all accounts and all languages. They require
administrator privileges and separate consent for automatic removal. Automatic cleanup follows the repo
profile to each Windows desktop, including setup with `--yes`.
Higher-risk apps always require manual confirmation.

HermitCrab can install its own prerequisites directly with your approval. These include the package manager, git
and chezmoi, plus optional WinGet configuration, the GitHub CLI and the 1Password desktop app and CLI. See [Setting up a clean machine](/docs/setup/).

| What | Checked by | Fixed by |
| --- | --- | --- |
| Dotfiles | `chezmoi status` / `diff` | `chezmoi apply`, which writes the file |
| Mac packages | `brew bundle check` | `chezmoi apply`, whose `run_onchange_` script runs `brew bundle` |
| Windows packages | `winget configure test`, plus `winget export` | `chezmoi apply`, whose script runs `winget configure` |
| Dev tools in mise's config | `mise ls` | `chezmoi apply`, whose script runs `mise install` |
| Toolchains | The chosen installer's own tool, then a search for every other install | `chezmoi apply`, which runs the installer's script |
| Settings | The item's own `check` command | `chezmoi apply`, which runs the setting's script |
| Fonts in the repo's `fonts/` | Each file against the installed one, and on Windows the registry | `chezmoi apply`, whose script installs them for this user |
| Manual steps and wishes | Ticks in this machine's fleet file | A person |

## Why chezmoi can't do the checking

chezmoi knows two things:

1. **The files it manages:** whether `~/.zshrc` on disk matches its source. That's what `chezmoi status`,
   `diff` and `verify` report, and it's why dotfiles *are* checked through chezmoi.
2. **The scripts it has run:** for each `run_onchange_` script, a hash of the script's contents from the last
   time it ran (in its `entryState` bucket; `run_once_` scripts are tracked in `scriptState`).

It has no idea whether a package is actually installed, or whether a setting is still set. For example:

- Your Brewfile lists `ghostty`, and a `run_onchange_before_install-packages.sh` runs `brew bundle`.
- You uninstall Ghostty by hand.
- `chezmoi status` reports **nothing**: no managed file changed, and the script's contents are the same. A
  `chezmoi apply` would do nothing either.
- Only `brew bundle check` notices that Ghostty is gone.

The same goes for settings: chezmoi can *run* the script that maps Caps Lock to Escape, but it can't tell
you that macOS reset the mapping after an update. Only the item's own `check` command can.

Catching exactly this kind of drift, the kind no single tool reports, is what HermitCrab is for.

## How a fix gets past `run_onchange_`

Because a `run_onchange_` script only re-runs when its *contents* change, `chezmoi apply` alone won't
reinstall the hand-uninstalled Ghostty. So a fix for a drifted package or setting first deletes that script's
entry from chezmoi's state, then runs `chezmoi apply` on just that script. The check side knows a fix is
needed; chezmoi still carries it out.

Which entry to delete, as tested with chezmoi v2.73.3:

| Script | Tracked in | Deleting it |
| --- | --- | --- |
| `run_onchange_…` | `entryState`, keyed by the script's target path | makes `chezmoi status` show it pending (` R`) again |
| `run_once_…` | `scriptState`, keyed by a hash of its contents, with its name | makes it run once more |
| `run_…` | nothing | not needed: it runs on every apply |

Deleting the `scriptState` entry of a `run_onchange_` script does nothing. A script that fails isn't recorded
as having run, so a failed fix is simply pending again next time.

Which script fixes what:

- **A setting:** the one its `apply:` names, by its path in the source repo
  (`.chezmoiscripts/run_onchange_caps-to-escape.sh`).
- **A package:** the scripts in the source repo that mention `brew bundle` (Homebrew), `winget configure`
  (WinGet) or `mise install` (mise; only this OS's script, `.ps1` on Windows and the other elsewhere). If there's
  none, HermitCrab says so instead of guessing. A mise tool also applies `~/.config/mise/config.toml`, because
  `mise install` installs what the config on disk lists; the fix writes the config in a run before the script's (see
  below), and the fix's preview shows what writing it would change.
- **A toolchain:** as a package when its choice is mise's config or the WinGet configuration; otherwise its installer's
  own script (`.chezmoiscripts/run_onchange_after_install-<runtime>-<installer>.sh.tmpl`). An installer that needs an
  administrator password, and a toolchain whose only drift is another install, aren't run: see [Toolchains](/docs/toolchains/).
- **A dotfile:** `chezmoi apply ~/<path>` for that file alone.

chezmoi doesn't create a missing folder above a file it's told to apply: `chezmoi apply ~/.config/mise/config.toml` on
a machine with no `~/.config/mise` fails with "no such file or directory" ("The system cannot find the path specified"
on Windows). So when folders above a dotfile, or above mise's config, aren't in the home folder, the fix names them
too, outermost first, with `--recursive=false`: `chezmoi apply --force --recursive=false ~/.config ~/.config/mise
~/.config/mise/config.toml`. That makes each folder alone, not everything the source has in it, and the commands
HermitCrab shows, the apply and the preview's dry run all name the same folders. Only a folder that isn't there at all
is named: one that is there, in any form, is left as it is, and so is everything above it. When every folder is there,
the apply is the plain one.

It doesn't use `chezmoi apply --parent-dirs`, which applies every folder above the file, including those already there.
Tested with chezmoi v2.73.3: a symlinked `~/.config` was replaced with an empty folder, and a `private_` folder that
was `0755` on disk was changed to `0700`, neither of which the fix had said it would do. An `exact_` folder's files
that chezmoi doesn't manage were kept either way. `--parent-dirs` is also new in chezmoi v2.53.0 (October 2024), and an
older chezmoi fails on it; `--recursive` was already in v2.10.0.

chezmoi applies the targets it's named in path order, and ignores a script's `before_` and `after_` while it does: with
chezmoi v2.73.3 and v2.75.0, `chezmoi apply ~/.config/mise/config.toml ~/.chezmoiscripts/install-mise-tools.sh` ran
mise's `after_` install script before it wrote the config, in whichever order the two were named, since
`~/.chezmoiscripts` sorts before `~/.config`; `mise install` found nothing to install, and the apply still succeeded.
A whole `chezmoi apply` keeps the order. So a fix with both files and scripts is separate chezmoi runs: the `before_`
scripts, then the files, then the other scripts, each run deleting its own scripts' state entries just before it
applies them. A fix of only files, or only scripts, is one run, as before. The first run that fails stops the fix, with
every run's output kept, and a script that didn't run keeps the state it had, so it isn't counted as run. The fix's
steps, and the commands HermitCrab shows for them, are listed in the order they run.

mise itself is installed the same way, never by HermitCrab directly. Settings › mise › **i**, offered only while mise
isn't found, adds mise to the spec as a mise toolchain would (the Brewfile on macOS and Linux; on Windows mise's own
install script and a config for it to render beside, since `jdx.mise` fails inside `winget configure`), then runs the
fix of that one item in the terminal pane, as **Set up this machine** does ([Where commands run](/docs/setup/#where-commands-run)),
and comes back to Settings so the backends are found afresh. It asks first, showing each file it will add or change and the exact commands.

On Windows, without an administrator or Developer Mode, WinGet can't link mise into `%LOCALAPPDATA%\Microsoft\WinGet\Links`;
it puts the package's own folder (`WinGet\Packages\jdx.mise_…\mise\bin`) on the user's PATH in the registry instead,
which a script already running doesn't see. So mise's script looks in `~\.local\bin`, the Links folder and the
registry's Machine and User PATH (expanded, after the script's own PATH) before it decides to install, and again
after. winget's exit code counts only when mise still isn't found: a second run's `winget install` exits
-1978335189 (nothing newer to install), which is no failure once mise is found. If WinGet says mise is installed and
it still can't be found, the script says so, lists every folder it looked in, and fails. A repo whose script is exactly
one an earlier HermitCrab wrote gets the current one when **i** installs mise, uncommitted, and the question says so; a
script someone changed is left alone. Either way, when the apply fails but mise is then found on the PATH a new shell
gets, the apply runs once more with that PATH, once only, and a failure with mise there says its tools failed rather
than that mise wasn't installed. fnm's toolchain script, the other tool WinGet installs as a portable package, reads
the registry's PATH the same way before it gives up, and HermitCrab's own checks look in both packages' folders too.

### What a fix shows while it runs

From the moment `f` is pressed (and `F`, `⇧A` after its yes, `:fix` and the Enter menu's fix), every item the fix
covers shows the spinner in place of its glyph, and its detail says where the fix is: working out what to run,
waiting for another fix to finish, fixing (with how long so far), then checking it again. While `chezmoi apply` runs,
the detail shows its latest three lines, cleaned as the Log cleans them; the Log (`L`) has all of it.

chezmoi runs one at a time. While one `chezmoi apply` runs, a second chezmoi can't read its state: it gives up after
about a second with "timeout obtaining persistent state lock". So fixes queue in the order they were asked for, and
working out a fix waits its turn too: a second `f` shows as waiting until the first fix and its check are done.
Pressing `f` again on an item that's being planned, waiting or fixed does nothing more. Quitting while a fix runs
works as it always has.

When the fix ends, its items are checked again, and each detail keeps how it went until that item's next check or
fix: fixed; finished but still not right, with what's wrong; or failed, with the reason and chezmoi's last lines.
`f` on an item it can't fix says why, on the item and in the message line: it can't be checked here, there's nothing
to fix, it needs an administrator or a terminal, or no script fixes it. When only a terminal can fix it, the item
says which key does: `↵ f`. A built-in Windows administrator setting is fixed only by its own `f`, after its own yes;
`F`, Fix all and `hermitcrab fix` leave it out and say so.

The detail pane puts these first. Right after the item's state line come the fix's progress or outcome, while there is
one, and then why the item needs attention (such as "It needs administrator approval: … press f on it"), before the
longer lines: the check, its output, the apply script and the rest. The narrow layout's detail has the same order under
its title, so neither has to be scrolled to see how a fix went.

## Item states

Every item ends in one of six states:

| State | Meaning |
| --- | --- |
| **drifted** | Present, but different from the spec: a dotfile edited by hand, a setting changed back, the wrong version. |
| **missing** | Should be there and isn't. |
| **check failed** | The check couldn't produce an answer: the tool isn't installed, it timed out, or its file is broken. |
| **manual** | A manual step or wish nobody has ticked on this machine yet. |
| **can't check here** | Doesn't apply to this OS or profile, needs a desktop session and this is SSH, or its backend is turned off. |
| **ok** | Matches the spec. |

"Can't check here" is decided **before** any command runs, from the item's `os` and `profiles` lists, which
platforms its package manager runs on, `session: local`, and whether its backend is turned off in Settings. So it
always says why, and it's never a failing command in disguise.

A broken check is neither drift nor "not applicable", and calling it either would be dishonest. The status screen
shows a failed check in its ⊘ "can't check" group with the reason, so the screen has five groups; `hermitcrab status`
and `--json` keep all six states.

### Installed but not in the setup

The Status view also lists what this machine has installed that the setup doesn't have: a group at the end of the
Items list, **Not in setup**, with a line for it in the States pane. It isn't a state. Nothing in it counts as drifted
or missing, it isn't in the tab badges, `F` never touches it, `hermitcrab status` doesn't report it or change its exit
code, and the fleet file doesn't record it as a result.

The package managers are asked once the checks are done, never before, so neither the first screen nor a check waits
for them. Until they answer, the group and its States line say they're looking. HermitCrab asks:

- Homebrew: `brew info --json=v2 --installed`, which reads Homebrew's own files, with its auto-update off. It lists
  the formulae installed on request (not those installed as another's dependency) and every cask.
- WinGet, on Windows: `winget export --include-versions`, into a temporary file deleted afterwards. A program no
  WinGet source has isn't in the export, so WinGet couldn't install it again; the group says how many there are in one
  line, without listing them.
- mise: `mise ls --global --json`.

It leaves out anything the repo already has in any form:

- a package any of the repo's files lists, for any profile or OS, matched the way the Add screen's search says
  "already in": the same package manager and kind, by any of its names (a tap's formula by its short name, aliases,
  old names);
- either half of a linked pair (`brew "awscli" # winget: Amazon.AWSCLI`);
- what a toolchain brings: its installer (mise, fnm, or a WinGet package such as `Rustlang.Rustup`), its mise tool,
  and Homebrew's own copies of its runtime (`node`, `node@22`);
- on Windows, mise's own WinGet package when the repo has mise tools, since the mise script installs it;
- the parts of Windows a draft leaves out too, and HermitCrab itself.

HermitCrab's prerequisites (git, chezmoi, the GitHub CLI, mise) are listed like any other package: a draft lists them,
and a repo that doesn't wouldn't install them on a new machine. A package the repo has only for another profile isn't
listed; the group's detail names it with its profile, and it already shows under Can't check here.

`↵` on a package offers:

- **Add to the setup**: the Add screen at that package, as if it had been picked from the search, including its offer
  of the other OS's package. The files are written and left uncommitted, as with any add.
- **Leave it out on this machine**: it moves to **Left out here**, and `↵` there brings it back.
- **Open its homepage**, only when the package manager's own output named one. Nothing is looked up for it.
- **Uninstall**: the same question and command as uninstalling an item, run in the terminal pane.

Under a `/` filter, both headers count what the filter leaves of all they have, as the state groups' headers do:
**Not in setup (1 of 3)**, **Left out here (0 of 2)**.

The detail shows the tool that installed it, its version, its homepage when known, and that the setup doesn't have it.
What's left out is kept in this machine's `fleet/<host>.yaml`, by kind:

```yaml
left-out:
  cask:
  - zoom
  formula:
  - wget
```

An older HermitCrab reads that file with a warning that it doesn't know `left-out`, never an error, and drops the key
when it next writes the file.

The package managers are asked again after `R`, a fix, or a check of a package or toolchain. After an add, a removal or
an uninstall, the reloaded screen shows the last answer, marked "looking again", until the next one. A package manager
that fails is a line in the group saying which and why, and the others' packages are still listed. Names and versions
are made printable before they're shown. The Status list can't select several rows, so packages are added one at a
time. These packages have no stage: the group stays at the end when the list is grouped by stage, their stage column is
blank, and the `/` filter's `stage:none` finds them where `stage:10` doesn't.

## Stages on the status screen

A staged item shows its stage on the status screen. In the Items list it's a column between the id and the kind:
`stage 10` where the list has room, `s10` where it's narrow, and blank for an item without a stage. A repo with no stages
has no column at all. The id comes first: where even `s10` would leave the id too short to read, the column goes, as
the kind column does in the narrow layout. A linked pair (a Homebrew package and its WinGet package) shows this OS's
stage, or the other's when only that one has one, and the detail pane's `stage` line says when the two differ
(`10 · its windows package has 20`). Setup stages an item by its own stage only, so a pair whose stage comes from the
other OS's half alone is listed, grouped and filtered under that stage, but setup on this OS installs it with the
unstaged items, and its detail line says so (`20, from its windows package; setup here doesn't stage it`). Give both
halves the stage to have both OSes install it there. The board's cards end their second line with the stage.

Settings › **Group status by** › stage groups the list by stage, in the order setup runs them, with the items that have
no stage last. Grouping by kind and backend work the same way: the items that need attention come first in each group,
`F` fixes the selected group (`Fix all stage 10`) and the headers count what the filter leaves. The setting is saved
as `"groupBy": "state"` with `"groupByStage": true`, so an older HermitCrab still reads the file, grouping by state.
The `/` filter takes `stage:10` (that stage exactly, so `stage:1` isn't stage 10; a linked pair answers to either
OS's stage) and `stage:none`.

## Each tool's quirks

These came from recording each tool's real output:

| Tool | Quirk | What HermitCrab does |
| --- | --- | --- |
| `brew bundle check` | Without `--no-upgrade`, an outdated package reads the same as a missing one. | Passes `--no-upgrade`, so outdated counts as ok: a Brewfile doesn't pin versions. |
| `brew bundle check` | Everything goes to stderr, mixed with warnings about the machine's own packages. | Reads only the `→ … needs to be installed` lines. Exit 1 with none of those means brew itself failed. |
| `winget configure test` | Says only "in" or "not in" the described state, so it can't tell missing from wrong-version. | When something isn't in state, also runs `winget export --include-versions` to see what's actually installed. |
| `winget configure test` | With nobody signed in to the PC's desktop, every package fails with a COM error, `0x8000401A` ("the configured identity is incorrect"), and has no verdict. The output's first line is only the first package's header, and the reason comes after each package's Module and Settings and the agreement paragraph. | Says in plain words that WinGet can only check packages while someone is signed in to this PC's desktop. Any other failure shows the first line after the agreement paragraph that carries the error, past WinGet's generic "The configuration unit failed" and its pointer to the log. WinGet's whole output stays in the item's detail. |
| `chezmoi status` | Exits 0 even when files have drifted; `chezmoi verify` exits 1 but names no file. | Reads each line's second letter (what `chezmoi apply` would do): `A` is missing, `M` or `D` is drifted, and a file not listed is ok. Scripts are excluded. |
| `fnm list` | Every line starts with `*`; which version is current is only colour, on a terminal. `fnm current` fails without `fnm env` in the process. | Reads `fnm list`, whose `default` alias says the default. |
| `which -a` | Lists every copy, including one per shell's `fnm_multishells` directory. | Groups copies by who owns them. |
| `pkgutil --pkg-info` | Exits 1 with "No receipt for … found" when the `.pkg` was never installed. | Not there, not a failed check. |
| `mise ls --global --json` | Answers for the config on **disk**, which may differ from the repo's. A requested version that isn't installed is listed with `installed: false`; a tool the config doesn't ask for isn't listed at all. | Compares each tool's `requested_version` with what the repo's config asks for: same and installed is ok, not installed or not listed is missing, another version is drifted. Runs from the home directory, so a project's `mise.toml` doesn't count. |
| A setting's `check` on Windows | Runs in PowerShell, where unquoted `echo not set` prints two lines. | Starts PowerShell with `-NonInteractive -OutputFormat Text`; quote your strings. |
| `winget search` | No structured output. Redirected, it sizes columns to the widest cell and cuts nothing; Source is left out with `--source`. Nothing found is exit 0x8A150014 with "No package found matching input criteria." An msstore package's version is `Unknown`. | Reads the table by its header's positions, as `winget list`; a cell cut short with `…` is skipped. Nothing found is an empty answer, not a failure. |
| `brew search` | Redirected, prints formulae, a blank line, then casks, with no headings; nothing found is exit 1 with "Error: No formulae or casks found". | Runs `--formula` and `--cask` apart, and reads a line without a space as a name. |
| `mise registry --json` | Leaves `description`, `url` and `aliases` out when a tool has none. Constructed from mise's source; not yet recorded against a real mise. | Reads each as optional, and falls back to the plain table when `--json` is refused. |

## Package versions

For each installed Homebrew formula or cask, each WinGet package and each mise tool, HermitCrab also shows the version installed
and the newest its package manager knows of, and marks it **↑** when there's an update. Other Brewfile entries
(`mas`, `vscode`, `whalebrew`) get no versions. An available update is information, not a state: the Brewfile
doesn't pin versions, so an outdated package stays **ok**. A WinGet resource that pins `settings.version` is
different: installed at another version, it is **drifted**, as before. So is a mise tool whose config on this
machine asks for another version than the repo's. Nothing is installed or upgraded.

| Tool | Read with | Notes |
| --- | --- | --- |
| Homebrew | `brew info --json=v2 --installed`, beside `brew bundle check` | Its per-package `outdated` is what `brew outdated` says. Only the Brewfile's entries are shown, not their outdated dependencies. For a cask that updates itself (`auto_updates`) and installs exactly one app, the installed version is the app's own, since Homebrew's record stays at what it installed. It's the app's `bundle_short_version`, or the cask's way of writing it when that, the build (`bundle_version`) or the two together match the newest or recorded version. It's called up to date only when it matches the newest: when it doesn't and Homebrew doesn't count it outdated, both versions are shown without a verdict. Any other (a command, a `.pkg`, several apps, or an app with no usable version) shows Homebrew's record, and says so. `hermitcrab status --json` marks both `updatesItself`, and gives the record as `recorded` when `installed` is the app's own. |
| WinGet | `winget list`, beside `winget configure test` | Read as text (there's no structured output): columns from the header, which must be in English. |
| mise | `mise outdated --json`, beside `mise ls` | Lists only tools with a newer version **within what the config asks for** (`node = "22"` stops at 22.x), as `mise upgrade` would install; a tool it leaves out is up to date. It asks each tool's source, through mise's cache, so offline the newest is unknown and the check stands. |

"Newest" is only as fresh as the package manager's index. For Homebrew that's its last `brew update`, which the
detail pane shows as a date (the newest of `.git/FETCH_HEAD` and the API files in its cache); HermitCrab never
runs `brew update` itself. For winget the time of its last source refresh isn't known, and the detail pane says so.
