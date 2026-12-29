---
"HermitCrab": patch
---

In a repo with profiles, the other OS's package for the same app can now go in this profile's file straight away, with no shared Brewfile or WinGet configuration beside it: newly drafted install scripts run only the files the repo has, and do nothing when it has none. Beside an install script drafted before this, a profile's file is still refused until the shared file exists. WinGet results from the Microsoft Store or any source but winget's, which can't be added, now come after those that can and no longer stop a name having one clear match, so "vlc" is ready with VideoLAN.VLC. The single package form's key hints break between keys when they don't fit.