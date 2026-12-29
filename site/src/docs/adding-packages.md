---
title: "Adding packages"
navTitle: "Adding packages"
order: 3
description: "Search Homebrew, the Mac App Store, WinGet and mise for one package or a whole list, then write them into the repo's own files."
---

The **Package** kind of Add packages, toolchains or settings (`a`), the one it opens on, finds a package and writes it into the repo's file for it, so the usual fix
installs it through chezmoi. HermitCrab installs nothing itself: after adding, a package that isn't installed here shows as **missing** until
`f` (or `chezmoi apply`) runs its package script; one that's already installed shows as **ok**. Adding reloads the repo, as every add does, so the status screen lists it
straight away.

1. **Query.** Homebrew (its JSON index, cached), the Mac App Store on a Mac (`mas search`), WinGet (`winget search`) and mise (`mise registry --json`) are searched at once.
2. **Results** go up as each source answers.
3. **Pick one** and HermitCrab shows what it will write, and where: the Brewfile (or a profile's), the WinGet configuration (or a profile's), or mise's `[tools]`, plus `hermitcrab.yaml` when you add a note or a setup stage.

**A list of packages.** Know what you want already? Press `+` on the Package kind, or just type a comma or paste a few
lines into the search, and give it a list: `chrome, vscode, ripgrep, node`, or one name a line. Names are separated by
commas or new lines (spaces are part of a name, as in `visual studio code`), and a list written as a sentence works too:
`chrome, ripgrep, node and task.` gives four names. A name on a line of its own is kept whole, `and` and all. Blank
lines, bullets and repeats are ignored. `⇥` searches every name, three at a time, and `esc` stops it.

The review shows each name with its match, source and state:

| State | What it means |
| --- | --- |
| ready | One clear match: the name is the package's id, name or alias (`rg` for `ripgrep`). When mise has a tool of the same name too, it's only ready if they're plainly the same project, such as both installing from the same GitHub repository; then Homebrew's or WinGet's is picked. A Microsoft Store match, or one from any WinGet source but `winget`'s, can't be added, so it doesn't stand in the way: `vlc` is ready with `VideoLAN.VLC`, and the Store's VLC is still among the choices, after everything that can be added. |
| needs a choice | Something was found, but nothing the name clearly means (`chrome` for the `google-chrome` cask), or two packages share the name and may be different software (Homebrew's `task` is Taskwarrior, mise's is go-task). It's also never picked for you when a package manager didn't answer. `↵` lists what was found, with the highlighted one in full under them, as the search shows it: its installs, its description and its page (`^o` opens it). |
| already listed | The repo has it already, in the file chosen. |
| refused | It can't be added; the reason is shown under the rows. A name only the Microsoft Store has is refused, saying so, rather than not found. |
| not found | Nothing by that name. `e` edits the name and searches again. |
| same as … | An earlier name has the same match: it's added once. |
| skipped | `x` leaves it out; `x` again brings it back. |

Choose who they're for once with `←→` (the same choices as one package's For row; mise's config is always every
machine's), then `a` adds every ready row in one go. Nothing is written until every file has been worked out and checked,
so if one package can't go in, none do, and the review says why. A list has no Setup stage or note: add a package that
needs one on its own. One typed on the form before you open the list isn't used, and the list says so.

**Where it searches.** This machine's own package managers: Homebrew's formulae (and its casks on a Mac), the Mac App
Store on a Mac, and mise on macOS and Linux; WinGet and mise on Windows. A backend turned off in Settings isn't searched. The sources run at once and
each one's results go up as it answers; one that's missing, offline or past its time limit says so beside the others' and
holds nothing up. A query needs two letters; a leading `-` is dropped, so it never reaches a command as an option.

| Source | Searched with | Notes |
| --- | --- | --- |
| Homebrew | https://formulae.brew.sh/api/formula.json and `cask.json`, cached | Names, descriptions, versions and homepages without running brew. Cut down to what a search needs and kept in HermitCrab's cache (`~/Library/Caches/hermitcrab/brew-index.json`, `~/.cache/hermitcrab/` on Linux): about 4.4 MB, from 53 MB of JSON that's 7.7 MB gzipped. A cache older than a day is refreshed with its ETags, so an unchanged index costs a 304. Offline, the old cache is searched and the results say how old it is; with no cache at all, `brew search --formula` / `--cask` and `brew info --json=v2` answer from Homebrew's own copy of the index. Disabled packages aren't offered; deprecated ones say so. |
| WinGet | `winget search --query <q> --count 50` | Every source winget has, the Microsoft Store's (`msstore`) too, though a Store package can't be added (below), so `winget`'s own come first. A text table, read as `winget list`'s is. No description: the row says what matched (`Tag: ripgrep`). |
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
- a note or a setup stage, when one is typed: a `kind: package` item in `hermitcrab.yaml` with its `backend:`.

