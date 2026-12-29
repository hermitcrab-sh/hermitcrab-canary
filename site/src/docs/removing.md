---
title: "Removing and uninstalling"
navTitle: "Removing and undoing"
order: 8
description: "Removing items from the spec, uninstalling packages, undoing settings, opting in to Windows app cleanup, and starting over on a computer."
---

**Removing a spec item never uninstalls it.** Taking an item out of the spec and taking it off the machine are two different
things, and HermitCrab keeps them apart:

- **Removing from the spec** stops HermitCrab managing it: its line goes from `hermitcrab.yaml` and its native file (the
  Brewfile, the WinGet configuration, mise's config). That never uninstalls software or deletes a file from the machine:
  the package stays installed and the dotfile stays on disk; HermitCrab just stops checking them. In the repo, removing
  the last toolchain a chezmoi install script serves also deletes that script, since nothing uses it any more; a script
  another item still needs stays, and so does a package a remaining toolchain installs with (fnm or mise in the
  Brewfile), whose removal is refused, naming the toolchain. An item disappearing from the spec, by this or by an edit to
  the repo, never leads to an uninstall.
- **A package linked to another OS's** ([one item for both](/docs/adding-packages/#linked-packages-one-item-for-both-oses))
  asks which to remove: `y` only this OS's, `b` both, and no is still the default. The question names the one that would
  stay. Removing only this OS's takes the link off too, so the other is an item of its own again: on Windows the
  Brewfile line stays without its `# winget:` link, and on a Mac the Brewfile line goes and the WinGet package stays in
  the configuration. Both files change together or not at all.
- **Uninstalling** is a person's explicit choice, for one item at a time, from the TUI's Enter menu on a package or
  toolchain HermitCrab has seen installed. Apply, fix, setup and sync never uninstall these items automatically.
- **Windows app cleanup** has a collapsed group in Status Items and a **Cleanup** tab. Space toggles the same
  selection in both. Press `p` to preview, then `y` to apply. Appx affects the current account. Desktop
  Microsoft 365 (including bundled OneNote) and standalone desktop OneNote affect **all accounts and all
  languages**. Sync notebooks first. Fix all leaves these apps alone. Saving for review (`s`) or opting into automatic setup (`a`) changes the repo profile
  without removing anything now. Automatic setup includes `--yes` and skips manual-only apps. The standalone
  `hermitcrab debloat` picker asks before each removal.

Before a package or toolchain uninstall, the TUI shows exactly what will run: the command for each place the item came from, as the package
manager's own documentation gives it. For a toolchain that's its chosen installer's command only: other copies of the
runtime (another installer's, one on PATH) stay where they are, and the confirmation names each HermitCrab found, with
how to remove it, as the detail pane does.

| Installed by | What runs |
| --- | --- |
| Homebrew, a formula / a cask | `brew uninstall <formula>` / `brew uninstall --cask <cask>` |
| WinGet (a package, or .NET or a toolchain the official installer put there through WinGet) | `winget uninstall --id <id> --exact` |
| mise (a tool, or a toolchain through mise) | `mise uninstall <tool>@<version>`, the version its check saw installed |
| fnm | `fnm uninstall <version>` |
| rustup | `rustup toolchain uninstall <name>` (rustup itself stays) |
| The Python install manager | `pymanager uninstall <tag>`, which asks you to confirm itself (https://docs.python.org/3/using/windows.html: "The `--yes` option bypasses the confirmation prompt", so it isn't passed) |

Where there's no single safe command, nothing runs, and the TUI says so and shows the steps instead: Microsoft's `.pkg`
for .NET on a Mac (Microsoft's documented `sudo rm -rf /usr/local/share/dotnet/…/<version>` per version and `sudo pkgutil
--forget` for its receipts, linked to https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions?pivots=os-macos),
nodejs.org's and python.org's `.pkg`s, the dotnet-install script's `~/.dotnet`, and Mac App Store apps. Dotfiles,
settings, manual steps and wishes have no uninstall at all.

The question is short so it reads at a glance, the same for uninstall, undo and remove from the spec: what it removes in
one line ("Homebrew formula ripgrep 14.1.1"), each command on one line (the middle of a long one cut to `…`), one line on
how it runs, and the answers. Everything else is behind `i` (more), never shown by default: the other installs left in
place and how to remove each, the notes, the commands in full, a link. The box is as wide as that needs, up to 76
columns. After the uninstall runs, the terminal prints those notes again under the outcome.

The confirmation defaults to **No**. A yes runs it with a terminal, as [Set up this machine](/docs/setup/#where-commands-run)
does, because an uninstaller can ask a question or for a password (`sudo` in a cask's uninstall): in the terminal pane,
or handed over to the plain terminal when the pane can't be used. The commands are printed and run, stopping at the first
that fails, with how it went. When the pane is closed (or the TUI starts again) the screen opens with the outcome and,
when the uninstall worked, offers to remove the item from the spec too: kept there, the next apply would install it again.

## Undoing a setting

A per-user setting picked from the settings library (including choices from macos-defaults, WinUtil
and Win11Debloat) can be undone, and only as a person's choice, the way an
uninstall is: **Undo…** (`u`) in the Enter menu of that setting. Nothing else undoes one: apply, fix, setup, saving and
taking it out of the spec never do, nothing in a pulled change to the spec leads to it, and there's no `hermitcrab` verb
or flag for it. A setting written by hand has no Undo, since HermitCrab can't know what it changed.

Each tweak carries, as data beside its `check` and `set`, what it writes: on macOS the `defaults` domain and key and the
app its `set` restarts (`killall Finder`) or whether it activates the value (`activate`, with `unset`: the value macOS acts on while the key isn't set); on Windows each registry value, with WinUtil's `OriginalValue`, Windows' own
value (or none, where WinUtil removes it). Each slot, the name a saved value's file takes, is one plain file name (letters,
digits, `.`, `-`, `_`, never `..`), so a saved value can't land outside HermitCrab's undo folder.

HermitCrab knows a setting came from the library because the add screen records it: picking a tweak and adding it writes
`tweak: <its id>` on the item. Only a setting that records a tweak, with that tweak's `check` still, offers Undo; one
written by hand doesn't, even with a check copied from the library, and neither does a library setting whose check was
changed, since it may no longer be the same setting.

**Saved before it's set.** The chezmoi script a library setting gets first saves what's there, once, on this machine:
`~/Library/Application Support/HermitCrab/undo/<domain>.<key>` holds `defaults read-type`'s type and `defaults read`'s
value, or `absent` when the key wasn't set; on Windows `%LOCALAPPDATA%\HermitCrab\undo\<tweak>.json` holds each registry
value's kind and value, or that it wasn't there. Never in the spec repo: it's this machine's. Only the first set saves, so
running the script again, or a second tweak on the same key (the Dock on the left, then on the right), keeps what was
there before HermitCrab.

**What Undo runs:**

| Saved | macOS | Windows |
| --- | --- | --- |
| A value | `defaults write <domain> <key>` with `-bool`, `-int`, `-float` or `-string` and the value, by its saved type | `Set-ItemProperty` with its own kind (DWord, QWord, String, ExpandString) |
| A value it can't write back exactly | Nothing: a dictionary, array, data or date | Nothing: Binary, MultiString or another kind |
| Not set before | `defaults delete <domain> <key>` | `Remove-ItemProperty`, if it's there |
| Nothing (set before HermitCrab saved values, or on another machine) | `defaults delete <domain> <key>`: macOS's own default | WinUtil's `OriginalValue`, or `Remove-ItemProperty` where it has none |

**A saved value is never lost.** One HermitCrab can't write back exactly refuses the undo: nothing runs, and the question
says where the saved value is, to put back by hand. A saved file that can't be read is refused the same way. On Windows
the restore stops at the first error, and removes a value only if it's there. A restore that fails keeps the saved value,
so it can be tried again. Then the app the `set` restarted is restarted the same way (`killall Finder`), so the value takes effect; an app
that isn't running doesn't make the undo fail, it picks the value up when it starts. A keyboard or trackpad setting whose `set` activates the value (Key repeat rate and Delay until repeat from version 2, the Trackpad settings Click weight and Dragging from version 2) is activated the same way, with `activateSettings -u` and only when this account is the one signed in at the Mac's screen (asked of macOS's own `/usr/bin/stat` and `/usr/bin/id`); otherwise it applies at the account's next sign-in. Deleting a key and activating leaves the value live as it was, so for a key that wasn't set (or nothing saved) Undo writes `unset` first (an integer, or a boolean as for three-finger drag), activates it, then deletes the key. Once the value is back, the saved
file is deleted, so a later set saves afresh.

The question shows the exact commands and defaults to **No**. A yes runs them with a terminal, as an uninstall does (the
terminal pane, or the plain terminal as the fallback); afterwards the screen offers to take the setting out of the spec as
a separate question: kept there, the next apply sets it again.

## Starting over on this computer

`hermitcrab reset` puts this computer back to where HermitCrab's first
run begins: the next `hermitcrab` asks for the repo again, as on a new machine. Like an uninstall, it's only ever a
person's choice, for this computer only, and nothing else does it.

**What it deletes**, each path shown in full before anything happens:

- chezmoi's local repo, the source folder as chezmoi itself reports it (`chezmoi dump-config`), wherever it is. Deleted
  with `chezmoi purge`, pointed only at that folder and the cache.
- chezmoi's config file (`chezmoi.toml`, or `.yaml`, `.json`, `.jsonc`) and its state (`chezmoistate.boltdb`), one file at
  a time. Their folder goes too only when nothing else is left in it.
- chezmoi's cache folder, when it's chezmoi's own: one named `chezmoi` that isn't inside, and doesn't hold, the repo,
  chezmoi's config folder or HermitCrab's folders.
- HermitCrab's cache (the package index and remembered package matches), its preferences (`preferences.json`, with the
  repo's place) and `first-run.txt` (the setup questions asked once on a computer).

| | chezmoi, by default | HermitCrab's cache | HermitCrab's preferences and first-run.txt |
| --- | --- | --- | --- |
| macOS | `~/.local/share/chezmoi`, `~/.config/chezmoi/`, `~/.cache/chezmoi` | `~/Library/Caches/hermitcrab` | `~/Library/Application Support/HermitCrab/` |
| Linux | `~/.local/share/chezmoi`, `~/.config/chezmoi/`, `~/.cache/chezmoi` | `~/.cache/hermitcrab` | `~/.config/HermitCrab/` |
| Windows | `%USERPROFILE%\.local\share\chezmoi`, `%USERPROFILE%\.config\chezmoi\`, `%USERPROFILE%\.cache\chezmoi` | `%USERPROFILE%\AppData\Local\hermitcrab\cache` | `%APPDATA%\HermitCrab\` |

**What it never touches**, and says so: installed apps and tools (chezmoi and mise included), the dotfiles chezmoi
already wrote to the home folder, git's name and email, the GitHub sign-in, what's saved for undoing settings (no setting
is undone), HermitCrab's setup logs, and anything on GitHub. In chezmoi's config folder it deletes only chezmoi's own
config file and state: a key beside them (`key.txt`), any other file and any folder stay exactly where they are. So does
a key chezmoi's config names (`age.identity`, `age.identities`), wherever it is. The confirmation lists each kept path,
never its contents, and the result lists them again. A `cacheDir` that isn't chezmoi's own (`~/.cache`, say) is kept too,
with the reason, and the rest of the reset goes ahead.

**Work that may exist nowhere else.** Before asking, it checks the local repo for what deleting it would lose, and says
each in plain words: changes not committed, files git doesn't track (ignored ones too), commits on a branch that no
remote has, stashes, a repo with no remote at all, and a key inside the repo that isn't committed and pushed. Commits
counted as pushed are checked with the remote itself (`git ls-remote --heads`, read-only, with no prompt and a short
wait), by commit, not by branch name: only when the commits its branches are at now hold every commit here is nothing
lost. A remote that moved on since the last fetch is fine: its new commits are fetched as objects only, with no ref
changed, to see that they still hold this computer's. A remote that doesn't answer (offline included), says the repo
isn't there, no longer has a branch, or was rewritten (force-pushed), counts as "this may be the only copy". So does a
check that can't run. The remote is named by its name and host only, never its
URL. This computer's own `fleet/<host>.yaml`, as HermitCrab wrote it, isn't counted (it's listed as going); one HermitCrab
can't tell it wrote is.

**The question defaults to No.** With nothing to lose, `y` goes ahead. With work that may be lost, the screen says what
and how to keep it: save the repo in HermitCrab (`s`, which commits and pushes) for changes and commits, `git stash pop`
first for a stash, and a copy somewhere else for files git ignores and keys, which saving doesn't keep. Only typing
`reset` goes ahead.
`--yes` skips the question only when nothing would be lost; otherwise it refuses unless `--discard-changes` is given too.
Without a terminal and without `--yes`, nothing changes. Just before deleting, it looks again: anything to delete, or
work that may be lost, that wasn't on the screen stops it, with nothing changed.

**It stops and explains** when chezmoi's source folder is a link, isn't a git repo, sits inside another repo, or is the
home folder or holds it. With chezmoi not installed and nothing of HermitCrab's there, it says there's nothing to clear.
If something can't be deleted (a file in use on Windows), it says what was cleared and what's still there and exits 1;
running it again finishes the job. At the end it says that `hermitcrab` starts the first run, and that the repo on GitHub
is still there, but only when the remote confirmed it just before. For a completely blank start, delete the repo on
GitHub yourself.
