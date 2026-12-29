#!/usr/bin/env bash
# End-to-end test of `hermitcrab setup` on a CLEAN macOS or Linux VM: nothing but the OS and curl. It installs for real
# (Homebrew, the Command Line Tools, git, chezmoi, a couple of formulae, mise), so run it only on a throwaway VM, never
# on a machine you use.
#
# What it does:
#   1. Fetches HermitCrab's source as a tarball (a clean Mac has no working git yet) and installs the .NET 10 SDK per
#      user with Microsoft's dotnet-install.sh, into a temp directory, to build it.
#   2. Runs `hermitcrab setup <repo> --profile e2e --yes` against a test repo, which installs HermitCrab's prerequisites,
#      clones the repo, renames nothing (its package script is already before_), adds the shell lines and applies it.
#   3. Asserts: setup exited 0; `hermitcrab status --json` has nothing drifted, missing or failed; the setting that
#      needs jq ran (so packages were installed first: its script sorts before the package script); ~/.zshrc has the
#      Homebrew and mise lines; a new interactive zsh finds jq and mise; the manual step is still manual.
#
# The test repo: HERMITCRAB_E2E_REPO, a URL the VM can clone. Without it, the script makes one from the fixture below:
# it runs setup once with no repo to install the prerequisites (git among them), builds the repo with that git, and
# runs setup again against it. So only with HERMITCRAB_E2E_REPO is the one-command path tested from nothing; push the
# fixture somewhere and set it for that. tests/e2e/clean-vm-setup.sh --print-fixture DIR writes the fixture to DIR.
#
# Homebrew's installer needs sudo, on Linux too. On a VM run unattended, give the user passwordless sudo; run by hand,
# setup asks for the password once (sudo -v) and Homebrew's installer uses it. Run it as an ordinary user: Homebrew's
# installer stops as root, except in a container.
#
# Needs: macOS 14+ or Linux (Debian/Ubuntu/Fedora), bash, curl, tar, and network access.
# Env:   HERMITCRAB_REF       the branch or tag to build (default main)
#        HERMITCRAB_SOURCE    a local checkout to build instead of fetching one
#        HERMITCRAB_E2E_REPO  the test repo to clone (see above)
# Usage: tests/e2e/clean-vm-setup.sh
#        tests/e2e/clean-vm-setup.sh --print-fixture DIR
set -uo pipefail

# The test repo. Its Brewfile has formulae, so setup installs Homebrew on Linux as well as on a Mac, and the packages
# install on both. mise's config is macOS-only (.chezmoiignore), so mise's tools are checked on a Mac.
write_fixture() {
  local dir="$1"
  mkdir -p "$dir/.chezmoiscripts" "$dir/dot_config/mise"
  cat > "$dir/.chezmoi.toml.tmpl" <<'EOF'
{{- $profile := promptChoiceOnce . "profile" "Which profile is this machine" (list "e2e" "other") -}}
[data]
    profile = {{ $profile | quote }}
EOF
  printf 'hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nBrewfile.*\nconfiguration.*.dsc.yaml\nfleet/**\n{{ if ne .chezmoi.os "darwin" }}.config/mise/**\n{{ end }}\n' > "$dir/.chezmoiignore"
  printf 'brew "jq"\nbrew "mise"\n' > "$dir/Brewfile"
  # The package script as HermitCrab drafts it: before_, so it runs before every file and setting.
  cat > "$dir/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl" <<'EOF'
{{ if ne .chezmoi.os "windows" -}}
#!/bin/sh
# Runs again whenever the Brewfile changes: {{ include "Brewfile" | sha256sum }}
command -v brew >/dev/null 2>&1 || PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$PATH"
exec brew bundle --file="{{ .chezmoi.sourceDir }}/Brewfile" --no-upgrade
{{ end -}}
EOF
  # Sorts before install-packages, and needs Homebrew's jq, by its own path, so a jq the image already has doesn't count:
  # it only works if the packages were installed first.
  cat > "$dir/.chezmoiscripts/run_onchange_a-setting.sh.tmpl" <<'EOF'
#!/bin/sh
for jq in /opt/homebrew/bin/jq /usr/local/bin/jq /home/linuxbrew/.linuxbrew/bin/jq; do
  if [ -x "$jq" ]; then exec "$jq" -n '"set"' > "$HOME/.hermitcrab-e2e-setting"; fi
done
echo "Homebrew's jq isn't installed yet." >&2
exit 1
EOF
  cat > "$dir/.chezmoiscripts/run_onchange_after_install-mise-tools.sh.tmpl" <<'EOF'
{{ if and (eq .chezmoi.os "darwin") (stat (joinPath .chezmoi.sourceDir "dot_config/mise/config.toml")) -}}
#!/bin/sh
# Runs again whenever mise's config changes: {{ include "dot_config/mise/config.toml" | sha256sum }}
command -v mise >/dev/null 2>&1 || PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"
exec mise install
{{ end -}}
EOF
  printf '[tools]\nshfmt = "3"\n' > "$dir/dot_config/mise/config.toml"
  printf '# The e2e test repo'"'"'s zshrc.\nexport EDITOR=vi\n' > "$dir/dot_zshrc"
  cat > "$dir/hermitcrab.yaml" <<'EOF'
items:
  - id: a-setting
    kind: setting
    note: Needs jq, so it proves the packages were installed first.
    check: test -f "$HOME/.hermitcrab-e2e-setting"
    apply: .chezmoiscripts/run_onchange_a-setting.sh.tmpl
  - id: sign-in
    kind: manual
    note: A manual step, which setup leaves for a person and doesn't count as left undone.
EOF
}

