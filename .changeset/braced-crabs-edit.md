---
"HermitCrab": patch
---

Fixes from trying the preview on Windows Server over SSH:

- **Edit** now puts the cursor in the form's first field, so typing goes there at once instead of being ignored until Tab. This covers every way the form opens, including **Add to the setup** from Not in setup.
- An entry written on one line in braces (`- { id: Amazon.AWSCLI, kind: package, backend: winget, os: windows }`) can be edited: its note, stage, OS, link and "no version here" are written inside the braces, with any comment kept. A value that needs lines of its own rewrites just that entry as a block. Before, saving failed with the YAML parser's "did not find expected '-' indicator"; a change HermitCrab can't make safely now says why in plain words.
- The detail pane, wide and narrow, shows a fix's progress and outcome, and why the item needs attention, right under its state line, before the long check and apply text.
- **Settings Home Page** in the Windows library is now an administrator setting for your account: `f` asks Windows for approval and `reg.exe` writes your own registry hive, so it works for a normal account. Its question asks "Apply for your account?". The old Settings Home Page, S0 Sleep Network Connectivity and Microsoft Outlook New Version are no longer offered: their scripts write policies a normal account can't change, and Microsoft documents the last two differently. A spec that already has one still loads, but `f`, `F` and `hermitcrab fix` no longer run a script that can only fail; they say what to do instead.
- Under a `/` filter, the Not in setup and Left out here headers count what the filter leaves, such as "Not in setup (1 of 3)", as the other groups do.
