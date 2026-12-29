---
"HermitCrab": patch
---

When `e` (**Find its Windows package…**) couldn't look up a package, the search said only "(offline?)", and on a narrow terminal the note was cut off mid-sentence. It now says which index or manifest it couldn't get and what went wrong, for example "WinGet's index didn't download: cdn.winget.microsoft.com didn't answer in time.", in a note that fits two lines at 80 columns. The Log view (`3`) has the full story: the address, each error's type and message, and for WinGet's index that SQLite can't read, SQLite's version and result code. In the review of every package at once (`E`), a row that couldn't be looked up says why on its detail line too, and the Log has each reason once per look rather than once per row. A download that fails on the way, or times out, is now tried once more before the lookup gives up, and a lookup that failed isn't remembered, so pressing `e` again really tries again.
