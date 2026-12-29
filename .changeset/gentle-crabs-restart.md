---
"HermitCrab": patch
---

New: `hermitcrab reset` starts over on this computer, back to where HermitCrab's first run begins. It deletes chezmoi's local repo, chezmoi's config file, state and cache, and HermitCrab's cache and settings, after showing every path. It keeps everything else: installed apps, the dotfiles in your home folder, git's name and email, the GitHub sign-in, what's saved for undoing settings, any key or other file beside chezmoi's config, and anything on GitHub. Before asking, it checks the local repo for work that may exist nowhere else (changes not committed, untracked or ignored files, commits or stashes no remote has, a remote that can't confirm it still has the repo) and names each. Then you type the word `reset` to go ahead, and `--yes` refuses unless `--discard-changes` is given too. If a file can't be deleted, it says what's left and running it again finishes the job.
