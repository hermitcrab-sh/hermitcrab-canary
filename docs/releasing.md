# Releasing HermitCrab

HermitCrab ships as downloads on [GitHub Releases](https://github.com/hermitcrab-sh/hermitcrab/releases): one Native
AOT `hermitcrab` binary per platform, with no .NET runtime to install, which `install/install.sh` on macOS and
`install/install.ps1` on Windows (served by the website as `https://hermitcrab.sh/install.sh` and `/install.ps1`)
download and install. It is on no NuGet feed.

The binary is the CLI project, `src/HermitCrab.Cli`. It already contains the TUI (`hermitcrab` with no command opens
it), so one executable covers both.

## What a release carries

Five files, under names with no version in them, so that
`https://github.com/hermitcrab-sh/hermitcrab/releases/latest/download/<name>` always serves the newest release. The
website and the installer link to these exact names: renaming one breaks them.

| Asset | What it is |
| --- | --- |
| `hermitcrab-osx-arm64.tar.gz` | `hermitcrab` for Apple silicon, and `LICENSE`, at the archive's root. |
| `hermitcrab-osx-x64.tar.gz` | `hermitcrab` for Intel Macs, and `LICENSE`, at the archive's root. |
| `hermitcrab-win-x64.zip` | `hermitcrab.exe` for x64 Windows, `conpty.dll`, `x64\OpenConsole.exe`, `arm64\OpenConsole.exe` and `LICENSE`, at the archive's root. |
| `hermitcrab-win-arm64.zip` | The same for Arm64 Windows. |
| `SHA256SUMS` | The SHA-256 of all four archives, which the installers check before installing. |

A version with a prerelease suffix
(`1.2.0-beta.1`) is released as a GitHub prerelease, which `releases/latest` skips. A [preview build](#preview-builds)
carries the same five files on the prerelease tagged `preview`. The library of settings and recipes is published apart,
on the prerelease tagged `library` ([Library updates](#library-updates)).

## Platforms

macOS, on Apple silicon (`osx-arm64`) and Intel (`osx-x64`), and Windows, on x64 (`win-x64`) and Arm64
(`win-arm64`). A platform is released only once it is shown to build and run in CI:

- **Windows** builds with Native AOT once `src/HermitCrab.Cli/WindowsAot.targets` lets Vanara's two known trim
  warnings through ([windows.md](windows.md)). The release smoke-tests the x64 binary on the Windows runner; the
  Arm64 one is cross-compiled there and checked for its architecture, not run. The test suite still runs on macOS
  only: `HermitCrab.Tui.Tests` has Windows-only failures ([windows.md: tests on Windows](windows.md#tests-on-windows)).
- **Linux** built in an earlier release run, but nothing runs on it in CI: the test suite runs on macOS only, and the
  terminal pane's pty shim (`src/HermitCrab.Cli/Native/PortaPty`) is linked into the binary on macOS only, so a Linux
  build would need the shim beside it or linked in the same way.

To add one: get it building and its tests running on its own runner, then add a job to `build` in
`.github/workflows/release.yml` that publishes `-r <rid>`, smoke-tests the binary where it runs, and makes
`hermitcrab-<rid>.tar.gz` (a `.zip` for Windows) and its own `SHA256SUMS.<os>` lines; add the asset to the release
job's check, its join of the checksum files, and the installer's `rid()`. On Linux, build on the oldest Ubuntu to
support (the binary links the build machine's glibc: Ubuntu 22.04 gives glibc 2.35).

## How a release runs

```mermaid
graph LR
  A["shiprig release (your Mac)"] -->|"version, commit, tag v1.2.3, push"| B["tag on GitHub"]
  B --> R["runners: Owlwatch's or GitHub's, per macOS job"]
  R --> C["test (macOS)"]
  R --> D["build: AOT binary per Mac, archives, checksums"]
  B --> W["build-windows: AOT exe per Windows, zips, checksums"]
  C --> E["release: GitHub Release v1.2.3 with the archives and SHA256SUMS"]
  D --> E
  W --> E
```

- **Locally**, `shiprig release` (`.changeset/release.jsonc`) consumes the changesets, bumps `<Version>` in the Cli
  csproj, writes `src/HermitCrab.Cli/CHANGELOG.md`, commits, tags `v<version>` and pushes after asking. It builds and
  publishes nothing itself.
- **The tag** starts `.github/workflows/release.yml`:
  1. `version` checks that the tag is on `main` and matches the csproj's `<Version>`. Beside it, `runners` picks
     Owlwatch's runner or GitHub's for each macOS job, when Owlwatch is switched on
     ([Owlwatch runners](#owlwatch-runners)); otherwise it is skipped and they run on GitHub's.
  2. `test` runs the whole suite on macOS.
  3. `build` runs `dotnet publish -r osx-arm64` and `-r osx-x64` on one macOS runner (Native AOT compiles only for
     the OS it runs on; the arm64 runner links x64 too). It smoke-tests the binaries (`--version` must say the
     tag's version, `info` must run, the x64 one under Rosetta when the runner has it), checks each is one file of
     the right architecture, then makes the archives and their lines of `SHA256SUMS` (`SHA256SUMS.macos`).
  4. `build-windows` runs `dotnet publish -r win-x64` and `-r win-arm64` on one of GitHub's `windows-latest`
     runners, whose Visual Studio links Arm64 too. It smoke-tests the x64 exe (`--version` and `info`, as on macOS), checks that each publish
     folder holds exactly `hermitcrab.exe`, `conpty.dll`, `x64\OpenConsole.exe` and `arm64\OpenConsole.exe`, each
     built for the right processor, then zips each folder with `LICENSE` and writes `SHA256SUMS.windows`.
  5. `release`, the only job that can write to the repository (`contents: write`), joins the two checksum files into
     `SHA256SUMS`, checks the five assets and their checksums, takes the version's section of the changelog as the notes, and creates the GitHub Release: as a
     draft with its assets, then published, so `releases/latest` never points at a release still uploading.
- Run by hand from the Actions tab (`workflow_dispatch`), the workflow tests and builds, and uploads the assets as
  `release-assets-macos` and `release-assets-windows` workflow artifacts (each with its own `SHA256SUMS.<os>`), and
  releases nothing. With **preview** ticked it publishes a [preview build](#preview-builds) instead.

No secrets are needed: the release job uses the workflow's own `GITHUB_TOKEN`, and the runner picker shows Owlwatch
nothing but the run's OIDC token.

## Cutting a release

From an up-to-date `main` with a clean working tree:

```bash
git switch main && git pull
shiprig status --verbose          # what will release, at which version
shiprig release --dry-run         # the plan; nothing runs
shiprig release                   # version, commit, tag, then asks before pushing
```

Then watch the **Release** run in the Actions tab. When it's green the release is on the
[releases page](https://github.com/hermitcrab-sh/hermitcrab/releases), and the installer installs it.

### Changesets

A PR that changes what users get adds a changeset:

```bash
shiprig add -p HermitCrab --bump patch -m "What changed, for the person reading the changelog."
```

### shiprig and NuGet

shiprig sees the Cli csproj as a .NET package, and has no setting that makes a .NET package tag-only: `shiprig
publish` would pack it and push it to nuget.org. So the release pipeline has no `publish` step (and no `release`
step: the GitHub Release is the workflow's, made once the binaries exist), and `.changeset/config.json` turns trusted
publishing off, so a stray `shiprig publish` has no credential to push with. Don't run `shiprig publish`.

### When a release fails

- **Before the push** (local steps): fix it, then `shiprig release --from <step>` as shiprig prints.
- **In CI, before `release`**: nothing was released. Fix it on `main`, then either delete the tag and release again
  (`git push --delete origin v1.2.3`, `git tag -d v1.2.3`), or release the fix as the next version.
- **In CI, during `release`**: re-run the failed job. It finds the release if it was already made and replaces its
  assets.
- **Rehearsing**: `shiprig release --rehearse` runs `version` for real (the csproj's `<Version>`,
  `src/HermitCrab.Cli/CHANGELOG.md`, the changesets it consumes) and commits, tags and pushes nothing. On a clean
  `main`, `git restore .` undoes it. To rehearse the build, run the workflow by hand.

### Building locally

The same binary as CI, for the Mac you're on. `global.json` pins the SDK to .NET 10 (never 11); if `dotnet --version`
says no 10.0 SDK is found, install the latest .NET 10 SDK, as CI's `setup-dotnet` does from the same file.

```bash
rid="osx-$(uname -m | sed 's/x86_64/x64/')"   # osx-arm64 on Apple silicon, osx-x64 on Intel
dotnet publish src/HermitCrab.Cli/HermitCrab.Cli.csproj -c Release -r "$rid"
src/HermitCrab.Cli/bin/Release/net10.0/$rid/publish/hermitcrab --version
```

[Testing the installer](installing.md#testing-the-installer) turns that into an archive and installs it the way a
release would.

## Preview builds

A preview build is HermitCrab as it stands, before a release, built by the same workflow from any branch and
published so it can be installed on a real Mac or Windows PC:

```bash
curl -fsSL https://hermitcrab.sh/preview.sh | sh
```

```powershell
irm https://hermitcrab.sh/preview.ps1 | iex
```

These are the short forms of `curl -fsSL https://hermitcrab.sh/install.sh | sh -s -- --preview` and
`& ([scriptblock]::Create((irm https://hermitcrab.sh/install.ps1))) -Preview`: `preview.sh` and `preview.ps1`
(`install/`) download the installer and run it with that flag. The preview's release notes give the short forms. The
install page's [Preview builds](https://hermitcrab.sh/docs/install/#preview-builds) section has these, the downloads,
and how to go back to the release (the ordinary install line).

There is one preview at a time: the GitHub prerelease tagged `preview`, which each preview build replaces, with the
same five asset names as a release, so `https://github.com/hermitcrab-sh/hermitcrab/releases/download/preview/<name>`
is always the newest. It is always a prerelease and never the latest release, so `releases/latest`, the website's
ordinary links and an install without `--preview` (or `HERMITCRAB_VERSION=preview`) never see it.

### Publishing one

From the Actions tab: **Release** → **Run workflow**, pick the branch (`main` or any other), tick **preview**, run.
Or from a terminal:

```bash
gh workflow run release.yml --ref <branch> -f preview=true
gh run list --workflow release.yml --limit 1    # then watch it in the Actions tab
```

Unticked (or `-f preview=false`, the default), a manual run stays a rehearsal that publishes nothing.

### Windows only

When only the Windows build matters, or GitHub has no macOS runners free, pick **platforms: windows** as well (the
default is `all`):

```bash
gh workflow run release.yml --ref <branch> -f preview=true -f platforms=windows
```

Nothing then runs on macOS: the tests run on Linux, `build` is skipped, and `build-windows` builds and smoke-tests the
Windows archives as usual. The `preview` job carries the two Mac archives over from the preview published now
(`.github/scripts/carry-macos-assets.sh`): it downloads them with that preview's `SHA256SUMS`, checks each archive
against its line, and stages them and their lines for the usual asset check, so the new preview still has all five
assets, the Mac install line keeps working, and `SHA256SUMS` covers all four archives. The notes say the Mac archives
were not built by this run and name the preview that built them (on a Mac, `hermitcrab --version` prints that
preview's version). A re-run after a failure that left no preview takes them from the run's own draft
(`preview-staging-<run>`), which already holds them. With no preview to carry from, the job fails and says so; run
with `platforms=all` once first.
`platforms=windows` without `preview` ticked is refused.

### What the run does

- **`version`** stamps the build without committing anything: the csproj's `<Version>` with the patch raised by one,
  then `-preview.<run number>` (`0.2.1` gives `0.2.2-preview.57`), from `.github/scripts/preview-version.sh`. Every
  `dotnet publish` gets it as `-p:Version`, and `hermitcrab --version` prints it (the smoke tests check that it
  does). It sorts after the release it was built on and before the next one. The `main` check is for `v*` tags only,
  so any branch can be built.
- **`test`** runs the suite on Linux, as CI does (a release and a rehearsal run it on macOS), so a preview never waits
  for a macOS runner to test. **`build`** and **`build-windows`** run as for a release: the smoke tests, the one-file
  and architecture checks. With [platforms=windows](#windows-only), `build` is skipped.
- **`preview`**, the only job besides `release` with `contents: write`, runs only when `version`, `test` and
  `build-windows` succeeded and `build` succeeded or was skipped for platforms=windows: a failed or cancelled job stops
  it. It runs the asset check a release runs (`.github/scripts/check-release-assets.sh`), then
  `.github/scripts/publish-preview.sh`:
  1. deletes any draft a failed run left (tag `preview-staging-<run>`);
  2. stops if the preview there now comes from a later run, so a slow older run never replaces a newer one;
  3. creates the new preview as a draft under the tag `preview-staging-<run>`, with all five assets and notes naming the
     version, branch and commit and saying it's an untested preview, and checks GitHub holds every asset, whole;
  4. points the `preview` tag at the commit built (creating it the first time);
  5. deletes the old preview release (the tag stays);
  6. publishes the draft as tag `preview`, prerelease, not latest, and checks that is what GitHub has.

  Until step 5 the old preview serves in full. Between 5 and 6, two API calls apart, a download is a 404, which the
  installers report as "no preview build". An install that straddles the swap gets one file of each and fails its
  checksum check, installing nothing.
- Previews publish one at a time (the `preview` job's concurrency group, `release-preview`), whatever branch they come
  from. A third waiting preview replaces the second, so the newest wins. That group is separate from a release's, so a
  preview never waits on a release or cancels it, and the other way round.

`tests/e2e/preview-release.sh` runs the version, asset-check and publish scripts against a stub `gh` (a first preview,
a replacement, re-runs after failures, an older run refused, a Windows-only preview carrying the Mac archives, a damaged
carried archive and no preview to carry from refused), and `tests/e2e/install-preview.sh` and
`tests/e2e/install-preview-windows.ps1` the installers' preview path against a local folder.

### When a preview fails

- **Before `preview`**: nothing was published; the preview there stays as it was. Fix it and run again.
- **During `preview`**: re-run the failed job (or the whole run). It cleans up its draft and starts the swap again. If
  it failed after deleting the old preview, there is no preview until it succeeds.
- **"the preview is already … from run N"**: a later run published first. Run the workflow again to publish this
  commit as a newer preview.

A `preview` tag can't start a release: the workflow's tag trigger is `v*`, the `release` job runs only for a pushed
`v*` tag, and a tag made with the workflow's own token starts no workflow. shiprig tags `v<version>` only
(`.changeset/config.json`), and its `status` and release plan come out the same with a `preview` tag at `HEAD`.

## Library updates

HermitCrab's library of settings and recipes ships inside the binary, and it can also be updated between releases:
each installed copy downloads
`https://github.com/hermitcrab-sh/hermitcrab/releases/download/library/hermitcrab-library.signed` at most once a day
([How it works: Library updates](how-it-works.md#library-updates)). Its entries are commands that run on people's
machines, so a downloaded library is used only when it's **signed with a key the maintainer keeps off GitHub and off
the website**, and HermitCrab checks that signature against public keys built into the binary. Whoever takes over the
GitHub account can replace the file, but can't sign one; whoever has the key can sign one, but has to get it published
too.

The keys are in `LibraryKeys.Trusted` (`src/HermitCrab.Engine/Library/Updates/LibraryKeys.cs`): the one libraries are
signed with, and a spare. With no `library/hermitcrab-library.signed` in the repository, the Library workflow does
nothing, and installed copies' daily check fails with a 404, so publish a library before the first release that has
the keys.

The tool is `tools/library-signing.cs`, a .NET file-based app that signs and verifies with HermitCrab's own code. Run
it from the repository's root, on the Mac, with the .NET SDK installed (as for building HermitCrab). Each command
builds it first, which takes a minute the first time. `create-key` refuses to run on Windows, where it can't make the
key file readable only by you.

**Signing builds and runs the code in your checkout, with the key open.** Anything in that checkout (a changed tool, a
build step, a package) could read the key or sign something else. Sign only from a clean checkout of `main` that you
have reviewed: `git status` shows nothing, and `git log origin/main..` shows nothing either.

### Making the key (once)

1. Pick a folder **outside every git repository** and outside anything synced to a shared place, such as
   `~/Keys`, and make it (`mkdir -m 700 ~/Keys`). The tool refuses a path inside a repository, with links followed as
   the system follows them (`/bin/pwd -P` in the folder), writes the key at that resolved path, and never writes over
   a file (or a link) that's there.
2. Make the key pair:

   ```bash
   dotnet run --file tools/library-signing.cs -- create-key ~/Keys/hermitcrab-library.pem
   ```

   It asks for a passphrase twice (at least 12 characters; a long random one from a password manager). The private
   key is written readable only by you, encrypted with the passphrase. It prints one line, the public half.
3. **Back it up now** (below), before anything depends on it.
4. Paste the printed line into the list in `LibraryKeys.cs`, commit, and release HermitCrab. Only copies of HermitCrab
   built with the key trust it, so a library signed with it reaches people as they update HermitCrab.

A **spare key** is worth making at the same time: run `create-key` again with another path and another passphrase,
back it up separately in the same way (its file and its passphrase never in the same place), and paste both lines
into `LibraryKeys.cs`. Any listed key is trusted, so if the first is lost or leaks, the spare already works on every
installed copy. `public-key` prints a key's public line again:

```bash
dotnet run --file tools/library-signing.cs -- public-key ~/Keys/hermitcrab-library.pem
```

### Backing the key up

The key file is useless without its passphrase, and the passphrase without the file, so the two are never kept in the
same place: whoever gets one place then has only half.

- The key file: copy `~/Keys/hermitcrab-library.pem` to two places that aren't this Mac and hold no passphrase: an
  encrypted USB drive kept at home, and a secret store of its own (not the password manager that holds the
  passphrase). That store must not be one CI or any GitHub workflow can read, and you shouldn't sign in to it with
  GitHub: taking over the GitHub account would open it too.
- The passphrase: in the password manager only. Not on paper beside the USB drive, and not in the store that holds the
  file.
- Check a backup works once: `public-key` on the copy prints the same line.

Never commit it, put it in a repository secret, or copy it to a CI machine: signing in CI would let whoever controls the
GitHub account sign too, which is exactly what the key is there to prevent.

### Publishing a library

1. Change the library and raise its top-level `serial` by one. For [Windows catalog changes](../src/HermitCrab.Engine/Library/README.md#windows-catalogs),
   `python3 -I tools/update-tweaks.py --local-only` generates both sections and raises the serial for you.
   Check the preset, compatibility notes, administrator choices and app identities in the diff before signing.
   HermitCrab accepts only a serial higher than both its built-in library's and the copy it keeps.
2. Sign it over the published file:

   ```bash
   dotnet run --file tools/library-signing.cs -- sign ~/Keys/hermitcrab-library.pem src/HermitCrab.Engine/Library/library.json library/hermitcrab-library.signed
   ```

   It checks the published `library/hermitcrab-library.signed` first, shows the serials and a diff of everything that
   changed since it, and signs only when you type `yes` and the passphrase. It refuses a serial that isn't higher, a
   published file that doesn't verify (see [If the key is lost](#if-the-key-is-lost)), and a key that isn't in
   `LibraryKeys.cs`, and verifies what it signed before writing it. It also refuses a library HermitCrab wouldn't read
   whole (one it refuses, or one with any entry it would leave out), and one that changes or leaves out a setting or
   recipe version the published file or the checkout's built-in library has: a version, once out, never changes, so
   give a change a new version. (The built-in library is the checkout's own `library.json`, which is usually the file
   being signed, so in practice the published file is the comparison that counts; `tools/check-library-published.py`
   guards released versions in pull requests.)
3. Commit `library/hermitcrab-library.signed` and push it to `main`. The **Library** workflow
   (`.github/workflows/library.yml`, `.github/scripts/publish-library.sh`) checks the signature against the keys in
   that commit's `LibraryKeys.cs`, refuses a serial no higher than the published library's, and replaces the asset of
   the prerelease tagged `library`, the way the preview is replaced. It holds no secret but its `GITHUB_TOKEN`, runs
   only from `main`, publishes only the file on `main`'s tip (so re-running an old run can't put back an older
   library), and never makes the release GitHub's latest, so the installers never see it. When that same file is
   published already, it changes nothing, but still checks that GitHub has it as a prerelease, not latest, under the
   tag, and serves it byte for byte.

GitHub can take a few seconds to show a release it has just made, so the script asks again for about half a minute before
it gives up. `tests/e2e/library-release.sh` runs it against a stub `gh` that is slow in the same way.

**When a publish fails**, run the workflow again (Actions → Library → Re-run, or Run workflow on `main`). Every step is
safe to repeat: a draft left behind is deleted, and if it failed between deleting the old release and publishing the
new one (the download is a 404 meanwhile, which installed copies take as a failed check for the day), the rerun
publishes it.

To check a file by hand:

```bash
dotnet run --file tools/library-signing.cs -- verify library/hermitcrab-library.signed
```

The committed file is the library, byte for byte, after one line holding the signature, so its history shows what each
publish changed. The library inside the binary should catch up at each release: once a release's built-in library has
the published serial, the download is passed over on machines with that release.

### If the key is lost

Nothing can be signed with it again, and nothing already published stops working.

- With a spare in `LibraryKeys.cs`: sign with the spare from now on, and add a new spare in the next release.
- Without one: make a new key, add it to `LibraryKeys.cs` (take the lost one out), and release HermitCrab. Installed
  copies built without the new key keep their last library until they update HermitCrab.

Once the lost key is out of `LibraryKeys.cs`, the published file no longer verifies, so `sign` refuses to go over it
until you say that's why:

```bash
dotnet run --file tools/library-signing.cs -- sign ~/Keys/hermitcrab-library-spare.pem src/HermitCrab.Engine/Library/library.json library/hermitcrab-library.signed --replace-untrusted
```

It says the published file isn't signed by a trusted key, shows the serial it claims as unverified, still shows the
whole diff, and still needs `yes`. The push of that file then fails the Library workflow on purpose, for the same
reason; publish it by hand: Actions → **Library** → **Run workflow** on `main`, with **replace_untrusted** ticked. It's
off by default and never set by a push.

### If the key leaks

Assume someone else can sign libraries every installed HermitCrab will accept. **A leaked key stays trusted by every
installed copy until it updates HermitCrab**: nothing can take a key out of a binary already on a machine. To use it,
they also have to get their file served from this repository's `library` release (the GitHub account) or break HTTPS,
so keep the account's sign-in and its tokens tight. Then:

1. Take the leaked key out of `LibraryKeys.cs`, add the spare if it isn't there already (or a new key), and release
   HermitCrab straight away. A copy that updates no longer trusts the copy the leaked key signed, and deletes it at
   its next check, so an enormous serial published with that key doesn't hold good libraries off.
2. If a library you didn't sign may have been published, publish a good one with a serial above it, signed with a key
   installed copies already trust (the spare), so machines that took the bad one replace it at their next check. This
   doesn't stop the leaked key: whoever holds it can sign a higher serial still, for as long as installed copies trust
   it, so step 1 is the fix and this only limits the damage meanwhile. Sign it with `--replace-untrusted` and publish
   it with **replace_untrusted** ticked, as in [If the key is lost](#if-the-key-is-lost).
3. Publish a security advisory (SECURITY.md) saying which versions trust the leaked key, asking people to update
   HermitCrab, and, until they can, to turn off **Download library updates** in Settings.

## Owlwatch runners

GitHub's macOS runners can keep a release or preview waiting: a run has failed after 15 minutes with no Mac runner
free, and another sat with its Mac jobs queued. So the macOS jobs of `release.yml` can run on Owlwatch's runners
instead, and fall back to GitHub's whenever Owlwatch can't take them. It is off until switched on (below), and while
it is off the workflow runs exactly as it did before: on GitHub's runners, with nothing asked.

| Job | Owlwatch label | Otherwise |
| --- | --- | --- |
| `test`, for a release or a rehearsal | `owlwatch-6vcpu-macos-latest` | `macos-latest` |
| `build` | `owlwatch-12vcpu-macos-latest` | `macos-latest` |

`build-windows` always runs on GitHub's `windows-latest`, which has always been free for our runs and has the C++
tools it needs: Owlwatch's Windows image doesn't ([What was confirmed](#what-was-confirmed)). `version`, a preview's
`test` (on Linux), `release` and `preview` always run on GitHub's `ubuntu-latest`. The only
jobs with `contents: write` never run on Owlwatch. `ci.yml` stays on GitHub's runners too: it is one short Linux job,
and it is the workflow fork pull requests run.

### How each job gets its runner

- **`runners`** runs only when the repository variable `OWLWATCH_BUILDS` is `true`. It runs on GitHub's
  `ubuntu-latest`, beside `version`, and is the only job with `id-token: write`. Its one step is
  [owlwatch-sh/runner-picker](https://github.com/owlwatch-sh/runner-picker), pinned to the commit of v1.0.4, which
  sends Owlwatch the run's OIDC token (it names this repository and run, and is no secret) and gets an answer per
  label. If Owlwatch is healthy and offers the label, the job gets Owlwatch's label, and otherwise GitHub's. When
  Owlwatch's machines for a label are restarting, the picker waits up to Owlwatch's grace period first (never more
  than 30 minutes). It asks only for the labels the run uses: a preview tests on Linux, and
  [platforms=windows](#windows-only) builds nothing on macOS. A preview with platforms=windows uses no Owlwatch label
  at all, so `runners` is skipped for it, as when Owlwatch is off.
- **A busy Owlwatch keeps the job.** The picker checks health; it doesn't schedule. A job given Owlwatch's label waits
  for an Owlwatch machine, as it would wait for one of GitHub's.
- **If the picker can't answer**, every job still runs on GitHub's runners, and the Mac archives are never skipped.
  The picker itself chooses GitHub's label whenever Owlwatch is down, refuses or doesn't answer in time. Beyond that,
  each job's `runs-on` ends with GitHub's label (`|| 'macos-latest'`). The jobs run whether
  `runners` succeeded, failed or was skipped (`!cancelled()`). `release` and `preview` name the result each needed
  job must have, because a plain `if` would count the skipped `runners` job upstream and skip them too. The picker step
  is `continue-on-error` with a 32-minute limit. So a broken, slow or skipped `runners` job leaves its outputs empty,
  and the jobs fall back.
- **Nothing else changes.** The tests, the smoke tests, the asset check and the checksums are the same steps in the
  same jobs, whichever machine runs them, and `release` and `preview` still wait for all of them.
- **Where it shows.** The picker step's summary has a table of the runner each job got and why. A fallback is also a
  warning on the run. The picker's "Runner fallback used" issue is off (`alert: false`), because it would need
  `issues: write`.

### What the jobs need from a machine

Each job checks first that the machine has what it needs, and fails in one `::error::` line naming what's missing,
rather than deep in a link error:

- **macOS** (`test` on macOS, and `build`): `.github/scripts/check-macos-toolchain.sh`. It checks that the Xcode
  command line tools are there through `xcrun`: `clang` (the PortaPty shim on every macOS build, and the Native AOT
  link), `libtool`, `lipo` and `otool`, and the macOS SDK. `build`'s smoke test runs the arm64 binary, so it needs an
  Apple silicon Mac. It runs the x64 binary only under Rosetta, and without Rosetta checks only its architecture.
- **Windows** (`build-windows`, on GitHub's `windows-latest`): its first step, in Windows PowerShell, checks for an x64 machine (the smoke test runs
  the x64 exe) and PowerShell 7 (`pwsh`, which the other steps run in). It checks that `vswhere` finds Visual Studio
  with the C++ tools for x64 (`Microsoft.VisualStudio.Component.VC.Tools.x86.x64`) and Arm64
  (`…VC.Tools.ARM64`), the way ILCompiler looks for them, and that the Windows SDK's x64 and arm64 libraries are
  there.
- Every job also downloads the .NET SDK `global.json` names (`setup-dotnet`) and the NuGet packages.

### What was confirmed

Owlwatch publishes no list of what its images hold, nor of its labels, so the first run with `OWLWATCH_BUILDS` on (a
preview, [run 52196043344](https://github.com/hermitcrab-sh/hermitcrab/actions/runs/52196043344)) was the test:

- **`owlwatch-12vcpu-macos-latest` works for `build`.** Owlwatch offered it, a machine took the job within seconds, and
  the whole job passed on it: the toolchain check, the publish, the smoke test and the archives.
- **`owlwatch-8vcpu-windows-2025` exists, but can't build.** Owlwatch offered it and a machine took the job, which
  failed the C++ tools check with `Missing: Microsoft.VisualStudio.Component.VC.Tools.ARM64`, and nothing else. That
  component is what links win-arm64. So `build-windows` went back to GitHub's `windows-latest`. It can move back to
  Owlwatch once Owlwatch's Windows image has that component: put its route back in the `runners` job and its
  `runs-on` back to `needs.runners.outputs.build-windows || 'windows-latest'`, and the check names anything else
  missing on the first run.
- **`owlwatch-6vcpu-macos-latest`, for `test`, is still unconfirmed:** a preview tests on Linux, so only a release or
  a rehearsal with `OWLWATCH_BUILDS` on asks for it.

A label Owlwatch doesn't offer is declined, and that job falls back to GitHub's. A machine that lacks a tool fails its
job at the check, and the run fails. Then delete the variable (below) and start a new run, which builds on GitHub's
runners. Re-running only the failed jobs keeps the runners `runners` already picked.

### Switching it on

In this order, by an owner of the `hermitcrab-sh` organization:

1. **Install Owlwatch's runner app** on the organization: <https://github.com/apps/owlwatch-runners/installations/new>,
   choose `hermitcrab-sh`, then **Only select repositories** → `hermitcrab`. It receives `workflow_job` events and
   registers the runners for them.
2. **In Owlwatch's dashboard, add the repository and turn its fallback on.** Until fallback is on, Owlwatch answers
   "Owlwatch" for every label (the picker's README), so a Mac job would wait for an Owlwatch Mac even when there
   isn't one.
3. **Let its runners serve a public repository**, if Owlwatch registers them for the organization:
   <https://github.com/organizations/hermitcrab-sh/settings/actions/runner-groups>, open the group they join, and tick
   **Allow public repositories**. An organization's runner groups don't serve public repositories until that's ticked.
4. **Hold fork pull requests for approval**: <https://github.com/hermitcrab-sh/hermitcrab/settings/actions>, under
   **Approval for running fork pull request workflows from contributors**, choose **Require approval for all external
   contributors** ([Forks](#forks), below).
5. **Switch it on**: <https://github.com/hermitcrab-sh/hermitcrab/settings/variables/actions> → **New repository
   variable**, named `OWLWATCH_BUILDS`, value `true`. Or from a terminal:
   `gh variable set OWLWATCH_BUILDS --body true --repo hermitcrab-sh/hermitcrab`.
6. **Run a preview** ([Publishing one](#publishing-one)) and read the **Pick runners** job's summary.

To switch it off, delete the variable (`gh variable delete OWLWATCH_BUILDS --repo hermitcrab-sh/hermitcrab`), or set it
to anything but `true`.

### Forks

`release.yml` never runs for a fork: a tag push and a manual run both need write access to this repository. `ci.yml`
does run for a fork's pull request, and stays on GitHub's runners. But a pull request runs its own copy of a workflow,
so a fork could write an Owlwatch label into its copy, and no condition in a workflow file can stop that. What keeps
forks off Owlwatch is this repository's approval setting for fork pull requests ([step 4](#switching-it-on)): a
maintainer approves each run and sees the changed workflow first. Owlwatch's own rules for which jobs its runners
take, and the runner group's repository access, decide the rest.

## Signing and notarization

The binaries are not signed with a Developer ID or notarized, so a copy downloaded with a browser is blocked by
Gatekeeper until the user allows it; the one-liner is not affected ([Installing: macOS
Gatekeeper](installing.md#macos-gatekeeper)). (Each binary carries the ad-hoc signature the linker adds, which Apple
silicon needs to run it at all.) Signing would take:

1. An Apple Developer Program membership and a **Developer ID Application** certificate for it.
2. In `build`: import the certificate into a temporary keychain from two secrets (the `.p12`, base64, and its
   password), then `codesign --sign "Developer ID Application: …" --options runtime --timestamp` each binary before
   archiving.
3. Notarize: zip each signed binary and `xcrun notarytool submit --wait` it, with an App Store Connect API key (three
   more secrets: key, key id, issuer). A bare binary can't have its ticket stapled, so Gatekeeper checks it with
   Apple online on first run.
4. `SHA256SUMS` then covers the signed archives.

## Repository settings

The workflow refuses a tag whose commit isn't on `main`, but that check lives in the workflow file, so it only catches
mistakes: anyone who can push could change it on a branch. Two settings close that gap:

- **A tag ruleset** (Settings → Rules → Rulesets → New tag ruleset): target `v*`, restrict creations, updates and
  deletions, and bypass for repository admins only. Then only an admin can make the tag that releases.
- **An environment for the release job**: an environment `release` that only `v*` tags may deploy to, and
  `environment: release` on the workflow's `release` job. Environments are free on public repositories.

While only the maintainer has push access, the `main` check is enough; add both before adding any collaborator.

## Before the first public release

Release v0.1.0 went out before the switch to GitHub Releases, so it has a tag and no GitHub Release; the first public
release is the next version, made by a plain `shiprig release`.

1. Make the repository public: release downloads from a private repository need a GitHub sign-in, so the installer
   and the website's links would fail.
2. Optionally rehearse: Actions → Release → Run workflow on `main`, which builds everything and releases nothing.
3. `shiprig release`.
