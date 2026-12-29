#!/usr/bin/env bash
# End-to-end test of toolchain items on a throwaway macOS VM that already has HermitCrab's prerequisites (run
# clean-vm-setup.sh first). It installs for real: fnm, two Node versions, the .NET SDK's .pkg (needs passwordless sudo),
# rustup, mise's node/python/dotnet, and Homebrew's node to provoke the overlap check. Never run it on a machine you use.
#
# Phases, each a fresh spec repo cloned by `hermitcrab setup`:
#   A  mise toolchains, plus a managed ~/.zshrc and mise config that differ from this machine's: setup --yes refuses and
#      names them (exit 1), then --overwrite-local-changes proceeds.
#   B  Node through fnm (22 default, and 20) and Rust through rustup: each ends ok.
#   P  .NET through Microsoft's .pkg (needs passwordless sudo): ends ok.
#   C  Homebrew's node installed beside fnm's: the Node toolchains turn drifted and name it.
#   D  .NET through the per-user dotnet-install.sh.
# Env:   HC      the hermitcrab command (default ~/hc/hermitcrab)
#        DOTNET  the dotnet that runs write-toolchain-scripts.cs (default dotnet). Give a path rather than putting a
#                build SDK on PATH, where the .NET toolchain's overlap check would find it.
# Usage: tests/e2e/mac-toolchains.sh [A|B|C|D|P ...]
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
hc="${HC:-$HOME/hc/hermitcrab}"
export PATH="/opt/homebrew/bin:$HOME/.local/bin:$HOME/.cargo/bin:$PATH" TMPDIR="${TMPDIR:-/tmp}"
work="$HOME/tc-work"
failures=0
check() { if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; failures=$((failures + 1)); fi; }

# new_repo NAME: an empty spec repo with the Brewfile and package script clean-vm-setup.sh's fixture has, plus fnm.
new_repo() {
  local dir="$work/$1"
  rm -rf "$dir" && mkdir -p "$dir/.chezmoiscripts"
  printf 'brew "jq"\nbrew "mise"\nbrew "fnm"\n' > "$dir/Brewfile"
  printf 'hermitcrab.yaml\nBrewfile\n' > "$dir/.chezmoiignore"
  cat > "$dir/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl" <<'EOF'
{{ if eq .chezmoi.os "darwin" -}}
#!/bin/sh
# Runs again whenever the Brewfile changes: {{ include "Brewfile" | sha256sum }}
command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:$PATH"
exec brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile" --no-upgrade
{{ end -}}
EOF
  "${DOTNET:-dotnet}" run "$here/write-toolchain-scripts.cs" -- "$dir" > /dev/null || { echo "FAIL: writing the toolchain scripts"; exit 1; }
  echo "$dir"
}

commit_repo() { git -C "$1" init -q -b main && git -C "$1" add -A && git -C "$1" -c user.name=e2e -c user.email=e2e@example.invalid commit -q -m fixture; }

# fresh_source: forget the last phase's repo, so setup clones the next one.
fresh_source() { rm -rf "$HOME/.local/share/chezmoi" "$HOME/.config/chezmoi"; }

status_of() { # status_of ID: the state status --json gives the item
  "$hc" status --json < /dev/null 2> /dev/null | python3 -c "import json,sys; d=json.load(sys.stdin); items=d if isinstance(d,list) else d.get('items',d); print(next((i.get('state') for i in items if i.get('id')==sys.argv[1]),'absent'))" "$1"
}