if [ "${1:-}" = "--print-fixture" ]; then
  [ -n "${2:-}" ] || { echo "usage: $0 --print-fixture DIR" >&2; exit 2; }
  write_fixture "$2"
  echo "Wrote the fixture to $2. git init it, commit, push it, and set HERMITCRAB_E2E_REPO to its URL."
  exit 0
fi

os="$(uname -s)"
case "$os" in
  Darwin | Linux) ;;
  *) echo "SKIP: $os isn't macOS or Linux"; exit 0 ;;
esac
command -v curl > /dev/null || { echo "FAIL: curl is needed"; exit 1; }

# A runner's environment can lack TMPDIR, and the .NET SDK's first run then fails creating a named mutex (lstat("")).
export TMPDIR="${TMPDIR:-/tmp}"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failures=0
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; failures=$((failures + 1)); fi
}

echo "== Building HermitCrab"
if [ -n "${HERMITCRAB_SOURCE:-}" ]; then
  src="$HERMITCRAB_SOURCE"
else
  ref="${HERMITCRAB_REF:-main}"
  curl -fsSL "https://github.com/hermitcrab-sh/hermitcrab/archive/$ref.tar.gz" -o "$work/hermitcrab.tar.gz" \
    || { echo "FAIL: couldn't download HermitCrab at $ref"; exit 1; }
  mkdir -p "$work/src" && tar -xzf "$work/hermitcrab.tar.gz" -C "$work/src" --strip-components=1
  src="$work/src"
fi

# The SDK global.json asks for, per user, from Microsoft's script (https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script).
curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$work/dotnet-install.sh" || { echo "FAIL: couldn't download dotnet-install.sh"; exit 1; }
bash "$work/dotnet-install.sh" --channel 10.0 --install-dir "$work/dotnet" > "$work/dotnet-install.log" 2>&1 \
  || { cat "$work/dotnet-install.log"; echo "FAIL: .NET SDK install"; exit 1; }
export DOTNET_ROOT="$work/dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# Framework-dependent, not the Native AOT binary the release ships: AOT links with clang, which comes with the Command
# Line Tools that setup is about to install, so a clean Mac can't build it yet.
"$work/dotnet/dotnet" publish "$src/src/HermitCrab.Cli" -c Release -p:PublishAot=false -o "$work/bin" > "$work/build.log" 2>&1 \
  || { tail -40 "$work/build.log"; echo "FAIL: build"; exit 1; }
hc="$work/bin/hermitcrab"
[ -x "$hc" ] || hc="$work/dotnet/dotnet $work/bin/hermitcrab.dll"

