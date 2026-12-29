# Homebrew fixtures

Captured on 2026-10-25 on macOS with Homebrew 7.0.10, running
`HOMEBREW_NO_AUTO_UPDATE=1 brew bundle check --verbose --no-upgrade --file=<Brewfile>`.

- `Brewfile`: asciiquarium and the claude-code cask are installed; cowsay and hermitcrab-no-such-cask aren't.
- `check-missing.stderr.txt`: exit code 1. **Everything goes to stderr**, and the captured machine's own
  "circular dependency" warning comes first, so a parser must read only the `→` lines.
- `check-ok.stdout.txt`: a Brewfile listing only asciiquarium. Exit code 0, with the verdict on stdout.
- `check-invalid.stderr.txt`: a Brewfile with a Ruby syntax error (scratch path replaced with `/repo`).
  Exit code 1 with **no** `→` lines, so nothing was checked.

What the capture showed:

- `--no-upgrade` reports only missing packages. Without it, the outdated claude-code cask got the same
  "needs to be installed or updated" line as the missing ones, so outdated and missing can't be told apart.
- An exit code of 1 means "something is missing" only when there are `→` lines. Otherwise brew itself failed.

## Versions

Captured on 2026-11-09 on macOS with Homebrew 7.0.12, running
`HOMEBREW_NO_AUTO_UPDATE=1 brew info --json=v2 --installed` (1.2 seconds for 186 formulae and 11 casks).

- `info-installed.json`: the full output cut down to 5 of the formulae and 3 of the casks, each entry whole:
  asciiquarium (installed with a revision, `1.1_7`), aws-c-auth (an outdated dependency no Brewfile lists),
  depot (a tap formula, `depot/tap/depot`, outdated), gh (up to date), glib (three kegs installed, the newest
  linked, and an old name `glib-utils`), the claude-code cask (outdated), the antigravity-cli cask
  (`auto_updates`: Homebrew's record is behind and it isn't counted outdated) and the rigsmith/tap/clauderig-ui
  cask (a tap cask, outdated).

What the capture showed:

- Each entry's `outdated` agrees with `brew outdated --json=v2` run beside it: 96 formulae and 7 casks, the
  same set (`brew outdated` names tap formulae in full and casks short; `brew info` gives both names).
- A formula's installed version includes its revision (`1.1_7`) and `versions.stable` doesn't (`1.1`, with
  `revision: 7`); `brew outdated` writes the newest as `stable_revision` (aws-c-auth's `1.0.3_1`).
- `brew update` touches `$(brew --repository)/.git/FETCH_HEAD` and rewrites the API files under
  `$(brew --cache)/api/` (here `api/internal/packages.arm64_golden_gate.jws.json`); both had the same time.

## Search

Captured on 2026-11-10 on macOS with Homebrew 7.0.12, read-only, with `HOMEBREW_NO_AUTO_UPDATE=1` and output redirected,
as the package search runs them. No home path appears in any of them.

- `search-formula-ripgrep.txt`: `brew search --formula ripgrep`. Exit 0.
- `search-cask-firefox.txt`: `brew search --cask firefox`. Exit 0.
- `search-none.stderr.txt`: `brew search hermitcrabnosuchthing`'s stderr. Exit 1, nothing on stdout.
- `info-search.json`: `brew info --json=v2 --formula ripgrep ripgrep-all` and `brew info --json=v2 --cask firefox
  firefox@esr`, joined into one `{"formulae": […], "casks": […]}` (each command printed one half with the other empty).
- `api-formula.json`, `api-cask.json`: a slice of https://formulae.brew.sh/api/formula.json and `cask.json`, downloaded
  the same day (32 MB and 19 MB; 5 MB and 3 MB gzipped, 0.9 s and 0.2 s with `curl --compressed`). Five formulae: git,
  ripgrep (alias `rg`), ripgrep-all (alias `rga`), aescrypt-packetizer (disabled) and aamath (deprecated); three casks:
  firefox, firefox@esr and ghostty. Each entry is whole except its bulkiest fields (bottles, dependencies, artifacts,
  `variations` and the like), which a search never reads.

What the capture showed:

- Redirected, `brew search ripgrep` prints the formulae, a blank line, then the casks, with **no headings**; the
  `==> Formulae` headings are for a terminal only. So the search runs `--formula` and `--cask` apart.
- Nothing found is exit 1 with `Error: No formulae or casks found for "…".` on stderr: an answer, not a failure.
- `brew info --json=v2` entries are the same shape as the API's (`name`, `full_name`, `aliases`, `oldnames`, `desc`,
  `homepage`, `versions.stable`, `deprecated`, `disabled`; a cask's `token`, `name[]`, `desc`, `version`, `old_tokens`), so
  one reader serves both.
- Of 7,823 casks, 2,635 have no `desc`; their `name` (`Mozilla Firefox`) describes them instead. All 8,724 formulae have one.
- The API's ETags are weak (`W/"…"`) and it serves `cache-control: max-age=600`.

## Recorded on a clean VM

Recorded on 2026-12-01 on a macOS 26.6.2 VM (arm64) with Homebrew 7.0.7, redirected to a file:

- `recorded-search-ripgrep.txt`, `recorded-search-firefox.txt`: `brew search <name>` with no `--formula` or `--cask`:
  formulae, a blank line, then casks, and no `==>` headings. HermitCrab asks per kind, so it never sees the blank line,
  but the parser skips it either way.
- `recorded-search-none.stderr.txt`: `brew search zzznotapackagezzz`, exit 1, the message on stderr.
- `recorded-api-formula-ripgrep.json`: ripgrep's entry from https://formulae.brew.sh/api/formula.json as served that
  day (8753 formulae, 33 MB; the cask index had 7867, 20 MB). It has fields the modelled `api-formula.json` doesn't
  (`manifest_sha256`, `variations`, `executables`, `compatibility_version`); `ReadFormulaeAsync` reads it unchanged.

## Install analytics

Downloaded on 2026-12-04 from https://formulae.brew.sh/api/analytics/install/30d.json and
https://formulae.brew.sh/api/analytics/cask-install/30d.json (public, no login; 1.7 MB and 1.1 MB, 300 KB and 220 KB
gzipped; weak ETags and `cache-control: max-age=600`, as the index has), then cut down to a few items each, every item
and the header fields kept as served:

- `analytics-formula-30d.json`: 13 of 22,199 items: the most installed (ca-certificates), git, ripgrep, ripgrep-all,
  lazygit, git-lfs, firefoxpwa, the formulae that start with "chrome", two tap formulae (`aeroxy/tap/chrome-devtools`, the least
  installed `krizpoon/tap/copybara`) and `homebrew/cask/codex`, a cask's name that turns up in the formula file.
- `analytics-cask-30d.json`: 10 of 14,761 items: codex (the most installed), google-chrome and its @canary and @beta,
  chrome-remote-desktop-host, firefox, firefox@esr, ghostty, github and the tap cask `caligraltd/tap/google-chrome-linux`.

What the download showed:

- Both files are `{category, total_items, start_date, end_date, total_count, items}`; each item is
  `{number, formula | cask, count, percent}`. The formula file's key is `formula`, the cask file's `cask`.
- `count` is a string with thousands separators (`"65,007"`); the smallest is `"1"`.
- A tap's package is named in full (`user/tap/name`); a core one by its short name. No name has a space, and none
  appears twice.
