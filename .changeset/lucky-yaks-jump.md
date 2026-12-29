---
"HermitCrab": patch
---

Adding a Homebrew or WinGet package can now give it a setup stage, which decides when `hermitcrab setup` installs it. Type a number, or press `/` in the Setup stage box to pick from a list of suggested stages that also shows what your repo has in each. Giving a setting a stage makes it a checkpoint: setup waits there until its check passes, and can offer to open something, such as System Settings. The cloud examples now use the suggested stages, with every cloud service in one.