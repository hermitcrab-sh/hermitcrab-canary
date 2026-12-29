---
title: "The spec repo"
navTitle: "The spec repo"
order: 2
description: "hermitcrab.yaml, the item kinds, profiles, and where every file lives."
---

## The item kinds

The spec (`hermitcrab.yaml`) lists eight kinds of item:

| Kind | Listed in | Checked by | Fixed by |
| --- | --- | --- | --- |
| `package` | The Brewfile, the WinGet configuration or mise's config; the spec only adds a note | `brew bundle check` / `winget configure test` / `mise ls` | `chezmoi apply`, which runs the package script |
| `dotfile` | chezmoi's source; the spec only adds a note | `chezmoi status` / `diff` | `chezmoi apply` |
| `setting` | The spec, with its own `check` and `apply` | The `check` command: exit 0 means in place | The `apply` script, run through chezmoi |
| `manual` | The spec | A tick in this machine's fleet file | A person |
| `wish` | The spec | A tick in this machine's fleet file | A person, until it's automated and becomes a `setting` |
| `toolchain` | The spec, plus mise's config or the WinGet configuration when that's who installs it | The installer's own tool, then a search for other installs | `chezmoi apply`, which runs the installer's script |
| `folder` | The spec; Windows only | Where Windows records the folder, or Dropbox's `info.json` | `chezmoi apply`, which runs the folders script; Dropbox's, a person |
| `font` | The repo's `fonts/` folder; the spec only adds a note, an `os` or `profiles` | Each file against the one in the user's fonts folder, and on Windows the registry | `chezmoi apply`, which runs the fonts script |

