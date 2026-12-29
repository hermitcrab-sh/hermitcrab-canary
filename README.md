> [!IMPORTANT]
> **Disposable Glidepath canary for CI only.** This repository does not publish releases.
> For installation, releases, and support, visit [HermitCrab](https://github.com/hermitcrab-sh/hermitcrab).
> This snapshot comes from [upstream commit 5f9d6f2](https://github.com/hermitcrab-sh/hermitcrab/commit/5f9d6f2506649c4e5e58ae275f3c61d543f28f98).

# HermitCrab

HermitCrab shows, on one screen, whether a machine matches how you want it set up, and fixes what has drifted.

You describe the machine once, in a [chezmoi](https://www.chezmoi.io/) source repo: dotfiles, a Brewfile or WinGet
configuration, dev toolchains, fonts, settings with their own check and apply commands, and the manual steps no tool can
do.
HermitCrab asks each tool whether the machine is right, groups everything by state (drifted, missing, can't check,
manual, ok), and when something isn't right, it asks chezmoi to put it right.

![The wide Status screen: states, the repo, the items grouped by state, and the selected dotfile's diff](docs/screenshots/xaml-wide-status/01-open.png)

<sub>The wide Status screen of the running app, against the sample repo from `tests/e2e/tui-fixture.sh`.</sub>

## Status

Early: version 0.1. Released for macOS (Apple silicon and Intel) and Windows (x64 and Arm64), as native executables
with no .NET runtime to install:

```bash
curl -fsSL https://hermitcrab.sh/install.sh | sh        # macOS
```

```powershell
irm https://hermitcrab.sh/install.ps1 | iex             # Windows, in PowerShell
```

Much of the engine also handles Linux, and the test suite covers it, but Linux isn't released yet. See
[docs/installing.md](docs/installing.md) and, for Windows, [docs/windows.md](docs/windows.md).

Expect the spec format and the screens to change before 1.0.

## How it works

**Each tool checks its own part of the machine.** HermitCrab uses chezmoi to fix drift. It can also install
prerequisites directly with your approval and run optional Windows cleanup. Appx removal affects the current
account. Desktop Microsoft 365 and OneNote removal affects all accounts and requires administrator privileges.

- `chezmoi status` and `diff` check dotfiles; `brew bundle check`, `winget configure test` and `mise ls` check
  packages; a setting's own `check` command checks it; manual steps are ticked off in a per-machine fleet file.
- A fix is a `chezmoi apply`, which writes dotfiles and runs your `run_onchange_` scripts, with HermitCrab making
  sure the scripts whose items drifted actually run again.

[docs/how-it-works.md](docs/how-it-works.md) has the whole design: why chezmoi alone can't do the checking, the item
kinds, toolchains, profiles, setting up a clean machine, and where things live.
[docs/hermitcrab-and-mise.md](docs/hermitcrab-and-mise.md) covers how it shares dev tools with mise.

[Install stages and cloud setup](docs/how-it-works.md#install-stages-on-macos-and-windows) covers sequencing
Homebrew and WinGet apps and waiting for Dropbox, OneDrive, Google Drive, Box Drive or iCloud Drive.

## Running it

```text
hermitcrab [--source DIR]                       opens the TUI
hermitcrab setup [REPO] [--1password] ...       sets up a machine without the TUI
hermitcrab debloat [--source DIR]               reviews Windows apps and automatic cleanup
hermitcrab 1password                            checks access or helps you sign in at any time
hermitcrab status [--source DIR] [--json [--verbose]]   checks every item
hermitcrab prompt [--verbose]                  prints an audit prompt for an agent
hermitcrab fix (ID... | --all) [--dry-run]      shows chezmoi's plan and diffs, asks, applies, checks again
```

On a Windows desktop, expand **Windows cleanup** in Status Items or open **Cleanup**. Press Space to
select apps, `s` to save for review, `a` to opt into automatic setup, or `p` to preview local removal.
[Windows cleanup](site/src/docs/setup.md#optional-windows-app-cleanup) explains how the selection and automatic mode follow your profile.

For Windows preferences, open **Add item → Setting → Pick from the library**. Browse by category or search,
then choose **Win11Debloat Recommended** to preview and customize the preset. Saving records individual
settings in your profile. It leaves Windows and installed apps unchanged.
See the [coverage and limitations](docs/windows-settings.md).

Interactive setup on macOS and Windows looks for 1Password use in your templates and scripts.
To check access or sign in again, choose **Set up 1Password** on Welcome or in the command palette, or use
`hermitcrab 1password` without a repo.
[The setup guide](site/src/docs/setup.md#using-1password) covers installation and sign-in.

Status exits 1 when something needs fixing. Use `hermitcrab prompt --verbose` to ask an agent to verify
the detailed report. Verbose JSON can contain secrets in dotfile diffs, check commands and output.

The spec repo is chezmoi's source directory unless `--source` names another. See
[Running it](docs/how-it-works.md#running-it) for the details.

## Building from source

You need the .NET 10 SDK (`global.json` pins the 10.0 feature band) and, to try it for real, chezmoi on your `PATH`.

```bash
git clone https://github.com/hermitcrab-sh/hermitcrab.git
cd hermitcrab
dotnet build
dotnet run --project src/HermitCrab.Cli -- status --source /path/to/your/chezmoi/source
```

Tests run on Microsoft Testing Platform, so runner options go after `--`:

```bash
dotnet test --project tests/HermitCrab.Engine.Tests
dotnet test --project tests/HermitCrab.Ui.Tests -- --filter "FullyQualifiedName~Palette"
```

A native executable, as released, comes from `dotnet publish src/HermitCrab.Cli -r osx-arm64` (Native AOT builds
only for the OS it runs on).

The code is in four projects: `HermitCrab.Engine` (the spec, the checks and fixes, no UI), `HermitCrab.Ui` (view models,
no Avalonia), `HermitCrab.Tui` (the terminal UI, on [Consolonia](https://github.com/Consolonia/Consolonia) and
Avalonia) and `HermitCrab.Cli` (the `hermitcrab` command).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md), and [SECURITY.md](SECURITY.md) for reporting a vulnerability and for what a
spec repo can do to the machine it runs on.

## Credits

Some of the preferences, theme and command-palette code is copied from Avalloy, with its tests
([docs/avalloy-components.md](docs/avalloy-components.md)). The settings library comes from
[macos-defaults](https://github.com/yannbertrand/macos-defaults), [WinUtil](https://github.com/ChrisTitusTech/winutil)
and [Win11Debloat by Raphire](https://github.com/Raphire/Win11Debloat)
([MIT notices](src/HermitCrab.Engine/Library/library-NOTICE.txt)).

The Windows app catalog uses package IDs and names from [Win11Debloat by Raphire](https://github.com/Raphire/Win11Debloat)
(MIT, `src/HermitCrab.Engine/Setup/windows-apps-NOTICE.txt`).

## License

[MIT](LICENSE), copyright (c) 2026 John Campion.
