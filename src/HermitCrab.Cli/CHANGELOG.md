# HermitCrab

## 0.2.1

### Patch Changes

- On Windows, the screen before HermitCrab opens now draws the crab and its ✓ and ○ marks in Windows Terminal, where they came out as ? and √, with the rows after a ○ pushed right. HermitCrab switches the console to UTF-8 while it runs and puts the code page back when it exits, including on Ctrl+C. Where the console can't take UTF-8, or the output goes to a file, it writes plain ASCII marks.

## 0.2.0

### Minor Changes

- A `folder` item puts one of Windows' own folders (Desktop, Documents, Downloads, Music, Pictures, Videos) somewhere other than the home folder, such as C:\Data\Documents, or says where Dropbox's folder should be. HermitCrab checks each one, and a fix moves Windows' folders through a chezmoi script that reads them from the spec, linking PowerShell's profile folders back to where chezmoi keeps them; Dropbox's folder is checked, and the fix says how to move it in Dropbox. Shell setup now finds PowerShell's profile under wherever Windows has Documents, OneDrive's included, instead of assuming ~\Documents. YamlDotNet is now 18.1.2, past a stack-exhaustion advisory.
- The Add screen (a) adds Windows folders: pick Documents, Downloads, Dropbox or another from a row, type where it goes, and it writes the folder item into hermitcrab.yaml. After the first, the next folder and its path are suggested beside it.
- HermitCrab is now released for Windows, on x64 and Arm64: install it in PowerShell with `irm https://hermitcrab.sh/install.ps1 | iex`, which checks the download against the release's SHA256SUMS, puts hermitcrab.exe and its ConPTY files in %LOCALAPPDATA%\Programs\HermitCrab and adds that folder to your PATH, or download hermitcrab-win-x64.zip or hermitcrab-win-arm64.zip yourself and keep its files together.

### Patch Changes

- Use `hermitcrab prompt` to print an audit prompt for an agent. Add `--verbose` to request `hermitcrab status --json --verbose`, which includes check output, dotfile diffs, package metadata and toolchain conflicts when available. Diffs and check output can contain secrets.
- `hermitcrab exclude` keeps folders out of Time Machine backups and Spotlight search on a Mac, with no sudo: `add`, `remove`, `check` (whose exit code makes it a setting's check) and `list`.
- Order Homebrew and WinGet packages with numbered stages. Setup can open an app with your permission and wait for a required folder before continuing. Examples cover Dropbox, OneDrive, Google Drive, Box Drive and iCloud Drive on macOS and Windows. Use `sync-first` to request selected files and folders before continuing setup.
- Homebrew apps that update themselves now show the version the app is really at, not the one Homebrew first installed, and are called up to date only when that matches the newest. When only Homebrew's record is known (a command-line tool or a .pkg, say) and it's behind the newest, HermitCrab says it can't tell. `hermitcrab status --json` marks these apps with `updatesItself`, and gives Homebrew's record as `recorded` when `installed` was read from the app.
- `hermitcrab exclude` works on Windows too, for search: it keeps folders out of Windows Search with no administrator, with the same `add`, `remove`, `check` and `list`. After `remove`, files can stay out of search until Windows, or its Windows Search service, restarts. Backups on Windows aren't covered yet.
- A Spec view: the spec repo's files as HermitCrab reads them (hermitcrab.yaml, the Brewfiles and WinGet configurations per profile, mise's config and the chezmoi scripts HermitCrab wrote), marked for this machine's OS and profile, with the Status selection's lines and the uncommitted changes marked; e opens the file in your editor. ] and [ step through the views: Status, Spec, Log, Settings.
- Keys typed after Set up this machine, uninstall, undo, editing a spec file or installing mise now reach that command, not the TUI that closed for it: the first ↵ no longer blanks the screen, a typed y is read as yes, and a sudo password arrives whole.
- HermitCrab is now released on GitHub Releases: install it with `curl -fsSL https://hermitcrab.sh/install.sh | sh`, which checks the download against the release's SHA256SUMS, or download hermitcrab-osx-arm64.tar.gz or hermitcrab-osx-x64.tar.gz yourself. It no longer comes from a NuGet feed, and the installer needs no token.
- A friendlier first run on a clean machine: a banner, then a tidy checklist of HermitCrab's prerequisites (Homebrew, git and chezmoi; WinGet, git and chezmoi on Windows) with why each is needed and a live line for the one installing, instead of hundreds of lines of installer output. The installers' output goes to a log (~/Library/Logs/hermitcrab on macOS, %LOCALAPPDATA%\HermitCrab\Logs on Windows), and when one fails its last lines are shown with the log's path. sudo still asks for your password in the terminal: once on a Mac.

## 0.1.0

### Minor Changes

- First release: `hermitcrab` as one native binary for each Mac (Apple silicon and Intel), with no .NET runtime to install. Adds `hermitcrab --version`.