**Setup stage** is an optional whole number, for a Homebrew or WinGet package; mise's tools have none. **Set up this
machine** and `hermitcrab setup` install lower stages first, each finished before the next, and everything without a stage
after them. Type a number, or press `/` in the box to pick from a list that also shows what your repo has in each stage:

| Stage | Suggested for |
| --- | --- |
| 10 | Install essential tools |
| 20 | Set up passwords and sign-ins |
| 30 | Install cloud sync |
| 40 | Install apps that need synced files |
| 50 | Install developer tools |
| 60 | Install remaining apps |
| 70 | Sign in to other apps |
| Final | Everything else: no stage |

Only the order matters to setup, so any number works for anything.

A staged cask is written with `os: macos`, since casks don't install on Linux and setup would stop there.

In a repo with profiles, the For row lists every machine (the shared file), then this machine's profile's file
(`Brewfile.work`, `configuration.work.dsc.yaml`), marked as this one and chosen, then each of the repo's other profiles'. A
profile's file is created with its `.chezmoiignore` pattern when the repo has none, and needs no shared file beside it: the
install script runs the shared file and this machine's profile's, each only when the repo has it, and with neither it
does nothing. An install script written before HermitCrab did that reads the shared file whatever, so beside one of
those, with no shared file, only every machine is offered. Another profile's file installs nothing here: its package shows as "can't
check here", and the confirmation says so. mise's config has no profile files. A repo with no
Brewfile or WinGet configuration yet gets one, with its `.chezmoiignore` line and the
`run_onchange_before_install-packages` script, so packages install before the rest of an apply.

Every file is worked out and read back before any is written, as the other adds are. Refused, with nothing written:

- a package any of the repo's files lists already, by its name or another of its names (a tap's `homebrew/core/git` is
  `git`), saying which file;
- a cask whose name a listed formula has (or the other way round): HermitCrab keeps one item per name in a Brewfile;
- a name that isn't written like one of its package manager's (a quote, a space, a line break), since a Brewfile is Ruby
  and the WinGet configuration YAML;
- a stage when the package file can't be split into stages, such as a Brewfile with an `if`, or when `hermitcrab.yaml`
  already has an item for the package with another stage or none: set it there;
- a mise version with anything but letters, digits and `. _ : + @ / -`;
- a WinGet package known to fail inside `winget configure`, where one failing unit fails the whole configure on every
  machine (the units after it still install, but the run ends in an error, so its chezmoi script runs again on every
  apply): `jdx.mise` (add a tool from mise's results, and mise's own script installs it with a plain `winget install`),
  Python's install manager (an MSIX package: add Python as a toolchain instead), and anything from the Microsoft Store,
  whose apps are mostly MSIX and install only while someone is signed in at the desktop, or from any source but
  `winget`'s, which the configuration installs from. Each says so as soon as it's picked.

## A package with a recipe

Some apps need a person to finish setting them up, such as signing in to Tailscale. When HermitCrab's library has a
[recipe](/docs/recipes/) for the package you pick, the form shows it under the package, already on: its name and version,
and what counts as set up. `i` shows the commands it runs on each OS, and `i` or `esc` goes back. Leave it on and `↵`
writes `recipe: tailscale@1` on the package's entry in `hermitcrab.yaml`; turn it off with space and the package is added
as any other. When you add the other OS's package too and the recipe has it, that one gets the line as well. A package
the library has no recipe for looks as it always has.

## The same app on the other OS

