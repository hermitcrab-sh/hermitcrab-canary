---
title: "Toolchains"
navTitle: "Toolchains"
order: 4
description: "Say which tool owns each dev runtime, and find every other install of it."
---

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
(`Node.js through the official installer isn't offered on Windows; there it's mise or fnm`). Which installers a runtime has, and what each means on each OS, is data built into HermitCrab, its runtime catalog, like the settings library. The loader refuses a runtime or installer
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
person uninstalls anything (see [Removing and uninstalling](/docs/removing/)). A fix of a toolchain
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
terminal pane ([Where commands run](/docs/setup/#where-commands-run)), so there the installers do run, and ask.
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
source, for chezmoi to write ([The shell's lines](/docs/setup/#the-shells-lines)); the .NET, Rust and Python lines are still only shown.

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

