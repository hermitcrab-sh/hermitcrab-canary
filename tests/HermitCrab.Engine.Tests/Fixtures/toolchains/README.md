# Toolchain fixtures

What a toolchain check reads to find other installs of a runtime. **Recorded** on one Mac (macOS 26, arm64) on
2026-11-10 with read-only commands, its home directory replaced with `/Users/tester`. That Mac happens to have the
overlaps the check is for: Homebrew's `dotnet` beside Microsoft's `.pkg` in `/usr/local/share/dotnet`, and fnm's Node
beside Homebrew's `node`.

- `path-node.txt`, `path-dotnet.txt`, `path-python3.txt`, `path-rustc.txt`: the unix PATH lookup the backend runs,
  `which -a <command>` with each copy's `realpath`, `path TAB resolved` per line. Every shell started with
  `fnm env` adds its own `fnm_multishells` directory, so fnm's one Node shows up thirteen times; Homebrew's links
  resolve into its Cellar; `/usr/bin/python3` is Apple's stub, not an install.
- `brew-list-formula-versions.txt`: `brew list --formula --versions`, filtered with grep to these runtimes' lines
  (the rest of that machine's formulae are its own business). One line per formula: name, then installed versions.
- `dotnet-list-sdks-pkg.txt`: `/usr/local/share/dotnet/dotnet --list-sdks` for Microsoft's `.pkg` install.
- `rustup-toolchain-list.txt`: `~/.cargo/bin/rustup toolchain list` with rustup 1.29.0.
- `pkgutil-no-receipt.txt`: what `pkgutil --pkg-info org.nodejs.node.pkg` prints to stderr, exit 1, when nodejs.org's
  `.pkg` was never installed.

Not recorded (the runtimes aren't installed through these here, and HermitCrab doesn't install them to test itself):

- `../mise/ls-installed.json`: **constructed** from mise's source (`JSONToolVersion` in `src/cli/ls.rs`, read
  2026-11-10), as `mise ls --installed --json` keys every tool mise has installed, config or not.
- `where.exe` on Windows prints one path per line; its not-found message and exit code aren't documented, and a
  lookup that fails is read as "nothing on PATH". Confirm on a Windows box.