Pick a Homebrew cask or formula and the form also offers its WinGet package, when HermitCrab can show it's the same app
(the cask `firefox` with WinGet's `Mozilla.Firefox`); on Windows, a WinGet package offers its cask or formula. It shows
under the For choices once it's found, with its id, publisher, homepage and why it's offered, and the form never waits
for it. It's off until you turn it on: `space` or `←→` on its line. Then `↵` writes both in the same go, each to its own
package manager's file, so the other OS's package manager needn't be installed here; if either can't go in, neither is
written. The confirmation names both, and says the other OS's package installs nothing here. The two are also linked, so
they show as one item ([Linked packages](#linked-packages-one-item-for-both-oses)); the form's Writes line ends
`Links them (# winget: Mozilla.Firefox).` When nothing is found, nothing extra shows.

- **Which file.** The pair goes in the same machines' file on its OS: the Brewfile's pair in `configuration.dsc.yaml`,
  `Brewfile.work`'s in `configuration.work.dsc.yaml`, so only that profile's machines get it, even in a new repo that
  has no shared file for the other OS yet: nothing is put in a shared file it wasn't chosen for. A repo with no file
  for the other OS gets the one chosen, with its install script and `.chezmoiignore` line, exactly as adding on that OS
  would. Only beside an install script written before profiles' files could go without the shared one does a profile's
  pair say it can't go in yet; choose every machine to add both there.
- **Note and stage.** Both go with the pair too, and the form says so (`…, each with the note and stage in
  hermitcrab.yaml.`): it's the same app, and setup orders every OS's packages by the same stage numbers, so a pair without
  the stage would install after every stage on its OS. A staged cask is still `os: macos`.
- **In a list,** a ready row with a pair says `ready, pair off`, and the footer shows the pair, who publishes it, its
  homepage and why. `p` adds the highlighted row's pair too (`ready + pair`); `P` turns every pair shown on, or all of them
  off when they're all on already. A name that needs a choice gets its pair once it's chosen. When two names' packages
  pair with the same one, both names are added and the pair is written once, with the first: the second says
  `ready, pair with <first name>`, and skipping the first, or turning its pair off, leaves the pair to the second.
- **Never offered:** a pair the repo lists already; one for a mise tool, which installs the same everywhere; a WinGet
  package the configuration refuses (above); and any WinGet package with an MSIX installer, which installs only while
  someone is signed in at the desktop and fails inside `winget configure` otherwise.

**How a pair is found.** Both indexes are read on this machine; nothing is asked of winget or brew. A pair needs the same
name (the same id, name, moniker or command, allowing for a publisher's prefix as in `Mozilla.Firefox` and an `-app` or
`-desktop` on Homebrew's side) and something showing they come from the same place: the same code repository, the same
homepage, the same website, the same download site, or a homepage on the publisher's own domain. A beta isn't offered for
a stable package, nor a locale's build. The strongest evidence wins, and when two candidates are as strong as each other,
or one as strong couldn't be checked, nothing is offered rather than a guess. On a Mac or Linux, WinGet's few best
candidates by name have their manifests fetched, best first, stopping once none left could win. On Windows, Homebrew's
index answers alone, and only the WinGet package's own manifest is fetched, when some formula or cask has a name like it.
The reason shown is the evidence: "The same name, and both come from github.com/warpdotdev/warp."

**What it downloads.** Only public files, over HTTPS, with nothing about you or your repo in the request:

| What | From | When |
| --- | --- | --- |
| WinGet's index, `source2.msix`: about 4.3 MB, every package's id, name, moniker, publisher, tags and commands | `https://cdn.winget.microsoft.com/cache/source2.msix`, the file winget itself reads | At most once a day; an unchanged index costs a 304 |
| A package's version list and its newest manifest, asked for by its id | `https://cdn.winget.microsoft.com/cache/packages/<id>/…`, then the manifest it names | Only for a candidate; the newest 1,000 are kept |
| Homebrew's index, `formula.json` and `cask.json`: about 7.7 MB gzipped (53 MB of JSON), kept as a 4.4 MB cut-down copy | `https://formulae.brew.sh/api/`, as the search above has it | On Windows, where the search doesn't download it: as soon as the package search opens, then at most once a day; an unchanged index costs a 304 |

Nothing else is sent. The index is a SQLite database, read with the system's own SQLite (`libsqlite3` on macOS and
Linux, `winsqlite3.dll` on Windows) and opened read-only. Each download has a size limit, compressed and unpacked; a
manifest must match the hash the index gives for it, and an id must be one a file can hold before it's shown or written.
Anything that can't be read means no pair, never an error. Cut-down copies are kept beside Homebrew's, as
`winget-index.json` and `winget-manifests.json` in `~/Library/Caches/hermitcrab/` (`~/.cache/hermitcrab/` on Linux,
`%LOCALAPPDATA%\hermitcrab\cache` on Windows).

## A repo made on another OS

Clone a repo made on a Mac onto Windows and its Homebrew packages show as "can't check here": Homebrew doesn't run on
Windows. The same goes for a WinGet package on a Mac or Linux. Each one can have this OS's version added beside it:

- **`↵` then `e`, Find its Windows package…** (named for this OS). The Add screen opens and looks for it as a pair is
  found, above. What it finds is on the form, already picked: its name, id, publisher, homepage and why it matched. It
  goes in this OS's file for the same machines: a package from the Brewfile goes in `configuration.dsc.yaml`, one from
  `Brewfile.work` in `configuration.work.dsc.yaml`, whatever this machine's own profile is. The original stays where it
  is, linked to the new one so the two show as one item, and nothing is written until `↵`. A wrong match: `/` searches,
  starting from the package's plain name. When the repo lists the match already, the form says which file has it, and
  `↵` writes only the link (`↵ link to cask "firefox"`); the same when you pick a package the repo lists in that search.
  A Mac App Store app you pick there is added too, but it can't be linked, so the two stay separate items. When the
  repo lists it already, `↵` only remembers that it's this package's Mac version, so nothing looks for one again.
- **Nothing found:** the search opens with the plain name typed in (`tursodatabase/tap/turso` is searched as `turso`,
  `Mozilla.Firefox` as `Firefox`), and says no package is clearly the same app: Git for Windows and Homebrew's `git`
  have different homepages, so you pick `git` yourself. When it couldn't look, it says so instead, since that isn't the
  same as there being none, and says what it couldn't get and why ("WinGet's index didn't download:
  cdn.winget.microsoft.com didn't answer in time."). The Log (`3`) has the whole story: the address, the error's type and
  message, and SQLite's version and result code for an index it can't read. A download that fails on the way is tried
  once more first, and `e` again looks again from the start. `esc` closes it. A match that doesn't install here doesn't count: on Linux, a WinGet package's cask.
- **No Windows version:** `^n` in that search, or `↵` then `n` on the item (after a yes), marks the package as having
  none, so nothing looks for it again. The mark is the item's `os` list in `hermitcrab.yaml`, which every version of
  HermitCrab reads: a Homebrew package gets `os: [macos, linux]`, a WinGet package `os: [windows]`. A package with no entry
  there gets one (`id`, `kind: package`, `backend`, `os`); one that has an entry keeps its other keys and comments, and an
  `os` list already there only loses this OS. Only OSes the package's own package manager can't run on come out, so on
  macOS and Linux (or Windows) it's checked and installed exactly as before. The detail pane then says it's marked, not
  that anything's wrong. Like every change to the repo, it's uncommitted until `s` saves it.
- **Look again:** once it's marked, `↵` then `n` takes the mark off: `os` goes, and the entry too when the mark was all
  it held, leaving the file as it was. `e` still finds a version by hand without taking the mark off first.

### All of them at once

With more than one, `↵` then `E` (**Find Windows packages for all 64…**), or `E` on the status screen, opens one review of
them all; What's next offers it too, with the real count, until you've opened it. Packages marked as having no Windows
version aren't looked up, nor ones whose Windows package the repo has already; the first line says how many it skipped.
Each row looks up its package as it can, all at once, and shows what it found: **ready** (picked, because pairing is sure
of it), **needs a choice** (the name search found something, and nothing is picked for you), **not found**, or
**couldn't look** (offline, or a search that failed). A row that couldn't be looked up says why under it, and the Log
(`3`) has each reason in full once. The ones that couldn't look go together at the end, and never count
as not found: `r` looks again for all of them, `↵` for one.

On a row, `↵` chooses or changes its match, `e` edits the name it searches for, `x` leaves it out and `n` marks it as having
no Windows version; `N` marks every row not found. Nothing is written until `a`, which adds the ready ones and writes the
marks in one go, each in the file for its original's machines, and says how many were found and not found. `esc` closes
without writing anything.

A Mac App Store app, a tap, or a cask on Linux (which Homebrew checks there) isn't offered any of this.

## Linked packages: one item for both OSes

When a Homebrew package and a WinGet package are the same app, HermitCrab shows them as one item: on Windows the WinGet
package, with its real state, and on a Mac or Linux the Homebrew one. The source column says it has both (`winget +
brew` on Windows, `brew + winget` on a Mac), and the other OS's package has no row of its own, so it isn't counted under
"can't check here". The detail pane names both, with the file each is in, and the homepage:

```text
homepage  aws.amazon.com/cli
windows   winget Amazon.AWSCLI · configuration.dsc.yaml
mac       brew "awscli" · Brewfile
```

The link is a comment on the Brewfile line, which `brew bundle` ignores and you can write or remove by hand:

```ruby
brew "awscli" # winget: Amazon.AWSCLI
cask "firefox" # the browser; winget: Mozilla.Firefox
```

Only a `brew` or `cask` line can have a link. A Mac App Store app (`mas`) can't be linked, so it and the app's WinGet
package show as two items.

A comment already on the line stays: the link goes after it, behind a `;`. HermitCrab writes a link only when you've
said the two are the same app: adding a package with its other OS's pair, `↵` then `e` on another OS's package, or `e`
when the repo lists the match already, where `↵` writes only the link. It never links two packages because their names
look alike. Nothing else in either file changes, Windows line endings stay, and like every change to the repo it's
uncommitted until `s` saves it.

The homepage comes from what's cached: Homebrew's index, and the WinGet manifests pairing fetched. On a machine that has
never downloaded Homebrew's index, the pane fetches it once, in the background, and fills the homepage in when it lands;
it never waits for it, and shows nothing if it can't. Removing a linked item asks whether to remove both or only this
OS's ([Removing](/docs/removing/)).

A link whose WinGet package isn't in the repo counts as none, and a WinGet package links to one Homebrew package: when
two lines name it, the first is linked and the second shows on its own. `backend:winget` and `backend:brew` in the
filter both find a linked item. The Spec tab still shows each file as it's written, with both lines marked.

## Editing an item

`c` on an item in the Repo tab opens Add's form, filled in with what the item has now. **Edit…** near the top of its ↵
menu, and **Edit** in the command palette (`:`), do the same. Change what you want and `↵` saves; `esc` closes without
writing anything. The first line says which files it would write, and the line under the hint says what changes in each
before you save.

| Kind | What you can change |
| --- | --- |
| Package | which machines it's for (every machine, or one profile, which moves it to that profile's file), the OSes it's for, its version (a mise tool's, or a WinGet pin; empty unpins it), its link to the other OS's package, its note and setup stage, and its [recipe](/docs/recipes/) when the library has one for it (off until you turn it on; a `setup-check` or `setup-launch` written on the entry is kept and still wins) |
| Toolchain | its version, its installer, fnm's default, its id and note. Going from `dotnet-10` to .NET 11 is one edit: the id follows the version |
| Setting | its note, and its check unless it came from the settings library |
| Folder | its path and note |
| Font | its note |
| Manual step, wish | its note |

A Brewfile has no versions, so a Homebrew package's form says so instead of showing a version box. A linked package
(`brew "awscli" # winget: Amazon.AWSCLI`) is one item in two files, and an edit that applies to both changes both: its
note, its stage, and which profile it's in. Making one fnm toolchain the default takes the default off the one that had
it, in the same save.

Saving writes every file or none, and edits only the item's own lines: comments, order, indentation and Windows line
endings stay. If one of the files changed since the form opened, nothing is written and it says so; open the form again.
Saving with no change writes nothing. The repo reloads with the item still selected and checks it again. Nothing is
installed or upgraded, and like every change to the repo it's uncommitted until `s` saves it.

An entry written on one line, in braces, stays on one line:

```yaml
  - { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows, stage: 10 } # the CLI
```

A note, stage, OS or link is written inside the braces (quoted when it needs to be), a value you clear takes its key
out, and the comment stays after them. The same goes for marking it as having no version for an OS, and removing it
takes its line out. A value that can't be written on one line, such as a check over several lines, rewrites just that
entry as a block. Braces over several lines, or with a comment inside them, can't be edited here: the form says so, and
nothing is written.

Some things aren't edited here, and the form says why instead of opening, offering the file in the Spec view, where `e`
opens your editor:

- a dotfile, which is its own file: edit it from the Spec view, or with `chezmoi edit`;
- a version in a mise config that's a template or encrypted, and a line HermitCrab can't read back exactly, such as a
  Brewfile entry over several lines;
- anything at all while `hermitcrab.yaml` has errors;
- moving a package that's in more than one file, or that has `profiles:` in its entry;
- a package's own name: remove it and add the other one instead.
