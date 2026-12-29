---
"HermitCrab": patch
---

A package item can name a recipe from HermitCrab's library instead of pasting its setup check and launch command: `recipe: tailscale@1` signs Tailscale in on macOS and Windows. A recipe is pinned to a version that never changes, so what runs only changes when you change that line. A setup-check or setup-launch written on the item still wins. Settings from the library now record their version too (`tweak: id@2`); a setting added earlier keeps its Undo.
