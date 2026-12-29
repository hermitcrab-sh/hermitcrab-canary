---
"HermitCrab": patch
---

"Start a new repo from this machine" now works inside tmux on a Mac where the clipboard doesn't, for example tmux in an SSH session. Homebrew refuses to run `brew services` there, and listing what's installed asks it which services are started, so the repo was never made. HermitCrab now asks Homebrew what's installed, and checks your Brewfile, as if from outside tmux, so a Brewfile with a started service checks there too; anything that installs, starts or stops something still runs in tmux as before. When Homebrew fails because another `brew` it ran failed, HermitCrab now shows that `brew`'s reason instead of a line ending "Here's the output:".

On the status screen, What's next now puts each step's detail on its own line under the step when the Items pane is too narrow to show it beside, as at 120 columns, where it was cut to a few letters ("6 fi…").
