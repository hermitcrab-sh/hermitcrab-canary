# Installing HermitCrab

HermitCrab is one native binary, `hermitcrab`, with no .NET runtime to install. It runs on macOS, on Apple silicon
and on Intel Macs, and on Windows, on x64 and Arm64, where `hermitcrab.exe` comes with the ConPTY files its terminal
pane uses. Linux isn't released yet ([Releasing: platforms](releasing.md#platforms)).

## The one-liner

On any Mac, even a brand-new one with no Homebrew or git:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | sh
```

The website serves `install/install.sh` from this repository as it is. The installer:

1. picks the archive for this Mac, `hermitcrab-osx-arm64.tar.gz` or `hermitcrab-osx-x64.tar.gz` (arm64 on Apple
   silicon, even from a terminal running under Rosetta);
2. downloads it and `SHA256SUMS` from the latest
   [GitHub Release](https://github.com/hermitcrab-sh/hermitcrab/releases), or from the release `--version` (or
   `HERMITCRAB_VERSION`) names, and stops without installing anything if the archive's checksum doesn't match;
3. puts the `hermitcrab` binary in `~/.local/bin`, replacing an older one in place;
4. adds `~/.local/bin` to PATH in the shell's startup file (`~/.zshrc`, `~/.bash_profile`, fish's `conf.d`) if it
   isn't on PATH already, and says so;
5. runs `hermitcrab --version`, then, in a terminal, asks whether to set the Mac up. A yes opens HermitCrab, which
   installs its own prerequisites (Homebrew, git, chezmoi) and then, on its first run, asks for the spec repo. With
   `HERMITCRAB_SETUP_ARGS` it runs `hermitcrab setup` with those arguments instead.

Running it again upgrades in place. It needs only curl, tar and shasum, which every Mac has. When something goes
wrong (no network, no such release, a checksum that doesn't match, an unsupported machine) it says what and exits
non-zero. When `hermitcrab setup` stops, the installer exits with setup's code (2: no spec repo given or found).

| Option | What it does |
| --- | --- |
| `--preview` | Install the newest [preview build](#preview-builds) instead of the latest release. |
| `--version VERSION` | Install this version (`1.2.3` or `v1.2.3`) instead of the latest release. |

Options go after `sh -s --`, as in `curl -fsSL https://hermitcrab.sh/install.sh | sh -s -- --version 1.2.3`. An
unknown option, `--version` with no version, or both options together stop the installer before it downloads
anything.

| Variable | What it does |
| --- | --- |
| `HERMITCRAB_VERSION` | Install this version (`1.2.3` or `v1.2.3`), or `preview` for the newest preview build: what `--version` and `--preview` do. Still supported, so lines written with it keep working; an option wins over it. |
| `HERMITCRAB_SETUP` | `1`: run `hermitcrab setup` without asking, with no terminal needed. `0`: don't offer to set the Mac up. |
| `HERMITCRAB_SETUP_ARGS` | Arguments for `hermitcrab setup`, e.g. the spec repo: `HERMITCRAB_SETUP_ARGS=you/dotfiles`. A yes then runs `hermitcrab setup` with them rather than opening HermitCrab. |
| `HERMITCRAB_INSTALL_DIR` | Install somewhere other than `~/.local/bin`. |
| `HERMITCRAB_NO_MODIFY_PATH` | `1`: leave the shell's startup files alone. |
| `HERMITCRAB_RELEASE_BASE` | For testing: a folder URL (`https:`, `http:` or `file:`) holding the archives and `SHA256SUMS`, used instead of GitHub. The version asked for is then ignored. |

