---
title: "Install HermitCrab"
navTitle: "Install"
order: 0.5
templateEngineOverride: njk,md
description: "Download HermitCrab for macOS or Windows: a one-line installer, direct downloads with checksums, or build it from source."
---

HermitCrab is released for **macOS**, on Apple silicon and Intel, and for **Windows**, on x64 and Arm64. Builds for
**Linux aren't available yet**.

## One-line install

### macOS

In a terminal on your Mac:

```sh
{{ site.install.command }}
```

The script downloads the archive for your Mac from the latest release and checks it against the release's
`{{ site.checksums.name }}`. It puts the `hermitcrab` binary in `~/.local/bin`, adding that folder to your `PATH` if it
isn't there already. Then it offers to set the Mac up: on a new machine HermitCrab installs what it needs first (see
[Setting up a clean machine](/docs/setup/)). Running the same command again upgrades in place.

It's an ordinary shell script, so you can read it before running it:

```sh
curl -fsSL {{ site.install.scriptUrl }} | less
```

### Windows

In PowerShell (Windows PowerShell or PowerShell 7, no administrator needed):

```powershell
{{ site.installWindows.command }}
```

The script downloads the archive for your PC from the latest release, x64 or Arm64, and checks it against the
release's `{{ site.checksums.name }}`. It puts `hermitcrab.exe`, and the ConPTY files its terminal pane uses, in
`%LOCALAPPDATA%\Programs\HermitCrab`, adding that folder to your user `PATH` if it isn't there already. Then it offers
to set the PC up: on a new machine HermitCrab installs what it needs first (see
[Setting up a clean machine](/docs/setup/)). Running the same command again upgrades in place, even while HermitCrab
is running.

To read the script before running it:

```powershell
irm {{ site.installWindows.scriptUrl }}
```

## Download

Each release has an archive for each Mac and each kind of Windows PC, and a checksum file. A Mac's archive holds the
`hermitcrab` binary and its `LICENSE`; a Windows one holds `hermitcrab.exe`, the ConPTY files beside it (`conpty.dll`,
`x64\OpenConsole.exe` and `arm64\OpenConsole.exe`) and `LICENSE`. These links always point at the newest release:

| Platform | Download |
| --- | --- |
{%- for d in site.downloads %}
| {{ d.label }} | [`{{ d.name }}`]({{ d.url }}) |
{%- endfor %}
| Checksums for all of them | [`{{ site.checksums.name }}`]({{ site.checksums.url }}) |

