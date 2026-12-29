---
"HermitCrab": patch
---

`hermitcrab fix` now exits 1 when it refused an item it was asked about, for example a toolchain that needs an administrator password or Dropbox's folder, even if it fixed the other items or it was a `--dry-run`. After an apply it names each refused item again in a short line, since chezmoi's output may have pushed the reason out of sight. When every item is refused, it no longer adds "Nothing to fix." after the refusals. Items for another machine, manual steps and items that are already right still don't count.