Variables go after the pipe, on `sh`:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | HERMITCRAB_SETUP=1 HERMITCRAB_SETUP_ARGS=you/dotfiles sh
```

To read the script before running it:

```bash
curl -fsSL https://hermitcrab.sh/install.sh -o install.sh
less install.sh
sh install.sh
```

## The one-liner on Windows

In PowerShell, Windows PowerShell 5.1 (every Windows 10 and 11 has it) or PowerShell 7, as yourself, with no
administrator:

```powershell
irm https://hermitcrab.sh/install.ps1 | iex
```

The website serves `install/install.ps1` from this repository as it is. The installer:

1. picks the archive for this PC, `hermitcrab-win-x64.zip` or `hermitcrab-win-arm64.zip`, by the processor Windows
   runs on (Arm64 even from an x64 PowerShell emulated on an Arm64 PC);
2. downloads it and `SHA256SUMS`, over https only, from the latest release or the one `-Version` (or
   `HERMITCRAB_VERSION`) names, and stops without installing anything if the archive's checksum doesn't match;
3. puts `hermitcrab.exe`, `conpty.dll`, `x64\OpenConsole.exe` and `arm64\OpenConsole.exe` in
   `%LOCALAPPDATA%\Programs\HermitCrab`. A running `hermitcrab.exe` can't be overwritten, but it can be renamed, so
   each file there is moved aside to `.old` and the new one moved in; a `.old` still in use goes at the next upgrade;
4. adds that folder to the user's `PATH` in the registry if it isn't on it, keeping the `%VARIABLES%` already in it
   as they are, and tells Windows the environment changed, so new terminals find `hermitcrab`. The PowerShell window it
   ran in has it at once;
5. runs `hermitcrab --version`, then, at a console, asks whether to set the PC up. A yes opens HermitCrab in the same
   window, which checks its prerequisites (WinGet, git, chezmoi) and then, on its first run, asks for the spec repo.
   With `HERMITCRAB_SETUP_ARGS` it runs `hermitcrab setup` with those arguments instead;
6. once hermitcrab has run, whatever it exited with, reads the machine's and the user's `PATH` from the registry again
   and adds to the end of this window's `PATH` the folders it doesn't have yet (with their `%VARIABLES%` expanded), so
   what setup installed through WinGet, such as chezmoi and git, works in this window too. The window's own entries stay
   as they are, in their order, the registry isn't written, and the exit code is setup's. Where hermitcrab isn't run
   (`HERMITCRAB_SETUP=0`, or a no), the window's `PATH` gets only the HermitCrab folder.

It takes the same variables as `install.sh`, except that `HERMITCRAB_INSTALL_DIR` names the folder for
`hermitcrab.exe` and its files, and `HERMITCRAB_NO_MODIFY_PATH=1` leaves the user's `PATH` alone. Set them in the
session first:

```powershell
$env:HERMITCRAB_SETUP = '1'; $env:HERMITCRAB_SETUP_ARGS = 'you/dotfiles'; irm https://hermitcrab.sh/install.ps1 | iex
```

In place of the options it takes `-Preview` and `-Version VERSION`, which `iex` can't pass, so the script is run as a
script block instead, or as a file (`-File install.ps1 -Version 1.2.3`):

```powershell
& ([scriptblock]::Create((irm https://hermitcrab.sh/install.ps1))) -Version 1.2.3
```

They are refused as the options are, and win over `HERMITCRAB_VERSION` the same way.

Run through `iex`, a failure prints why and sets `$LASTEXITCODE` to 1 (or to setup's code), without closing the
window. To read it first, or to get an exit code from a script:

```powershell
irm https://hermitcrab.sh/install.ps1 -OutFile install.ps1
notepad install.ps1
powershell -ExecutionPolicy Bypass -File install.ps1
```

`irm | iex` isn't subject to the execution policy, since no script file runs; a downloaded `install.ps1` is, hence
`-ExecutionPolicy Bypass` for that one run.

## Preview builds

A preview build is an untested build from before a release, which may be broken
([Releasing: preview builds](releasing.md#preview-builds)). `--preview` (`-Preview` in PowerShell) installs the
newest one, from the prerelease tagged `preview`, through the same checksum check. The short lines do that:

```bash
curl -fsSL https://hermitcrab.sh/preview.sh | sh
```

```powershell
irm https://hermitcrab.sh/preview.ps1 | iex
```

`preview.sh` and `preview.ps1` (`install/` in this repository) only download the installer and run it with the
option, so these longer lines do the same:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | sh -s -- --preview
```

```powershell
& ([scriptblock]::Create((irm https://hermitcrab.sh/install.ps1))) -Preview
```

`HERMITCRAB_VERSION=preview` still works too. In PowerShell, though, a variable set with `$env:` stays set in that
window and makes the ordinary line install the preview as well, which the parameter doesn't. `hermitcrab --version`
says which build is installed: a preview's version ends in `-preview.<build>`. When there's no preview, the installer
says so and installs nothing; a checksum mismatch just as a new preview comes out means one is being replaced, and
trying again a minute later works.

To go back to the release, run the ordinary install line (in PowerShell, if you set `HERMITCRAB_VERSION` in that
window, clear it first: `$env:HERMITCRAB_VERSION = $null`). The installer prints the line to use. The preview's files
are at
`https://github.com/hermitcrab-sh/hermitcrab/releases/download/preview/<file>`, under the same names as a release's.

## Downloading it yourself

Each release has the same five files, under names that don't change from one release to the next:

| File | What it is |
| --- | --- |
| [`hermitcrab-osx-arm64.tar.gz`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/hermitcrab-osx-arm64.tar.gz) | `hermitcrab` for Apple silicon Macs. |
| [`hermitcrab-osx-x64.tar.gz`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/hermitcrab-osx-x64.tar.gz) | `hermitcrab` for Intel Macs. |
| [`hermitcrab-win-x64.zip`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/hermitcrab-win-x64.zip) | `hermitcrab.exe` for x64 Windows, with its ConPTY files. |
| [`hermitcrab-win-arm64.zip`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/hermitcrab-win-arm64.zip) | `hermitcrab.exe` for Arm64 Windows, with its ConPTY files. |
| [`SHA256SUMS`](https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/SHA256SUMS) | The SHA-256 of each archive. |

`https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/<file>` is always the newest release;
`https://github.com/hermitcrab-sh/hermitcrab/releases/download/v1.2.3/<file>` is one release. Each Mac archive holds
the `hermitcrab` binary and `LICENSE` at its root, with no folder around them. Each Windows archive holds, at its root,
`hermitcrab.exe`, `conpty.dll`, `x64\OpenConsole.exe`, `arm64\OpenConsole.exe` and `LICENSE`, to keep together in one
folder: without `conpty.dll` and the host folders beside it, the terminal pane falls back to the console host built
into Windows without saying so. From a terminal on a Mac:

```bash
base=https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download
curl -fsSLO "$base/hermitcrab-osx-arm64.tar.gz"
curl -fsSLO "$base/SHA256SUMS"
shasum -a 256 -c SHA256SUMS --ignore-missing
tar -xzf hermitcrab-osx-arm64.tar.gz
mkdir -p ~/.local/bin && mv hermitcrab ~/.local/bin/
```

### macOS Gatekeeper

The binaries are not signed with an Apple Developer ID or notarized by Apple yet. What that means depends on how the
file arrived:

- **Through the one-liner, or curl as above: nothing.** curl doesn't mark what it downloads as quarantined, so
  Gatekeeper never checks it and `hermitcrab` just runs.
- **Through a browser: a block.** Safari, Chrome and the rest mark the download as quarantined, and the Finder passes
  the mark on to the binary it unpacks. The first `hermitcrab` then stops with "Apple could not verify “hermitcrab” is
  free of malware" (older macOS: "cannot be opened because the developer cannot be verified"). To allow it, either
  open System Settings → Privacy & Security and click **Open Anyway** for `hermitcrab` after the first attempt, or
  remove the mark before running it:

  ```bash
  xattr -d com.apple.quarantine ~/.local/bin/hermitcrab
  ```

  Check `SHA256SUMS` first: the quarantine is the only thing that stood between the download and running it.

## Building from source

With the .NET 10 SDK (the version `global.json` names) and Xcode's command line tools, on a Mac:

```bash
git clone https://github.com/hermitcrab-sh/hermitcrab.git
cd hermitcrab
rid="osx-$(uname -m | sed 's/x86_64/x64/')"   # osx-arm64 on Apple silicon, osx-x64 on Intel
dotnet publish src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid"
src/HermitCrab.Cli/bin/Release/net10.0/$rid/publish/hermitcrab --version
```

That is the release build: one Native AOT binary in `publish/`, which you can copy anywhere. A plain
`dotnet run --project src/HermitCrab.Cli` runs it in place without the ahead-of-time compile.

## Testing the installer

To try a change to `install/install.sh` without a release, build an archive, serve it, and install into a throwaway
home:

```bash
# The archive the installer will look for: arm64 on Apple silicon, even in a shell running under Rosetta.
rid=osx-arm64; [ "$(/usr/sbin/sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ] || rid=osx-x64
dotnet publish src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid"
mkdir -p /tmp/hc-release /tmp/hc-home
COPYFILE_DISABLE=1 tar -czf "/tmp/hc-release/hermitcrab-$rid.tar.gz" -C "src/HermitCrab.Cli/bin/Release/net10.0/$rid/publish" hermitcrab
(cd /tmp/hc-release && shasum -a 256 hermitcrab-*.tar.gz > SHA256SUMS)
HOME=/tmp/hc-home HERMITCRAB_RELEASE_BASE=file:///tmp/hc-release HERMITCRAB_SETUP=0 sh install/install.sh
```

On Windows, `tests/e2e/install-windows.ps1` does the same from a `win-x64` or `win-arm64` publish: it packs the
folder as the release does, then installs it with `install.ps1` into a throwaway folder, through `iex` and as a file,
and checks the files, the version, an upgrade over a running `hermitcrab.exe`, the user's `PATH` and the failures,
and, with a stand-in `hermitcrab.exe` whose setup adds a folder to the user's `PATH` as WinGet does, that the window
has that folder afterwards, once, after its own entries, and keeps setup's exit code. It puts the user's `PATH` back
afterwards.

`tests/e2e/install-preview.sh` checks which release the installer downloads for each option and `HERMITCRAB_VERSION`,
the preview above all (a missing preview, a checksum mismatch, going back, the options that are refused), with a
stand-in curl that serves the GitHub URLs from a local folder; pass it a built `hermitcrab` to pack that instead of a
stand-in. On Windows, `tests/e2e/install-preview-windows.ps1` does the same for `install.ps1` and its parameters, in
Windows PowerShell 5.1 and PowerShell 7.

`tests/e2e/install-clean-mac.sh` runs it end to end on a clean Mac: a piped install, a new login shell finding
`hermitcrab`, a re-run, and, in a terminal, the yes that opens HermitCrab on its prerequisites screen and then its
first-run screen. It changes the real `~/.local/bin` and `~/.zshrc`, so run it only on a throwaway VM. By default it
installs the latest release; set `HERMITCRAB_RELEASE_BASE` to test archives of your own.
