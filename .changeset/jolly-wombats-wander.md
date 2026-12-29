---
"HermitCrab": patch
---

`hermitcrab fix` no longer says "Nothing to fix." and exits 0 when an item it was asked about couldn't be checked, for example a WinGet package while nobody is signed in to the desktop. It names each such item with the reason its check failed and exits 1, with `--all` or ids, with `--dry-run`, and when it fixed other items in the same run. Items for another machine and manual steps still don't count, as in `hermitcrab status`.