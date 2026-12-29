# How HermitCrab works

**Each tool checks its own part of the machine.** HermitCrab uses `chezmoi apply` to fix drift in managed
packages, settings and dotfiles.

Optional Windows cleanup uses `Remove-AppxPackage` for the current account. Desktop Microsoft 365 and
standalone OneNote use Microsoft's Office Deployment Tool for all accounts and all languages. They require
administrator privileges and separate consent for automatic removal. Automatic cleanup follows the repo
profile to each Windows desktop, including setup with `--yes`.
Higher-risk apps always require manual confirmation.

HermitCrab can install its own prerequisites directly with your approval. These include the package manager, git
and chezmoi, plus optional WinGet configuration, the GitHub CLI and the 1Password desktop app and CLI. See [Setting up a clean machine](#setting-up-a-clean-machine).

```mermaid
graph LR
  subgraph Check["Check: is the machine right?"]
    C1[chezmoi status / diff] --> D[Dotfiles]
    C2[brew bundle check] --> P1[Mac packages]
    C3[winget configure test + export] --> P2[Windows packages]
    C6[mise ls] --> P3[Dev tools in mise's config]
    C7["the chosen installer (mise / fnm list / WinGet / its probe), then every other install"] --> T[Toolchains]
    C4[the item's check command] --> S[Settings]
    C8["each file's contents, and Windows' registry"] --> O[Fonts]
    C5[fleet file ticks] --> M[Manual steps and wishes]
  end
  subgraph Fix["Fix: make it right"]
    A[chezmoi apply] --> F1[writes dotfiles]
    A --> F2["runs run_onchange_ scripts → brew bundle / winget configure / mise install / fnm install / dotnet-install / the fonts script / setting scripts"]
  end
```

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
  administrator password, and a toolchain whose only drift is another install, aren't run: see [Toolchains](#toolchains-who-installs-a-runtime).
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
fix of that one item in the terminal pane, as **Set up this machine** does ([Where commands run](#where-commands-run)),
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
one, and then why the item needs attention (its summary, such as "It needs administrator approval: … press f on it"),
before the longer lines: the check, its output, the apply script and the rest. The narrow layout's detail has the
same order under its title, so neither has to be scrolled to see how a fix went.

## The item kinds

The spec (`hermitcrab.yaml`) lists eight kinds of item:

| Kind | Listed in | Checked by | Fixed by |
| --- | --- | --- | --- |
| `package` | The Brewfile, the WinGet configuration or mise's config, with optional setup in the spec | `brew bundle check` / `winget configure test` / `mise ls` | `chezmoi apply`, which runs the package script |
| `dotfile` | chezmoi's source; the spec only adds a note | `chezmoi status` / `diff` | `chezmoi apply` |
| `setting` | The spec | The `check` command: exit 0 means in place | The `apply` script through chezmoi, or explicit approval for built-in administrator settings |
| `manual` | The spec | A tick in this machine's fleet file | A person |
| `wish` | The spec | A tick in this machine's fleet file | A person, until it's automated and becomes a `setting` |
| `toolchain` | The spec, plus mise's config or the WinGet configuration when that's who installs it | The installer's own tool, then a search for other installs | `chezmoi apply`, which runs the installer's script |
| `folder` | The spec; Windows only | Where Windows records the folder, or Dropbox's `info.json` | `chezmoi apply`, which runs the folders script; Dropbox's, a person |
| `font` | The repo's `fonts/` folder; the spec only adds a note, an `os` or `profiles` | Each file against the one in the user's fonts folder, and on Windows the registry | `chezmoi apply`, which runs the fonts script |

`a` on the status screen, **Add packages, toolchains or settings** (also in What's next and the command palette), adds
any of them but dotfiles without editing a file by hand. Its kinds are in the order a new machine usually needs them:
Package, Toolchain, Setting, Folder, Font, Manual, Wish, and it opens on Package. A setting has two paths, as a package's search
does: first **Pick from the library**, which opens the settings library (ready-made settings for this OS, with their
check and set commands, from the library, `src/HermitCrab.Engine/Library/library.json`; `/` opens it too), and then **Write your own**,
the blank form with its check and set. What either saves is an ordinary `setting`. Linux has no library yet, so there
it's only Write your own.

**Windows settings.** Open **Add item → Setting → Pick from the library**. Each row covers one setting.
Search for words like `ads`, `Bing` or `spyware`. **All settings** shows the whole library, **Configured** shows
settings already in the spec and **Needs attention** shows mismatches, unreadable or protected choices and conflicts
during a preset preview. Choose a category in the sidebar or use the arrows beside its name on narrow screens.

- **Tab** moves between search, results and categories. Use **↑↓** or **PgUp/PgDn** to move, **Enter** to leave
  categories and **/** to return to search. With nothing checked, **Enter** on a new setting still opens the
  single-setting form with its commands. **Write your own** and the existing item editor are still available.
- In results use **←→** or **Choice** to pick a value and **Space** or the checkbox to include it. Checked rows
  stay selected across searches. Unchecking cancels a proposed change and keeps any saved preference.
- Choose **Win11Debloat Recommended** (`p` outside search) for a preview of the supported settings from
  [Raphire/Win11Debloat](https://github.com/Raphire/Win11Debloat). Read the limits, then choose **Customize**.
  New suggestions start checked. Conflicts show **Keep** until you explicitly check a replacement. The preset
  hides the Recall pin and leaves snapshot capture unchanged. App removal is separate. No upstream scripts run.
  See the [Windows settings inventory](windows-settings.md) for coverage and limitations.
  **Esc** leaves the preset and restores your earlier selections.
- Choose **Review** (`r` outside search) to see every selected change, including ones hidden by filters.
  **Esc** returns to editing. Only **Save to profile** (`y`) writes the reviewed choices. Each becomes a pinned
  Windows setting in `hermitcrab.yaml`, scoped to this machine's profile when present, otherwise shared.
  In a repo with profiles, choose this machine's profile before saving. Two profiles can choose the same value
  independently. The checklist keeps shared entries, custom scripts and modified checks intact. Replacements
  keep their original id. The single-setting form adds a shared entry and the ordinary editor names shared scope.
  Save and sync the repo as usual to share it with other machines. The status screen checks for drift. Use
  `f` to fix it later. Device settings and protected account policies require individual administrator approval.
- **Optional one-time precaution.** Before applying changes, open **Create a restore point** in Windows and
  choose **Create**. This step is separate from profile settings. HermitCrab does not create a restore point.

Opening the Windows library reads only built-in checks in bounded PowerShell batches. On macOS the named
choices are checked in one `/bin/sh` call. **Current** shows the matching value even when the search names
another choice. **Unknown** means no choice matched. **Unavailable** means the read failed. Reopen the
library to refresh it. Neither browsing nor saving applies any change to Windows.

The picker compares that result with the usual Windows 11 default and explains when to pick each option.
Defaults can vary by build, hardware and policy. They are independent of the value saved for Undo.
For example, [Task View](https://winhance.net/docs/features/customizations/taskbar.html) is normally shown
even though WinUtil's rollback hides it. Both Sticky Keys presets leave the feature and shortcut off.
They differ in the [feedback, locking and two-key flags](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-stickykeys).

The library also has 28 Windows preferences defined in `local_windows()` in `tools/update-tweaks.py`.
Each writes a single DWORD under the current user's registry hive and has two or three choices sharing one Undo snapshot.
These include File Explorer options (hidden files and protected operating system files among them), app and system colors,
the taskbar behaviors in Settings › Personalization › Taskbar, the Run dialog and Snap layouts.
Some depend on Windows 11, the display hardware or snapping being enabled. The check reads the stored preference.
Explorer and open apps may take until the next sign-in or relaunch to show the change.

A few need more than Windows 11:

- **Taskbar apps on multiple displays** and **Combine buttons on other taskbars** only matter while the taskbar shows on all displays.
- **Smaller buttons** needs Windows 11 24H2 with the June 2025 update (build 26100.4484) or later.
- **Run dialog (Win+R)** needs Windows 11 25H2 or 26H2 with the November 2026 update (builds 26200.10075 and 26300.10075)
  or later, and Microsoft turns it on gradually, so Settings may not show the toggle yet. On a PC without the new dialog,
  the value is ignored and Win+R keeps opening the classic one, while the picker still reports the stored **Modern**.
- **Share any window** has more than on and off on newer builds, which can limit it to some apps. Those read as **Unknown**.

Automatic hiding of the taskbar isn't in the library: Windows keeps it inside a binary value (`StuckRects3`), not a DWORD.
Use `python3 -I tools/update-tweaks.py --local-only` to regenerate those choices without refreshing either upstream source.

On macOS, `local_macos()` adds two settings with named choices under Keyboard, **Key repeat rate** (`KeyRepeat`) and
**Delay until repeat** (`InitialKeyRepeat`), found by searches such as "key repeat", "keyboard speed", "repeat rate" and
"repeat delay". Each is one integer in `NSGlobalDomain`, in units of 1/60 s (2 repeats every 33 ms, 25 waits 417 ms, as
measured on macOS 26.6 and 27), written with `defaults write … -int`, and its choices are positions of the slider in
System Settings › Keyboard, in the slider's order:

| Setting | Choices (value, time) | macOS default (not set) |
| --- | --- | --- |
| Key repeat rate | Slow (120, 2000 ms), Medium (30, 500 ms), Standard (6, 100 ms), Fast (2, 33 ms), Faster than Settings (1, 17 ms) | 83 ms |
| Delay until repeat | Long (120, 2000 ms), Medium (68, 1133 ms), Standard (25, 417 ms), Short (15, 250 ms), Shorter than Settings (10, 167 ms) | 500 ms |

The rate slider's other stops (90, 60, 12) and the delay's (94, 35) aren't offered, and neither is the rate's Off.
The last choice of each goes one step past the slider, which System Settings can't set; a delay that short can repeat a
key on an ordinary tap. A fresh Mac has neither key, and then repeats every 83 ms after 500 ms (5 and 30, `IOHIDSystem`'s
own defaults), which no choice gives, so the picker names the default by its time. Opening the library (which reads
these choices' checks in one `/bin/sh` call, and which keys aren't set) shows **Current 83 ms (not set)** for a key that
isn't set; a value no choice names, such as one of the stops not offered, reads **Unknown**. Where press-and-hold shows
accents for a held letter, that letter doesn't repeat at any rate: **Key held down behavior** (`ApplePressAndHoldEnabled`),
also under Keyboard, turns that off.

**When it takes effect.** `defaults write` only saves the value: macOS reads it at the next sign-in. So the newest
version of each choice then runs Apple's `activateSettings -u` (in `SystemAdministration.framework`), which applies the
account's saved keyboard and trackpad values at once, as System Settings does. It applies them to whoever is signed in at
the Mac's screen, whichever account runs it, so the script runs it only when that's the account running the script
(`/usr/bin/stat -f %Su /dev/console` is `/usr/bin/id -un`). Both are named by their paths: with Homebrew's coreutils first
on PATH, a bare `stat` is GNU's, which doesn't read `-f %Su` that way, so activation would never run. Over SSH, or from an
account that isn't the one signed in at the screen, the value is saved and applies at that account's next sign-in. The
tool is undocumented, so one that's missing or fails leaves the value saved, and the setting doesn't fail. Undo does the
same after it writes back what was saved. Deleting a key and activating leaves the value live as it was, so for a key
that wasn't set Undo first writes macOS's own value (5, or 30) and activates it, then deletes the key: the keyboard is at
macOS's default at once, and the key isn't set. Version 1 of each choice (published before this) writes the value only,
and its Undo writes back or deletes only, so both apply from the next sign-in. Version 2 activated by a bare `stat` and
`id`; version 3 names macOS's own, and is otherwise the same. A repo that pins an earlier version is offered the newest
(`v` in the item's ↵ menu, as for any newer library version), and taking it changes the script and, if the item's note is
still the old version's title, the note too (version 1's titles gave the wrong times). Undo always uses the line with the
paths, whichever version is pinned. A HermitCrab from before version 2 skips versions 2 and 3, since it doesn't know
`undo`'s `activate` and `unset`, and keeps using version 1.

**A changed script runs again.** A setting's script is a `run_onchange_` script, and a newer version changes it, so
`chezmoi status` reports it as ` R` until chezmoi runs it here, while its check (the same as before) already passes on a
Mac whose saved value matches. So `f` on such a setting runs its script although it's in place, and **Set up this
machine** (`S`, `hermitcrab setup`) applies when a script of one of this machine's spec items is waiting, naming each,
with nothing else to do; this is what makes a moved setting take effect on another machine that pulls the change. Setup
says each one's script hasn't run here yet in its current version, which is also true of a script chezmoi never ran on
this machine, such as on a second Mac whose value was already right: setup runs it once, and then has nothing to apply.
A plain `run_` script runs on every apply, so chezmoi always reports it, and it doesn't count: otherwise setup would
never again have nothing to apply. A setting in place whose script isn't waiting still has nothing to fix, and an item
whose script chezmoi never ran here isn't counted as drifted for it: a machine set up another way would otherwise show
noise.

On macOS the library's Trackpad settings from macos-defaults that `defaults write` only saves are activated the same
way, from version 2: **Click weight** (`FirstClickThreshold`, Light 0 and Firm 2), **Dragging without drag lock**
(`Dragging`), **Dragging with drag lock** (`DragLock`) and **Dragging with three finger drag**
(`TrackpadThreeFingerDrag`), all in `com.apple.AppleMultitouchTrackpad`. `with_activation()` in `tools/update-tweaks.py`
adds the activation, `unset` and a description to what upstream gives, so a refresh keeps them. Measured on macOS 26.6
in a virtual machine, as the HID system's parameters (`HIDParameters` on `IOHIDSystem`, and each HID service's
`HIDEventServiceProperties`) show them: the write changed nothing live, `activateSettings -u` applied it, deleting the
key and activating left the new value live, and writing macOS's own value, activating and then deleting the key put it
back. HermitCrab's own scripts for all five, set and Undo, did the same, for a key that was set before and one that
wasn't, and run over SSH by another account they left the trackpad of the account at the screen alone. Activating
applies every saved keyboard and trackpad value of the account, not only the one just written: with Dragging with three
finger drag from version 1 saved but not yet live, `f` on Key repeat rate's version 3 made both live. A value saved this
way is what that account gets at its next sign-in anyway. macOS's own values, which a fresh account stores and the
trackpad drivers' defaults give, are 1 for Click weight and 0 (off) for the others, an integer except three-finger
drag's boolean, so `unset` is `1`, `0` or `false`. The virtual machine has no trackpad, so this shows the value reaching
the HID system at once, not a finger on a trackpad. Not measured: a Bluetooth Magic Trackpad keeps its own copy of most
of these in `com.apple.driver.AppleBluetoothMultitouch.trackpad`, which these settings don't write, so they may not
reach one; drag lock modifies tap dragging, which System Settings turns on with it, so **Dragging with drag lock** alone
may do nothing without **Dragging without drag lock**; and when System Settings turns on three-finger drag it also moves
three-finger swipes to four fingers (`TrackpadThreeFingerHorizSwipeGesture` and `TrackpadThreeFingerVertSwipeGesture`
0), which this setting doesn't.

**Copilot key** (search "copilot key") is one Windows lets only you change. Its choices are **Right control** and
**Context menu**, stored per account as `BrandedKeyChoiceType` under `HKCU\Software\Microsoft\Windows\Shell\BrandedKey`.
Writing that value is refused even with full access to the key: the UserChoice Protection Driver (UCPD)
[reportedly protects it](https://kolbi.cz/blog/2025/07/15/ucpd-sys-userchoice-protection-driver-part-2/), as it does the
default browser. HermitCrab doesn't get round that. It checks the value, and until it's right the item is **manual**, not
drifted, and says what to choose in Settings › Bluetooth & devices › Keyboard. `o` in its Enter menu opens Settings on the
PC's desktop, and **Set up this machine** offers to, without waiting for it. There's no script and no Undo. The spec has
only the check and the pinned `tweak:`; the page and the instructions come from the library (`byHand`). It needs a keyboard
with the key and a late 2026 Windows 11 update. The check reads only the stored value, so it can't tell whether the
keyboard honours it. [Microsoft says](https://support.microsoft.com/en-us/accessibility/windows/copilot/understand-updates-to-the-copilot-key-on-windows-devices)
shortcuts that combine the remapped right Ctrl with Win or Shift don't work as usual.

**Administrator settings** need individual approval. Search the Windows library for "administrator" to find them.
The picker shows whether a setting affects everyone on the PC or just the signed-in account. Windows protects
some account policies too, including Settings Home Page and search box web suggestions.

- [Widgets](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-newsandinterests#allownewsandinterests) controls the Widgets board and taskbar entry on Windows 11.
- [Clipboard history](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience#allowclipboardhistory) controls whether users can keep previous clips with Win+V. Blocking it leaves ordinary copy and paste available.
- [Cross-device clipboard sync](https://learn.microsoft.com/windows/client-management/mdm/policy-csp-privacy#allowcrossdeviceclipboard) controls whether users can sync clipboard contents between devices.

These policies require a supported edition (Pro, Enterprise, Education or IoT Enterprise). **Allowed** is the default
and lets each person choose whether to use the feature. **Blocked** prevents everyone on the PC from using it.
The picker shows the stored policy. **Not configured** means there is no explicit override. Undo restores that
absence or the previous explicit value. It cannot recover clipboard contents.

**Settings Home Page** shows (**On**, the default) or hides (**Off**) the Home page of the Settings app for the
signed-in account. Windows keeps it as the Settings Page Visibility policy, under User Configuration, in that account's
`HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer`, and only an administrator can write a Policies key,
HKCU's included. The approved `reg.exe` may run as the administrator whose password was typed, whose HKCU isn't yours,
so it names your hive by your SID: `reg.exe add HKU\<SID>\Software\…\Policies\Explorer /v SettingsPageVisibility /t
REG_SZ /d hide:home` for Off, and `reg.exe delete` of that value for On, since Microsoft documents `hide:` and
`showonly:` lists but not `show:`. The SID is the signed-in account's own, and only that shape (`S-1-5-21-…`) is
accepted, so nothing else can be named. Microsoft's list of Settings page ids doesn't include `home`, so whether Windows
honours it may depend on the build. Its question asks **Apply for your account?** and says it affects only your
account; the fix line and the outcome say "for your account".

The built-in one's ids are `windows-settings-home-page-on` and `-off`. The library was first published with three
settings that run as ordinary scripts and write Policies keys, so for a normal account they can only fail, with "Access
to the registry key … is denied": Settings Home Page (`windows-hide-settings-home-on` and `-off`), S0 Sleep Network
Connectivity (`windows-standby-fix-on` and `-off`) and Microsoft Outlook New Version (`windows-new-outlook-on`). A
published version never changes or goes away, so they stay in `library.json`, and a spec that pins one (bare or
`@1`) still loads, keeps its Undo and can be removed. The Add screen no longer offers them: `MachineSetting.RetiredScripts`
lists them in code, and `TweakCatalog.For` leaves them out. `f`, `F` and `hermitcrab fix` don't run their scripts; they
say why and what to do instead. For the Settings Home Page that's to remove the item (`del`) and add "Settings Home
Page" again from the library, now an Administrator setting. The other two are no longer offered at all: Microsoft
documents the standby connectivity policy only for the whole PC (Computer Configuration), and documents
`DoNewOutlookAutoMigration` and `NewOutlookMigrationUserSetting` set to 0, which that setting wrote, as turning the move
to the new Outlook off. Setup and `chezmoi apply` still run such an item's script, which fails as before.
`tools/update-tweaks.py` skips any WinUtil tweak that writes a Policies key and says so for the published ones it keeps.
A test fails if the Add screen offers a script setting that writes one, or if the library has any besides these five.

Adding one records a read-only check in the spec. If it doesn't match, the item is **drifted** and waits on an
administrator, as Python's installer does on Windows: `hermitcrab status` and `hermitcrab fix` exit 1 for it, the JSON
status says `needsPerson`, and setup names it ("needs an administrator") without failing. A check that can't answer
stays as any failed check does.

Select it on a local Windows desktop and press `f`. It opens the question the Enter menu's
**Fix · apply as administrator** opens (`a` there does the same), with the exact `reg.exe` command. Press `y` to
approve; Enter cancels. Windows asks for administrator consent or credentials. The row shows the fix as any fix does,
then the item is checked again, and its detail keeps how it went. **Undo as administrator** stays in the Enter menu.
Organization policies can override these preferences.

Whatever happens after the yes, the item is checked again before its outcome is said: set, approval refused
("Windows approval was refused"), Windows refusing the change, a value Windows didn't keep, or the setting changed
since the question opened. So does `f` when there's nothing to change because it's already in that state, so a row
that was out of date doesn't stay that way. If `reg.exe` runs with approval and still fails, the item says Windows
refused the change even as an administrator, with `reg.exe`'s exit code, and that Group Policy or device management
may still be able to set it.

**Widgets** is one that Windows refuses: on current Windows 11, apps can't write `AllowNewsAndInterests`, even
elevated. Community reports name the UserChoice Protection Driver (UCPD)
([Winhance #780](https://github.com/memstechtips/Winhance/issues/780),
[WinDebloat #109](https://github.com/SimonCropp/WinDebloat/pull/109)); Microsoft doesn't document it. HermitCrab
still tries the write, because it works where that protection isn't there. When Windows refuses it, or doesn't keep
it, the item stays drifted and says to set it yourself: **Edit group policy** › Computer Configuration ›
Administrative Templates › Windows Components › Widgets › **Allow widgets**, set to **Disabled** for Blocked or
**Enabled** for Allowed, then press `r`. HermitCrab doesn't get round the protection: no copy of `reg.exe`, no other
process doing the write, no `Registry.pol` or PolicyManager values. The policy text is part of the built-in list, so
nothing in a repo can change what it says.

Only the system copy of `reg.exe` receives elevation. The built-in list fixes the key, value name and allowed
values (a DWORD, or the Settings Home Page's one string). No repo script runs elevated. These items have no apply script and won't trigger a prompt from
a check, `F`, Fix all, `hermitcrab fix`, setup or chezmoi: those leave them out and say so ("2 settings need
administrator approval: press f on each one"), and the engine's fixer refuses them without looking for a script.
SSH and headless sessions can check them but can't apply them: there, `f` says on the item to open HermitCrab on
the PC's Windows desktop.
The first change saves the previous value or its absence under the initiating account's
`%LOCALAPPDATA%\HermitCrab\undo` directory. Undo needs that snapshot and its own approval.
If the value or snapshot has changed since the prompt opened, review the action again.

A setting's optional **Setup stage** makes it a checkpoint: **Set up this machine** stops at that numbered stage until the
check exits 0, for something only a person can do, such as signing in to iCloud. The check has to exit 1 until then; any
other code is a check that failed. Nothing sets a checkpoint, so Set gives way to **Open**, an optional command setup offers
to run, such as `open -a "System Settings"`. It's written with `stage`, `setup-wait: true` and `setup-launch`.
`/` in the Stage box lists suggested stages; see [Adding packages](../site/src/docs/adding-packages.md).

A macOS setting from the library that needs an app restarted to take effect ends its set in
`&& { killall <app> 2>/dev/null || true; }`, where `<app>` is the one that setting needs, such as Finder, Dock or
SystemUIServer: with nobody logged in at the desktop (a Mac set up over SSH, a headless VM) that app isn't running to
restart, and the value is written all the same. A setting added before that (until 2026-12) has a plain
`&& killall <app>`, which fails its chezmoi script on such a Mac. HermitCrab leaves the script as it is, since it's the
person's file: its check still shows the value in place, and changing that line to the new form, keeping its own app,
fixes the script.

Packages, dotfiles and fonts stay in their own files, so there's never a second list to keep in sync. Anything the
Brewfile lists shows up as an item even if the spec never mentions it.

mise's config, `~/.config/mise/config.toml`, is different: it's itself a dotfile chezmoi manages
(`dot_config/mise/config.toml` in the repo, or a `.tmpl`). So it's both a dotfile item, checked by chezmoi like any
other, and the list of mise's tools: when chezmoi manages it, HermitCrab reads it as chezmoi would write it here
(`chezmoi cat`) and every key of its `[tools]` table is a package with `backend: mise`. A tool's `os = [...]` limits
its item to those OSes, as a spec item's `os:` does. See [HermitCrab and mise](hermitcrab-and-mise.md).

A setting's `check` has to *compare*: `hidutil property --get UserKeyMapping` exits 0 whatever the mapping
is, so it would always say ok. Something like `hidutil property --get UserKeyMapping | grep -q 0x700000029`
does the job.

### Install stages on macOS and Windows

Use a positive integer `stage` on a Homebrew or WinGet package in `hermitcrab.yaml`. Keep the actual
install declaration in the Brewfile or WinGet configuration as usual. The add screen (`a`) writes both when you type a
**Setup stage**. For example, with `brew "git"`,
`cask "onedrive"` and `cask "visual-studio-code"` in the Brewfile:

```yaml
items:
  - { id: git, kind: package, backend: brew, os: macos, stage: 10 }
  - id: onedrive
    kind: package
    backend: brew
    os: macos
    stage: 30
    setup-wait: true
    setup-launch: open -a OneDrive
    note: Sign in to OneDrive and wait for Projects to appear in Finder.
    setup-check: 'test -d "$HOME/Library/CloudStorage/OneDrive-Personal/Projects"'
  - { id: visual-studio-code, kind: package, backend: brew, os: macos, stage: 40 }
```

**Set up this machine** and `hermitcrab setup` run the numbered stages in ascending order. Equal numbers
form a batch. A stage must install successfully and satisfy all its required checks before the next one
starts. Setup skips satisfied stages on resume. After the stages, unnumbered required setup runs, then
the full chezmoi apply handles the remaining packages, dotfiles and settings. A direct `chezmoi apply`
or a targeted fix still uses the repo's normal scripts, without these checkpoints.

Each numbered install uses a temporary chezmoi source and script state, with only the current stage's
entries from each applicable package file. The original package files are unchanged. Stages use the
standard brew bundle or winget configure commands. Keep custom installer work in the repo's scripts
for the final apply. Package managers can also install their own prerequisites.

Use one declaration per line in staged Brewfiles. Taps, `cask_args` and inline options are preserved. Conditional or
multi-line Ruby should go in a separate, unstaged file. WinGet stages use schema 0.2. Keep resources
connected by `dependsOn` together in the same file and stage. Unsupported splits stop setup.

#### Stages on the status screen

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

#### Cloud services

Copy only the items you use from the [macOS example](examples/cloud-macos.yaml) or
[Windows example](examples/cloud-windows.yaml) into the same `items` list. Both include example
essentials and an editor. Replace sample paths with the actual account and an existing synced
subfolder you need, such as a project directory. Use your own path even when the account name,
company name or drive letter differs only slightly.

| Service | macOS | Windows |
| --- | --- | --- |
| Dropbox | File Provider folder in Finder | Personal path in Dropbox's account metadata |
| OneDrive | Personal or organization folder in Finder | Personal account's UserFolder and directory. Change Personal to the matching Business account key for work. |
| Google Drive | Account-specific My Drive location | Streaming drive or folder, configurable in Drive preferences |
| Box Drive | Box-Box folder in Finder | Box folder under the user profile or a custom location |
| iCloud Drive | System Settings and the iCloud Drive folder | Installed iCloud app or Microsoft Store, then the iCloud Drive folder |

The iCloud examples are settings with a `check`, `setup-wait: true`, optional `setup-launch` and no
`apply`. They work without a package manager entry. Sign-in happens inside each app. Folder checks
verify that the named path is available. A cached directory can survive sign-out and a visible file
may still be online-only. Use a more specific read-only check if later steps need offline contents.
macOS File Provider controls many of these locations. The examples never move a sync root.

#### Request files before continuing

Add `sync-root` and `sync-first` to a package or a check-only setting in `hermitcrab.yaml`.
The following example requests one file and a complete folder, in that order. Use the folder
that the client actually syncs on this machine. For example, the Windows root might be
`'D:\Dropbox'` and a Mac running File Provider might use `'~/Library/CloudStorage/Dropbox'`.

```yaml
items:
  - id: Dropbox.Dropbox
    kind: package
    backend: winget
    os: windows
    stage: 30
    sync-root: 'D:\Dropbox'
    sync-first:
      - Projects/Settings.json
      - Documents/Templates
```

Use `~/` for the signed-in user's home on either platform, or an absolute local path. Keep
the root consistent with the account check. The list takes literal relative paths, one or
more, without wildcards, drive letters or parent traversal. Use forward slashes on either OS.
If the app also needs interactive sign-in, keep its `setup-check` and `setup-launch` from
the cloud examples. A setting always needs a `check`. The list implies `setup-wait: true`.

During setup, once the app is installed and its check passes, HermitCrab reads each selected
file to the end, recursively including hidden files in selected folders. File contents are
discarded. This can trigger downloads and use network bandwidth and disk space. A directory
must contain at least one file. A missing or unreadable path, a symbolic link or junction
under the root, or a 30-minute timeout per entry pauses setup. On a local desktop you can
retry the failed entry immediately. An unattended run stops with exit code 1. After fixing
the problem, rerun setup. If a path is excluded by selective sync, enable it in the client first.

Each setup run reads the selections again even when the app is already configured. Status,
validation and ordinary fixes never request these downloads. A successful read verifies the
currently visible contents only. The client controls queue priority, cloud freshness and
whether it later frees up disk space. Use the client's offline setting for permanent storage.

### Interactive setup after installation

Some apps need a person to sign in or choose a folder. Keep the package in its normal package file. In
`hermitcrab.yaml`, add a matching `package` item with a read-only `setup-check` and an optional `setup-launch`.
For example, a macOS app that writes its preferences after first run might use:

```yaml
items:
  - id: example
    kind: package
    backend: brew
    os: macos
    note: Open Example and complete the welcome screen.
    setup-check: 'test -f "$HOME/Library/Preferences/com.example.app.plist"'
    setup-launch: open -a Example
```

The check runs from the source directory whenever the package manager reports the package is in state.
Use PowerShell on Windows and `/bin/sh` elsewhere. Exit 0 means ready. Exit 1 means **manual** and shows
the first line of output, falling back to the note. Other exit codes, timeouts and missing shells mean
**check failed**. Keep checks quick and free of secrets. Both commands have a 30-second limit.

By default, after a successful apply, **Set up this machine** and `hermitcrab setup` offer to run the launch command
once on a local desktop with a terminal. Use a command that returns after opening the app. Complete the
steps in the app and answer yes to check again, or answer no to defer. A later setup can resume without
reinstalling. Only a passing check clears the manual state. As with other manual work, pending setup
doesn't fail the run. With `--yes`, over SSH or without a desktop or terminal, HermitCrab reports the
instructions without launching or waiting. Status and fix never run the launcher.

#### Recipes

For an app the library has a recipe for, one line replaces the check and launch command. The recipe is named with the
version it's pinned to:

```yaml
items:
  - id: tailscale-app
    kind: package
    backend: brew
    os: macos
    recipe: tailscale@1
  - id: Tailscale.Tailscale
    kind: package
    backend: winget
    os: windows
    recipe: tailscale@1
```

`recipe:` goes on `package` items only. It supplies `setup-check`, `setup-launch` and what to tell the person when the
check prints nothing. Each comes from the recipe's entry for this package on this machine's OS. A `setup-check` or
`setup-launch` written on the item wins over the recipe's, and `stage` and `setup-wait` work beside it as they do
without one. A published version of a recipe never changes, so `tailscale@1` runs the same commands on every machine
until you change the line to a newer version. The recipes are in `src/HermitCrab.Engine/Library/library.json` (its
README says how they're written). A value that isn't `name@version` is an error in the spec. A recipe or version this
HermitCrab's library doesn't have, or one with nothing for this package or OS, doesn't stop the spec loading: that item
shows **check failed** with the reason, and never counts as set up. `recipe:` arrives in HermitCrab 0.3.0; an older
one doesn't know it and refuses a spec that uses it.

An `id` has no spaces, except a `brew` package's: a Mac App Store app's id is its name in the Brewfile, and many have them
(`1Password for Safari`). It can't start or end with one. That arrives in HermitCrab 0.3.0 too, and an older one refuses
the spec.

A Safari extension from the App Store installs with `mas`, but only a person can turn it on. Its recipe
(`1password-safari`, `kagi-safari`, `raindrop-safari`, `simplify-gmail-safari`) reads whether it's on from Safari's own
list, `~/Library/Containers/com.apple.Safari/Data/Library/Safari/WebExtensions/Extensions.plist`, keyed by the
extension's bundle id and team id, which is the list for Safari's default profile. macOS can keep a terminal out of that
folder; the check then says to allow it, and never counts the extension as on. `setup-launch` opens the app.

A recipe *covers* a package when it has an entry with the same OS, backend and id (exactly, case included) for every OS
the package installs on (`RecipeMatch.Covers`): a cask is macOS only, a formula macOS and Linux, a WinGet package
Windows, a mise tool all three, each cut down by the item's `os:` list. So `tailscale@1`, which has `cask
"tailscale-app"` on macOS, covers that cask but not a formula of the same name, which would have no check on Linux.

**On the Add screen.** Picking a package the library has a recipe for (`RecipeMatch.For`, the newest version that
covers it) adds a row under the package and its pair (`AddItemRecipe.cs`): the recipe's title and version, its
description, and `i shows what it runs, on macOS and Windows`. It's on. `space` or `←→` turns it off; `i` replaces the
form with what it runs for each OS (`LibraryText.Lines`: the package, its check, what opens it, what to do to finish),
which `↑↓` scrolls and `i` or `esc` closes, as the stage picker does. With the row on, `↵` passes
`PackageAddition.Recipe`, and `RepoActions.AddPackagesAsync` writes `recipe: tailscale@1` on the package's item,
creating it when there's none, after refusing, with nothing written, a recipe that doesn't cover the package. With the
pair turned on and covered too, its item gets the line as well, and the row says `For both packages`. An item the
package already has gets the key added; one that names a recipe already keeps it, and the summary says so. With the row
off, or for a package no recipe covers (which has no row), nothing changes from before.

**Editing.** A package's edit form has the same row when the library has a recipe that covers it, off, so saving
without touching it writes nothing, or on for an item that names one, so turning it off takes the line out. Only the
`recipe:` key is written or removed (`WithKeys`): an item's own `setup-check` and `setup-launch` stay, and the row says
they still win. A linked pair's other entry follows when it named the same recipe and the new one covers it. Status
gets no new state or count for a package that could use a recipe and doesn't.

**A newer version.** When the library in use has a higher version of the recipe an item pins that still covers it
(`RecipeMatch.Newer`), or of the library setting an item pins (`TweakCatalog.Newer`), the item's details add a line
(`recipe  tailscale@1 · version 2 is in the library · ↵ v reviews it`) and its ↵ menu a `v` row, **Review
tailscale@2…**. The item still checks with the version it pins, so its state, group and the counts stay as they were.
`v` asks a question with every change open (`RepoActions.ReviewNewerAsync`, which writes nothing): which items move,
each OS's package with its check and what opens it as a line diff (`- ` taken out, `+ ` put in) and what to do to
finish, before and after. An item with its own `setup-check` or `setup-launch` is named as keeping it, since it still
wins. An item pinned to the old version that the new one doesn't cover is named as staying where it is. Only `y` moves
anything (`RepoActions.AcceptNewerAsync`): it reads `hermitcrab.yaml` again and refuses, writing nothing, when the
item's pin changed since, or when the version isn't still the newer one that covers it, so a pin never moves to the
version it has or a lower one. Then every item pinned to the old version that the new one covers gets the new pin, in
one write. The pin is in the repo, but the commands come from each machine's own library: a machine whose library hasn't
got the new version yet shows those items as **check failed** until its library or HermitCrab updates, so the review and
the result both say so. A setting has no such gap, since its check is written in `hermitcrab.yaml` itself.

For a setting, the review shows its title, its check and what sets it, before and after. Accepting writes its check and
`tweak:` in `hermitcrab.yaml` and its script, which runs again on each machine's next apply, every file or none; `f` on
it, or **Set up this machine**, runs it here at once, though its check already passes (**A changed script runs again**,
above). Add writes a setting's title as its `note` for a choice (a key repeat time, say) and for a Windows setting, and
its description otherwise. A note that still reads exactly the old version's title becomes the new one's, and the
review says so; any other note, a description Add wrote or a note you wrote or changed, stays as it is. It's
refused, and the review says why, when Undo couldn't put back what was there: the new version saves a different value
first (`TweakUndo`'s slot, domain, key or registry values). It's refused too when the setting has more than the library
gave it (a stage, a launch, an expected value, or a script of its own, shared or changed by hand), since its script
can't then be replaced cleanly.

Everything shown from the library goes through `LibraryText`, which turns it into plain text
(`ToolText.Printable`: no escape sequences or control characters), so a library can't change what the terminal does.

Set **`setup-wait: true`** on a package when later setup depends on it. Without a stage, if installation is needed,
HermitCrab first applies just the package's chezmoi targets. A shared WinGet or Homebrew script can
install several packages in this step. Setup waits for you to finish in the app and confirm a recheck.
Only a passing check allows the full apply to start. Answering no to the recheck pauses setup with
exit code 1. Unattended runs also stop with exit code 1 if a required check hasn't passed. Rerun setup
to continue. Packages for other OSes or profiles don't block this machine.

Keep dependent actions in separate scripts. A plain `run_` installer runs on every apply, so use
`run_onchange_` as in the generated package scripts to avoid repeating installation in the full apply.

For **Dropbox on Windows**, add `Dropbox.Dropbox` to WinGet and copy the
[Dropbox package entry](examples/cloud-windows.yaml) into the spec's
`items` list. Set `$expected` to the previous personal sync folder, including the final folder name.
The example enables waiting and reads Dropbox's local `info.json` (falling back to roaming app data), compares the personal
path case-insensitively and tells you when to use Advanced Settings or Preferences → Sync → Move.
It never signs in for you, moves files or writes Dropbox preferences. A different path on another
machine needs a different expected value. A matching path does not verify that syncing has finished.

For **Tailscale**, copy the entry for your OS from the [Tailscale example](examples/tailscale.yaml), which names the
`tailscale@1` recipe, or from [the same check written out](examples/tailscale-own-check.yaml). Setup offers to open
the app, you sign in there, and the check reads `tailscale status --json`. Signed in counts as set up, even while
Tailscale is turned off. A device still waiting for a tailnet admin's approval says so. Add a `stage` and
`setup-wait: true` when later setup needs your tailnet.

A standalone `chezmoi apply` does not read HermitCrab's setup fields. A repo that needs its own action in plain
chezmoi can use a [`run_after_` script](https://www.chezmoi.io/user-guide/use-scripts-to-perform-actions/).

## Toolchains: who installs a runtime

A toolchain says which tool owns a dev runtime on every machine:

```yaml
- id: node
  kind: toolchain
  runtime: node        # node, python, dotnet, rust or go
  via: fnm             # mise, fnm (Node only) or official
  version: "24"        # quoted: unquoted, YAML turns 3.10 into 3.1
  default: true        # fnm only: the one fnm defaults to, where a machine has several
  note: Node through fnm, so each project's .nvmrc picks its version.

- id: dotnet
  kind: toolchain
  runtime: dotnet
  via: official
  installer: user      # where the choice has more than one installer; leave it out for the OS's default
  version: "10"

- id: go-1.27
  kind: toolchain
  runtime: go
  via: official        # or mise for per-project versions
  version: "1.27"
```

`os:` and `profiles:` work as on any item; an `os:` the choice isn't offered on is an error that says what is
(`Node.js through the official installer isn't offered on Windows; there it's mise or fnm`). Which installers a runtime has, and what each means on each OS, is data:
`src/HermitCrab.Engine/Toolchains/runtimes.json`, embedded like the settings library. A runtime mise or WinGet installs is a new
entry there; one with its own installer also gets its script's lines there. The loader refuses a runtime or installer
the catalog doesn't have, an installer the runtime isn't offered with (`fnm doesn't install Python; choose mise or
official`), and a version written with anything but letters, digits, dots, dashes and underscores, since it ends up in a
shell command.

| Runtime | mise | fnm | official on Windows | official on macOS |
| --- | --- | --- | --- | --- |
| Node | `node` in `[tools]` | `fnm install`, and `fnm default` for the default | not offered: mise or fnm | nodejs.org's `.pkg` (needs a password) |
| Python | `python` | | python.org's install manager, from its MSI (an administrator, once): `pymanager install --update` | python.org's `.pkg` (needs a password) |
| .NET | `dotnet` | | WinGet `Microsoft.DotNet.SDK.<major>` | Microsoft's `.pkg` into `/usr/local/share/dotnet` (needs a password); `installer: user` for its `dotnet-install.sh`, per user into `~/.dotnet` |
| Rust | `rust` | | WinGet `Rustlang.Rustup` (stable) | `rustup-init`, per user into `~/.cargo` |
| Go | `go` | | go.dev MSI | go.dev `.pkg` |

On Linux, the official choices are the Go archive and the per-user .NET and Rust scripts.

**Where the choice lives.** Through mise, the toolchain *is* mise's `[tools]` entry: the catalog joins them, the mise
backend checks it, and a fix writes mise's config and runs `mise install`, as for any mise tool. A different version in the
spec and in mise's config is a load warning, since mise installs what its config says. On Windows, official .NET and Rust use a
`WinGetPackage` resource checked by `winget configure test`. Python and Go use installer scripts.
Like fnm and the Unix installers, they read `hermitcrab.yaml` when chezmoi renders them (`include "hermitcrab.yaml" |
fromYaml`) and install every toolchain there for their runtime and installer that applies to this OS and profile. So the
spec stays the one place a version is written, and a new version changes what the script renders, which runs it again.
Rendered with chezmoi v2.73.3; with no toolchain for it on a machine, a script renders empty and chezmoi skips it.

**The check.** First the chosen installer, through its own tool:

| Installer | Checked with | ok · drifted · missing |
| --- | --- | --- |
| mise | `mise ls --global --json` (the mise backend) | as any mise tool |
| fnm | `fnm list`, which needs no `fnm env` (`fnm current` does) | the version is there (and, for the default, is fnm's `default`) · the default's there but isn't fnm's default · not there |
| WinGet | `winget configure test` (the WinGet backend) | as any WinGet package |
| Microsoft's `.pkg` | `/usr/local/share/dotnet/dotnet --list-sdks` | an SDK within the version · only other SDKs · no `dotnet` there |
| dotnet-install | `~/.dotnet/dotnet --list-sdks` | an SDK within the version · only other SDKs · no `~/.dotnet/dotnet` |
| Official Go | `go version` at the system location with `GOTOOLCHAIN=local` | requested version or patch within it · different version · no executable |
| rustup | `~/.cargo/bin/rustup toolchain list` | a `stable-…` toolchain for `stable` · others only · no rustup |
| nodejs.org `.pkg` | `pkgutil --pkg-info org.nodejs.node.pkg` | its version within the major · another major · no receipt |
| python.org `.pkg` | `pkgutil --pkgs` (`org.python.Python.PythonFramework-3.14`) | that version's receipt · · none |
| Python install manager | `pymanager list --only-managed --format=jsonl` (`"tag": "3.14-64"`), or `C:\Program Files\PyManager\pymanager.exe` when it isn't on PATH | that version · only others · none, or no `pymanager` |

A version matches what asks for it or anything within it: `24` takes `24.16.0`, `stable` takes
`stable-aarch64-apple-darwin`, and `24` doesn't take `240.1`.

**Other installs.** Then every other install of the runtime, whoever the choice is:

- Homebrew's formulae and casks (`node`, `node@*`, `python@*`, `dotnet`, `dotnet@*`, cask `dotnet-sdk`, `rust`, `go`, `go@*`), from one
  `brew list --formula --versions` and one `--cask` for every toolchain;
- mise's copies (`mise ls --installed --json`), and fnm's (`fnm list`), when they aren't the choice;
- the catalog's other installs' probes: Microsoft's `.pkg` in `/usr/local/share/dotnet` beside `~/.dotnet`, rustup,
  the `.pkg` receipts, `C:\Program Files\nodejs`. SDKs in `/usr/local/share/dotnet` are Microsoft's `.pkg`'s only when
  pkgutil has a `com.microsoft.dotnet` receipt; with none they're named as something else's, with no removal guessed;
- Go in `/usr/local/go` on macOS and Linux or `C:\Program Files\Go` on Windows. The check runs that copy's
  `go version` with `GOTOOLCHAIN=local` so a project can't select a different version for the check;
- copies on PATH (`which -a`, with where each link leads; `where.exe` on Windows) that none of those accounts for. A copy
  belongs to whoever's directory it's in, else to where its links lead: Homebrew's links on an Intel Mac lead into its
  Cellar, but a mise shim is a link to mise, which Homebrew may have installed. Apple's `/usr/bin/python3` stub and
  Windows' Store aliases aren't installs. The Python install manager's shims in `C:\Program Files\PyManager` and its
  `%LocalAppData%\Python\bin` are its own, and python.org's full installer's all-users copies are in
  `C:\Program Files\Python3XX`. Every shell started with `fnm env` puts its own `fnm_multishells` directory on
  PATH, so fnm's one Node can show up many times: they're one install.

An install that keeps its copies where the chosen one does isn't another one: mise's Rust is rustup's own `~/.cargo`.
And mise is asked where its copies really are: its .NET installs every SDK into one root, `DOTNET_ROOT` when that's set
and `~/.local/share/mise/dotnet-root` otherwise, and each version's `install_path` is a link to it. Neither `mise where`
nor `mise settings` names that root, so the check follows those links; whatever is there (`~/.dotnet`, with
`DOTNET_ROOT=~/.dotnet`) is mise's, and isn't counted again as dotnet-install's.

Any other install makes a toolchain whose own installer is fine **drifted**, and each is named with who owns it and how
to remove it, in the summary and the detail pane (`also` and `remove`). **Nothing is removed automatically**: only a
person knows whether something else depends on it (`brew` refuses to uninstall a Python other formulae need), and only a
person uninstalls anything (see [Removing and uninstalling](#removing-and-uninstalling)). A fix of a toolchain
drifted only by other installs is refused for that reason; one that's missing or at the wrong version still installs
the chosen one, and the other installs stay listed.

**fnm's default.** fnm has one default Node, so where two or more fnm toolchains apply to one machine, one is marked
`default: true`. The loader works this out for every kind of machine the spec describes, each OS with each profile its
items name and none, and refuses a spec where such a machine has none marked, or more than one; the only fnm toolchain a
machine has is its default without the field. The fnm script installs every one, then sets the default once.

**Passwords.** nodejs.org's, python.org's and Microsoft's `.pkg` installers need an administrator password. A fix with
`f`, `F` or `⇧A` runs `chezmoi apply` with no terminal, where a password prompt would wait for ever, so:

- the Fixer doesn't run them: it refuses with the command to run in a terminal, the same state deletion and
  `chezmoi apply` a fix would have run (`chezmoi --source … state delete --bucket=entryState --key=… && chezmoi --source … apply …`);
- and the script itself never waits: it calls `sudo` only when it has a terminal, and `sudo -n` otherwise, which fails
  at once. So a plain `chezmoi apply` from a script or a CI job fails rather than hangs, and one in a terminal asks.

The Enter menu's **Fix** (**Fix (install)** on a missing item), and "Set up this machine" (below), are different: they run with a terminal, the
terminal pane ([Where commands run](#where-commands-run)), so there the installers do run, and ask.
The per-user installers need no password, which is why they're the official choice where the vendor has one.

**Official Go** installs one version for all users. Choose a release line (`"1.27"`) for its newest stable patch at
install time, or pin a patch (`"1.27.2"`). Use separate OS or profile rules for different versions. The script chooses
the amd64 or arm64 download from [Go's release list](https://go.dev/dl/?mode=json&include=all) and checks its SHA-256
before installation. A fix needs a terminal and administrator rights.

- macOS and Linux need `curl` and `jq`. The macOS package installs in `/usr/local/go`. Linux unpacks a fresh tree
  before switching `/usr/local/go` to it. Each upgrade keeps the old tree under `/usr/local/.go.XXXXXXXX/previous`
  and prints the exact path. After verifying the new version and saving any local files, remove that backup manually
  to reclaim the space. Add `/usr/local/go/bin` to your Linux PATH.
- Windows runs the MSI and checks `C:\Program Files\Go\bin\go.exe`. If the session can't show a UAC prompt,
  run the install from an elevated terminal.

**.NET on a Mac defaults to Microsoft's `.pkg`**, system-wide in `/usr/local/share/dotnet`, where IDEs
like Rider look, and on PATH through `/etc/paths.d/dotnet`. Its script asks `builds.dotnet.microsoft.com/dotnet/Sdk/<channel>/latest.version`
for the newest SDK, downloads `dotnet-sdk-<version>-osx-<arm64|x64>.pkg` and checks it against the `.sha512` Microsoft
publishes beside it before `installer` runs. That file is `<hash>  <file>`, so the check takes its first field. It needs a password, so its fix is run in a terminal, as the other `.pkg`s
are. `installer: user` chooses Microsoft's `dotnet-install.sh` instead: per user into `~/.dotnet`, no password, but it
doesn't put itself on PATH or set `DOTNET_ROOT` (Microsoft's docs say to add `export DOTNET_ROOT=$HOME/.dotnet` and
`export PATH=$PATH:$DOTNET_ROOT:$DOTNET_ROOT/tools` to `~/.zshrc`), and IDEs have to be pointed at `~/.dotnet`.
Whichever isn't chosen is another install when it's there. On Linux `dotnet-install.sh` is the only official one.

**Python on Windows is python.org's install manager**, which replaces the full installer python.org deprecated in 3.14.
Its script runs `pymanager install -y --update <version>`: `pymanager` rather than `py`, as python.org advises for
scripts, since the old launcher's `py` may come first on PATH; `-y` so it never asks; `--update` because without it an
older 3.14.x already there stays ("already installed"). Runtimes go per user into `%LocalAppData%\Python`.

**The install manager comes from python.org's MSI**, the docs' "advanced install": `python-manager-26.4.msi`, whose URL
and SHA-256 are in the catalog. It installs per machine, into `C:\Program Files\PyManager` (`pymanager.exe`, `py.exe`,
and `python.exe` and `python3.exe` shims), and puts that folder on the machine PATH, so it needs an administrator, once; after that any user installs
runtimes with `pymanager install`, with no prompt, in any session, over SSH too. On a clean Windows Server 2025 VM,
`msiexec /i … /qn /l*v …` exited 0 as an administrator and 1601 as a standard user. When `pymanager` isn't there, the
script downloads the MSI into `%TEMP%`, checks its SHA-256 before anything runs it, and then:

- elevated, runs `msiexec /i … /qn /l*v …` and waits for it;
- not elevated but at a console of its own (not SSH, not session 0, a window station, an interactive logon, and its
  input not redirected), runs it through UAC (`Start-Process -Verb RunAs`), which asks whoever is there;
- anywhere else prints what an administrator runs and exits 0, so the rest of `chezmoi apply` goes on.

A fix from HermitCrab runs chezmoi with its input redirected, so the script never puts up a UAC prompt under it. And
the check already knows: with no `pymanager`, in a session that isn't elevated, the toolchain is **missing** and waits on
an administrator (`ItemResult.NeedsPerson` is `Administrator`). The detail says what one runs in PowerShell (download,
hash check, `msiexec`), and a fix doesn't run the script but gives those commands and then the user's own, the same
state deletion and `chezmoi apply` a fix would have run. Once the manager is there, nothing waits on anyone: a fix runs
`pymanager install` as the user. A HermitCrab started before the MSI put Program Files on PATH asks
`C:\Program Files\PyManager\pymanager.exe` directly.

The MSI doesn't put `%LocalAppData%\Python\bin`, where `pymanager` puts `python3` and `python3.<minor>`, on PATH; `py`
works without it. Adding the toolchain says what to add to your user PATH, and the detail keeps saying it (`shell`).
Nothing of the install manager goes in a WinGet configuration.

**python.org's `.pkg` and your shell profile.** By default it edits the shell profile (its `PythonProfileChanges`
choice), a file chezmoi probably manages, which would then show as drifted. The script turns that choice off
(`installer -applyChoiceChangesXML`); its `/usr/local/bin` links put `python3` on PATH without it. The choice's id was
read from python-3.14.10-macos11.pkg with `installer -showChoicesXML`.

**The shell.** fnm needs `eval "$(fnm env --use-on-cd --shell zsh)"` in `~/.zshrc`, dotnet-install the two lines above,
rustup (run with `--no-modify-path`, so it leaves the profile alone) `. "$HOME/.cargo/env"`, and the Python install
manager `%LocalAppData%\Python\bin` on your user PATH. HermitCrab never writes
your shell profile itself: it's your dotfile, in chezmoi. Adding the toolchain says what to add, and the detail pane keeps
saying it (`shell`). Setting the machine up offers to add mise's, fnm's and Homebrew's lines to the profile's chezmoi
source, for chezmoi to write ([The shell's lines](#the-shells-lines)); the .NET, Rust and Python lines are still only shown.

**Adding one.** Add packages, toolchains or settings (`a`): its Toolchain kind offers this OS's runtimes, who can install each here, and the
versions to start from. The installers are a list with the recommended one first, marked *(recommended)* and chosen
until you pick another; beside the highlighted one (under it, in a narrow terminal) are the same six facts for each, so
they can be compared, and below them one line on why you'd pick it:

| Fact | Says |
| --- | --- |
| Where | where the runtime goes, and whether it's per user or for everyone |
| Versions | how you switch: per project, one global, or one version only |
| Updates | how a newer version gets there |
| Password | whether it needs an administrator password |
| Found by | how well IDEs and the runtime's own tools find it |
| Shell | what your shell profile needs |

The recommendation, the line and the facts are data in `runtimes.json` (`recommendedOn`, `why`, `facts`), beside the
installer they describe:

| Runtime | Recommended | Why |
| --- | --- | --- |
| .NET | official: Microsoft's `.pkg` on macOS, WinGet's SDK on Windows, `dotnet-install.sh` on Linux | On macOS and Windows, IDEs, `dotnet workload` and most docs expect the SDK in the system location, where these put it. Linux has no system-wide choice here, so it's Microsoft's own script, per user into `~/.dotnet`. mise's .NET lives in mise's own directory with `DOTNET_ROOT` to manage; it's fine for switching versions per project. |
| Node | fnm | Built for Node and fast; each project's `.nvmrc` or `.node-version` picks its version, with no password. mise suits a machine where mise already runs everything else; nodejs.org's `.pkg` is one version for everyone, and `npm -g` then needs `sudo`. |
| Python | mise on macOS and Linux; official (the install manager) on Windows | mise gives a prebuilt CPython per user, no password, and a version per project. On Windows python.org's install manager is its own recommended way, per user, with `py` to pick a version. python.org's macOS `.pkg` needs a password for every update. |
| Rust | official (rustup) | The Rust project's own installer, for toolchains, components and targets; mise runs rustup underneath anyway. |
| Go | mise | One config works across macOS, Linux and Windows. Each project can select its own Go version. |

The id it suggests is the runtime's with the version's major: `dotnet-10` for 10 or 10.0.100, `node-22`, `python-3.13`
for 3.13.1 (`idParts` in the catalog says how many numbers make the major: two for Python, Rust and Go). A version that
isn't a number, such as `latest`, `lts` or `stable`, suggests the bare runtime, `dotnet`. When the spec has that id
already the suggestion gets `-2`, `-3` and so on, since two items can't share one. It follows the runtime and version
until you type an id of your own.

Adding writes everything the choice needs, worked out and checked before anything is written:

- the spec item (official is for this OS only, since it means something different on each);
- mise's `[tools]` entry in its source (a template's too) and the `mise install` scripts; a config on this machine that
  isn't in the repo is refused, since chezmoi would replace it;
- or the WinGet resource, indented as the others are;
- or the installer's scripts, never overwriting one the repo has;
- and fnm or mise themselves in the Brewfile (`brew "fnm"`) or the WinGet configuration (`Schniz.fnm`): this
  OS's file, created with its install script and `.chezmoiignore` line when the repo has none, and the other OS's when
  the repo has it. On Windows mise isn't put in the WinGet configuration: mise's own script installs it with a plain
  `winget install --id jdx.mise` when it isn't there, after looking on the registry's PATH as well as WinGet's Links
  folder (without an administrator, WinGet puts mise in its package's own folder and that on the PATH). Its package depends on the Visual C++ redistributable
  (`Microsoft.VCRedist.2015+.x64`, in winget-pkgs' `jdx.mise` 2026.12.0 manifest), and inside `winget configure` that
  failed on two fresh Windows Server 2025 VMs with 0x8A150110, `APPINSTALLER_CLI_ERROR_INSTALL_DEPENDENCIES` ("Failed to
  install package dependencies"), while a plain `winget install` worked. A repo that already lists `jdx.mise` in its
  WinGet configuration keeps it; take it out with Leave out (`x`) if it fails there.

Sources, read on 2026-11-10:

- fnm: `src/commands/ls_local.rs`, `default.rs`, `current.rs`, `directories.rs`, README and `.ci/install.sh` at
  https://github.com/Schniz/fnm; `fnm list`, `fnm default` and `fnm current` recorded with fnm 1.39.0.
- .NET: https://learn.microsoft.com/dotnet/core/install/windows (WinGet ids),
  https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script, https://learn.microsoft.com/dotnet/core/install/macos
  (`DOTNET_ROOT`, PATH), https://learn.microsoft.com/dotnet/core/install/remove-runtime-sdk-versions and
  `scripts/obtain/uninstall/dotnet-uninstall-pkgs.sh` in https://github.com/dotnet/sdk.
- Node: https://nodejs.org/dist/latest-v24.x/ and its `SHASUMS256.txt`; the macOS installer in `tools/macos-installer`
  and the `Makefile` of https://github.com/nodejs/node (nodejs.org documents no uninstaller); WinGet's
  `manifests/o/OpenJS/NodeJS` in https://github.com/microsoft/winget-pkgs (packages per major only up to 23).
- Python: https://docs.python.org/3/using/windows.html (the install manager, `pymanager` for scripts, the MSI at
  https://docs.python.org/3/using/windows.html#pymanager-advancedinstall; the full installer is deprecated from 3.14),
  https://www.python.org/ftp/python/pymanager/, https://github.com/python/pymanager (`src/manage/`:
  `commands.py` for `-y`, `install_command.py` for `--update`, `list_command.py` for `--format=jsonl`, `installs.py`
  for the fields, `src/pymanager.json` for the paths) at e634365, https://www.python.org/ftp/python/index-windows.json,
  https://docs.python.org/3/using/mac.html and https://www.python.org/ftp/python/.
- Rust: https://rust-lang.github.io/rustup/installation/other.html, rustup's `src/cli/self_update/shell.rs` and
  `env.sh`; winget-pkgs' `manifests/r/Rustlang/Rustup`.
- Elevation and the console check: https://learn.microsoft.com/dotnet/api/system.security.principal.windowsprincipal.isinrole
  (under UAC an administrator's filtered token isn't in the Administrators role),
  https://learn.microsoft.com/windows/win32/msi/command-line-options (`/i`, `/qn`, `/l*v`) and
  https://learn.microsoft.com/windows/win32/msi/error-codes (1601, 3010); Windows' well-known SIDs (INTERACTIVE `S-1-5-4`
  is in the token of every interactive logon, Remote Desktop's too; NETWORK, BATCH and SERVICE logons don't carry it),
  https://learn.microsoft.com/windows/win32/secauthz/well-known-sids;
  https://learn.microsoft.com/dotnet/api/system.environment.userinteractive (a visible window station, not the logon);
  https://learn.microsoft.com/windows/win32/services/interactive-services (services run in session 0). Win32-OpenSSH
  sets `SSH_CLIENT`, `SSH_CONNECTION` and `SSH_TTY`: `session.c` in https://github.com/PowerShell/openssh-portable at 0172cc6.
- mise: `registry/*.toml`, `docs/lang/dotnet.md`, `docs/lang/rust.md`, `src/plugins/core/dotnet.rs` (the shared root and
  its `install_path` links), `src/cli/where.rs` and `src/cli/ls.rs` at https://github.com/jdx/mise.
- .NET's `.pkg`: `https://builds.dotnet.microsoft.com/dotnet/Sdk/<channel>/latest.version`, the files and their `.sha512`
  beside them, and `release-metadata/<channel>/releases.json` (checked live, 2026-11-10); `dotnet-install.sh` builds the
  same `latest.version` URL.
- Homebrew: https://formulae.brew.sh and `Library/Homebrew/cmd/list.rb` in https://github.com/Homebrew/brew.

## Windows folders: Documents somewhere else

A `folder` item says where one of Windows' own folders lives when that isn't the home folder, or where Dropbox keeps its
folder. It's for Windows only: with no `os` it's Windows', a Mac reports it as "can't check here", and an `os` that names
another OS is an error.

```yaml
items:
  - id: documents
    kind: folder
    folder: documents        # desktop, documents, downloads, music, pictures, videos or dropbox
    path: C:\Data\Documents
  - id: dropbox
    kind: folder
    folder: dropbox
    path: C:\Data\Dropbox
```

The path is a whole Windows path, on a drive or a share; a plain YAML value keeps its backslashes. Two items for the same
folder that both apply to one machine are an error, but each profile may put it somewhere of its own.

**Checking.** One PowerShell run reads every known folder from
`HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders`, expanded (a fresh profile writes
`%USERPROFILE%\Documents` there), where Windows records them; Documents is the value `Personal`, Downloads its GUID. The
item is ok when that's its path, compared as Windows compares paths: case aside, either slash, a trailing separator or
not. Dropbox's folder is the `path` of either account (`personal`, `business`) in `%LOCALAPPDATA%\Dropbox\info.json`;
with no such file Dropbox isn't signed in, and the item is missing.

**Fixing.** One chezmoi script, `.chezmoiscripts/run_onchange_after_windows-folders.ps1.tmpl`, moves them all. Like the
toolchain scripts it carries no paths of its own: it reads every `folder` item but Dropbox from the spec when chezmoi
renders it, those for this machine's profile, so a new path in the spec runs it again, and off Windows it renders empty.
For each folder not already where the spec says, it makes the new folder and calls `SHSetKnownFolderPath`, the API
Explorer's own Location tab uses. It moves no files: it says what's still in the old folder, and to sign out and back in
so every app sees the new one. A spec written by hand doesn't come with the script, so a fix whose repo lacks it writes
it there first, uncommitted, and its plan says so; Set up this machine does the same.

**PowerShell's profile.** PowerShell reads its profile from `Documents\PowerShell` (and Windows PowerShell's from
`Documents\WindowsPowerShell`), so moving Documents moves where it looks. chezmoi writes only inside the home folder, so
it can't write `C:\Data\Documents\PowerShell\…` at all. The folders script keeps them where chezmoi does: once it has
moved Documents anywhere but `~\Documents`, it makes each of those two folders in the new Documents a junction to the same
folder under `~\Documents` (a junction needs no administrator). A profile chezmoi manages stays
`Documents/PowerShell/Microsoft.PowerShell_profile.ps1` in the repo, and PowerShell reads it through the junction. A
folder of that name that's already there and isn't a junction is left alone, and the script says what to do with it.

**Dropbox** keeps its folder's path to itself and has no supported way to set it from outside the app, so its fix is
refused with the steps: Settings › Sync › Dropbox folder location › Move, choosing the folder to put it in (Dropbox makes
its own `Dropbox` folder inside), after signing in.

Moving a folder isn't undone: removing the item from the spec leaves the folder where it is.

**Adding one.** The Add screen's Folder kind (`a`, on any OS: the item is Windows' wherever it's written) has a row of
the seven folders to choose from with ←→, then the path. It suggests an id (`documents-folder`) and, once the spec puts
a folder somewhere, the path beside it: with Documents at `C:\Data\Documents` it opens on the next folder the spec
doesn't move yet, at `C:\Data\Desktop`, and follows the folder chosen until the path or id is typed over. What it
writes is checked by the parser that loads the spec, so a path Windows can't take, or a folder the spec already puts
somewhere on the same machines, is refused with the loader's reason and nothing is written. A Dropbox path whose last
folder isn't one Dropbox would name (`Dropbox`, or an account's, `Dropbox (Personal)`), which the loader only warns
about, is refused here, since it's never where Dropbox is. The form itself (the row, the suggestions, the refusals) is
covered by the engine, UI and TUI tests; the end-to-end script below writes its items by hand and never opens the Add
screen, so it proves the checking and fixing, not the adding.

`tests/e2e/windows-folders.ps1` proves the checking and fixing on a real Windows account, through the real CLI and chezmoi: status,
the fix that writes and runs the script, the registry and the shell API after it, the junctions, a new `pwsh` loading
chezmoi's profile through them, and Dropbox's check and refusal. It moves that account's real Documents and Downloads
and puts them back, so it runs only on a throwaway VM, with `HERMITCRAB_E2E_MOVES_FOLDERS=1`. It passed on Windows Server
2025 with chezmoi 2.75.0 on 2026-12-26.

## Fonts: kept in the repo, installed on Mac and Windows

Fonts live in the repo's `fonts/` folder, and the folder is the list, as the Brewfile is for packages:

```text
fonts/
  JetBrains Mono/                 one item, with every font file in it, however deep
    JetBrainsMono-Regular.ttf
    JetBrainsMono-Bold.ttf
  Hack-Regular.ttf                one item
```

Nothing goes in `hermitcrab.yaml` unless a font needs a note, or is only for some machines:

```yaml
items:
  - id: work-font
    kind: font
    path: fonts/Work Sans         # fonts/ and one name, as it's spelled in the repo
    os: windows
    profiles: [work]
```

HermitCrab installs `.ttf`, `.otf` and `.ttc` files, for this user only, so neither OS asks for an administrator. Names
starting with a dot are left out, and so is any other file (a licence, a readme). Every file is installed under its own
name into one folder, so two of the same name in `fonts/` are a warning. Linux has no script: a font is "can't check
here" there, and an `os` that names it is an error.

**A public repo shares its fonts with everyone.** Open fonts (the SIL Open Font License, for one) allow that; most
bought ones don't, so keep those in a private repo, as far as their licence lets you copy them at all.

**Checking.** Each file is compared by its contents with the one of the same name in `~/Library/Fonts`, or
`%LOCALAPPDATA%\Microsoft\Windows\Fonts` on Windows. Windows also has to have it registered, as a value under
`HKCU\Software\Microsoft\Windows NT\CurrentVersion\Fonts`, or no app sees it; one PowerShell run reads that for every font.
A font with no file installed is missing, and one with some missing, changed or not registered is drifted. A copy
installed for every user, or under another file name, doesn't count.

**Fixing.** One chezmoi script per OS, `.chezmoiscripts/run_onchange_after_install-fonts.sh.tmpl` and `.ps1.tmpl`, installs
them all. Each reads `fonts/` and the spec when chezmoi renders it and carries every file's hash, so adding or changing a
font runs it again; on the other OS, or with no font for this machine, it renders empty. It copies only what differs. On
Windows it registers each file, and tells the apps already open. A font an app has open there may not be replaceable:
the script says which, installs the rest and fails. A repo whose `fonts/` was filled by hand has no script, so a fix
writes it first, uncommitted, and its plan says so; Set up this machine does the same.

**Adding one.** The Add screen's Font kind (`a`) copies a font from this machine into the repo, by its path:

- a font file, which becomes `fonts/<file>`;
- a folder, such as an unpacked download, which becomes `fonts/<folder>` with every font file in it and nothing else;
- a name ending in `*`, such as `~/Library/Fonts/JetBrainsMono*`, for one family among other fonts: `fonts/JetBrainsMono`.

It also writes both scripts and adds `fonts/**` to `.chezmoiignore`. The original stays where it was, and nothing is
committed. A name the repo already has, or one Windows can't have, is refused before anything is written. Copying the
files into `fonts/` yourself does the same, with `fonts/**` in `.chezmoiignore`; HermitCrab warns when it isn't there.

**Removing one** takes it out of the repo, with its entry in the spec, and with the last font the two scripts. It stays
installed on every machine: delete it in Font Book, or in Windows' Settings › Personalization › Fonts.

`tests/e2e/windows-fonts.ps1` proves the checking and fixing on a real Windows account, through the real CLI and chezmoi:
the copy, the registry, a name with brackets and an accent, a changed file, one no longer registered, and a font kept to
macOS. It installs fonts for that account and takes them out again, so it runs only on a throwaway VM, with
`HERMITCRAB_E2E_INSTALLS_FONTS=1`. It passed on Windows Server 2025 with chezmoi 2.75.0 on 2026-12-27.

## Adding a package: search, then write

The **Package** kind of Add packages, toolchains or settings (`a`), the one it opens on, finds a package and writes it into the repo's file for it, so the usual fix
installs it through chezmoi. HermitCrab installs nothing itself: after adding, the package shows as **missing** until `f`
(or `chezmoi apply`) runs its package script. Adding reloads the repo, as every add does, so the status screen lists it
straight away.

```mermaid
graph LR
  Q[query] --> B[Homebrew: its JSON index, cached]
  Q --> W[WinGet: winget search]
  Q --> M[mise: mise registry --json]
  B --> R[results, each as it arrives]
  W --> R
  M --> R
  R --> P[pick one: what it writes, where]
  P --> F["Brewfile(.profile) · configuration(.profile).dsc.yaml · mise's [tools]"]
  P --> S["hermitcrab.yaml, when it has a note"]
```

**Where it searches.** This machine's own package managers: Homebrew's formulae (and its casks on a Mac), the Mac App
Store on a Mac, and mise on macOS and Linux; WinGet and mise on Windows. A backend turned off in Settings isn't searched. The sources run at once and
each one's results go up as it answers; one that's missing, offline or past its time limit says so beside the others' and
holds nothing up. A query needs two letters; a leading `-` is dropped, so it never reaches a command as an option.

| Source | Searched with | Notes |
| --- | --- | --- |
| Homebrew | https://formulae.brew.sh/api/formula.json and `cask.json`, cached | Names, descriptions, versions and homepages without running brew. Cut down to what a search needs and kept in HermitCrab's cache (`~/Library/Caches/hermitcrab/brew-index.json`, `~/.cache/hermitcrab/` on Linux): about 4.4 MB, from 53 MB of JSON that's 7.7 MB gzipped. A cache older than a day is refreshed with its ETags, so an unchanged index costs a 304. Offline, the old cache is searched and the results say how old it is; with no cache at all, `brew search --formula` / `--cask` and `brew info --json=v2` answer from Homebrew's own copy of the index. Disabled packages aren't offered; deprecated ones say so. |
| WinGet | `winget search --query <q> --count 50` | Every source winget has, the Microsoft Store's (`msstore`) too, though a Store package can't be added (below), so `winget`'s own results come first and the rest after them. A text table, read as `winget list`'s is. No description: the row says what matched (`Tag: ripgrep`). |
| App Store | `mas search <q>` | A Mac's Mac App Store, through [mas](https://github.com/mas-cli/mas), in the store's own order (Apple's search, which matches descriptions too), with each app's store number and version. Searched with Homebrew, since its apps go in the Brewfile. No mas: the results say `brew install mas` installs it. |
| mise | `mise registry --json`, read once and searched here | Every tool mise knows by a short name, with its description and backends. A mise without `--json` is read through its plain table (names and backends only). No mise: the results say it isn't installed. |

Each result shows its name and id, the newest version its index knows, the source, and whether the repo lists it already
(and in which file) or it's installed here (`brew list`, `mas list`, `winget list`, `mise ls --installed`). A query matches when every
word appears in the name, another name (aliases, old names, a cask's own name, a mise tool's backends) or the description,
and the best come first: the name itself, then another name, then names starting with it, then containing it, then
descriptions. Homebrew's formulae and casks are ranked together, so `firefox` finds the cask before the formulae that only
mention Firefox.

**What it writes.** Picking a result shows the line and the file before anything is written:

- a formula or cask: `brew "ripgrep"` or `cask "firefox"` at the end of the Brewfile;
- an App Store app: `mas "Xcode", id: 497799835` at the end of the Brewfile, which `brew bundle` installs with mas
  (installing mas first when it isn't there). Its name goes in the line as the store has it, so a name with a quote, a
  backslash or a `#` is refused. Its item in `hermitcrab.yaml`, when it has one, has the same name as its id, spaces and
  all (`id: 1Password for Safari`). A staged one is `os: macos`, as a staged cask is, and so is one with a recipe;
- a WinGet package: a `WinGetPackage` resource in `configuration.dsc.yaml`, from the `winget` source, indented
  as the others are;
- a mise tool: `ripgrep = "latest"` (or the version typed) under `[tools]` in mise's config, in its source as chezmoi names
  it, with the `mise install` scripts and mise itself in the package file, as a mise toolchain has. A config on this machine
  that isn't in the repo is refused, since chezmoi would replace it.
- a note, when one is typed: a `kind: package` item in `hermitcrab.yaml` with its `backend:`.

In a repo with profiles, the For row lists every machine (the shared file), then this machine's profile's file
(`Brewfile.work`, `configuration.work.dsc.yaml`), marked as this one and chosen, then each of the repo's other profiles'. A
profile's file is created with its `.chezmoiignore` pattern when the repo has none, and needs no shared file beside it: the
install script checks for each file (chezmoi's `stat`) and runs only those the repo has, the shared one first, so a script
with neither does nothing and succeeds. An install script drafted before that check includes the shared file whatever, and
fails to render without it; beside one of those (`RepoActions.ReadsSharedFile`), a profile's file is offered only once
the repo has the shared file, and is refused until then rather than written. Another profile's file installs nothing here: its package shows as "can't
check here", and the confirmation says so. mise's config has no profile files. A repo with no
Brewfile or WinGet configuration yet gets one, with its `.chezmoiignore` line and the
`run_onchange_before_install-packages` script, so packages install before the rest of an apply.

Every file is worked out and read back before any is written, as the other adds are. Refused, with nothing written:

- a package any of the repo's files lists already, by its name or another of its names (a tap's `homebrew/core/git` is
  `git`), saying which file;
- a cask whose name a listed formula has (or the other way round): HermitCrab keeps one item per name in a Brewfile;
- a name that isn't written like one of its package manager's (a quote, a space, a line break), since a Brewfile is Ruby
  and the WinGet configuration YAML;
- a mise version with anything but letters, digits and `. _ : + @ / -`;
- a WinGet package known to fail inside `winget configure`, where one failing unit stops the whole configure on every
  machine: `jdx.mise` (add a tool from mise's results, and mise's own script installs it with a plain `winget install`),
  Python's install manager (an MSIX package: add Python as a toolchain instead), and anything from the Microsoft Store,
  whose apps are mostly MSIX and install only while someone is signed in at the desktop, or from any source but
  `winget`'s, which the configuration installs from. Each says so as soon as it's picked.

### Adding a list of packages

Someone who knows what they want can give the Add screen a list instead of one query: `+` on the Package kind opens it,
and so does typing a comma into the search or pasting lines into it. The names are separated by commas or new lines,
never spaces, since a name can have them (`visual studio code`). A line with a comma is read as a sentence lists things:
its last name may follow a separate `and` or `&`, with or without a comma before it (`chrome, ripgrep, node and task`),
and a full stop at the end of the line goes, while dots inside a name (`Google.Chrome`) stay. A name on a line of its
own is kept whole, since an app's name can have `and` or `&` in it, and only a separate word counts (`pandoc` is
untouched). Blank entries, list bullets (`-`, `*`, `•`, `1.`, `[ ]`), quotes and repeats (compared without case, spaces
or hyphens) are dropped. The text is untrusted: a paste on the Add screen has its escape sequences and control
characters taken out before it's shown, each name again before it's searched, and a leading `-` goes too. In the list's
box ↵ is a new line, so a terminal that sends a paste as keys (no bracketed paste) still gives the whole list; ⇥
searches. At most 100 names are searched.

```mermaid
graph LR
  L[names: commas or lines] --> S["each searched in every source, 3 names at once"]
  S --> C{clear match?}
  C -->|yes| R[ready]
  C -->|no| N[needs a choice / not found]
  R --> V["review: refused? already listed? same as another name?"]
  N --> V
  V --> A["a: one write for every ready row"]
```

**Matching.** Each name is searched as a query is, in every source at once, with at most three names searching at a time
(`winget search` is a process a query); the review shows how many are done, and esc stops the rest, which stay as "not
searched" for ↵ to search again. A name's match is picked for the person only when it's clear
(`PackageMatcher.ClearMatch`):

- a result is an *exact* match when the name is its id, its own name or another of its names (an alias, an old name), with
  case, spaces, hyphens and underscores not counting, so `Visual Studio Code` is `visual-studio-code`; a tap's formula
  counts by its short name, and a WinGet id by what follows the publisher (`Google.Chrome` for `chrome`);
- exactly one exact match from this OS's package manager (Homebrew, WinGet), and none from mise's, is clear;
- one from this OS's package manager and one from mise's is clear only when something shows they're the same project
  (`PackageMatcher.SameProject`). A shared name isn't enough: Homebrew's `task` is Taskwarrior and mise's is go-task, and
  `air`, `nu`, `grok` and `coreutils` differ the same way. What counts is a repository both name
  (`PackageMatcher.Repositories`): for Homebrew, the GitHub or GitLab repository in the formula's homepage or source
  download (kept in HermitCrab's copy of the index for this), for mise, the one its `aqua:`, `ubi:`, `github:`,
  `gitlab:` or `go:` backend installs from. On Windows, `winget search` gives no homepage, so a WinGet id's publisher
  being the repository's owner counts (`sharkdp.bat`, `jqlang.jq`). mise's own tools (a `core:` backend: `node`,
  `python`, `go`) are the language they're named for. Descriptions don't count: different tools can be described alike.
  When it's clear, this OS's package manager's is the one picked and mise's stays offered; when it isn't, both are offered
  and the review says why;
- a WinGet result from the Microsoft Store, or any source but `winget`'s, can't be added, so it doesn't count here and
  comes after those that can: `vlc` is clear with `VideoLAN.VLC` though the Store has a VLC too. A name whose only exact
  match is one of those is matched with it, so the review says why it can't be added rather than "not found";
- with none from this OS's package manager, exactly one exact match from mise's, and none from the App Store, is clear;
- an App Store app comes after Homebrew's formulae and casks: one exact formula or cask is clear though the App Store has
  an app of that name too, and the app stays offered. With none from Homebrew or mise, exactly one exact App Store app is
  clear;
- when any source failed or timed out for a name, nothing is clear for it: the one that didn't answer may have had another
  match. The App Store is the exception: since its apps come after Homebrew's, it failing alone leaves a clear formula or
  cask clear, and the review says its apps aren't among those found. A source that isn't on the machine (WinGet on a Mac,
  mas or mise not installed) doesn't count against it;
- anything else needs a choice: no exact match (`chrome` only appears in the `google-chrome` cask's name) or more than one
  (a formula and a cask both answering to `docker`). Picking a doubtful match would install the wrong software.

**Review.** One screen lists every name with its match, its source and its state: ready, needs a choice (↵ shows what
was found, exact matches first, with the highlighted one in full under them as the search shows its results: name,
source, version and installs, the description over two lines, and the page, which ^o opens), already listed (by the same
rule as one package, for the file chosen), refused (the reason is under the rows), not found (e edits the name and
searches again), the same package as an earlier name (it's added once), or skipped (x, and x again brings it back). Who
they're for is chosen once, from the For choices of this OS's package manager; each package then goes to its own package
manager's file for that choice, and mise's config, which has no profile files, is every machine's whichever is chosen.
`a` adds every ready row; the rest are left out, and the confirmation names them. A list has no Setup stage or note: a
package that needs one is added on its own. A stage or note already typed on the form when the list opens isn't applied
to the list's packages; the list says so, and they stay on the form for esc.

**Writing.** Adding one package and adding a list are the same call, `RepoActions.AddPackagesAsync`, which takes any mix
of package managers and files (`PackageAddition`: a search result and its destination). Every addition is checked first
(the refusals above, a mise version, the same package twice, a stage its `hermitcrab.yaml` item already has otherwise),
then every file is worked out on top of the ones before it (the second mise tool goes into the config the first one
created) and read back, then each staged package is checked against its file as the whole batch leaves it, and only then
is anything written. So one that fails, even the last, leaves every file as it was, and the review stays open saying
why. chezmoi is asked where mise's config is once for the whole list, and the repo is reloaded once.

A review row holds a list of packages: its own, and its other OS's pair when that's turned on (the cask `firefox` with
WinGet's `Mozilla.Firefox`), both written in the same call; the one-package form does the same. Only a repeated main
package makes a row a repeat: a pair two rows share is written once, with the first row that adds it. How a pair is
found (Homebrew's index, WinGet's `source2.msix` read with the system's SQLite, and a candidate's manifest from
WinGet's CDN, which is all that's sent) is in `site/src/docs/adding-packages.md`, "The same app on the other OS".

### Another OS's packages: finding this OS's, or marking them as having none

A repo made on one OS lists packages another can't install: Homebrew's on Windows, WinGet's on a Mac or Linux
(`Counterparts.Of`, which leaves out a cask on Linux, since Homebrew checks it there and pairing has nothing for it, and
`mas`, tap and other Brewfile lines). Each shows as "can't check here". The Enter menu on one has **Find its Windows
package…** (`e`, named for this OS) and **No Windows version…** (`n`).

```mermaid
graph LR
  E["↵ e on firefox (cask)"] --> L["PackagePairing.LookUpAsync"]
  L -->|a match that installs here| F["the form: Mozilla.Firefox, picked, with why"]
  L -->|none| S["the search, on the plain name"]
  L -->|couldn't look| S
  S -->|"^n"| M["hermitcrab.yaml: os: [macos, linux]"]
  F -->|"↵"| W["configuration(.profile).dsc.yaml"]
```

**Finding it.** `e` opens the Add screen (`AddItemViewModel.FindCounterpartAsync`) at once, saying it's looking, while
pairing looks up the original as it does for a pair. `LookUpAsync` says whether it could look: a missing index or a
manifest that couldn't be read where it might have decided the answer is `PairLookup.Failed`, not "none", with why:
`Problem`, short, names the source and what failed (a download and its HTTP status, a timeout, a zip or database that
won't read), and `Detail` has the address, each exception's type and message (`HttpIndexDownloader.Chain`), and for
WinGet's index SQLite's version, the statement and its result code (`SqliteFile.Problem`). The search's note leads with
`Problem`, cut to fit two lines at 80 columns, and leaves out what the status line says already (a source that isn't
here) and the `^n` the hint line has; `Detail` goes to the Log view. `HttpIndexDownloader` tries a download that failed
on the way (no connection, a timeout, a 5xx) once more, and an index that didn't load isn't kept
(`WingetIndex.LoadReportingAsync`, `BrewSearchSource.PairingIndexAsync`), so the next lookup downloads again. A match
is used only when it installs here (`RepoActions.OtherOs` is null for it), and goes on the form as a picked search
result would, with the original, the match's publisher and homepage, and its reason, and with no other-OS pair offered:
the original is that. Its file is this OS's for the same machines as the original's (`RepoActions.CounterpartDestination`,
the same rule as a pair's): the shared file's package goes in the shared file, a profile's in that profile's file, whatever
this machine's profile is. The original stays, and the two are linked (below), so they show as one item. When the repo
lists the match already, the form says which file has it, and ↵ writes only the link (`RepoActions.LinksOnly`); the same
when the person picks a listed package in that search. An App Store app picked in that search is added beside the original
but not linked (`RepoActions.CanLink`), so the two stay separate items. One the repo lists already has no link to write:
↵ only remembers it (`AddItemViewModel.RemembersOnly`), as `a` does in the review of them all, and nothing in the repo
changes. Either way it's kept by its store number (`Counterparts.Key`, `mas:497799835:xcode`), so the original isn't
counted as left to find. With no match the search opens on `Counterparts.PlainName` (a tap's
formula by its own name, a WinGet id without its publisher) and says no package is clearly the same app, or that it
couldn't look; esc there closes the Add screen, since the form was never shown. What the person does while it looks wins:
a search they open or a package they pick isn't replaced by a late answer.

**Marking.** A package with no version for this OS is marked in its own `os` list in `hermitcrab.yaml`, not with a key of
its own, so every version of HermitCrab reads the file as before (the spec loader refuses unknown keys). A Homebrew
package with no Windows version gets `os: [macos, linux]`, a WinGet package with no Homebrew version `os: [windows]`
(`Counterparts.Taken`): only OSes its package manager can't run on come out, so on its own OS nothing changes. Everything
that reads `os` goes through `SpecItem.AppliesTo`, which still holds there: the check (`Applicability`), Homebrew on Linux
(`Prerequisites.WantsLinuxHomebrew`), shell setup, profile switching and machine setup. The package scripts run
`brew bundle` and `winget configure` on whole files and don't read `os` at all. A hand-written `os` list that leaves this
OS out counts as a mark.

`RepoActions.MarkNoCounterpartAsync` edits the text, never re-serialises it: with no entry it writes one after the last item
(`id`, `kind: package`, `backend`, `os`), turning `items: []` into a list; an entry already there keeps its keys and
comments and gets an `os` line, or its `os` list loses this OS, keeping the line's comment. CRLF files stay CRLF. The result
is read back (no errors, the same items in the same order, the entry's other fields unchanged) before it's written, and
never committed. `UnmarkAsync` puts the OSes back, drops `os` when that's every OS, and drops the entry when the mark was
all it held, leaving the file as it was before, byte for byte. Nothing marks a package by itself: `n` asks first, and `^n`
in the search is the person's own key. Marked, the package's entry makes it a spec item, so `x` (leave out, for packages
the spec doesn't mention) no longer offers it. The detail pane's fix line says it's marked,
with `n` to look again; for one that isn't, it points at `e`.

**All of them at once.** With more than one left, the Enter menu also has **Find Windows packages for all N…** (`E`, also
a status-screen key and a What's next step with the real count). It opens the list review
(`PackageListViewModel.FindCounterpartsAsync`) on every other OS's package, less two kinds that are counted and never
looked up: marked ones (a hand-written `os` list counts), and ones whose counterpart this machine found before and the repo
lists now ("already there"). What was found is kept in `counterparts.json` in HermitCrab's cache (`CounterpartCache`), a
fact about two packages rather than about a repo, so What's next (`RepoActions.CounterpartsLeftAsync`) counts what's left
without looking anything up. Pairing then looks up every row at once (`IPackagePairs.LookUpAllAsync`), each row taking its
answer as it comes, with the progress on the first line and nothing else held up. Only pairing's match is picked; the rest
are searched for by their plain names (`PackageMatcher.MatchAllAsync`) with nothing picked, even a name a typed list would
pick, so each row is ready, needs a choice, or wasn't found. A row pairing couldn't look up, or whose search had a source
fail (`PackageMatch.Complete`), is "couldn't look" instead: never "not found". One pairing couldn't look up shows its
`PairLookup.Problem` on its detail line (`AddItemViewModel.Reason`), and each distinct `Detail` goes to the Log once per
look, not once per row, since offline they all fail for one reason. Those go together at the end, and `r` (or `↵`
on one) looks again. In the review, `x` leaves one out, `n` marks one, and `N` marks every row not found, never one that
couldn't look. Nothing is written until `a`, which sends the ready ones and the marks to `RepoActions.AddPackagesAsync`
together, so a refusal leaves every file as it was, and reports how many were found, to choose from, not found and
skipped. Each counterpart goes in the file for its original's machines, so there's no For row. Opening the review puts
What's next's step aside until HermitCrab starts again; `E` and the Enter menu still open it.

### Linked packages: one item for both OSes

A Homebrew package and a WinGet package for the same app are linked by a comment on the Brewfile line:

```ruby
brew "awscli" # winget: Amazon.AWSCLI
```

It's a comment because both files are other tools' and the spec loader refuses keys it doesn't know: `brew bundle`
ignores it, and every version of HermitCrab still reads the file. Only a `brew` or `cask` line can have one: an App Store
app (`mas`) can't be linked. `BrewfileParser` reads it into `NativeEntry.Link` with
`PackageLinks.Read`: a `winget:` token anywhere in the line's comment (after other text, or after a `;`), its id only when
it's written like a package name (`PackageRef.IsWritable`, at most 128 characters), since the file is untrusted. A `#`
inside the quotes isn't a comment.

**Reading.** `ItemCatalog.Build` folds each linked pair into one `CatalogItem`, given the OS it's for. On Windows the
WinGet item is the item and the Homebrew one its `Linked`; on a Mac or Linux the other way round. So the item has this OS's
real state, and the other OS's package has no row of its own and isn't counted under "can't check here". A link whose
WinGet package isn't in the repo is no link. A WinGet package links to one Homebrew package: when two lines name it, the
first wins and the second is an ordinary item. Item ids don't change, so the fleet file and `hermitcrab status` key the
item as before; the folded item isn't checked, and `FleetState.WithResults` leaves it out.

`Workspace.Items` is the listed set, one per app. `Workspace.AllItems` adds the linked items, for questions about what the
repo holds: whether a package is listed (`RepoActions.AlreadyListed`, the search's marks), the specs that removing an
item leaves, profiles, setup's Linux Homebrew and shell lines. `ForeignPackages` reads `Items`, so a linked Homebrew
package isn't offered `e` on Windows.

What shows it: the source column says both (`winget + brew` on Windows, `brew + winget` on a Mac), and `backend:` in the
filter matches either. The detail pane lists each side with its file (`windows  winget Amazon.AWSCLI · configuration.dsc.yaml`,
`mac  brew "awscli" · Brewfile`) and the homepage. `PackagePages` looks up the item's own page as before; when it has no
site, it takes the linked side's from caches only (Homebrew's index, `winget-manifests.json`), so the pane never waits.
On a machine that has never cached Homebrew's index (a freshly set-up PC, where only the search would fetch it), the
lookup says so (`ItemPages.WantsBrewIndex`), and the pane starts `BrewIndexWarmer`: the search's own download and cache,
in the background, at most once a session. When it lands, the pane looks the item up again and fills in the homepage,
only if that item is still the one shown. A download that fails shows nothing and isn't tried again that session. WinGet
manifests are never fetched for browsing: the ones pairing cached are enough. The Repo pane keeps both files and marks the other side's. The Spec tab still shows each file as
written, with both sides' lines on the band. `status --json` adds `"linked": {id, backend, file}`.

**Writing.** A link is written only from something the person confirmed (`PackageAddition.Counterpart`): a package added
with its other OS's pair, on the form or in a list; `e` on another OS's package and ↵; or `e` when the repo lists the
match already, where ↵ writes only the link. `RepoActions.AddPackagesAsync` writes links after the packages
(`RepoActions.LinkAsync`), on the Brewfile line as the batch leaves it, so a failed link leaves every file as it was. Both
packages have to be in the repo once the batch is written. In a batch a link is one to one, as the catalog reads it: when
two rows share a pair, only the first is linked.

`PackageLinks.WithLink` edits the line's text, never the file around it: with no comment it appends ` # winget: <id>`; a
link already there gets the new id; any other comment keeps its text and gets `; winget: <id>` after it. CRLF stays CRLF.
The result is read back (the same declarations, and only that line's link changed) before it's written, and never
committed. `PackageLinks.WithoutLink` takes it off again, dropping the comment when the link was all it held.

**Removing.** Removing a linked item asks which: `y` takes out only this OS's package, `b` both, and no is the default as
ever; the question names the package that would stay. `RepoActions.RemoveAsync(item, withLinked)` works out every file
first and writes all of them or none, as any removal does. With both, each side leaves its own file, and its spec entry
if it has one. With only this OS's on Windows, the Brewfile line stays and loses its link (`PackageLinks.WithoutLink`,
which keeps the rest of the comment and the line endings); on a Mac or Linux, the Brewfile line goes and the link with
it. Either way the other OS's package is an item of its own again, and the summary says where it stays and for which OS.

### Editing an item: Add's form, filled in

`c` on the Repo tab, **Edit…** near the top of an item's ↵ menu, and **Edit** in the command palette all open the same
thing: Add's form (`AddItemViewModel.ForEdit`, in `AddItemViewModel.Edit.cs`), filled in with what the item has now,
titled `Edit <id>`, with ↵ saving instead of adding. Its first line names the item and the files an edit would write. Only
an item the repo lists can be edited (`InSpec`, or a native line); something only on this machine has nothing to edit.

| Kind | What the form can change |
| --- | --- |
| Package | its machines (the shared file or one profile's, which moves the line or resource), the OSes it's for (in `hermitcrab.yaml`), its version (a mise tool's, or WinGet's `settings.version` pin, empty to unpin), its other-OS link (change, unlink, or "no version for this OS"), note and stage (not mise, which has no stages), and its recipe when the library has one that covers it ([Recipes](#recipes)) |
| Toolchain | its version, its id (which follows the version while it's the suggested one, so `dotnet-10` becomes `dotnet-11`), its installer when it runs here, fnm's default, note |
| Setting | note, and its check unless it's from the settings library |
| Folder | its path (with the same Dropbox rule as Add), note |
| Font | note, which makes its `hermitcrab.yaml` entry when it has none |
| Manual step, wish | note |

A Brewfile has no versions, so a Homebrew package's form says Homebrew installs its current one instead of showing a
version field. A linked pair (`brew "awscli" # winget: Amazon.AWSCLI`) is one item in two files: its note and stage
change on both spec entries, a move takes both sides to the same profile, and the version field names the WinGet side's.

**Planning.** `RepoActions.BeginEditAsync(item)` reads every file the item lives in and keeps a snapshot of each text, then
returns an `ItemEditor` (`RepoActions.Edit.cs`): its `Current` fields, what the form may show, or a `Refusal` and the file
to open instead. Each keystroke re-plans after a short pause (`ItemEditor.PlanAsync`): the new text of every file, made
from the snapshot by line-level helpers (`WithKeys` and `WithNewEntry` for `hermitcrab.yaml`, `MoveBrewLine`,
`MoveWingetResource`, `WithWingetVersion`, `WithMiseVersion`, `PackageLinks.WithLink`/`WithoutLink`) and Add's own `ToolchainFilesAsync` for an
installer's files, and one plain sentence per change, which the form shows under the hint as
`↵ saves …` (or why it can't). Names, versions and paths go through Add's own validation, since the Brewfile is Ruby and
the WinGet configuration YAML.

**Reading back.** Each new text is parsed again before anything is written: `hermitcrab.yaml` must hold the same items
in the same order with only the edited entries' fingerprints changed; a Brewfile, the same declarations with only the
edited line changed; a WinGet configuration, the same resources with only that one's settings; mise's config, the same
tools with only that version. Anything else refuses with "edit it by hand". Lines are edited in place, so comments,
order, indentation, CRLF and comments that aren't HermitCrab's stay. A move takes the line, or the resource with its
indent re-made for the other file, and creates the profile's file when it isn't there.

An entry written on one line, in braces (`- { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows, stage: 10 } # the CLI`),
is edited inside its braces (`RepoActions.Flow.cs`): a note, stage, os, version link or "no version here" is written
there, quoted when it needs to be, and a value taken out takes its key with it; its comment stays after the braces.
When the one line wouldn't read back as the same entry (a check over several lines, say), just that entry is rewritten
as a block, its comment moved to its first line. Braces over several lines, or with a comment inside them, are refused
in plain words, and nothing is written. Removing such an item takes its line out. Whenever a change would leave
`hermitcrab.yaml` with an error, the refusal says so in HermitCrab's words, not the YAML parser's.

**Saving.** `ItemEditor.SaveAsync` reads each file again and refuses when one changed since the form opened. It writes
every file or none: a write that fails puts the ones already written back. A plan with no change writes nothing and says
so. Nothing is committed, installed or upgraded. The repo reloads, the edited item stays selected, and it's checked
again (just that item when Check on launch is off).

**fnm's default.** fnm has one default per runtime. Making a toolchain the default takes `default: true` off the one that
had it, in the same save; taking it off the only default is refused, since one has to stay.

**Not edited here**, each with a reason and, where it helps, an offer to open the file in the Spec view (where `e` opens
your editor):

- a dotfile, which is its own file;
- a version in a templated or encrypted mise config (`.tmpl`, `encrypted_`), or a line HermitCrab can't read back
  exactly, such as a Brewfile entry over several lines or a mise tool written as a table;
- anything in a `hermitcrab.yaml` with errors, until they're fixed;
- a package listed in more than one file, or with `profiles:` in its spec entry, isn't moved;
- a WinGet resource with its settings written inline doesn't get a pin;
- a package's own identity: to swap it for another, remove it and add the other. Replacing from search was left out,
  since a new id also changes its spec entry, links and other machines' results;
- a setting's Set and Open commands and its stage, a toolchain's runtime, and the id of anything but a toolchain.

## Item states

Every item ends in one of six states, listed here in the order a status list shows them:

| State | Meaning |
| --- | --- |
| **drifted** | Present, but different from the spec: a dotfile edited by hand, a setting changed back, the wrong version. |
| **missing** | Should be there and isn't. |
| **check failed** | The check couldn't produce an answer: the tool isn't installed, it timed out, or its file is broken. |
| **manual** | An unticked manual step or wish, or an installed package that still needs first-run setup. |
| **can't check here** | Doesn't apply to this OS, or needs a desktop session and this is SSH. |
| **ok** | Matches the spec. |

"Can't check here" is decided **before** any command runs, from the item's `os` list, which platforms its
package manager runs on, and `session: local`. So it always says why, and it's never a failing command in
disguise.

"Check failed" is the one state the original spec didn't have. A broken check is neither drift nor
"not applicable", and calling it either would be dishonest.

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

## Each tool's quirks

These came from recording real output (see `tests/HermitCrab.Engine.Tests/Fixtures/`):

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

## Profiles: one repo, different kinds of machine

A repo can hold, say, a `standard` Mac and a `minimal-dev` Mac. The machine's profile lives in **chezmoi's data**,
not in HermitCrab: the repo's `.chezmoi.toml.tmpl` asks once, at `chezmoi init`, and chezmoi keeps the answer in the
machine's own config.

```text
{{- $profile := promptChoiceOnce . "profile" "Which profile is this machine" (list "standard" "minimal-dev") -}}
[data]
    profile = {{ $profile | quote }}
```

- **The repo's profiles** are that question's list. HermitCrab reads it from whichever `.chezmoi.*.tmpl` the repo has
  (the list may also be a variable set with `list`).
- **This machine's profile** is `.profile` in `chezmoi data --format=json`. A repo with no question and no
  `profiles:` in its spec never runs that, so it behaves exactly as it did before profiles.
- **Packages:** the shared `Brewfile` plus `Brewfile.<profile>`, and `configuration.dsc.yaml` plus
  `configuration.<profile>.dsc.yaml`. Each file is checked with its own `brew bundle check` (or `winget configure
  test`). A profile file's packages are only for that profile: on another machine they show as "can't check here".
  Versions are the machine's, read once, so a profile's packages show theirs like the shared file's.
- **Adding a package** offers every machine's file, this machine's profile's, and each other profile's, so a `minimal-dev`
  package can be added from a `standard` Mac. Nothing is installed for another profile; it shows here as "can't check here".
- **mise's tools** have no profile file: the config is a dotfile, so make it a template and put a profile's tools
  inside `{{ if eq .profile "work" }}…{{ end }}`. HermitCrab reads it as rendered for this machine, so another
  profile's tools aren't listed here at all, rather than showing as "can't check here". (mise's own
  `config.<env>.toml` would need `MISE_ENV` set on every machine, a second place to keep the profile.)
- **Spec items** take `profiles: [standard, …]`, which works like `os:`: an item for another profile is "can't check
  here", and no `profiles:` means every profile. A machine with no profile yet checks only what every profile shares,
  and HermitCrab warns that the repo has profiles.
- **The install script** a draft writes runs `brew bundle` on the shared Brewfile, then on this machine's profile's
  when it has one; both files' hashes are in it, so a change to either runs it again.

**The Spec view** tags each file in `[1] Files` with the profiles it's for, beside its mark: `work` for
`Brewfile.work`, `configuration.work.dsc.yaml` or the script of a setting with `profiles: [work]`, and `shared` for a
file every machine has (one word, so the wide layout's 40-column tree keeps the file names). In the file, the first line of an entry with `profiles:` in `hermitcrab.yaml`, and of a
`{{ if eq .profile "work" }}` block in mise's config, carries its own tag; lines of a profile's own file don't repeat
the file's. This machine's profile is drawn in the accent. A tag rather than a column or a group: it costs a row
nothing, so the tree keeps its groups and fits at 80 columns and in the compact layout. `p` (`P` back) steps a filter
through all, shared (every machine's) and each profile, named on `[1]`'s top border (`p profile: work (this machine)`): the tree
keeps the files with something for it, and the file mutes the lines that aren't. mise's config is tagged from its
source, the template unrendered: only an `if` made of `eq .profile "…"` tests (or'd together) counts, so an `else`,
an `and`, or a block on one line isn't tagged. A repo without profiles has no tags and no `p`.

How chezmoi's questions behave, as tested with chezmoi v2.73.3 and `--no-tty`:

| What | What chezmoi does |
| --- | --- |
| `chezmoi init <repo>` with no answer | Clones, then fails at the question (`error calling promptChoiceOnce: EOF`). The clone stays. |
| `--promptChoice profile=standard` | Ignored: the flag is keyed by the question's **text**, not the data key. |
| `--promptChoice "Which profile is this machine=standard"` | Answers it. A comma or `=` in the question can't be passed this way. |
| An answer that isn't in the list | Saved anyway: chezmoi doesn't check it, so HermitCrab does. |
| `init` again, with a value already saved | Keeps the saved value (`Once`); `--prompt` asks again. |
| `--promptDefaults` with no default | Fails with EOF, like no answer. |

So the welcome screen clones, and when chezmoi stops at the profile question, offers the repo's profiles and answers
with `--promptChoice` keyed by the question it read from the template. The list's last entry, "A new profile…", takes a
name the repo doesn't have yet: HermitCrab adds it to the end of the question's list, left uncommitted like any spec
edit, then answers with it; if chezmoi can't save it, the template is put back. "Start a new repo from this machine" names
this machine's profile (`standard` unless changed), writes the template with that one profile, and answers it the same
way. The status bar and Settings show the profile.

**What a draft lists:** every package Homebrew or WinGet says is installed, all ticked on the guide's first page, where
you untick what only this machine should have. They go in that profile's files, `Brewfile.<profile>` and
`configuration.<profile>.dsc.yaml`, not the shared ones: they're what one machine has, so a profile added later starts
with only what's shared, which is nothing until a package is added for every machine. On Windows, WinGet also lists parts of Windows itself, which come with
Windows or are installed as other apps' dependencies, and nobody chose them, so the draft leaves them out: the VCLibs,
Windows App Runtime and WinUI frameworks (`Microsoft.VCLibs.*`, `Microsoft.WindowsAppRuntime.*` and
`Microsoft.UI.Xaml.*`, whatever their version), App Installer (`Microsoft.AppInstaller`), Edge (`Microsoft.Edge`)
and the WebView2 runtime (`Microsoft.EdgeWebView2Runtime`). When some were, the guide's first page says so. Visual C++
redistributables, .NET, PowerShell and Windows Terminal stay in: people install those. One added from the Add screen,
or already in a repo, is checked like any other package. The guide numbers only the steps it will show, so with no
dotfiles found, saving the repo is step 2 of 2.

**Changing this machine's profile:** ↵ on Settings' "This machine's profile" picks one of the question's profiles. After
a yes (no is the default), which names the profile-only packages and items that stop and start being checked,
HermitCrab answers the question again the same way, with `--prompt` too when chezmoi kept the old value, and reads the
repo again. `--prompt` asks the template's other `prompt*Once` questions again too, so HermitCrab answers each with
this machine's value from `chezmoi data`, keyed by its text (`--promptString "Email address=me@example.com"`), and
refuses the switch when one can't be (no value, a multiple choice, a comma or `=`). It installs nothing: what the new
profile has that this machine doesn't shows as missing, to fix as usual. A name the list doesn't have, or one that
can't name a file, is refused. A repo whose template doesn't ask the question
has nothing to answer, so Settings offers "Enable profiles" instead (below), or `profile` set with `chezmoi edit-config`.

**Adding a profile to the repo:** Settings' "Add a profile" takes a short name (letters, digits, dots, dashes and
underscores, starting with a letter or digit, and not a name the list has in any case, since it names a file) and adds
it to the end of the question's `list`, inline or in the variable the question passes, leaving the rest of the template
byte for byte and uncommitted until it's saved. Its `Brewfile.<profile>` is made when a package is first added for it.
A template HermitCrab can't edit safely (the question asked twice, its list built some other way, its variable set
twice) is left alone and it says so. A repo with no profile question has no list to add to: turn profiles on first.

**Moving shared packages into a profile:** a package in the shared Brewfile or WinGet configuration goes to every
profile, so a repo drafted before drafts used the profile's files, or one that had packages before profiles were on,
gives a new profile everything the first machine had. Settings' "Move shared packages to a profile" (shown while a
shared file lists a package) takes one of the repo's profiles (↵ alone for this machine's), says how many move from
which file to which (and which file is deleted, and any install script or `.chezmoiignore` line it adds) before it
asks, no being the default. Each package moves as the edit
form's For moves one, its comment and link with it, both sides of a linked pair. A shared file left with nothing in it
but comments (or a WinGet configuration with no resources and nothing else) is deleted. One that still does something
stays: a Brewfile with a `tap`, a WinGet configuration with a setting resource. So does one that something needs: an
install script drafted before the shared file was optional, or any other script or template in the repo that names
it. Refused, with nothing changed, if any one package can't move as the edit form's For would refuse it (listed in a
profile's file as well, its profiles named in `hermitcrab.yaml`, its pair in another profile's file), if a shared line
isn't a package of its own to HermitCrab (another line of the same name stands for it), if the shared
Brewfile has anything but plain one-line `brew`, `cask`, `mas`, `vscode`, `whalebrew` and `tap` lines (an `if OS.mac?`,
`cask_args`, a `uv` line), if the
WinGet configuration's resources depend on each other or it has `assertions` or anything else beside its resources, or if a file changed since the move was worked out. Nothing is
installed or uninstalled, and the files are left for you to save.

**Turning profiles on:** a repo with no profile question (or no `.chezmoi.*.tmpl` at all) has Settings' "Enable
profiles" in place of the two rows above. It takes this machine's profile (↵ alone for `standard`, or the profile
chezmoi's config already has; the same naming rules as "Add a profile"), works out what it would write, and asks, no
being the default; i shows every line added or replaced. A yes:

- **With a config template** (TOML or YAML), adds two lines and keeps the rest byte for byte: the question at the top,
  offering only this machine's profile, and `profile = {{ $profile | quote }}` first under `[data]` (`data:` in YAML),
  at the indent of what's there. With no `[data]`, a new table goes at the end (or just before a `[data.…]` table); a
  `profile` already set to a plain string is replaced by the answer. A template it can't edit safely is refused, with
  why: `[data]` inside an `if`, `range` or `with`, data written inline or as dotted keys, `[data]` twice, `$profile`
  already used, `profile` set some other way, YAML that isn't one block-style document, or a JSON template.
- **With no config template**, makes one from this machine's chezmoi config (the file `chezmoi data` names as
  `.chezmoi.configFile`), so the next `chezmoi init` writes every setting in it back: its text as it is, each `{{` and
  `}}` in it written to print as itself (a merge command's arguments are templates of chezmoi's own), plus the same two
  lines. TOML and YAML configs only; a JSON one is refused. A config with no file yet gets HermitCrab's own template.
  The template is the repo's, so whatever the config holds goes to every machine that runs `chezmoi init` with it, and
  into git when it's saved: a key that looks like a secret (a token, a password) holding text is refused (`[age] passphrase
  = true` is a setting, not a secret), and values that are this
  machine's (an email address, its host name, a path in its home folder) are listed in the question's details to edit
  by hand, not changed.

Either way chezmoi's config file is first copied to `<config>.before-hermitcrab` (`-2`, `-3`… when that's taken), since
`chezmoi init` writes it again, and the summary says where. Then HermitCrab answers the question with `--promptChoice`
as the welcome screen does, answering the template's other `prompt*Once` questions with this machine's values as a
switch does, refused before anything is written when one can't be. If chezmoi fails, the template and the config are
put back. It installs nothing, and the template is left uncommitted for "save" to commit. The repo is read again, back
on Settings, where the profile row, "Add a profile" and the Spec view's `p` now work.

## Running it

```text
hermitcrab setup [REPO] [--profile NAME] [--source DIR] [--yes] [--manage-shell-profile] [--overwrite-local-changes]
hermitcrab status [--source DIR] [--json [--verbose]]
hermitcrab prompt [--verbose]
hermitcrab fix (ID... | --all) [--source DIR] [--dry-run] [--yes]
hermitcrab exclude (check | add | remove) FOLDER... [--backup | --search]
hermitcrab exclude list [--backup | --search] [--all]
```

- **`setup`** takes a machine from nothing to set up, without the TUI: see
  [Setting up a clean machine](#setting-up-a-clean-machine).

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
- **`exclude`** keeps folders out of backups and search: see
  [Keeping folders out of backups and search](#keeping-folders-out-of-backups-and-search).
- The spec repo is chezmoi's source directory (`chezmoi source-path`), unless `--source` names another.

chezmoi asks before overwriting a file that was edited by hand, and with no terminal that question fails the
whole apply. So `fix` passes `--force` to chezmoi: you've already confirmed HermitCrab's plan, which says
"Overwrite ~/.zshrc with the source version, replacing the edits made on disk" for exactly those files.

`tests/e2e/clean-vm-setup.sh` runs `setup` on a clean macOS or Linux VM, installing for real, and checks the result:
never run it on a machine you use.

`tests/e2e/mac-smoke.sh` runs `status` and `fix` end to end against real chezmoi and Homebrew in a
throwaway home directory, and `tests/e2e/windows-smoke.ps1` does the same on Windows against real chezmoi,
WinGet and PowerShell.

HermitCrab uses the same home directory chezmoi does: `%USERPROFILE%` on Windows, `$HOME` elsewhere. (.NET's
own answer on Windows ignores `USERPROFILE`, so with it pointed elsewhere a fix would have aimed at a
different home than the one checked.)

On Windows, WinGet's configuration feature has to be on, or every WinGet package reports "check failed" with
winget's own message, "Extended features are not enabled". Turn it on once per machine with
`winget configure --enable`. It updates App Installer from the Microsoft Store, which can take several
minutes and may end with an "operation aborted" error (`0x80004004`) when the update closes winget itself;
the feature is on all the same.
Setup offers to turn it on with the other prerequisites, once per machine
([The exception](#the-exception-hermitcrabs-prerequisites)).

## Keeping folders out of backups and search

`hermitcrab exclude` keeps a folder out of Time Machine's backups and Spotlight's search on a Mac, and out of Windows
Search on Windows; `--backup` or `--search` does just one. It needs no administrator, and is made for a `setting`:

```yaml
- id: git-not-indexed
  kind: setting
  os: [macos]
  check: hermitcrab exclude check "$HOME/Git"
  apply: .chezmoiscripts/run_onchange_after_git-not-indexed.sh.tmpl
```

with, in that script, `mkdir -p "$HOME/Git" && hermitcrab exclude add "$HOME/Git"`. The `mkdir` matters on a new machine:
none of them takes a folder that isn't there, and a script that fails stops the whole apply.

- **It exits** 0 when every folder stands where the verb wants it, 1 when one doesn't (or isn't there), and 2 when it was
  called wrongly or the OS couldn't be asked. A folder inside an excluded one counts as excluded, and a link counts as the
  folder it leads to. `add` and `remove` read the result back, so 0 means it's done. `--` goes before a
  folder whose name starts with a dash.
- **Backups on a Mac:** the exclusion is on the folder itself (`tmutil addexclusion`), so it follows the folder when it's
  moved and goes when it's deleted. Time Machine's other kind, on a fixed path, needs `sudo` and Full
  Disk Access; `check` counts one set in System Settings, but HermitCrab never makes one.
- **Search on a Mac:** it's the Search Privacy list in System Settings › Spotlight. macOS has no command for that list, so
  HermitCrab calls the functions System Settings does. Apple doesn't document them, so a macOS update could take them
  away; `exclude` then says so and exits 2. A `.metadata_never_index` file in the folder, the advice often given, does
  nothing on macOS 26.
- **Search on Windows:** it's a rule in Windows Search, the kind Indexing Options makes, set through the API Windows has
  for it. Windows Search only indexes some places to begin with (the users' folders, mostly), and a folder outside them
  counts as excluded. After `remove`, Windows Search says at once that it indexes the folder, but the running service can
  go on ignoring it, new files included, until Windows or its Windows Search service (`WSearch`) restarts. Files that were
  already in the folder come back when they next change after that. `exclude` says so, and leaves the service and your
  files alone.
- **Backups on Windows** aren't done yet. Without `--search`, `exclude` says that and does search; `--backup` exits 2.
- **`exclude list`** prints both. On Windows that's the rules a person or HermitCrab made, with Windows' own only counted;
  `--all` shows them. On a Mac, the search list is macOS's own. There's none for backups, so HermitCrab puts one together:
  what Spotlight finds with the exclusion's mark, the fixed paths in Time Machine's settings, and the folders kept out of
  search that are excluded from backups too, which Spotlight can't find. A folder excluded further inside one that's kept
  out of search is missed. Apps mark hundreds of their own files in `Library` folders, so those are only counted; `--all`
  shows them.

`tests/e2e/mac-exclusions.sh` runs the round on a real Mac, and `tests/e2e/windows-exclusions.ps1` on a real Windows, for
a VM.

## The views

The TUI's views are along the tab bar's right: **Status**, **Spec**, **Log** and **Settings**. `]` goes to the next and
`[` to the previous, round the end, past Settings when there are no preferences to edit; `L` and `,` still go straight to
the Log and Settings, and `esc` back.

**Spec** shows the spec repo as HermitCrab reads it, without leaving HermitCrab (`SpecFiles`). `[1] Files` lists the files
HermitCrab uses, found by the names the engine reads and writes rather than by looking around: `hermitcrab.yaml`; the
Brewfile and WinGet configuration and each profile's (`Brewfile.<profile>`, `configuration.<profile>.dsc.yaml`, for the
profiles the loader reads); mise's config as chezmoi names its source; and the chezmoi scripts HermitCrab writes (the
package and mise scripts, the toolchains' and each setting's `apply:` script). Last, **Machines** lists every
`fleet/<host>.yaml` git knows of (this machine's even without git): this machine's applies here and the others are
muted. A fleet file is a machine's, not a profile's, so it shows only while `p` is on all, carries no profile tag and
never `+` or `~`, since the save step leaves it out. HermitCrab writes these files, so `e` doesn't open them. With no
`fleet/` folder there is no Machines group. A file for another OS or profile is muted;
✓ marks one that applies here, `+` one not in the last commit and `~` one changed since, by the save step's rule (`git
status --porcelain`, the fleet file left out). `[2]` is the file with its lines numbered: the Status selection's lines on
the accent band (its Brewfile line, its WinGet resource, its `[tools]` lines, its entry in `hermitcrab.yaml`), found with
the parser that reads that file, and the uncommitted lines marked `+` (`-` where lines were taken out). Opening the view
shows the file holding the selection. `e` opens the file in your editor ([Where commands run](#where-commands-run)),
and `r` reads the repo again. In a repo with profiles, `p` filters by profile
([Profiles](#profiles-one-repo-different-kinds-of-machine)).

## Setting up a clean machine

Run `hermitcrab` on a machine with nothing on it, and it takes it the rest of the way: HermitCrab's own prerequisites,
the spec repo, then everything the repo describes through `chezmoi apply`. `hermitcrab setup REPO` does the same with no
TUI, for scripts and test VMs.

```mermaid
graph TD
  P["1. Prerequisites, in the plain terminal<br/>(the package manager, git, chezmoi;<br/>GitHub, if you want it)"] --> R["2. The repo<br/>(clone with a profile, draft, or a folder)"]
  R --> O["3a. The order: package scripts become before_"]
  O --> S["3b. The shell's lines, into the profile's chezmoi source"]
  S --> A["3c. One chezmoi apply of everything, with the terminal"]
  A --> C["4. Every item checked again: the status screen"]
```

### The exception: HermitCrab's prerequisites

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
- **What you see** (`Tui/Plain/PrerequisiteScreen.cs`): a small banner (`Tui/Plain/Banner.cs`: a crab, the name, the
  version `--version` gives and a welcome), then a checklist, one line per prerequisite with its mark, its state and why
  HermitCrab needs it, then one question naming what will be installed and saying the Mac asks for the password once.
  While they install, the checklist is drawn again in place with a live line: the latest line the current installer
  printed, cut to the terminal's width, and the log's path. At the end it says they're all ready and what happens next.
- **The log:** the output of every installer that runs collected (all but `sudo` and Linux's `sudo sh -c '…'`, below,
  which have the terminal) goes to `~/Library/Logs/hermitcrab/setup-<time>.log` on macOS,
  `%LOCALAPPDATA%\HermitCrab\Logs\` on Windows, and `$XDG_STATE_HOME/hermitcrab/logs` (`~/.local/state`) on Linux,
  not to the screen. When one of those fails, its last 15 lines are shown, with the log's path. When the log can't be
  written (the folder can't be made), the install goes on without one, and the failure tail is still shown.
- **The terminal:** colour only when the output is a terminal and `NO_COLOR` isn't set (`COLORTERM=truecolor` gets
  24-bit colour, anything else xterm's 256), every colour a theme token from `Themes/hermitcrab-nocturne.json`
  (`Styles/ThemeColors.cs` reads the embedded preset); ASCII marks and an ASCII crab without a UTF-8 locale; and with no
  terminal (piped, `TERM=dumb`) no escapes at all, each change a line of its own. What setup says and asks is wrapped
  between words at the terminal's width, with a column to spare, so a long question never breaks inside a word; a line
  that fits is left exactly as it is, and piped, every line is. A command or a shell profile's line is never wrapped, so
  it pastes as the one line it is.
- **Passwords:** `sudo -v` runs with the terminal (`InstallCommand.UsesTerminal`: nothing is redirected), so it asks for
  the password once, there. The installers after it run with their output collected (`IInstallProgress`), but they keep
  the terminal as their controlling terminal, so what they run through `sudo` uses the password `sudo -v` took, and a
  prompt they write to `/dev/tty` still reaches you (`tests/e2e/collected-prompt-reaches-tty.sh` checks that, installing
  nothing). On a Mac Homebrew's installer runs with `NONINTERACTIVE=1`: you've
  already confirmed the plan, so it doesn't ask again, and its `sudo -n` uses that password (read in Homebrew's
  `install.sh`, 2026-11-10). It also installs the Command Line Tools headlessly, through `softwareupdate`. On Linux the
  distribution's `sudo sh -c '…'` keeps the terminal, since it asks for the password itself.
- **Git on a Mac** is checked with `xcode-select -p` before `git` is run: without the Command Line Tools, `/usr/bin/git` is
  a stub that opens Apple's install dialog.
- **A window older than the install,** on Windows: where Windows doesn't let WinGet make links (no Developer Mode, not
  an administrator, so most PCs), WinGet leaves `%LOCALAPPDATA%\Microsoft\WinGet\Links` empty, puts chezmoi in its
  package's own folder under `WinGet\Packages` and adds that folder to the user's PATH in the registry. A window opened
  before that keeps its old PATH. So when something other than WinGet's configuration feature isn't found, the PATH is
  read from the registry, as a new window would, and put on this process's PATH, and everything is detected again before
  anything is offered: what's there isn't offered again, and the TUI started afterwards finds it too. The GitHub step does
  the same for the GitHub CLI, and `status`, `fix` and the commands that load the spec repo the same way read the PATH
  again and load again when chezmoi can't be found. When nothing is missing, no PowerShell is started for it.
- **Afterwards** each is detected again, and what was installed goes on this process's PATH, so chezmoi and the scripts it
  runs find it: Homebrew's prefix (`/opt/homebrew/bin` and `sbin`, what `brew shellenv` adds) and `~/.local/bin` first; on
  Windows the PATH is read back from the registry, where installers write it. A command that failed is named with what
  it said; without git and chezmoi, setup stops there. On Windows, when what was installed is found only through a PATH
  this process didn't start with, it says so ("chezmoi works here in HermitCrab now. If a PowerShell window opened before
  this can't find it, open a new one."): no program can change the PATH of the window it was started from by name.
  `install.ps1`, which runs in that window, brings it up to date afterwards ([installing.md](installing.md)).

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

In the TUI, Settings › **1Password** is a row after the backends (it isn't one: nothing is checked with it, and it
can't be turned off). It shows what `OnePassword.FindAsync` found: the app's folder and `op --version`, never
`op vault list` or anything else that could make 1Password ask for approval, so it says "access not checked". ↵ on it
(or `i` while the app or op is missing, as on mise's row) runs the `setup.1password` command, the same as `:1password`,
so it waits for a check or fix that's running. Over SSH or on Linux the row says why it can't set up there and offers
no key. When `chezmoi status` fails because a template needs 1Password (`OnePassword.NeededBy`, the text `RepoSetup`
recognises at init), each dotfile says so in plain words, with no detail (chezmoi's error can name the vault and item),
and its Enter menu offers **Set up 1Password**. Spec loading, a fix's preview and apply say the same.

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

### Keeping the setup on GitHub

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

### Where commands run

Homebrew's casks, the `.pkg` toolchain installers and uninstallers ask for a password or a question, and a TUI's own
screen can't take that prompt (the installer would wait for ever). So everything that can ask runs with a terminal of
its own: **Set up this machine** (`S`, `:setup`, or the What's next panel's first line on a machine that's never been
checked or has items not right), the Enter menu's **Fix** / **Fix (install)**, **Uninstall…**, **Undo…** and **Install mise**.

**In the terminal pane.** By default they run in a pseudo-terminal drawn in a pane over the body
(`Tui/Views/Pty`: Porta.Pty for the pseudo-terminal, XTerm.NET for the screen, its 16 colours the theme's `Hc.Ansi*`
tokens). The TUI writes the request to a file, as a handoff's is (`Tui/Host/Handoff.cs`: 0600 in a folder of the user's
own), and the pane runs `hermitcrab --run-in-pane REQUEST RESULT` on it (`Cli/PaneCommand.cs`). That runs it exactly as
the host runs a handoff (`HandoffLoop.HandOverAsync`), so the plans, their output, `stopping at the first that fails`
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
pseudo-terminal can't start (an OS Porta.Pty doesn't support, its shim not loading); and for everything when
`HERMITCRAB_NO_PANE=1` is set, for troubleshooting. The TUI, which runs as a child of the host (`Cli/TuiCommand.cs`,
`Tui/Host/HandoffLoop.cs`), writes its request and exits; the host runs it in the plain terminal, showing the plan and
asking where it asks, waits for ↵ and starts the TUI again. Its keys can't be stolen by the TUI's reader: the process that
ran the TUI has exited.

**The terminal's modes** are saved before each TUI child and put back after it, however it ended: on macOS and Linux
with `stty`; on Windows the console's input and output modes, with `GetConsoleMode` and `SetConsoleMode`
(`Cli/TuiCommand.cs`, `Tui/Plain/ConsoleModes.cs`). Consolonia turns line input, echo and processed input off and leaves
them off even after an ordinary quit, and PowerShell, unlike Command Prompt, doesn't turn them on again for the next
program, so a plain prompt there would show nothing typed and need ↵ twice. After a child that crashed, the screen
modes it left on are left too (the alternate screen, a hidden cursor, mouse reports), where the console handles escape
sequences. And since a window may already have been left that way, by an earlier run, an older HermitCrab or another
program, every `hermitcrab` but the TUI child and the terminal pane's command turns those three input modes on when it
starts, with input that isn't redirected, before it asks anything or saves the modes.

The Spec view's `e` opens the file in `$VISUAL`, else `$EDITOR`, else `vi` or `nano` (Notepad on Windows), and when the
editor exits the TUI starts again on the Spec view at that file, with the spec read again. With no editor at all the TUI
stays put and says where the file is.

### The order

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

### The shell's lines

mise and fnm need a line in the shell profile, or what they install isn't on PATH there; so does Homebrew where its prefix
isn't on PATH already (`/opt/homebrew` on Apple silicon, `/home/linuxbrew/.linuxbrew`). Setup works out which the repo
needs here (mise's tools or a toolchain through mise, a toolchain through fnm, a Brewfile), finds the login shell's
profile (`~/.zshrc`, `~/.bashrc`, or PowerShell's `Documents\PowerShell\Microsoft.PowerShell_profile.ps1`, under wherever
Windows has Documents), and leaves out a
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
| PowerShell's, with Documents outside the home folder and its `PowerShell` folder not linked back to `~\Documents` | Shows the lines: chezmoi can't write there. A `folder: documents` item for where it is makes the folders script link it (see [Windows folders](#windows-folders-documents-somewhere-else)). |

The lines are added before the apply, so the same `chezmoi apply` writes the profile with everything else.

### Applying everything

Setup checks every item, then shows the plan: what's where, and each script it will run again (a drifted or missing item's
script has its state cleared first, as a fix does). After confirmation and any [required package setup](#interactive-setup-after-installation), `chezmoi apply` runs over the whole source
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

`hermitcrab setup` exits 0 when everything is set up apart from optional manual steps, items that don't apply to this machine, and
items that wait on a person this session can't stand in for: official Python on Windows in a session that isn't elevated,
whose install manager an administrator installs once (`NeedsPerson`; see Toolchains). The closing summary names each of the
last kind with what that person runs, so exit 0 never hides one. One that's also drifted by another install of its runtime
(Homebrew's Python, say) still fails setup: removing that is a different job, which setup counts as left anywhere. It exits
1 when anything else is left, a prerequisite is missing, the apply failed, a file changed here would be replaced, or you
said no, and 2 when the repo can't be got
or loaded. Without a terminal and without `--yes`, it asks nothing and changes nothing.

## Removing and uninstalling

**Removing a spec item never uninstalls it.** Taking an item out of the spec and taking it off the machine are two different
things, and HermitCrab keeps them apart:

- **Removing from the spec** stops HermitCrab managing it: its line goes from `hermitcrab.yaml` and its native file (the
  Brewfile, the WinGet configuration, mise's config). That never uninstalls software or deletes a file from the machine:
  the package or font stays installed and the dotfile stays on disk; HermitCrab just stops checking them. In the repo, removing
  the last toolchain a chezmoi install script serves also deletes that script, since nothing uses it any more; a script
  another item still needs stays, and so does a package a remaining toolchain installs with (fnm or mise in the
  Brewfile), whose removal is refused, naming the toolchain. An item disappearing from the spec, by this or by an edit to
  the repo, never leads to an uninstall.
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

The confirmation defaults to **No**. A yes runs it with a terminal, as [Set up this machine](#where-commands-run)
does, because an uninstaller can ask a question or for a password (`sudo` in a cask's uninstall): in the terminal pane,
or handed over to the plain terminal when the pane can't be used. The commands are printed and run, stopping at the first
that fails, with how it went. When the pane is closed (or the TUI starts again) the screen opens with the outcome and,
when the uninstall worked, offers to remove the item from the spec too: kept there, the next apply would install it again.

### Undoing a setting

An ordinary per-user setting picked from the settings library (`tools/update-tweaks.py` generates the settings in `src/HermitCrab.Engine/Library/library.json`
from the local Windows and macOS choices, yannbertrand/macos-defaults, ChrisTitusTech/winutil and Raphire/Win11Debloat) can be undone, and only as a person's choice, the way an
uninstall is: **Undo…** (`u`) in the Enter menu of that setting. Nothing else undoes one: apply, fix, setup, saving and
taking it out of the spec never do, nothing in a pulled change to the spec leads to it, and there's no `hermitcrab` verb
or flag for it. A setting written by hand has no Undo, since HermitCrab can't know what it changed.

Each tweak carries, as data beside its `check` and `set`, what it writes: on macOS the `defaults` domain and key and the
app its `set` restarts (`killall Finder`) or whether it activates the value (`activate`, with `unset`: the value macOS acts on while the key isn't set); on Windows each registry value, with the local pair's default or WinUtil's
`OriginalValue` (or none, where WinUtil removes it). Each slot, the name a saved value's file takes, is one plain file name (letters,
digits, `.`, `-`, `_`, never `..`), so a saved value can't land outside HermitCrab's undo folder.

HermitCrab knows a setting came from the library because the add screen records it: picking a tweak and adding it writes
`tweak: <its id>@<version>` on the item, the version it was added from. A bare `tweak: <its id>` is version 1. Every
published version stays in the library unchanged, and a change upstream becomes a new version, so a setting added from an
earlier version keeps its link and its Undo. Only a setting that records a tweak, with that version's `check` still, offers Undo; one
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
| A value | `defaults write <domain> <key> -<type> <value>`, its own type (boolean, integer, float or string) | `Set-ItemProperty` with its own kind (DWord, QWord, String, ExpandString) |
| A value it can't write back exactly | Nothing: a dictionary, array, data or date | Nothing: Binary, MultiString or another kind |
| Not set before | `defaults delete <domain> <key>` | `Remove-ItemProperty`, if it's there |
| Nothing (set before HermitCrab saved values, or on another machine) | `defaults delete <domain> <key>`: macOS's own default | The local default or WinUtil's `OriginalValue`, or `Remove-ItemProperty` where it has none |

**A saved value is never lost.** One HermitCrab can't write back exactly refuses the undo: nothing runs, and the question
says where the saved value is, to put back by hand. A saved file that can't be read is refused the same way. On Windows
the restore stops at the first error, and removes a value only if it's there. A restore that fails keeps the saved value,
so it can be tried again. Then the app the `set` restarted is restarted the same way (`killall Finder`), so the value takes effect; an app
that isn't running doesn't make the undo fail, it picks the value up when it starts. A keyboard or trackpad setting whose `set` activates the value (Key repeat rate and Delay until repeat from version 2, the Trackpad settings Click weight and Dragging from version 2) is activated the same way, with `activateSettings -u` and only when this account is the one signed in at the Mac's screen (asked of macOS's own `/usr/bin/stat` and `/usr/bin/id`); otherwise it applies at the account's next sign-in. Deleting a key and activating leaves the value live as it was, so for a key that wasn't set (or nothing saved) Undo writes `unset` first (an integer, or a boolean as for three-finger drag), activates it, then deletes the key. Once the value is back, the saved
file is deleted, so a later set saves afresh.

The question shows the exact commands and defaults to **No**. A yes runs them with a terminal, as an uninstall does (the
terminal pane, or the plain terminal as the fallback); afterwards the screen offers to take the setting out of the spec as
a separate question: kept there, the next apply sets it again.

### Starting over on this computer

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
- HermitCrab's cache (the package index, remembered package matches and the library update), its preferences (`preferences.json`, with the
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

## Library updates

The library of settings and recipes ships inside the binary, and a newer one can arrive between releases, signed by
the maintainer ([Releasing: Library updates](releasing.md#library-updates) has the signing side). Repos pin what they
use to a version. On Windows, library updates can also refresh the Win11Debloat preset, categories, compatibility
guidance, administrator choices and cleanup app list. The picker resolves a preset when you review it. Saving
records individual choices. A later update leaves those choices and your selected package families alone.
Administrator entries refer to actions built into HC and keep their original approval requirements.

**When.** At most once a day, in the background, started the first time a run of HermitCrab reads the library (the
TUI and every command that loads the spec; not `--version`, `info` or `prompt`): nothing waits for it, not the first
screen, a check, setup or a fix, and a new library is used from the next time HermitCrab starts. It's skipped entirely
when **Download library updates** is off in Settings (on by default, saved in `preferences.json` as `libraryUpdates`;
headless commands read it too), or when the binary trusts no key (`LibraryKeys.Trusted` is empty).

**A recipe the library hasn't got.** When the spec names a `recipe:` (a version of one included) that the library in use
lacks, a newer library may have it, so this run doesn't wait for tomorrow: before the items are built
(`Workspace.LoadAsync`), HermitCrab waits for the background check if it's still going, and uses what it got when it
ran. When it didn't run (it ran earlier today, or another HermitCrab is checking), and every later time the run loads
the spec (a TUI reload), it checks at once, ignoring the daily limit. When another HermitCrab holds the lock, it waits
for that one to finish and looks at the copy it saved before downloading. After any such check it looks at the copy
again, whatever came of the check. The waiting is over in about 10 seconds whatever happens. A library it accepts is
used in the same run, adding to the built-in library exactly as one loaded at startup does, and the Log says so. The
same missing recipes are asked about at most once an hour (the state keeps when it last asked, and a SHA-256 of the
sorted `id@version` list it asked for; another list asks at once), so a typo in the spec doesn't make every run
download. Only `recipe:` does this; a setting's `tweak:` never does. Updates off, it doesn't happen, and the item's problem says to turn
them on (unless the binary trusts no key, when turning them on would fetch nothing); a failed download says so in the
problem too.

**What it sends.** One GET of
`https://github.com/hermitcrab-sh/hermitcrab/releases/download/library/hermitcrab-library.signed`, through the same
downloader as the package indexes (`HttpIndexDownloader`), with HermitCrab's version in the User-Agent. The file is
small and fetched at most once a day, so it's downloaded whole each time, with no ETag. Nothing about the person, the
machine or the repo.

**The file** is one line, `hermitcrab-library-signed 1 <signature>`, then the library's exact bytes. The signature is
ECDSA P-256 with SHA-256 (IEEE P1363, base64), over a fixed context string followed by those bytes, so it means only
"this is HermitCrab's library" and can't be reused for anything else the key signs. Library and signature are one file,
so a download never pairs one version's library with another's signature.

**What's checked, in order** (`SignedLibrary.Accept`), before anything inside the library is read:

1. HTTPS only, redirects included: the address the body came from after redirects (`IndexFetch.From`) must be HTTPS.
   .NET doesn't follow a redirect from HTTPS to HTTP in the first place; this is the second lock.
2. At most 4 MB: the download stops reading within one buffer past that.
3. The header line, exactly as above, and a signature that verifies with one of the public keys built into the binary.
   Each must be a P-256 key; another curve or a malformed entry verifies nothing.
4. Only then, the library's top-level `format` and `serial`: whole numbers, each named once, in a JSON object with
   nothing after it.
5. A `format` this HermitCrab reads, and a `serial` higher than both the built-in library's and the copy's, when the
   copy verifies. Nothing else is remembered. **If the copy is lost** (deleted, damaged, or the cache cleared), an older
   signed library can be accepted again. Its Windows catalogs may be older and it may lack newer entries.
   Published versions of settings and recipes stay unchanged, and specs pin them.

Every sentence below goes to the TUI's Log, or to stderr for a headless command, out of the way of output a script
reads. A refused file changes nothing and leaves one sentence, such as "A library update was refused, and nothing
changed: its signature doesn't match any key this HermitCrab trusts." A file no newer than the built-in library (a
release has caught up with it) is passed over without a word. The same bytes as the copy are unchanged, and nothing is
said. Offline or a server error is a failed check, said once in the Log, and tried again the next day; so is a check
that hasn't finished, body and all, within 60 seconds (the HTTP client's own timeout stops counting once the headers
are in), and any 304, since nothing asked whether the file had changed. The time of a check is written as it starts,
so one that stalls waits for its next turn like any other.

**One at a time.** A check holds `library-updates.lock` in the cache folder (opened so no other process can open it)
from reading the copy and the state to writing them. A second HermitCrab's daily check that finds it held skips: the
one holding it is checking already. A missing-recipe check waits for it instead, as above. A lock file that can't be
created at all is a failed check, said in the Log.

**The last good copy** is `library.signed` in HermitCrab's cache folder, the whole signed file, written to a temp file
and renamed over the old one, so it's never half written. Any program can write to the cache, so it's **verified again
every time it's loaded**, the same way as a download. With no copy, the built-in library is used. A corrupt, tampered or
oversized copy is set aside with a sentence in the Log and the built-in library is used; the next check, whatever the
day, deletes it and downloads again. (Deleted, rather than kept, so a refused download doesn't bring the check back at
every start.) A copy that can't be read at all is set aside the same way but left alone, and checks keep to the daily
schedule. A copy no newer than the built-in library (after updating HermitCrab) is ignored quietly. Turned off in
Settings, the copy isn't used, even though it stays. `library-updates.json` beside it holds when it last checked, and
when it last checked for missing recipes with the hash of their list. Over 8 KB, or damaged, it counts as no state,
which only means checking again. `hermitcrab reset` deletes the whole cache folder, all three files with it: the
folder updates use is found from the same home as everything else on the machine (`LocalTargetProbe.ResolveHome`).

**The setting itself** is read before every command, `--version` included, and that read never stops one. With no
`preferences.json`, updates are on. A preferences file that can't be read or parsed turns them off for that run, since
the person may have turned them off, and the Log says so.

## Where things live

- `hermitcrab.yaml`: what every machine should have, at the root of the chezmoi source repo.
- `Brewfile` and `configuration.dsc.yaml`: the package lists, beside it, with `Brewfile.<profile>` and
  `configuration.<profile>.dsc.yaml` for packages only one profile has.
- `.chezmoi.toml.tmpl`: chezmoi's config template, which asks which profile a machine is.
- `.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl` and `.ps1.tmpl`: the package scripts, which run
  `brew bundle` and `winget configure` when a package list changes. `before_`, so chezmoi runs them first
  ([The order](#the-order)).
- `dot_config/mise/config.toml` (or `.tmpl`): mise's config. It's a real dotfile, so it is **not** in
  `.chezmoiignore`; `.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl` and `.ps1.tmpl` run
  `mise install` when it changes.
- `.chezmoiscripts/run_onchange_after_install-<runtime>-<installer>.sh.tmpl` (and `.ps1.tmpl` for fnm): the toolchain
  scripts, which read their versions from `hermitcrab.yaml`.
- `fonts/`: the fonts, a folder or a file for each, and
  `.chezmoiscripts/run_onchange_after_install-fonts.sh.tmpl` and `.ps1.tmpl`, which install them.
- `fleet/<hostname>.yaml`: where one machine stands, meaning its manual-step ticks, the last check's
  states and what's left out of Not in setup there. It's committed beside the spec, and rewritten only when one of
  those changes.
- `brew-index.json` in HermitCrab's cache directory (not the repo): the package search's copy of Homebrew's index. Deleting
  it only means the next search downloads it again.
- `library.signed` and `library-updates.json` in HermitCrab's cache directory (not the repo): the last good library update,
  verified again whenever it's loaded, and when it was last checked ([Library updates](#library-updates)). Deleting them
  only means HermitCrab uses its built-in library until the next check.

All of these are in chezmoi's source directory, so **list them in `.chezmoiignore`**, or chezmoi copies them
into your home directory as if they were dotfiles:

```text
hermitcrab.yaml
Brewfile
configuration.dsc.yaml
Brewfile.*
configuration.*.dsc.yaml
fleet/**
fonts/**
```

HermitCrab warns when they aren't ignored, and leaves them out of the item list.

## In the code

- **`ITransport`** is how the engine touches a machine, with two exceptions (`MacSpotlightPrivacy` and
  `WindowsSearch`, below). It runs everything locally today, and it's the seam where SSH goes in phase 2.
- **`ItemCatalog`** merges the spec with the Brewfile, the WinGet configuration, mise's config, `fonts/` and chezmoi's file list.
- **`Applicability`** decides "can't check here".
- **`RuntimeCatalog`** is the toolchains' data; **`ToolchainBackend`** checks them, handing mise's and WinGet's to
  those backends; **`ToolchainScripts`** writes their scripts.
- **`RepoFonts`** reads `fonts/` and writes the scripts that install it; **`FontBackend`** checks it.
- Each **`IBackend`** checks the items of one kind and returns one result per item. **`Checker`** runs them
  in parallel and streams the results.
- **`Fixer`** turns drifted and missing items into `chezmoi apply` runs.
- **`Uninstalls.For`** says how one installed package or toolchain comes off the machine; **`Uninstaller`** runs that,
  with the terminal, only when a person has confirmed it. Nothing else calls them.
- **`PackageLinks`** reads and writes the `# winget:` comment that links a Brewfile line to a WinGet package;
  **`ItemCatalog`** folds the two into one item, `CatalogItem.Linked`.
- **`PackageSearch`** runs each **`IPackageSource`** (`BrewSearchSource`, `WingetSearchSource`, `MiseSearchSource`) at
  once and marks what the repo lists; **`RepoActions.AddPackageAsync`** writes what was picked.
- **`FolderExclusions`** is `hermitcrab exclude` on a Mac: `tmutil` for backups, and **`MacSpotlightPrivacy`** for search.
  **`WindowsSearchExclusions`** is it on Windows, over **`WindowsSearch`**. Those two are where the engine calls the OS
  itself rather than going through `ITransport`, since neither search has a command for it.
- **`SignedLibrary`** is the signed library file: signing, and the checks a file must pass (`Accept`), against
  **`LibraryKeys.Trusted`**. **`LibraryUpdates`** is the daily download and the last good copy in the cache.
  **`LibraryUpdater`** is one run's part: made in `Program.cs` before anything reads the library, it plugs the copy into
  `LibraryLoader.Newer`, starts the background check, looks for missing recipes, and moves the run to a newer library
  with `LibraryLoader.Advance`. **`LibrarySigning`** is what `tools/library-signing.cs` decides before it signs. All are in
  `src/HermitCrab.Engine/Library/Updates/`, and the tool signs with the same code.
- **`Workspace`** loads all of it for one machine; the CLI, and later the TUI, start there.
