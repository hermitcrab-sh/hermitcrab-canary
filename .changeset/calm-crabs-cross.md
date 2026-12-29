---
"HermitCrab": patch
---

A repo made on a Mac and cloned to Windows no longer leaves its Homebrew packages as dead ends. `↵` then `e` on one, **Find its Windows package…**, looks up the same app's WinGet package and puts it on the Add form, already picked, with who publishes it and why it matched, for the same machines' file (the Brewfile's in `configuration.dsc.yaml`, `Brewfile.work`'s in `configuration.work.dsc.yaml`). The original stays. When nothing matches, the search opens on the package's plain name and says so, or says it couldn't look when offline. A package with no Windows version can be marked so with `n` or `^n` in that search, which sets its `os` list in `hermitcrab.yaml` to `[macos, linux]` and changes nothing on a Mac; `n` again looks again. It works the other way on a Mac or Linux, for a WinGet package. Lookups send only a package's id.
