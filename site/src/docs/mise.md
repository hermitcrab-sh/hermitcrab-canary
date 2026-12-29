---
title: "HermitCrab and mise"
navTitle: "mise"
order: 5
description: "How mise fits in as a backend beside Homebrew and WinGet."
---

[mise](https://mise.jdx.dev) and HermitCrab overlap, but they work at different layers. mise manages the
tools on a machine: versions of Node, Python, .NET, Rust and many command-line tools, plus environment
variables and project tasks, from a global config and per-project ones. HermitCrab looks at the whole
machine: apps, dotfiles, OS settings and the manual steps no script can do, with a note on why each one
is there.

mise answers "are my tools at the right versions?" HermitCrab answers "does this whole machine match how
I want it set up?"

| | mise | HermitCrab |
| --- | --- | --- |
| Dev tools and command-line tools | ✓ | Through its backends |
| Desktop apps (Homebrew casks, WinGet apps) | ✗ | ✓ |
| Dotfiles | ✗ | ✓ (through chezmoi) |
| OS settings (`defaults`, the registry) | ✗ | ✓ |
| Manual steps and wishes, with notes on why | ✗ | ✓ |
| One status screen for the whole machine | ✗ | ✓ |
| Remote machines over SSH, several machines at once | ✗ | Planned |

## How they fit together

HermitCrab orchestrates; it doesn't rebuild what a tool already does. So mise is a backend beside Homebrew and
WinGet, not something HermitCrab copies. It works the way the Brewfile does:

- **List:** mise's global config, `~/.config/mise/config.toml`, is a dotfile in your chezmoi repo
  (`dot_config/mise/config.toml`, or a `.tmpl`). HermitCrab reads it the way chezmoi would write it here
  (`chezmoi cat`), and every tool under `[tools]` is a package item with backend `mise`, with your note on it from
  `hermitcrab.yaml`. A tool's `os = [...]` limits it to those OSes.
- **Check:** `mise ls --global --json` says, for each tool the config on disk asks for, the version and whether
  it's installed. A tool is **ok** when every version the repo's config asks for is installed, **missing** when one
  isn't (or this machine's config doesn't list it yet), and **drifted** when this machine's config asks for another
  version than the repo's. A missing or hung `mise` is **check failed**.
- **Versions:** an installed tool shows its version and the newest `mise outdated --json` offers within what the
  config asks for (`node = "22"` stops at 22.x), with **↑** when there's an update. That's information, not a state.
- **Fix:** a `run_onchange_after_` script runs `mise install` whenever the config changes. A fix writes the repo's
  config to `~/.config/mise/config.toml` (so mise reads the right tools) and re-runs that script, through
  `chezmoi apply` as always.
- **Profiles:** the config is a chezmoi template, so a tool for one kind of machine goes inside
  `{{ if eq .profile "work" }}…{{ end }}`. There's no `config.<profile>.toml`: mise would only read one with
  `MISE_ENV` set, a second place to keep the profile. A tool another profile's machines get isn't listed here at
  all, where a `Brewfile.<profile>` package shows as "can't check here".
- **Toolchains:** a `kind: toolchain` item with `via: mise` *is* the runtime's `[tools]` entry. The catalog joins
  them, so it's one item, checked and fixed as above, and adding it from Add packages, toolchains or settings (`a`) writes the entry into the config's
  source. See [Toolchains](/docs/toolchains/) for fnm and the official installers.
- **Installing mise itself:** HermitCrab installs nothing but its own prerequisites, and mise isn't one, so mise
  comes through the spec like everything else. When mise isn't found, Settings says so on its row, and **i** there
  installs it: HermitCrab shows what it will add to which file and the commands that will run, and asks (No is the
  default). On a yes it puts mise in the spec exactly as adding a mise toolchain does (`brew "mise"` in the Brewfile on
  macOS and Linux; on Windows mise's own install script, which runs a plain `winget install jdx.mise` since its Visual
  C++ dependency fails inside `winget configure`, with an empty `[tools]` config for it to render beside when the repo
  has no mise config; an encrypted one is refused, since the script can't render beside it), unless
  it's there already. Then it leaves the screen and runs that one item's fix in the plain terminal, so an installer's
  prompt reaches you, and comes back to Settings, where the backends are found again and mise's row shows whether it
  was found. If a new shell wouldn't find mise yet, or your shell profile doesn't activate it, it says where mise is
  and the lines the profile needs. On a Windows PC where you aren't an administrator, WinGet puts mise in its own
  folder rather than its Links folder; the script finds it there, and pressing **i** again doesn't fail because
  WinGet says mise is installed already. A repo with the script an earlier HermitCrab wrote, unchanged, gets the
  current one when **i** installs mise (left for you to commit); if mise is installed but its tools fail, HermitCrab
  says that, not that mise wasn't installed.
- **Starting a repo from this machine:** when mise is installed and has a config, the draft names it among the
  dotfiles to `chezmoi add` (it can hold secrets in `[env]`, so it's never copied unasked) and writes the install
  scripts, which do nothing until the config is in the repo.

What isn't built yet:

- **One list for both platforms:** command-line tools can move from the Brewfile and WinGet list into mise, so
  they're declared once for macOS and Windows. Nothing moves them for you.
- **mise's other config files:** `conf.d/*.toml`, `config.local.toml` and a project's `mise.toml` aren't read; only
  the global `config.toml` is.

## One owner per runtime

Whichever tool installs a runtime should be the only one that does. Homebrew's `dotnet` formula,
Microsoft's .NET installer and mise's `dotnet` all installed on one Mac will fight over `PATH` and
`DOTNET_ROOT`. The same goes for Node or Python installed by Homebrew and by a version manager.

A toolchain item says who the owner is (`via: mise`, `fnm` or `official`), and its check looks for every other install
of the runtime: Homebrew's formulae and casks, mise's and fnm's copies, the vendors' own installers, and copies on PATH.
Each one makes the toolchain **drifted**, named with who owns it and how to remove it. HermitCrab never removes one.
See [Toolchains](/docs/toolchains/).

mise's own copies are asked for where they really are: its .NET shares one root, which is `DOTNET_ROOT` when that's
set, so `~/.dotnet` can be mise's and isn't then another install.

Without a toolchain item nothing is checked for overlap: a tool both the Brewfile and mise's config list (`node` in
each) still shows as two package items with the same name.
