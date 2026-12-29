---
"HermitCrab": patch
---

1Password setup is easier to find. Settings has a 1Password row after the backends that shows whether the desktop app and the op CLI are installed, with op's version, and says access wasn't checked: opening Settings never asks 1Password anything. ↵ on the row starts the guided setup (i too while something is missing). When a chezmoi template needs 1Password and chezmoi can't use it, the dotfiles it stopped now say so in plain words instead of chezmoi's error, which could name the vault, and their ↵ menu offers Set up 1Password. Over SSH or on Linux the row says why it can't set up there.