Not sure which Mac you have? `uname -m` prints `arm64` on Apple silicon and `x86_64` on Intel. On Windows, Settings →
System → About shows the system type: an "x64-based processor" or an "ARM-based processor". (PowerShell's
`$env:PROCESSOR_ARCHITECTURE` names the processor PowerShell itself runs as, so an x64 PowerShell on an Arm64 PC says
`AMD64`; the one-line installer reads the system's own value instead.) Older releases are on the
[releases page]({{ site.releasesUrl }}).

### Verify the download

`{{ site.checksums.name }}` lists the SHA-256 of every archive in the release. Download it beside the archive, then
check the archive against its line (here for Apple silicon):

```sh
grep hermitcrab-osx-arm64.tar.gz {{ site.checksums.name }} | shasum -a 256 -c
```

It prints `hermitcrab-osx-arm64.tar.gz: OK` when the file is intact. On Windows, in PowerShell, compare the archive's
hash with its line:

```powershell
(Get-FileHash hermitcrab-win-x64.zip).Hash.ToLower()
Select-String hermitcrab-win-x64.zip {{ site.checksums.name }}
```

Anything other than the same hash means the download is damaged or isn't the released file: don't run it, download it
again.

### Unpack and run

The archive holds `hermitcrab` and `LICENSE` at its top level, so unpack it into a folder of its own:

```sh
mkdir hermitcrab-release && tar -xzf hermitcrab-osx-arm64.tar.gz -C hermitcrab-release
mkdir -p ~/.local/bin && mv hermitcrab-release/hermitcrab ~/.local/bin/
hermitcrab --version
```

If you downloaded the archive in a browser, macOS may refuse to run the binary. Clear the quarantine flag the
browser added, then try again:

```sh
xattr -d com.apple.quarantine ~/.local/bin/hermitcrab
```

If your shell can't find `hermitcrab`, add `~/.local/bin` to `PATH` in your shell's startup file (`~/.zshrc` on a
standard Mac).

On Windows, unpack the whole archive into a folder of its own and keep its files together: `hermitcrab.exe` looks for
`conpty.dll` and the `x64` and `arm64` folders beside it, and without them its terminal pane falls back to the console
host built into Windows. Then add that folder to your user `PATH`.

```powershell
Expand-Archive hermitcrab-win-x64.zip "$env:LOCALAPPDATA\Programs\HermitCrab"
& "$env:LOCALAPPDATA\Programs\HermitCrab\hermitcrab.exe" --version
```

## Preview builds

A preview build is HermitCrab as it stands before a release, so a change can be tried on a real machine before it
ships. It hasn't been released, it isn't tested the way a release is, and it may be broken. Each new preview build
replaces the last. For everyday use, install the release above.

### Install a preview

On a Mac:

```sh
{{ site.preview.command }}
```

On Windows, in PowerShell:

```powershell
{{ site.preview.commandWindows | safe }}
```

These run the same installers as above, with the same checksum check, but download from the
[preview release]({{ site.preview.releaseUrl }}) instead of the latest one. Neither line sets anything that stays,
so the ordinary install line still installs the release afterwards. When there's no preview build, the installer
says so and installs nothing.

To see which build you have:

```sh
hermitcrab --version
```

A preview build's version ends in `-preview.` and the number of the build.

### Download a preview

| Platform | Download |
| --- | --- |
{%- for d in site.preview.downloads %}
| {{ d.label }} | [`{{ d.name }}`]({{ d.url }}) |
{%- endfor %}
| Checksums for all of them | [`{{ site.preview.checksums.name }}`]({{ site.preview.checksums.url }}) |

Check, unpack and run them as you would a release: see [Verify the download](#verify-the-download) and
[Unpack and run](#unpack-and-run). If the check fails just as a new preview build comes out, download both files
again.

### Going back to the release

Run the ordinary [install line](#one-line-install) for your machine. It replaces the preview with the latest
release. If you set `HERMITCRAB_VERSION` in a PowerShell window yourself, clear it there first:
`$env:HERMITCRAB_VERSION = $null`.

## Build from source

{% if not site.buildFromSourceReady -%}
<p class="notice"><span class="label">Not yet.</span> The source isn't public yet, so these steps won't work until it
is. They're here so you know what to expect.</p>
{%- endif %}

You need git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Clone the
[repository]({{ site.repoUrl }}), then run HermitCrab straight from the source:

```sh
git clone {{ site.repoUrl }}.git
cd hermitcrab
dotnet run --project src/HermitCrab.Cli -- --version
```

Or build the same native binary a release ships. On Apple silicon:

```sh
dotnet publish src/HermitCrab.Cli -c Release -r osx-arm64
```

The binary is `hermitcrab` in `src/HermitCrab.Cli/bin/Release/net10.0/osx-arm64/publish/`. On an Intel Mac:

```sh
dotnet publish src/HermitCrab.Cli -c Release -r osx-x64
```

The binary is `hermitcrab` in `src/HermitCrab.Cli/bin/Release/net10.0/osx-x64/publish/`. On Windows, with Visual
Studio's C++ build tools as well, which Native AOT links with:

```powershell
dotnet publish src/HermitCrab.Cli -c Release -r win-x64
```

The publish folder, `src\HermitCrab.Cli\bin\Release\net10.0\win-x64\publish\`, holds `hermitcrab.exe` and the ConPTY
files that go with it.

## After installing

Run `hermitcrab` in a terminal. On a new machine it installs its own prerequisites (Homebrew, git and chezmoi on a
Mac; git and chezmoi through WinGet on Windows) after showing you the plan, then asks for your spec repo. [Setting up a clean machine](/docs/setup/) has the details, and
[Using HermitCrab](/docs/using/) covers the status screen and the CLI.
