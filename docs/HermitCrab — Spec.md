# HermitCrab — Spec

Oct 3, 2026

## Pitch

HermitCrab shows, on one screen, whether a machine matches how you want it set up, and fixes what has drifted. It holds your machine spec (apps, dotfiles, OS settings, and your notes on why) and drives the tools that already do the work: chezmoi, Homebrew, WinGet and the Linux package managers.

The gap: each of those tools has its own check command and, at best, its own terminal UI. Nothing shows the whole machine at once, keeps the intent behind each setting, or tracks the manual steps no script can do. HermitCrab is that layer, and it runs in a terminal, so it works over SSH on machines with no desktop.

## Name

HermitCrab, at hermitcrab.sh. A hermit crab moves into a new shell and brings its life with it; `.sh` is the shell-script extension, so the domain is part of the joke.

| Item | Status (Oct 3, 2026) |
| --- | --- |
| hermitcrab.sh | Registered |
| GitHub `hermitcrab-sh` | Chosen org |
| hermitcrab.tools, gethermitcrab.dev / .app / .com | Available (fallbacks) |
| hermitcrab.com / .io / .dev / .app | Taken |
| GitHub `hermitcrab` | Taken: an org with one Java repo, inactive since Feb 2012 |
| NuGet `HermitCrab` (bare ID) | Available |
| NuGet `SIL.Machine.Morphology.HermitCrab` | Existing: SIL's morphology parser, \~100k downloads |
| npm, PyPI, crates.io | Clear for `hermitcrab` and `hermit-crab` |
| Homebrew formula / cask `hermitcrab` | Available |
| WinGet | Not checked; IDs are Publisher.Name, so no real conflict |

Known issues, none judged fatal:

- **Glyph.** 🦀 is Rust's mascot (Ferris), which signals the wrong language for a .NET tool. Use 🐚, the shell itself.
- **Collision.** Hermit (Cash App) is a dev tool that installs toolchains per project, for the same audience.
- **Embedded strings.** *her*, *mit*, *crab*; "crabs" is slang for pubic lice, which the singular mostly escapes.
- **Connotation.** "Hermit" reads as isolated or antisocial; mild.
- **Typing.** `hermitcrab` is 10 characters; needs a short alias such as `hc` or `crab`.

## Principles

1. **Orchestrate, don't rebuild.** chezmoi, Homebrew, WinGet and apt/dnf do the actual work. HermitCrab never installs a package or writes a dotfile itself; it asks those tools to.
   - **The one exception: its own prerequisites** (decided Nov 10, 2026). On a clean machine, HermitCrab may install the tools it can't work without: the package manager (Homebrew on macOS; WinGet on Windows, which it can only point to, since WinGet has no installer of its own to run), git, and chezmoi. Each goes through its own official installer (Homebrew's `install.sh`, `brew install`, `winget install`, get.chezmoi.io, the Linux distribution's package manager), and only after the user has seen the plan, with the exact commands, and said yes. Widened Dec 26, 2026 to two it can go on without, offered only to a person (never with `--yes` or without a terminal) and dropped once they say no: WinGet's configuration feature (`winget configure --enable`), which every WinGet package's check needs, and the GitHub CLI (through the OS's package manager) with its own sign-in, to keep the spec repo on GitHub and clone it privately on the next machine. Neither is required to set up.
   - **1Password prerequisites** (Dec 27, 2026). When requested or detected in a repo, the optional desktop app and CLI can be installed through Homebrew or WinGet after explicit confirmation in a local desktop terminal. This can happen before chezmoi reads a template or later through `hermitcrab 1password`. Check existing access first and leave secret resolution to chezmoi. Other apps, mise, runtimes, dotfiles and settings still go through chezmoi.
2. **Plain files in Git.** The spec, Brewfile, WinGet YAML and chezmoi source all live in one repo the user owns. Delete HermitCrab and everything still works.
3. **TUI first.** The terminal UI is the main interface, so it works over SSH and on machines with no desktop. A GUI can come later on the same engine.
4. **Intent travels with the setting.** Every item can carry a note on why it exists. Manual steps and not-yet-automated wishes are first-class items, not a separate README.
5. **Honest status.** An item that can't be checked or applied in the current session (for example over SSH on a Mac) says so instead of failing quietly.

## Architecture

&#91;embedded content: architecture · 3 interfaces, 1 engine, 5 backends\]

The CLI, TUI and GUI all sit on one .NET engine with no UI of its own; it checks each backend directly but routes every fix through `chezmoi apply`. Packages install through chezmoi `run_onchange_` scripts that call Homebrew or WinGet whenever the Brewfile or WinGet YAML changes. The GUI is Avalonia; the TUI is either Consolonia, which renders Avalonia views in a terminal, or Terminal.Gui.

## The spec file

One file, `hermitcrab.yaml`, in the root of the chezmoi source repo, lists every item the machine should have. Each item has a kind, which backend checks it, which OSes it applies to, and an optional note. The format below is a first sketch, not a decision.

```yaml
items:
  - id: caps-to-escape
    kind: setting
    os: [macos]
    note: Caps Lock is Escape; I never use Caps Lock and live in Vim keys.
    check: hidutil property --get UserKeyMapping
    apply: scripts/macos/caps-to-escape.sh

  - id: ghostty
    kind: package
    os: [macos]
    backend: brew        # read from the Brewfile; no duplicate list here

  - id: 1password-signin
    kind: manual
    note: Sign in to 1Password before running chezmoi apply (secrets come from op://).

  - id: screenshots-folder
    kind: wish
    note: Screenshots go to ~/Screenshots, not the Desktop. Not automated yet.
```