repo="${HERMITCRAB_E2E_REPO:-}"
if [ -z "$repo" ]; then
  echo "== No HERMITCRAB_E2E_REPO: installing the prerequisites first, to build the test repo with git"
  $hc setup --yes --source "$work/not-a-repo" < /dev/null
  code=$?
  check "setup with no repo installs the prerequisites, then stops at the repo (exit 2)" '[ $code -eq 2 ]'
  export PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$HOME/.local/bin:$PATH"
  command -v git > /dev/null || { echo "FAIL: git still isn't here after the prerequisites"; exit 1; }
  write_fixture "$work/fixture"
  git -C "$work/fixture" init -q -b main && git -C "$work/fixture" add -A \
    && git -C "$work/fixture" -c user.name=e2e -c user.email=e2e@example.invalid commit -q -m fixture \
    || { echo "FAIL: couldn't make the fixture repo"; exit 1; }
  repo="file://$work/fixture"
fi

echo "== hermitcrab setup $repo --profile e2e --yes"
$hc setup "$repo" --profile e2e --yes < /dev/null 2>&1 | tee "$work/setup.log"
code=${PIPESTATUS[0]}
check "setup exits 0: everything but the manual step is set up" '[ $code -eq 0 ]'
check "setup said what it installed or found" 'grep -q "Set up\." "$work/setup.log"'

# A new process's PATH, as a new shell has it after the shell lines.
export PATH="/opt/homebrew/bin:/usr/local/bin:/home/linuxbrew/.linuxbrew/bin:$HOME/.local/bin:$PATH"
check "chezmoi is installed" 'command -v chezmoi > /dev/null'
check "git is installed" 'command -v git > /dev/null'
check "the setting that needs jq ran, so packages installed first" '[ -f "$HOME/.hermitcrab-e2e-setting" ]'

status="$($hc status --json < /dev/null 2> "$work/status.err")"
check "status --json has nothing drifted, missing or failed" \
  '! printf "%s" "$status" | grep -Eq "\"state\": \"(drifted|missing|check-failed)\""'
check "the manual step is still manual" 'printf "%s" "$status" | grep -A2 "\"id\": \"sign-in\"" | grep -q "\"state\": \"manual\""'
# Without this, a status that read no repo at all would pass the nothing-drifted check above.
check "status --json read the repo (it lists the setting)" 'printf "%s" "$status" | grep -q "\"id\": \"a-setting\""'

if [ "$os" = "Linux" ]; then
  check "Homebrew is installed in /home/linuxbrew, for the Brewfile's formulae" '[ -x /home/linuxbrew/.linuxbrew/bin/brew ]'
  check "jq came from Homebrew" '[ -x /home/linuxbrew/.linuxbrew/bin/jq ]'
fi

if [ "$os" = "Darwin" ]; then
  check "Homebrew is installed" '[ -x /opt/homebrew/bin/brew ] || [ -x /usr/local/bin/brew ]'
  check "~/.zshrc has mise's line" 'grep -q "mise activate zsh" "$HOME/.zshrc"'
  if [ -x /opt/homebrew/bin/brew ]; then
    check "~/.zshrc has Homebrew's shellenv line" 'grep -q "brew shellenv" "$HOME/.zshrc"'
  fi
  check "a new zsh finds jq and mise" 'env -i HOME="$HOME" PATH=/usr/bin:/bin:/usr/sbin:/sbin zsh -i -c "command -v jq && command -v mise" > /dev/null 2>&1'
  # `mise which`, not `command -v`: mise activate puts its tools on PATH from the prompt hook, which `zsh -c` never reaches.
  check "mise installed shfmt" 'env -i HOME="$HOME" PATH=/usr/bin:/bin:/usr/sbin:/sbin zsh -i -c "mise which shfmt" > /dev/null 2>&1'
fi

echo
if [ "$failures" -eq 0 ]; then echo "PASS"; else echo "$failures check(s) failed. setup's output:"; sed 's/^/  | /' "$work/setup.log"; exit 1; fi
