# The settings and recipes library

`library.json` is the library HermitCrab ships: the settings the Add item screen offers, and the recipes a package item
names with `recipe:`. It's embedded in the engine. A newer, signed copy can replace it at load (`LibraryLoader.Newer`).
That copy can add setting and recipe versions while keeping every existing pin. It can also refresh the Windows
picker and cleanup catalogs.

## Published versions never change

A spec pins an entry to a version: `recipe: tailscale@1`, `tweak: dock-autohide@2`. A bare `tweak: id` means version 1.
Because of that pin, **a version that has been published is never edited and never removed.** The library carries every
version. If an entry needs to change, add the next version. Specs move to it only when someone changes their pin.

`published.lock` lists every published version with a SHA-256 of its JSON. `PublishedLibraryTests` fails if a listed
entry is changed or removed, or if `library.json` has an entry the lock doesn't list. Lines in the lock are only ever
added, at the end. `tools/check-library-published.py origin/main` holds both files to the base branch, so a pull
request that changes an entry and its lock line together still fails. CI runs it on every pull request (`.github/workflows/ci.yml`).

## The file

```json
{
 "format": 1,
 "serial": 2,
 "sources": { "owner/repo": "commit the settings were generated from" },
 "settings": [ { "id": "…", "version": 1, … } ],
 "recipes": [ { "id": "…", "version": 1, … } ],
 "windowsSettings": { "revision": "…", "categories": […], "recommended": […], "notes": […], "guidance": […], "administrator": […] },
 "windowsApps": [ { "category": "…", "title": "…", "names": ["…"] } ]
}
```

- `format` is the file format. A HermitCrab refuses a format it doesn't know, as a whole.
- `serial` goes up by one with every published change to the file. Of two files, the one with the higher serial is newer.
- Each entry stands alone. An entry with a field this HermitCrab doesn't know is skipped, because the field might change
  what the entry means. So is an entry that isn't valid. The rest of the file is still used, and so is a whole section of
  a kind it doesn't know.
- Administrator actions (`MachineSetting`) are compiled into HermitCrab. A settings entry with `machineSlot`, or with an
  administrator action's id, is skipped.

### Windows catalogs

The two optional catalogs travel in the same signed file as settings and recipes. Each is a snapshot at the
library's serial. An older HC can skip the new sections. If a section is missing or invalid, an HC that understands
it can still use its built-in catalog. The signing tool refuses a file with skipped data.

- `windowsSettings` comes from `src/HermitCrab.Engine/Setup/windows-settings.json`. Its revision identifies the
  reviewed Win11Debloat source. Categories are ordered. Guidance identifies a slot and gives its category and
  description. Administrator entries identify exact choices HC implements. Registry targets, values, account scope,
  approval and undo stay in the engine. Adding a privileged operation requires an HC release.
- `recommended` lists choice IDs. Each must resolve to a different slot. Preview uses the available choices and
  shows the notes. Older builds skip unknown administrator and recommendation IDs individually, keeping the
  rest of the picker. The signing tool refuses every skipped ID. Saving pins the individual choices in the profile,
  so a later preset change cannot edit a profile.
- `windowsApps` comes from `src/HermitCrab.Engine/Setup/windows-apps.json`. Review changes from
  `tools/update-windows-apps.py` before rebuilding the library. App names match complete package names.
  The profile records the selected package families. HC skips well-formed families missing from the active
  catalog and keeps them when saving. A name absent from the built-in catalog requires interactive
  review, including a new name grouped with an existing app. An update can add warnings or require review,
  but it cannot remove built-in warnings or make a manual-only app automatic. Office removal remains a separate
  built-in operation.

After editing either source, run `python3 -I tools/update-tweaks.py --local-only` and review the generated diff.
The generator raises `serial` when the content changes. Catalog-only edits leave `published.lock` unchanged
because profiles pin settings and recipes, never catalog rows. Follow [the release guide](../../../docs/releasing.md#library-updates)
to sign and publish the file.

### A setting only a person can change

Windows refuses some values whatever the key's permissions say. A setting for one has an empty `set`, no `undo`, and:

```json
"byHand": {
 "slot": "windows-copilot-key",
 "page": "ms-settings:personalization-textinput-copilot-hardwarekey",
 "instructions": "In Settings › …, choose Right control."
}
```

Choices of one setting share the `slot`. `page` is a bare `ms-settings:` address (lower-case letters, digits and dashes),
the only thing it can open. These are generated by `by_hand()` in `tools/update-tweaks.py`. A HermitCrab from before
`byHand` skips the entry. Don't add a `guidance` row for its slot: such a HermitCrab would refuse the whole Windows catalog
over a slot it doesn't know. The entry's own category and description are used instead.

### A recipe

```json
{
 "id": "tailscale",
 "version": 1,
 "title": "Tailscale",
 "description": "What counts as set up, in a sentence.",
 "packages": [
  {
   "os": "macos",
   "backend": "brew",
   "id": "tailscale-app",
   "check": ["one line", "per line"],
   "launch": ["open -a Tailscale"],
   "instructions": "What to do, for when the check prints nothing."
  }
 ]
}
```

A package needs `os` (`macos`, `windows` or `linux`), `backend` (`brew`, `winget` or `mise`), its `id` in that backend's
file, and `check`. `launch` and `instructions` are optional. The check and launch work as `setup-check` and
`setup-launch` do (docs/how-it-works.md). Commands are written one line per string, so a change shows up as the lines it
touches.

## Adding or changing an entry

- **Settings** come from `tools/update-tweaks.py`. Don't edit them by hand. The script adds the next version of a setting
  whose upstream entry changed, and keeps every version of one upstream removed. It raises `serial` and appends the new
  lines to `published.lock`. A setting upstream removed is still offered on the Add screen, unless it's listed in
  `MachineSetting.RetiredScripts`: the settings kept for the specs that pin them but no longer offered, for which a fix
  says why instead of running the script. The script prints settings it no longer generates as `kept` (saying when that's
  because they write a Policies key), so look at them when you review its output, and add one to that list to stop
  offering it.
- **Recipes** are written by hand. For a new recipe or a new version, add the entry and raise `serial` by one. Then run
  `PublishedLibraryTests`: its failure prints the line to add to the end of `published.lock`.
- Never edit or remove an entry that's in `published.lock`. Add a new version.
