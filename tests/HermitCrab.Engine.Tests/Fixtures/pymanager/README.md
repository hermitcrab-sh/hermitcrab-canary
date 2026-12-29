# Python install manager fixtures

**Constructed, not recorded**: there's no Windows box here. Read on 2026-11-10 from pymanager `main` at
e634365f152e76c83a85b5d7f444dc287cfb4e31 (same as release 26.4 for these paths) and python.org's live index.

- `list-only-managed.jsonl`: `pymanager list --only-managed --format=jsonl`. `src/manage/list_command.py` prints
  one `json.dumps(install, default=str)` per install, so keys are separated by `", "` and `": "`. Each record is the
  index entry from https://www.python.org/ftp/python/index-windows.json (the 3.14 one copied from it, shortened), plus
  `source`, and `prefix`, `executable` (rewritten to the install's own path) and `default` from `src/manage/installs.py`.
  `--only-managed` leaves out the registry's and the Store's (`unmanaged`) installs. The tag carries the platform:
  `3.14-64`, or `3.14-arm64` on ARM64.

The real box settled both open questions (see [Recorded](#recorded)): `--format=jsonl` is how the option is spelled,
and the executable prints as `…\python.exe`. The check reads only `tag`.

## Recorded

Recorded on 2026-12-01 on a Windows Server 2025 VM (24H2, x64) with no one signed in: session 0, no
INTERACTIVE SID. The install manager 26.4 came from its MSI (`msiexec /i python-manager-26.4.msi /qn`, as an
administrator); then `pymanager install 3.13` and `pymanager install -y 3.12` ran without a prompt. The home
directory is replaced with `C:\Users\tester`.

- `recorded-list-only-managed.jsonl`: `pymanager list --only-managed --format=jsonl` with 3.13 installed.
- `recorded-list.txt`: `pymanager list` (the same as `py list`) with 3.13, the default, and 3.12.

How the model compared:

- **Every `run-for` entry has a `"tag"` too** (`3.13.17-64`, `3.13-64`, `3-64`), beside the install's own `"tag"`. The
  probe still reads one tag per install (`3.13-64`), as `The_install_managers_real_list_gives_one_tag_per_install` shows.
- `--format=jsonl` is how the option is spelled; `--format=json` gives `{"versions": [ … ]}`.
- `executable` prints as `…\pythoncore-3.13-64\python.exe`, with no `.\`.
- Each record also has `__original-shortcuts`, `hash`, `url` and `source`.
