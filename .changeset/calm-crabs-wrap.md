---
"HermitCrab": patch
---

The scripts HermitCrab writes into your spec repo now have Unix line endings on every OS. On Windows they were written with Windows line endings, so a package script drafted there, or added with a package's Mac pair, failed on a Mac or Linux with `no such file or directory` when the repo got there without git converting it. A script that's already in your repo isn't changed: if one has Windows line endings, re-save it with LF ones.