`a` on the status screen, **Add packages, toolchains or settings** (also in What's next and the command palette), adds
any of them but dotfiles without editing a file by hand. Its kinds are in the order a new machine usually needs them:
Package, Toolchain, Setting, Folder, Font, Manual, Wish, and it opens on Package. A setting has two paths, as a package's search
does: first **Pick from the library**, which opens the settings library (ready-made settings for this OS, with their
check and set commands, built into HermitCrab; `/` opens it too), and then **Write your own**,
the blank form with its check and set. What either saves is an ordinary `setting`. Linux has no library yet, so there
it's only Write your own.

A setting's optional **Setup stage** makes it a checkpoint: **Set up this machine** stops at that numbered stage until the
check exits 0, for something only a person can do, such as signing in to iCloud. The check has to exit 1 until then; any
other code is a check that failed. Nothing sets a checkpoint, so Set gives way to **Open**, an optional command setup offers
to run, such as `open -a "System Settings"`. It's written with `stage`, `setup-wait: true` and `setup-launch`.
`/` in the Stage box lists suggested stages; see [Adding packages](/docs/adding-packages/).

A macOS setting from the library that needs an app restarted to take effect ends its set in
`&& { killall <app> 2>/dev/null || true; }`, where `<app>` is the one that setting needs, such as Finder, Dock or
SystemUIServer: with nobody logged in at the desktop (a Mac set up over SSH, a headless VM) that app isn't running to
restart, and the value is written all the same. A setting added before that (until 2026-12) has a plain
`&& killall <app>`, which fails its chezmoi script on such a Mac. HermitCrab leaves the script as it is, since it's the
person's file: its check still shows the value in place, and changing that line to the new form, keeping its own app,
fixes the script.

Windows lets only you change a few settings, such as what the **Copilot key** does (Right control or Context menu). Add it
from the library as any other: until you've chosen it, the item is **manual** and says what to pick, and `o` in its Enter
menu opens Settings. Setup offers to open it too, and doesn't wait for it.

On Windows, the library's settings that need an administrator are approved one at a time: select one on the PC's
desktop and press `f`, and Windows asks for approval before `reg.exe` sets it. The prompt tells you whether
the change affects everyone or just your account. For example, **Settings Home Page** affects your account only. Until 2026-12 the library offered three settings whose scripts write Windows policies a normal
account can't change, so they can only fail: Settings Home Page, S0 Sleep Network Connectivity and Microsoft Outlook
New Version. They're no longer offered, but a spec that has one still loads, and `f`, `F` and `hermitcrab fix` say why
instead of running it. Remove the Settings Home Page item (`del`) and add "Settings Home Page" again from the library
to get the one that asks for approval. The other two have no replacement, since Microsoft documents the standby policy
only for the whole PC and the Outlook values as turning the move to the new Outlook off: remove them (`del`). Setup
still runs their scripts, which fail as before.

Packages, dotfiles and fonts stay in their own files, so there's never a second list to keep in sync. Anything the
Brewfile lists shows up as an item even if the spec never mentions it.

mise's config, `~/.config/mise/config.toml`, is different: it's itself a dotfile chezmoi manages
(`dot_config/mise/config.toml` in the repo, or a `.tmpl`). So it's both a dotfile item, checked by chezmoi like any
other, and the list of mise's tools: when chezmoi manages it, HermitCrab reads it as chezmoi would write it here
(`chezmoi cat`) and every key of its `[tools]` table is a package with `backend: mise`. A tool's `os = [...]` limits
its item to those OSes, as a spec item's `os:` does. See [HermitCrab and mise](/docs/mise/).

A setting's `check` has to *compare*: `hidutil property --get UserKeyMapping` exits 0 whatever the mapping
is, so it would always say ok. Something like `hidutil property --get UserKeyMapping | grep -q 0x700000029`
does the job.

## Windows settings

Open **Add item → Setting → Pick from the library**. Search for a term such as `Bing` or `ads`, or use
**Tab** to reach the category list. On narrow screens, use the arrows beside the category name.
**Configured** shows saved settings. **Needs attention** highlights mismatches, protected settings
and conflicts with a recommendation.

1. Select a setting and use **←** or **→** to choose a value. Press **Space** to include it.
   The checklist remembers your selections across searches.
2. For a starting point, choose **Win11Debloat Recommended** and read the preview. **Customize**
   selects new recommendations. A conflicting saved value stays in place unless you check its replacement.
   **Esc** leaves the preset and restores your earlier selections.
3. Choose **Review** to see every selected change, including any hidden by filters. **Save to profile**
   records individual versioned settings in `hermitcrab.yaml`. In a repo with profiles, choose one first.
   The checklist protects entries shared by multiple profiles. The single-setting form adds a shared entry.
4. Sync your repo to share the choices with other machines using the profile. Saving does not change
   Windows. Check **Status** for drift and use **Fix** to apply a change. Device settings affect all
   accounts. Both device settings and protected account policies require individual administrator approval.

HC adapts [Raphire’s Win11Debloat recommendations](https://github.com/Raphire/Win11Debloat)
using its own settings engine. Hiding the Recall pin leaves snapshot capture unchanged.
If you want a restore point, create one in Windows before applying changes.

With **Download library updates** enabled, HC can refresh the recommended choices, categories, compatibility
notes and cleanup app list between releases. You can still browse the built-in choices offline. A new preset
leaves your saved profile alone. Open the preview again to choose which changes to adopt.
[App cleanup](/docs/setup/#optional-windows-app-cleanup) is separate.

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

## Where things live

- `hermitcrab.yaml`: what every machine should have, at the root of the chezmoi source repo.
- `Brewfile` and `configuration.dsc.yaml`: the package lists, beside it, with `Brewfile.<profile>` and
  `configuration.<profile>.dsc.yaml` for packages only one profile has.
- `.chezmoi.toml.tmpl`: chezmoi's config template, which asks which profile a machine is.
- `.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl` and `.ps1.tmpl`: the package scripts, which run
  `brew bundle` and `winget configure` when a package list changes. `before_`, so chezmoi runs them first
  ([The order](/docs/setup/#the-order)).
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