The item kinds:

| Kind | Checked by | Fixed by |
| --- | --- | --- |
| `package` | The backend's list (Brewfile, WinGet YAML, apt list) | `chezmoi apply`, which runs the backend |
| `dotfile` | chezmoi | `chezmoi apply` |
| `setting` | The item's own `check` command | The item's `apply` script, run through chezmoi |
| `manual` / `wish` | The user ticks it | The user; a wish becomes a `setting` once automated |
| `folder` | Where Windows records it (Windows only), or Dropbox's `info.json` | A chezmoi script that reads the spec; Dropbox's, the user, by moving it in the Dropbox app |

Packages and dotfiles stay in their native files. HermitCrab reads them and only adds notes on top, so there is never a second list to keep in sync.

Per-machine state lives beside the spec in `fleet/<hostname>.yaml`: which manual steps are done on that machine and its last check results. The shared spec says what every machine should have; each fleet file says where one machine stands.

## Drift detection

Every backend already has a check command, so detecting drift is mostly calling each one and merging the answers into one list.

| Area | Backend | Check | Fix |
| --- | --- | --- | --- |
| Dotfiles | chezmoi | `chezmoi status`, `chezmoi diff`, `chezmoi verify` | `chezmoi apply` |
| Mac apps | Homebrew | `brew bundle check --verbose` | `brew bundle`, via a chezmoi `run_onchange_` script |
| Windows apps | WinGet | `winget configure test` | `winget configure`, via a chezmoi `run_onchange_` script |
| Linux packages | apt / dnf | A small per-distro installed-package check | Package install script, via chezmoi |
| OS settings | `defaults` / registry scripts | The item's own `check` command | The item's `apply` script |
| Manual steps | The user | Checkbox state stored in the repo | The user |

Each item ends in one of five states: **ok**, **drifted**, **missing**, **can't check here** (wrong OS or session), or **manual**. The TUI groups by state, drifted first.

HermitCrab shells out to the `chezmoi`, `brew` and `winget` binaries rather than reimplementing them, through one process-runner abstraction that later gets an SSH implementation for agentless mode.

## SSH modes

Two modes, built in this order:

1. **On the box.** SSH into the machine and run `hermitcrab` there. Needs HermitCrab and chezmoi installed on the target. A terminal UI handles this without extra work.
2. **From your box, agentless.** Run HermitCrab locally against `ssh user@host`, the way Ansible works: check or bootstrap a machine before anything is installed on it. Harder; it needs a bootstrap step that installs chezmoi remotely and streams check results back.

**macOS caveat.** Some Mac items need a logged-in desktop session and fail or misreport over SSH: `defaults` for GUI apps, Mac App Store installs through `mas`, and anything behind privacy permissions (TCC). Those items get a `session: local` flag in the spec, and over SSH they report "can't check here" instead of a false failure.

## MVP and later

The MVP covers Mac and Windows from day one, run on the box; agentless SSH follows as phase 2. Both are core to the product, so the engine is designed for remote targets from the start even though the first release runs locally.

**MVP**

- [ ] `hermitcrab.yaml` format with `package`, `dotfile`, `setting`, `manual` and `wish` items
- [ ] Backends: chezmoi, Homebrew and WinGet
- [ ] Runs on macOS and Windows (Windows Terminal), same spec repo for both
- [ ] `hermitcrab status`: CLI list of every item and its state
- [ ] TUI: the same list grouped by state, a detail pane with the item's note and diff
- [ ] Fix key that runs `chezmoi apply` for the selected item or all
- [ ] Manual and wish items as checkboxes, state committed to the repo
- [ ] Engine runs every check through a transport interface (local now, SSH in phase 2), so agentless needs no rewrite

**Phase 2: agentless**

- [ ] `hermitcrab status --host user@box`: run checks over SSH with nothing installed on the target
- [ ] Remote bootstrap: install chezmoi on the target and apply the spec
- [ ] Windows targets over OpenSSH, Mac and Linux targets over standard SSH

**Later**

- [ ] apt / dnf backends
- [ ] `hermitcrab init`: scan an existing machine and draft the spec, Brewfile and WinGet YAML
- [ ] Fleet view: status of several machines at once
- [ ] GUI front end on the same engine

## Open questions

**Decided Oct 3**

- [x] Name: HermitCrab. hermitcrab.sh registered; GitHub org `hermitcrab-sh`.
- [x] Repo: standalone and open source under MIT, not part of Rigsmith.
- [x] Stack: C# + Avalonia, with Consolonia for the TUI.
- [x] Spec format: YAML.
- [x] Storage: everything lives in the repo. Per-machine state (manual-step ticks, last check results) goes in `fleet/<hostname>.yaml`.
- [x] Audience: Windows and agentless SSH are core, not later.

**Still open**

- [x] Avalloy: the pieces HermitCrab needs are copied into it, so it has no Avalloy dependency (`docs/avalloy-components.md`).
- [ ] Consolonia gaps (SSH sessions, Windows consoles, shared views): not a blocker. Note them as they come up and raise them with the Consolonia project.