phase_A() {
  echo "== A: mise toolchains, and local changes"
  local dir; dir="$(new_repo A)"
  mkdir -p "$dir/dot_config/mise"
  printf '[tools]\nnode = "22"\npython = "3.12"\ndotnet = "9"\n' > "$dir/dot_config/mise/config.toml"
  printf '# The toolchain repo'"'"'s zshrc.\nexport EDITOR=vi\n' > "$dir/dot_zshrc"
  cat > "$dir/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl" <<'EOF'
{{ if and (eq .chezmoi.os "darwin") (stat (joinPath .chezmoi.sourceDir "dot_config/mise/config.toml")) -}}
#!/bin/sh
# Runs again whenever mise's config changes: {{ include "dot_config/mise/config.toml" | sha256sum }}
command -v mise >/dev/null 2>&1 || PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"
exec mise install
{{ end -}}
EOF
  cat > "$dir/hermitcrab.yaml" <<'EOF'
items:
  - id: node
    kind: toolchain
    runtime: node
    via: mise
    version: "22"
  - id: python
    kind: toolchain
    runtime: python
    via: mise
    version: "3.12"
  - id: dotnet
    kind: toolchain
    runtime: dotnet
    via: mise
    version: "9"
EOF
  commit_repo "$dir"
  printf '# This machine'"'"'s own zshrc, which the repo also manages.\nalias ll="ls -l"\n' > "$HOME/.zshrc"
  fresh_source
  "$hc" setup "file://$dir" --yes < /dev/null > "$work/A-refuse.log" 2>&1; local code=$?
  cat "$work/A-refuse.log"
  check "A: setup --yes refuses local changes (exit 1)" '[ $code -eq 1 ]'
  check "A: setup names ~/.zshrc" 'grep -q "zshrc" "$work/A-refuse.log"'
  check "A: ~/.zshrc was left alone" 'grep -q "alias ll" "$HOME/.zshrc"'
  "$hc" setup "file://$dir" --yes --overwrite-local-changes < /dev/null > "$work/A-overwrite.log" 2>&1; code=$?
  cat "$work/A-overwrite.log"
  check "A: --overwrite-local-changes proceeds (exit 0)" '[ $code -eq 0 ]'
  check "A: ~/.zshrc is the repo's now" 'grep -q "toolchain repo" "$HOME/.zshrc"'
  "$hc" status < /dev/null > "$work/A-status.txt" 2>&1; cat "$work/A-status.txt"
  "$hc" status --json < /dev/null > "$work/A-status.json" 2>&1
  for id in node python dotnet; do local s; s="$(status_of $id)"; check "A: $id via mise is ok (is $s)" '[ "$s" = ok ]'; done
}

phase_B() {
  echo "== B: fnm and rustup"
  # Leave nothing of phase A's mise runtimes, or of the image's Homebrew node, for the overlap check to find.
  printf '[tools]\n' > "$HOME/.config/mise/config.toml"
  rm -rf "$HOME/.local/share/mise/installs/"{node,python,dotnet}
  for f in $(brew list --formula | grep -E '^node(@|$)'); do brew uninstall --ignore-dependencies --force "$f" > /dev/null 2>&1; done
  local dir; dir="$(new_repo B)"
  cat > "$dir/hermitcrab.yaml" <<'EOF'
items:
  - id: node-22
    kind: toolchain
    runtime: node
    via: fnm
    version: "22"
    default: true
  - id: node-20
    kind: toolchain
    runtime: node
    via: fnm
    version: "20"
  - id: rust
    kind: toolchain
    runtime: rust
    via: official
    version: "stable"
EOF
  commit_repo "$dir"
  fresh_source
  "$hc" setup "file://$dir" --yes --overwrite-local-changes < /dev/null > "$work/B-setup.log" 2>&1; local code=$?
  cat "$work/B-setup.log"
  check "B: setup exits 0" '[ $code -eq 0 ]'
  "$hc" status < /dev/null > "$work/B-status.txt" 2>&1; cat "$work/B-status.txt"
  "$hc" status --json < /dev/null > "$work/B-status.json" 2>&1
  for id in node-22 node-20 rust; do local s; s="$(status_of $id)"; check "B: $id is ok (is $s)" '[ "$s" = ok ]'; done
  check "B: fnm's default is 22" 'fnm list 2>/dev/null | grep default | grep -q "v22"'
  fnm list > "$work/B-fnm-list.txt" 2>&1; /usr/local/share/dotnet/dotnet --list-sdks > "$work/B-dotnet-sdks.txt" 2>&1
  rustup toolchain list > "$work/B-rustup.txt" 2>&1
}

