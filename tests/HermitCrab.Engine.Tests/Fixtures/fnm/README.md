# fnm fixtures

- `list.txt`: **recorded** on a Mac (macOS 26, arm64) with fnm 1.39.0, `fnm list` run in a plain process, without
  `fnm env` applied. It prints the same as in a shell that has it: only which line is current changes, and that's
  colour on a terminal, never text. `fnm default` with no argument printed `v24.16.0`; `fnm current` without the
  env failed with ``error: `fnm env` was not applied in this context.``, which is why the check reads `fnm list`.
- `list-default-elsewhere.txt`: **constructed** from fnm's source (`src/commands/ls_local.rs` prints
  `* {version}{aliases}`, the aliases joined by `", "`; `system` is always listed), for a machine whose `default`
  alias points at another version than the one the spec asks for.

Read on 2026-11-10: https://raw.githubusercontent.com/Schniz/fnm/master/src/commands/ls_local.rs,
https://raw.githubusercontent.com/Schniz/fnm/master/src/commands/default.rs and
https://raw.githubusercontent.com/Schniz/fnm/master/e2e/basic.test.ts (whose empty install prints `* system`).

## Recorded

Recorded on 2026-12-01 on clean VMs after `hermitcrab setup` installed Node through fnm:

- `recorded-list-two-versions.txt`: `fnm list` on macOS 26.6.2 with 22 (`default: true`) and 20 installed.
- `recorded-list-windows.txt`: `fnm list` on Windows Server 2025 with 22 installed (fnm 1.39.0 from WinGet).
