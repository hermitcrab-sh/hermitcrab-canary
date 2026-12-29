# mise fixtures

**Constructed, not recorded.** mise isn't installed on the machine this backend was written on, and HermitCrab
doesn't install tools to test itself, so these files follow mise's documentation and source (read on 2026-11-10)
rather than a capture. Real captures now sit beside them as `recorded-*` files (see [Recorded](#recorded)); the
constructed ones stay, since they cover forms a single machine doesn't show (an `os` table, a version not installed).

- `config.toml`: a global config as `chezmoi cat ~/.config/mise/config.toml` renders it, with every `[tools]`
  form mise documents: a string, an array of versions, an inline table with `os`, a backend-prefixed key, and a
  `[tools."<name>"]` table. `[env]` and `[settings]` aren't tools.
- `ls-global.json`: `mise ls --global --json` for a machine whose own config differs from the repo's: node,
  ripgrep and npm:prettier are installed at what's asked for; python has 3.14 installed and 3.13 not; go is asked
  for at 1.24 here, not the repo's 1.25; usage isn't in this machine's config at all; cargo:eza isn't installed.
- `outdated.json`: `mise outdated --json` with node behind within its `22` request.
- `registry.json`: `mise registry --json` for five tools, in the shape of `RegistryToolOutput` in mise's
  `src/cli/registry.rs`: `short`, `backends`, then `bins`, `description`, `url` and `aliases` only when a tool has them.
  The descriptions are those of the registry's `registry/*.toml`; `usage` has none.
- `registry.txt`: the plain `mise registry` table for the same tools: a `Tool  Backends` header (`MiseTable` prints one),
  then each tool's backends joined with spaces. The padding is a guess: `src/ui/table.rs` wasn't read.
- `ls-installed.json`: `mise ls --installed --json`, for a toolchain check looking for mise's copies of a runtime it
  doesn't own: two Node versions (one no config asks for) and Rust, in rustup's own homes as mise's Rust uses them.

Where each shape comes from:

- `mise ls --json`: there's no sample in the docs. The help text says it's "an object keyed by tool name"; the
  record fields are those of `JSONToolVersion` in `src/cli/ls.rs`: `version`, `requested_version` and `source`
  only when a config asks for the version, `install_path`, `installed`, `active` (and `symlinked_to`, `broken`,
  `scheduled_for_pruning` when they apply). A requested version that isn't installed has `installed: false`; there's
  no "missing" field. The `source` object's shape is taken from the `mise outdated` docs sample.
- `--global` keeps only what the global config asks for (`config::is_global_config` in `ls.rs`).
- `mise outdated --json`: the docs' own sample, keyed by tool. Tools that are up to date aren't listed. Without
  `--bump`, `latest` is the newest version within the request (`22` → 22.x).
- `mise search` exists too, fuzzy by default, but has no JSON output: its table is `Tool  Description`, the description
  ending in the tool's homepage. `mise registry --json` gives the same with the backends, so that's what's read.
- Not confirmed: whether mise keys a registry tool by its short name (`node`) or its backend's full one
  (`core:node`, `aqua:…`); HermitCrab matches either.

## Recorded

Recorded on 2026-12-01 on a clean macOS 26.6.2 VM (arm64) with mise 2026.9.16 (from Homebrew), the home
directory replaced with `/Users/tester`. The modelled files above stay as they are; these sit beside them.

- `recorded-ls-global.json`: `mise ls --global --json` with `[tools] node = "22"`, `python = "3.12"`, `dotnet = "9"`,
  `shfmt = "3"`, all installed by `mise install`. `--installed` printed the same.
- `recorded-ls-global-behind.json`: the same with `node = "20"` and only node 20.10.0 installed.
- `recorded-outdated.json`: `mise outdated --json` for that: node 20.10.0, latest 20.20.2, `bump: null`.
- `recorded-outdated-bump.json`: `mise outdated --json --bump` for the first config: `bump` is the next major and
  `latest` the newest overall.
- `recorded-outdated-none.json`: `mise outdated --json` when every tool is at its newest within its request: `{}`.
- `recorded-registry.json`, `recorded-registry.txt`: `mise registry --json` and `mise registry`, cut down to seven
  tools (the full output is 280 KB and 80 KB).

How the model compared:

- **The table has no header.** Redirected, `mise registry` prints no `Tool  Backends` line; each name is padded to 30
  columns, then the backends joined with spaces. `ParseTable` drops the header only when it's there, so nothing is lost.
- The JSON is an array of entries, each naming its tool in `short` (`"short": "node"`), rather than an object keyed
  by the backend's name (`core:node`), and none of these seven has a `url`. Otherwise `short`, `backends`, `bins`, `description`, `aliases` are as modelled.
- `ls --json` and `outdated --json` have exactly the modelled fields. mise's .NET adds `symlinked_to`.
