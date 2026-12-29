# Handoff: HermitCrab TUI (status screen + settings)

## Overview
HermitCrab is a terminal UI that shows whether a machine matches its spec (`hermitcrab.yaml`, Brewfile, WinGet YAML, chezmoi source) and fixes drift by calling `chezmoi apply`. This package covers the main **Status** screen and the **Settings** screen. The product spec is included as `HermitCrab - Spec.md`.

**Chosen direction: 2a** (screenshots 01 and 02). It uses three panes, a tab per machine, a `:` command line with autocomplete, and a `^p` command palette. A board view (from 1c) is available as an alternate view on `v`. The 1a, 1b, 1c and S1 frames are kept as references for the palette overlay, the over-SSH "can't check" state, the board view and the Settings screen.

## About the design files
This document was written alongside a **design reference**, not code to ship: a static mock drawn in a browser to look like a terminal. The visual mock-up and its screenshots aren't in this repository; they're kept in the project's private history. The screenshot numbers below refer to its frames. Rebuild it in the real stack: **C# / .NET, with Consolonia or Terminal.Gui** for the TUI (see the spec's Architecture section). Every pixel measurement below maps to terminal **cells**:

- 1 cell ≈ 7.8 × 20 px in the mock (JetBrains Mono 13px, line-height 20px).
- The wide frame is **156×42** cells; the narrow frame is **80×24**.
- Rounded pane corners and 1px borders in the mock = single-line box drawing (`╭─╮ │ ╰─╯`, or `┌┐└┘` if rounded corners aren't available).
- Pane titles are inset into the top border: `╭─ [3] Items · 147 ───── list board v ─╮`.

## Fidelity
**High-fidelity for layout, colour, copy and glyphs.** Use the exact hex colours below as 24-bit truecolor. Provide a 256-colour fallback (nearest match) for terminals without truecolor. All item data in the mocks is sample data.

## Screens

### 1. Status — wide (≥120 cols) · screenshot 01
Rows, top to bottom:
1. **Machine tab bar** (1 row). Each tab reads `hostname transport badges`, for example `demo-mac local ~3 ✗3`, `win-desk ssh ✗2`, `mini-server ssh ✓`, followed by `+ host`. The active tab has an accent-900 background, accent-100 text and an accent underline. Inactive tabs use neutral-500 text with the transport word in neutral-600. Badges show only the non-zero counts for drifted and missing, or a green `✓` when everything is clean. Right-aligned in the same row are the view tabs `1 Status  2 Spec  3 Log  4 Settings`: the active one is accent-200, the rest neutral-500.
2. **Body**: three columns, 1 cell of top padding, 1-cell gaps.
   - **Left, 30 cols:** two stacked panes.
     - `[1] States`: five rows, label left and count right-aligned: `~ drifted 3`, `✗ missing 3`, `⊘ can't check 1`, `☐ manual 2`, `✓ ok 138`. Each row is in its state colour.
     - `[2] Repo`: a tree rooted at `~/.local/share/chezmoi` (root in neutral-500), with entries in neutral-400. Files with a problem get the state glyph right-aligned at a fixed column. The file behind the selected item is highlighted (accent-900 background, accent-200 text).
   - **Centre, flexible:** the `[3] Items · <total>` pane. This is the **focused pane**, shown by an accent border and an accent-300 title. The top-right of the border shows the view toggle `list board v`, with the active view in accent-200.
     - Items are grouped by state in this fixed order: **Drifted, Missing, Can't check here, Manual, Ok**.
     - Group header: `▾ Drifted (3)` in the state colour; `▸` when collapsed. Ok is collapsed by default.
     - Item row: 4 columns. Glyph (3 cols) in the state colour, id in neutral-200, kind (9 cols) in neutral-500, backend (9 cols) in neutral-500.
     - Selected row: full-width accent-900 background, accent-100 id, and accent-300 kind and backend.
     - Can't-check rows: the whole row is neutral-500.
   - **Right, 48 cols:** two stacked panes.
     - `[4] <item id>`: a two-column key/value block (`state`, `kind`, `os`, `source`) with keys in neutral-600 and values in neutral-400; the `state` value is in its state colour. After a blank row comes the item's note: a neutral-600 `# ` followed by the note text in neutral-200, wrapped.
     - `[5] chezmoi diff`: a unified diff. The `---`/`+++` header lines are neutral-600, `@@` hunks are sky, context lines are neutral-500, `-` lines are rose on a rose-900 background, and `+` lines are green on a green-900 background.
3. **Command line** (1 row, 1-row top rule in neutral-900): an accent `:` followed by the input. Ghost-text completion is shown in neutral-700, and the block cursor is accent-300.
4. **Status bar** (1 row, surface background):
   - Left: a mode badge. `LOCAL` is green on green-900; `SSH` is sky on sky-900.
   - Then `hostname · OS version` in neutral-400, then `branch@sha · checked 12s ago` in neutral-600.
   - Right: key hints. The key is in accent-200, the label in neutral-400: `f fix  F fix all  ␣ tick  v board  ↹ host  : cmd  ^p palette`.

**Autocomplete popup.** It's anchored above the command line, starting at the input's column. Width is about 60 cols; it has a surface background, a neutral-700 border and the md shadow (drop the shadow in a terminal).
- Each row holds a candidate on the left and its meta on the right, e.g. `package · brew · ✗`, with the glyph in its state colour.
- Characters that match the query are accent-300.
- The selected row has an accent-900 background.
- A footer row reads `⇥ complete · ↑↓ choose · ^p for all commands` in neutral-600.
- Candidates are item ids first (ranked by state: missing and drifted first), then flags (`--group=`, `--host`).

### 2. Status — narrow (<120 cols, e.g. 80×24) · screenshot 02
- The tree and the States pane are hidden. The per-tab badges carry the counts instead, and the tab labels shorten (`mini`).
- The view tabs collapse to the current view's name only.
- The list takes the full width with 3 columns: glyph, id, backend.
- The detail pane is a bottom split about 9 rows tall, with a top border in the accent colour when focused. It shows:
  - a title line: id, state and `kind · backend`;
  - the note;
  - the check command (neutral-600);
  - the check output, coloured by state;
  - the fix path (`fix: chezmoi apply → run_onchange_winget.ps1`).
- The status bar shortens to `f fix · ⏎ diff · : cmd · ? keys`.

### 3. Command palette (`^p`) · screenshot 03 (1a)
- A centred overlay about 66 cols wide and 2 rows below the tab bar. It has a surface background and an **accent** border.
- Input row: an accent `›`, the query and a block cursor, with a right-aligned `6 of 41` in neutral-600. A rule sits below the input row.
- Rows show a label and a right-aligned key. Matches are underlined in accent-300 and the selected row has an accent-900 background. Sample rows:
  - `Fix selected · .zshrc  f`
  - `Fix all drifted · 3 items  F`
  - `Fix all · 6 items, confirms first  ⇧A`
  - `Fix dry-run · chezmoi apply --dry-run  d`
  - `Fix missing packages · brew bundle`
  - `Fix selected over SSH… · phase 2`
- Footer: `Fixes run via chezmoi apply · ↵ run · ⇥ dry-run`.

### 4. Can't-check over SSH · screenshot 04 (1b)
This is the reference for the spec's "honest status" principle and the macOS caveat.
- Items flagged `session: local` show `⊘` in the "Can't check here (n) — needs local session" group.
- Their detail pane says why: *"Can't check over SSH. defaults for the Dock needs a logged-in desktop session, so this reports "can't check" instead of a false failure."*
- It also shows the last local result from `fleet/<host>.yaml`: `Last local result: ✓ ok · Sep 30 09:14`.
- The right half of the detail pane shows the item's `check`, `apply` and `expected` values.
- 1b also shows the table form (columns ST, ID, KIND, BACKEND, OS, NOTE) and the filter chip `/ filter: -state:ok`.

### 5. Board view (`v`) · screenshot 05 (1c)
- Four equal columns: Drifted, Missing, Can't check, Manual. Ok items are only counted.
- Column titles are in the state colour, and the focused column has an accent border.
- Each card has 2 rows: glyph + id, then `kind · backend` in neutral-500. The selected card has an accent-600 border and an accent-900 background. Can't-check cards have a dashed border and dimmed text.
- Each column ends with its bulk action: `F fix column`, `F install via brew bundle`, `␣ tick · commits to fleet/`.
- The header shows `🐚 host`, `147 items · 138 ok · 94%` and a 1-row progress bar split ok/drifted/missing (green, amber, rose on a neutral-900 track). In a terminal, draw it with `█`/`▏` partial blocks.
- A bottom drawer shows the note, `check`/`apply`/`os`, and expected vs got (expected in green, got in rose).
- Keys: `h/l column · j/k card`.

### 6. Settings · screenshot 06 (S1)
- Uses the same layout: a left `Sections` list (General, **Backends**, Transport, Keys, Appearance), a centre form pane (focused) and a right help pane for the highlighted row.
- **Backends** table, with columns enabled / NAME / VERSION / PATH:

  | Enabled | Name | Version | Path |
  | --- | --- | --- | --- |
  | `[x]` | chezmoi | 2.52.1 | /opt/homebrew/bin/chezmoi |
  | `[x]` | brew | 4.4.2 | /opt/homebrew/bin/brew |
  | `[x]` | winget | — | not on this OS · checked on win-desk |
  | `[ ]` | apt / dnf | — | later |

- Then:
  - Radios: `Group status by (•) state ( ) kind ( ) backend ( ) stage`.
  - Checkboxes: Run all checks on launch; Confirm before Fix all; Commit manual ticks to fleet/<host>.yaml; Show ok items expanded.
  - A text field for the spec repo path.
- `[x]` is green, `[ ]` is neutral-500, and the selected radio is accent-200.
- The tab-row hint reads `writes ~/.config/hermitcrab/config.yaml`.
- Status bar: a `SETTINGS` badge (accent-800 background, accent-100 text) and `saved`, with `j/k move · ␣ toggle · ↵ edit · esc back`.

## Interactions & behaviour
- **Focus:** `Tab`/`Shift-Tab` or `1–5` cycle panes. Only the focused pane gets the accent border and title.
- **Navigation:** `j/k` or arrows move the selection; `h/l` collapse and expand groups (in board view they move between columns). `Enter` opens or expands the diff.
- **Fix:**
  - `f` fixes the selected item.
  - `F` fixes everything in the current group or column.
  - `⇧A` fixes all, after a confirm dialog when that setting is on.
  - `d` does a dry run.
  - Every fix calls `chezmoi apply` (with the target path for a single item). HermitCrab never installs packages or writes dotfiles itself.
  - While a fix runs, the row's glyph becomes a spinner (`⠋⠙⠹…`) and its output streams into the `3 Log` view.
- **Manual items:** `Space` toggles `☐` and `☑`; the tick is committed to `fleet/<hostname>.yaml`. A ticked manual item moves to Ok.
- **Recheck:** `r` rechecks the selected item; `R` rechecks all. The status bar shows `checked Ns ago`.
- **Hosts:** `↹` / `⇧↹` switch machine tabs, and `+ host` prompts for `user@host`. The SSH (agentless) transport is phase 2: show the tab, but disable checks with an explanatory row until it exists.
- **Views:** `v` toggles list and board; the selection is kept.
- **Command line:** `:` opens it. `Tab` accepts the ghost or highlighted completion; `Esc` closes it.
- **Palette:** `^p` opens it and filters commands fuzzily; `Tab` previews a dry run.
- **Filter:** `/` filters by text or `state:`/`kind:`/`backend:`/`stage:` tokens (`stage:10`, `stage:none`); prefix a token with `-` to negate it.
- **Responsive:** below 120 cols use the narrow layout. Below 60 cols, hide the detail pane and open it full-screen on `Enter`.
- **Errors:** if a backend binary is missing, its items show `⊘` with the note "chezmoi not found at <path> — see Settings › Backends".

## State
- `hosts[]`: { name, transport `local|ssh`, os, lastChecked, counts by state }
- `activeHost`, `activeView` (`status|spec|log|settings`), `statusMode` (`list|board`), `focusedPane`, `selectedItemId`, `collapsedGroups`, `filter`
- `items[]` for each host: { id, kind `package|dotfile|setting|manual|wish`, backend, os[], note, state `ok|drifted|missing|cant_check|manual`, reason (for cant_check), diff/checkOutput, source path }
- `commandLine` { open, text, completions[], selected }, `palette` { open, query, results[], selected }
- `settings`: backends (enabled, path, version), groupBy, checkOnLaunch, confirmFixAll, commitTicks, showOkExpanded, specRepoPath

## Design tokens (truecolor hex)
These come from the Nocturne design system. The state colours were added for this design.

**Ground and text**
- bg `#161826`
- surface `#232532` (status bar, popups, title bar)
- text `#e9e9ed`

**Neutral ramp**
- 100 `#f3f5fe`
- 200 `#e4e7f5`
- 300 `#cfd3e5`
- 400 `#b2b6ca`
- 500 `#9397ab`
- 600 `#75798c`
- 700 `#595d6c`
- 800 `#3f424d` (unfocused pane borders)
- 900 `#292b31`

**Accent (focus/selection only)**
- base `#9184d9`
- 100 `#f5f4ff`
- 200 `#e7e5fe`
- 300 `#d2cefd`
- 400 `#b5abfc`
- 500 `#968ae0`
- 600 `#796cbf`
- 700 `#5d5294`
- 800 `#423a6a`
- 900 `#2b2741` (selected row background)

**State colours (foreground / tinted background)**
- ok: `✓` green `#72cf8e` on `#16321f`
- drifted: `~` amber `#f2b95a` on `#3c2a0d`
- missing: `✗` rose `#f47a81` on `#451e20`
- manual / wish: `☐` sky `#6ac5e8` on `#0a3341`; sky is also used for the SSH badge and `@@` hunks
- can't check: `⊘` neutral-500 `#9397ab`, with no tinted background

**Rules**
- The accent marks focus and selection only; never use it to mean a state.
- State is always shown by **glyph plus colour**, so it still reads in 16-colour or monochrome terminals.

**Type:** JetBrains Mono (in the terminal, use whatever font the user has set). Weights are regular only; reserve bold for nothing, or for the active tab at most. Window chrome outside the terminal uses Inter, which isn't relevant to the TUI.

## Assets
- No images.
- Glyphs: `~ ✗ ✓ ⊘ ☐ ☑ ▾ ▸ › ␣ ↹ ⇥ ⇧ ↵ ⏎`, box-drawing characters and `🐚`. Use the brand glyph 🐚 only in the board header and about screens; it's double-width in most terminals.

## Files
- `HermitCrab - Spec.md`: the product spec this design implements.
- The real app's wide Status screen, as built, is in `docs/screenshots/xaml-wide-status/`.
