#!/usr/bin/env bash
# Builds a throwaway spec repo with something in every state, for running the TUI against by hand or from
# tests/e2e/tui-smoke.sh. Everything lives under the directory it prints (a fake HOME): your real home and
# dotfiles are never read or written, and the install scripts only echo.
#
# Needs chezmoi and brew. Usage: home="$(tests/e2e/tui-fixture.sh)"; then run `hermitcrab` with HOME="$home"
# and HERMITCRAB_PREFS_DIR="$home/prefs" (settings live outside HOME on macOS, so set it too).
set -euo pipefail

home="$(mktemp -d)/home"
src="$home/.local/share/chezmoi"
mkdir -p "$src/.chezmoiscripts" "$src/dot_config/ghostty"

installed="$(brew list --formula -1 | head -1)"

printf 'eval "$(starship init zsh)"\nalias ll="eza -la --git"\nalias hc="hermitcrab"\nexport EDITOR=nvim\n' > "$src/dot_zshrc"
printf '[user]\n  name = Fixture\n' > "$src/dot_gitconfig"
printf 'font-family = JetBrains Mono\ntheme = nocturne\n' > "$src/dot_config/ghostty/config"
printf 'brew "%s"\nbrew "hermitcrab-e2e-no-such-formula"\ncask "hermitcrab-e2e-no-such-cask"\n' "$installed" > "$src/Brewfile"
cat > "$src/configuration.dsc.yaml" <<'YAML'
properties:
  configurationVersion: 0.2.0
  resources:
    - resource: Microsoft.WinGet.DSC/WinGetPackage
      id: powertoys
      directives:
        description: Install PowerToys
      settings:
        id: Microsoft.PowerToys
        source: winget
YAML
printf 'hermitcrab.yaml\nBrewfile\nconfiguration.dsc.yaml\nfleet/**\n' > "$src/.chezmoiignore"
printf '#!/bin/sh\necho "(fixture) would run: brew bundle --file=Brewfile"\n' > "$src/.chezmoiscripts/run_onchange_install-packages.sh"
printf '#!/bin/sh\ntouch "$HOME/caps-done"\n' > "$src/.chezmoiscripts/run_onchange_caps-to-escape.sh"
cat > "$src/hermitcrab.yaml" <<YAML
items:
  - id: .zshrc
    kind: dotfile
    path: ~/.zshrc
    note: Starship prompt and zoxide. hc is the short alias for hermitcrab.
  - id: caps-to-escape
    kind: setting
    check: test -f "\$HOME/caps-done"
    apply: .chezmoiscripts/run_onchange_caps-to-escape.sh
    expected: the marker file exists
    note: Caps Lock sends Escape, for vim.
  - id: $installed
    kind: package
    backend: brew
    note: Installed on every Mac.
  - id: Microsoft.PowerToys
    kind: package
    backend: winget
    note: FancyZones for window snapping; Alt+Space launcher.
  - id: 1password-signin
    kind: manual
    note: Sign in to 1Password and turn on the SSH agent.
  - id: screenshots-folder
    kind: wish
    note: Point screenshots at ~/Pictures/Screenshots some day.
YAML

HOME="$home" chezmoi --no-tty apply > /dev/null

# Drift: edit one dotfile, delete another, and leave the setting's marker missing.
printf 'eval "$(starship init zsh)"\nalias ll="ls -la"\nexport EDITOR=nvim\n' > "$home/.zshrc"
rm -f "$home/.config/ghostty/config" "$home/caps-done"

echo "$home"
