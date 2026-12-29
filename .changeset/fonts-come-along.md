---
"HermitCrab": patch
---

Keep fonts in the repo and have them installed on every Mac and Windows PC. Each folder or font file (`.ttf`, `.otf`, `.ttc`) in the repo's `fonts/` is an item: HermitCrab compares its files with the installed ones, on Windows checks they're registered too, and `f` installs what's missing or changed, for this user, with no administrator. The Add screen's new Font kind copies one in from a font file, a folder, or a name ending in `*` such as `~/Library/Fonts/JetBrainsMono*`, and writes the chezmoi scripts that install it. An entry in `hermitcrab.yaml` is only needed for a note, an `os` or `profiles`. Removing a font takes it out of the repo and leaves it installed. A public repo shares its fonts with everyone, so check their licence first.