phase_P() {
  echo "== P: .NET through Microsoft's .pkg"
  local dir; dir="$(new_repo P)"
  cat > "$dir/hermitcrab.yaml" <<'EOF'
items:
  - id: dotnet
    kind: toolchain
    runtime: dotnet
    via: official
    version: "9"
EOF
  commit_repo "$dir"
  fresh_source
  "$hc" setup "file://$dir" --yes --overwrite-local-changes < /dev/null > "$work/P-setup.log" 2>&1; local code=$?
  cat "$work/P-setup.log"
  check "P: setup exits 0" '[ $code -eq 0 ]'
  "$hc" status --json < /dev/null > "$work/P-status.json" 2>&1
  local s; s="$(status_of dotnet)"; check "P: dotnet is ok (is $s)" '[ "$s" = ok ]'
  /usr/local/share/dotnet/dotnet --list-sdks > "$work/P-dotnet-sdks.txt" 2>&1; pkgutil --pkgs | grep -i dotnet > "$work/P-pkgutil.txt" 2>&1
}

phase_C() {
  echo "== C: Homebrew's node beside fnm's"
  brew install node > "$work/C-brew.log" 2>&1 || tail -20 "$work/C-brew.log"
  "$hc" status < /dev/null > "$work/C-status.txt" 2>&1; cat "$work/C-status.txt"
  "$hc" status --json < /dev/null > "$work/C-status.json" 2>&1
  local s; s="$(status_of node-22)"
  check "C: node-22 is drifted (is $s)" '[ "$s" = drifted ]'
  check "C: status names Homebrew's node" 'grep -qi "homebrew" "$work/C-status.txt" && grep -qi "node" "$work/C-status.txt"'
}

phase_D() {
  echo "== D: .NET through the per-user dotnet-install.sh"
  local dir; dir="$(new_repo D)"
  cat > "$dir/hermitcrab.yaml" <<'EOF'
items:
  - id: dotnet
    kind: toolchain
    runtime: dotnet
    via: official
    installer: user
    version: "8"
EOF
  commit_repo "$dir"
  fresh_source
  "$hc" setup "file://$dir" --yes --overwrite-local-changes < /dev/null > "$work/D-setup.log" 2>&1; local code=$?
  cat "$work/D-setup.log"
  "$hc" status < /dev/null > "$work/D-status.txt" 2>&1; cat "$work/D-status.txt"
  "$hc" status --json < /dev/null > "$work/D-status.json" 2>&1
  check "D: ~/.dotnet has an 8.0 SDK" '"$HOME/.dotnet/dotnet" --list-sdks 2>/dev/null | grep -q "^8\."'
  local s; s="$(status_of dotnet)"
  # A .NET in /usr/local/share/dotnet (the workspace image's, or phase P's) is a second install, so drifted naming it,
  # and setup's exit 1 for it, are the right answer on such a machine; ok and exit 0 where there's none.
  echo "D: dotnet is $s (drifted is expected while /usr/local/share/dotnet has an SDK)"
  if [ -x /usr/local/share/dotnet/dotnet ]; then
    check "D: setup exits 1, leaving only the second .NET drifted (exit $code, $s)" '[ $code -eq 1 ] && [ "$s" = drifted ]'
  else
    check "D: setup exits 0 (exit $code)" '[ $code -eq 0 ]'
  fi
}

for phase in "${@:-A B C D P}"; do
  for p in $phase; do
    declare -F "phase_$p" > /dev/null || { echo "Unknown phase $p: choose from A B C D P" >&2; exit 2; }
  done
done
mkdir -p "$work"
for phase in "${@:-A B C D P}"; do for p in $phase; do "phase_$p"; done; done
echo
if [ "$failures" -eq 0 ]; then echo "PASS"; else echo "$failures check(s) failed"; exit 1; fi
