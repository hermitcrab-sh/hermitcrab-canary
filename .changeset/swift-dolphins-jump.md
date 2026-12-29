---
"HermitCrab": patch
---

A new repo drafted on Windows no longer lists parts of Windows itself: the VCLibs, Windows App Runtime and WinUI frameworks, App Installer, Edge and the WebView2 runtime are left out, and the guide says so. You can still add one from the Add screen, and a repo that already lists them keeps checking them. The guide numbers only the steps it shows, so it no longer jumps from step 1 to step 3 when no dotfiles were found. The questions setup asks before HermitCrab opens wrap between words at the terminal's width, not in the middle of a word. When WinGet can't check any package, the status says why, not just the first package's name. With nobody signed in to the PC's desktop, it says WinGet can only check packages then.