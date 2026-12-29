# Pairing fixtures

Recorded on 26–27 December 2026, so pairing a Homebrew package with its WinGet package (and back) is tested
against the real indexes, with no network.

## Answer keys

Hand-checked. Each row is a package and the answers that are right for it; `-` means nothing should be offered.

- `mac-to-winget.tsv`: 165 Homebrew casks and formulae, picked to include the awkward ones: channels
  (`firefox@esr`, `firefox@nightly`), versions (`temurin@17`), names that mean something else on the other side
  (`warp`, `task`, `helm`), refused packages (`mise`) and packages with no WinGet counterpart.
- `windows-to-homebrew.tsv`: 163 WinGet ids, each the first right answer above plus 24 more from the Windows side.
- `unseen-80.tsv`: 80 random packages the rules were **never tuned against**. Keep it that way: when a change fails
  here, that's a finding about the change, not a row to edit.

## Data

- `source2.msix`: WinGet's index (`https://cdn.winget.microsoft.com/cache/source2.msix`, schema 2), cut down
  from 17,671 packages to the 2,668 that any test package's name, moniker, id, command or tag could find, plus the
  base package of any locale variant among them. The schema, metadata and rows are the real ones; only the `hash`
  of a package whose manifest is in `winget-cdn.zip` is recomputed (below).
- `winget-cdn.zip`: what pairing fetches from the CDN, by URL path under `cache/`: `versionData.mszyml` and the
  merged manifest for each test package's best five index candidates and each Windows test package (537). The
  manifests are rebuilt from the fields winget-pkgs had for each package's newest version (publisher, homepage,
  publisher's site, release notes, first installer URL). winget-pkgs' summary has no installer types, so the
  packages whose live CDN manifest (27 December) has an MSIX or APPX installer get their real installer URLs, each
  typed by its extension: Slack, Notion, 1Password, Bitwarden, Claude, ChatGPT, Teams, PowerShell, Unity Hub. Their
  hashes are recomputed, so the index → versionData → manifest chain verifies as Microsoft's does.
- `brew-formula.json`, `brew-cask.json`: formulae.brew.sh's `formula.json` and `cask.json`, cut down to the test
  packages and every formula or cask a Windows test package's name could find (296), each entry cut to the fields
  HermitCrab reads.
- `recorded/`: real CDN files, byte for byte, for what the cut-down data can't show: Firefox's `versionData.mszyml`
  and its 162.0.2 merged manifest (the chain verifies against the real index's hash `eb3a971e…`), and Microsoft
  Safety Scanner's `versionData.mszyml`, whose eight MSZIP blocks each refer back to the one before.

The script that cut these down from the full downloads isn't in the repository; it's kept with the research notes.
