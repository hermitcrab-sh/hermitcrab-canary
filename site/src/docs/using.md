---
title: "Using HermitCrab"
navTitle: "Using HermitCrab"
order: 1
description: "The status screen, its keys and views, and the hermitcrab command line."
---

Run `hermitcrab` with no arguments in a terminal and it opens the status screen: every item in your spec, checked and
grouped by state, drifted first. The CLI below does the same jobs without the screen, for scripts.

## The status screen

Five panes: **[1] States** (counts per state), **[2] Repo** (the spec repo's files, with a mark on any file that has a
problem), **[3] Items** (the list), **[4]** the selected item (its state, kind, OSes, source, your note, and what a fix
would do) and **[5] chezmoi diff** for a dotfile. In a narrow terminal the list takes the full width and the detail
moves to a split below it. `v` switches the list to a board, one column per state.

## Keys

`?` shows every key and command, and `^p` opens the command palette, which finds any of them by name.

| Key | Does |
| --- | --- |
| `f` | Fix the selected item |
| `F` | Fix every item in the selected group |
| `⇧A` | Fix everything, after a confirmation |
| `d` | Dry run: what `chezmoi apply` would do |
| `␣` | Tick or untick a manual step or wish |
| `r` / `R` | Check the selected item again / check everything again |
| `a` | Add packages, toolchains or settings |
| `S` | Set up this machine: one `chezmoi apply` of everything, with a terminal |
| `s` | Save the repo: commit, then create or push to a remote |
| `x` | Take the selected package out of its package file, so other machines don't get it; press `x` again to confirm. It stays installed here |
| `del` | Remove the selected item from the spec (asks first) |
| `o` / `i` | Open the item's homepage / its package page |
| `/` | Filter the list: text in the id, `state:`, `kind:`, `backend:`, `stage:10` or `stage:none`; `-` before a word leaves those out |
| `:` | The command line, with completion |
| `^p` | The command palette |
| `v` | List or board view |
| `[` / `]` | Previous / next view |
| `L` | The Log |
| `,` | Settings, including the **1Password** row: ↵ there sets up 1Password |
| `g` | Get started with dotfiles |
| `?` | Keys and commands |
| `q` | Quit |

