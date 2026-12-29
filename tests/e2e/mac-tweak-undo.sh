#!/bin/sh
# A real round of a settings-library tweak and its undo, on a clean macOS VM (never a workstation: it changes the
# Finder's and the Dock's settings). Sets two tweaks through HermitCrab's engine and chezmoi, then undoes them:
#   desktop-createdesktop, whose key isn't set on a fresh Mac, so undo must take it out again;
#   dock-tilesize, after giving the Dock a size of its own (64), so undo must put back exactly 64, not the tweak's 36.
# Each step prints defaults read, what HermitCrab saved, and the Finder's and the Dock's process ids, which change when
# killall restarts them to pick the value up.
# Usage: mac-tweak-undo.sh DRIVER   (DRIVER: tests/e2e/tweak-undo.cs published for this Mac; chezmoi on PATH)
set -eu
driver="$1"
src="$(mktemp -d)/source"
mkdir -p "$src"
printf 'items: []\n' > "$src/hermitcrab.yaml"
printf 'hermitcrab.yaml\n' > "$src/.chezmoiignore"
saved="$HOME/Library/Application Support/HermitCrab/undo"

show() {
  echo "== $1"
  printf 'finder CreateDesktop: '; defaults read com.apple.finder CreateDesktop 2>/dev/null || echo '(not set)'
  printf 'dock tilesize:        '; defaults read com.apple.dock tilesize 2>/dev/null || echo '(not set)'
  printf 'Finder pid: %s  Dock pid: %s\n' "$(pgrep -x Finder || echo none)" "$(pgrep -x Dock || echo none)"
  for f in "$saved"/*; do [ -e "$f" ] && printf 'saved %s: %s\n' "${f##*/}" "$(tr '\n' ' ' < "$f")"; done
  [ -d "$saved" ] && [ -n "$(ls -A "$saved")" ] || echo 'saved: (nothing)'
}

defaults delete com.apple.finder CreateDesktop 2>/dev/null || true
defaults write com.apple.dock tilesize -int 64
killall Dock 2>/dev/null || true
rm -rf "$saved"
sleep 3
show "before: the Mac as its person had it"

for id in desktop-createdesktop dock-tilesize; do "$driver" add "$src" "$id"; done
# A tweak's set restarts its app best effort: with no one logged in there's no Finder or Dock, and the scripts still
# succeed. Then each must have saved what was there, and each value must be the tweak's.
chezmoi --source "$src" apply --no-tty
echo "chezmoi apply exited 0"
[ "$(cat "$saved/com.apple.finder.CreateDesktop" 2>/dev/null)" = absent ] \
  && [ "$(tr '\n' ' ' < "$saved/com.apple.dock.tilesize" 2>/dev/null)" = "integer 64 " ] \
  && [ "$(defaults read com.apple.finder CreateDesktop 2>/dev/null)" = 0 ] \
  && [ "$(defaults read com.apple.dock tilesize 2>/dev/null)" = 36 ] \
  || { echo "the settings weren't saved and set" >&2; exit 1; }
sleep 3
show "after chezmoi apply ran the settings' scripts"

for id in desktop-createdesktop dock-tilesize; do echo "-- undo $id"; "$driver" undo "$src" "$id"; done
sleep 3
show "after undo"
