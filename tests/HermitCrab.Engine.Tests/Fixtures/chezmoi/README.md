# chezmoi fixtures

Captured on 2026-10-25 on macOS with chezmoi v2.73.3, against a throwaway source repo and a throwaway home
directory (`--source`, `--destination` and `--persistent-state` all pointed into scratch).

The source has `dot_zshrc`, `dot_gitconfig`, `dot_config/ghostty/config` and
`run_onchange_install-packages.sh`. After a first `chezmoi apply`:

- `~/.zshrc` was edited by hand, and `~/.gitconfig` was deleted.
- In the source, `dot_zshrc` gained a line, `dot_newfile` was added, and the install script was changed.

Files:

- `status.txt`: `chezmoi status`. Exit code **0**, even though files have drifted.
- `status-files.txt`: `chezmoi status --exclude=scripts`, the same without the ` R` script line.
- `managed.txt`: `chezmoi managed --include=files,symlinks`. Paths are relative to home.
- `diff-zshrc.txt`: `chezmoi --no-pager diff ~/.zshrc`. `-` is what's on disk; `+` is what apply would write.
- `state-scripts.json`: the `scriptState` bucket of `chezmoi state dump --format=json`, keyed by the SHA-256
  of each script's contents, with its name and when it last ran.
- `status-no-source.stderr.txt`: `chezmoi status` with a source directory that doesn't exist. Exit code 1.
  The scratch path is replaced with `/home/tester`.

From a second throwaway repo with three scripts under `.chezmoiscripts/` (two `run_onchange_`, one
`run_once_`), after `chezmoi apply`:

- `managed-scripts-source.txt`: `chezmoi managed --include=scripts --path-style=source-relative`.
- `managed-scripts-target.txt`: the same without `--path-style`: target names, with the `run_…_` prefixes gone.
- `state-dump-scripts.json`: `entryState` and `scriptState` from `chezmoi state dump --format=json`, with the
  home directory replaced by `/home/tester`. Tested on that repo: deleting a `run_onchange_` script's
  `entryState` key makes it pending again, while deleting its `scriptState` entry does nothing. A `run_once_`
  script re-runs when its `scriptState` entry is deleted.

How to read `chezmoi status`: two letters, then the path.

- First letter: how the file changed since chezmoi last wrote it.
- **Second letter: what `chezmoi apply` would do now.** This is the one that matters for drift:
  - space: nothing, so the file matches;
  - `A`: create it (it's missing);
  - `M`: change it (it has drifted);
  - `D`: delete it;
  - `R`: run a script.

So `DA .gitconfig` is missing, `MM .zshrc` has drifted, and ` A .newfile` is missing (never applied).
`chezmoi verify` exits 1 on drift but doesn't say which file, so it's no use per item.