↵ on an item opens its menu, with the actions that need a terminal of their own: **Fix (install)**, **Uninstall…** and
**Undo…** (see [Removing and undoing](/docs/removing/)). On a dotfile that couldn't be checked because a chezmoi
template needs 1Password, ↵ opens this menu instead of the diff, with **Set up 1Password** (`p`) first, as Settings'
1Password row has (see [Using 1Password](/docs/setup/#using-1password)).

On a package for another OS (a Homebrew package on Windows, a WinGet package on a Mac or Linux), the menu also has
**Find its Windows package…** (`e`, named for this OS), which adds this OS's version beside it and links the two so they
show as one item ([Linked packages](/docs/adding-packages/#linked-packages-one-item-for-both-oses)), and **No Windows
version…** (`n`), which marks it as having none so it isn't looked for again; `n` on a marked one looks again. With more
than one, **Find Windows packages for all N…** (`E`, also on the status screen) reviews them all at once. See [A repo
made on another OS](/docs/adding-packages/#a-repo-made-on-another-os).

## The views

The TUI's views are along the tab bar's right: **Status**, **Spec**, **Log** and **Settings**. `]` goes to the next and
`[` to the previous, round the end, past Settings when there are no preferences to edit; `L` and `,` still go straight to
the Log and Settings, and `esc` back.

**Spec** shows the spec repo as HermitCrab reads it, without leaving HermitCrab. `[1] Files` lists the files
HermitCrab uses, found by the names the engine reads and writes rather than by looking around: `hermitcrab.yaml`; the
Brewfile and WinGet configuration and each profile's (`Brewfile.<profile>`, `configuration.<profile>.dsc.yaml`, for the
profiles the loader reads); mise's config as chezmoi names its source; and the chezmoi scripts HermitCrab writes (the
package and mise scripts, the toolchains' and each setting's `apply:` script). A file for another OS or profile is muted;
✓ marks one that applies here, `+` one not in the last commit and `~` one changed since, by the save step's rule (`git
status --porcelain`, the fleet file left out). `[2]` is the file with its lines numbered: the Status selection's lines on
the accent band (its Brewfile line, its WinGet resource, its `[tools]` lines, its entry in `hermitcrab.yaml`), found with
the parser that reads that file, and the uncommitted lines marked `+` (`-` where lines were taken out). Opening the view
shows the file holding the selection. `e` opens the file in your editor ([Where commands run](/docs/setup/#where-commands-run)),
and `r` reads the repo again. In a repo with profiles, `p` filters by profile
([Profiles](/docs/spec-repo/#profiles-one-repo-different-kinds-of-machine)).

## The command line

```text
hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile] [--overwrite-local-changes]
hermitcrab status [--source DIR] [--json [--verbose]]
hermitcrab prompt [--verbose]
hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
```

- **`setup`** takes a machine from nothing to set up, without the TUI: see
  [Setting up a clean machine](/docs/setup/).

- **`status`** checks every item and lists them grouped by state, with notes on anything that needs
  attention. It exits 0 when nothing needs fixing, 1 when something is drifted, missing or couldn't be
  checked, and 2 when the spec repo can't be loaded. `--json` puts the warnings and items on stdout.
  Read the JSON on both exit 0 and exit 1. An `ok` package can still have `updateAvailable` set to true.
  For apps that update themselves (`updatesItself`), `recorded` gives the package manager's version
  when `installed` comes from the app itself.
- **`status --json --verbose`** adds these fields to each item when available.
  - `detail` holds check output or diagnostics. For drifted or missing dotfiles, HC also asks chezmoi
    for a `diff`. **Check commands, output and diffs can contain secrets.** Review them before sharing.
  - Packages with version data include `pinned`. Where known, `index` names the
    version source and `indexUpdatedAt` gives its last refresh time.
  - `toolchain.installer` gives the chosen installer's status. `toolchain.others` lists other installs
    with `owner`, `what` and `remove` instructions. `needsPerson` identifies a required role such as `administrator`.
- **`prompt`** prints instructions for an agent to run status, verify the findings and report discrepancies
  without applying fixes. `prompt --verbose` asks for the detailed JSON report. Neither prompt runs checks.
- **`fix`** checks, then shows what `chezmoi apply` will do and the diff for each dotfile, then asks before
  applying, then checks the fixed items again. `--dry-run` stops after showing the plan; `--yes` skips the
  question. Without a terminal and without `--yes`, it changes nothing. It exits 0 when there was nothing to
  fix, the dry run's plan covers every selected item, or every fixed item checks ok afterwards; 1 when an item
  is still wrong: one it refused (it says why before the plan, and names it again after an apply), one whose
  check couldn't answer, or one the apply didn't fix, even if it fixed the rest; and 2 for a usage error or a
  spec repo it can't load. Items for another machine, manual steps and items already right don't count.
- The spec repo is chezmoi's source directory (`chezmoi source-path`), unless `--source` names another.

chezmoi asks before overwriting a file that was edited by hand, and with no terminal that question fails the
whole apply. So `fix` passes `--force` to chezmoi: you've already confirmed HermitCrab's plan, which says
"Overwrite ~/.zshrc with the source version, replacing the edits made on disk" for exactly those files.

HermitCrab uses the same home directory chezmoi does: `%USERPROFILE%` on Windows, `$HOME` elsewhere. (.NET's
own answer on Windows ignores `USERPROFILE`, so with it pointed elsewhere a fix would have aimed at a
different home than the one checked.)

On Windows, WinGet's configuration feature has to be on, or every WinGet package reports "check failed" with
winget's own message, "Extended features are not enabled". Turn it on once per machine with
`winget configure --enable`. It updates App Installer from the Microsoft Store, which can take several
minutes and may end with an "operation aborted" error (`0x80004004`) when the update closes winget itself;
the feature is on all the same.
Setup offers to turn it on with the other prerequisites, once per machine
([Setting up a clean machine](/docs/setup/)).
