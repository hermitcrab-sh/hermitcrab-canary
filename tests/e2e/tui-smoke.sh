#!/usr/bin/env bash
# End-to-end smoke test of the TUI: the real `hermitcrab` (no command opens the TUI) in a real terminal (tmux), against real chezmoi and
# Homebrew, in a throwaway HOME (tests/e2e/tui-fixture.sh). It reads the screen back with `tmux capture-pane`.
#
# Needs: macOS or Linux with tmux, chezmoi, brew and the .NET 10 SDK. Takes about 40 seconds.
# Usage: tests/e2e/tui-smoke.sh
# HERMITCRAB=path/to/hermitcrab tests that executable (a Native AOT publish, say) instead of building.
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
tools=(tmux chezmoi brew)
[ -n "${HERMITCRAB:-}" ] || tools+=(dotnet)   # a prebuilt binary needs no SDK
for tool in "${tools[@]}"; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

home="$("$repo/tests/e2e/tui-fixture.sh")" || { echo "FAIL: fixture"; exit 1; }
session="hermitcrab-tui-smoke-$$"
trap 'tmux kill-session -t "$session" 2> /dev/null; rm -rf "$(dirname "$home")"' EXIT

if [ -n "${HERMITCRAB:-}" ]; then
  tui="'$HERMITCRAB'"
  running="^$HERMITCRAB"
else
  # A real git repo with an identity, so a tick has somewhere to be committed.
git -C "$home/.local/share/chezmoi" init -q
git -C "$home/.local/share/chezmoi" config user.name "HermitCrab smoke test"
git -C "$home/.local/share/chezmoi" config user.email "smoke@example.invalid"
git -C "$home/.local/share/chezmoi" add -A
git -C "$home/.local/share/chezmoi" commit -qm "The fixture"

log="$(mktemp)"
  dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
  tui="dotnet '$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll'"
  running="^dotnet .*hermitcrab.dll"
fi

failures=0
screen() { tmux capture-pane -p -t "$session"; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; screen | sed 's/^/      | /'; failures=$((failures + 1)); fi
}
key() { tmux send-keys -t "$session" "$@"; sleep 0.4; }
# Wait (up to 20s) for text to appear on screen.
wait_for() { for _ in $(seq 1 80); do screen | grep -qF -- "$1" && return 0; sleep 0.25; done; return 1; }
echo_on() { stty -a < "$(tmux display -p -t "$session" '#{pane_tty}')" | tr ' ' '\n' | grep -qx echo; }

tmux new-session -d -s "$session" -x 156 -y 42 "HOME='$home' HERMITCRAB_PREFS_DIR='$home/prefs' $tui; sleep 30"

wait_for "[3] Items · 10"
check "wide: the three panes and the item count" 'screen | grep -qF "[1] States" && screen | grep -qF "[3] Items · 10" && screen | grep -qF "[5] chezmoi diff"'
check "wide: the states pane counts drifted and missing" 'wait_for "✗ missing                3" && screen | grep -qF "~ drifted                2"'
check "wide: groups in the design's order, Ok closed" 'screen | grep -nE "▾ Drifted|▾ Missing|▾ Can.t check|▾ Manual|▸ Ok" | cut -d: -f1 | sort -n -c'
check "wide: the selected dotfile's diff is shown" 'wait_for "+alias ll=\"eza -la --git\""'
# c edit comes early in the hints, so at 156 columns the bar ends at : cmd (^p palette and [ ] views are cut).
check "wide: status bar badge and key hints" 'screen | tail -1 | grep -qE "^ LOCAL .* c edit  o home .*: cmd"'

key R
echo_states=""
for _ in $(seq 1 16); do echo_on && echo_states="${echo_states}on " || echo_states="${echo_states}off "; sleep 0.25; done
check "a recheck never turns terminal echo back on" '[[ "$echo_states" != *on* ]]'

tmux resize-window -t "$session" -x 80 -y 24
sleep 1
check "narrow: no side panes, detail split at the bottom" '! screen | grep -qF "[1] States" && screen | grep -qF ".zshrc ~ drifted  dotfile · chezmoi"'
check "narrow: short key hints" 'screen | tail -1 | grep -qF "f fix · : cmd · ? keys · c edit"'
tmux resize-window -t "$session" -x 156 -y 42
sleep 1

key ,
check "settings: lists the real chezmoi with its version" 'wait_for "[x]chezmoi" && screen | grep -qE "\[x\]chezmoi +[0-9]+\.[0-9]+"'
check "settings: saved under HERMITCRAB_PREFS_DIR, not the real Library" '[ -f "$home/prefs/preferences.json" ]'
# An empty "status": {} is what a trimmed or source-generated model that lost its properties writes.
check "settings: the file holds the settings, not an empty object" 'grep -qF "\"checkOnLaunch\": true" "$home/prefs/preferences.json"'

key Space
check "settings: space moves the group-by radio" 'wait_for "(•) kind"'
key Escape
check "group by kind: the list has a group per kind" 'wait_for "Dotfiles (" && screen | grep -qF "Packages ("'
check "group by kind: the States pane is still by state" 'screen | grep -qF "[1] States"'
key ,
key Space
key Space
check "settings: back to grouping by state" 'wait_for "(•) state"'

key k
key k
key Space
check "settings: space turns brew off" 'wait_for "[ ]brew"'
key Escape
check "brew off: its packages stop counting as missing" 'wait_for "✗ missing                1"'
key ,
key Space
check "settings: space turns brew back on" 'wait_for "[x]brew"'
key j
key j
key j
key j
key j
check "settings: commit ticks starts off" 'wait_for "[ ] Commit manual ticks"'
key Space
check "settings: space turns commit ticks on" 'wait_for "[x] Commit manual ticks"'
key Escape
check "brew on: its packages are checked again" 'wait_for "✗ missing                3"'

key C-p
check "palette: opens with the fix commands" 'screen | grep -qF "Fix selected · .zshrc"'
key Escape
sleep 1

# Under tmux these reach the app as loose keys: [1;2F, ending in F (fix the group), and [15;2~. Nothing may happen.
# (Shift+Up leaked as [1;2A, A being fix all, until Consolonia 12.1.4.21; it's Up now, and would move the selection.)
key S-End
key S-F5
sleep 3
check "Shift+End and Shift+F5 don't act as keys" '! grep -qF "eza -la --git" "$home/.zshrc" && ! screen | grep -qF "Fix all ·"'

key F
check "F: asks first, since the group would overwrite edits" 'wait_for "Fix drifted ·" && ! grep -qF "eza -la --git" "$home/.zshrc"'
key n
sleep 1

key f
check "f: fixes the selected dotfile" 'wait_for "Fixed .zshrc." && grep -qF "eza -la --git" "$home/.zshrc"'
check "f: the dotfile moved to ok" 'screen | grep -qF "~ drifted                1"'

key :
key t i c k ' ' 1 Tab Enter
check ":tick: the manual step is ticked into the fleet file" 'wait_for "☐ manual                 1" && grep -q "1password-signin" "$home/.local/share/chezmoi/fleet/"*.yaml'
sleep 2
source_repo="$home/.local/share/chezmoi"
check ":tick: committed, with the item named" 'git -C "$source_repo" log -1 --format=%s | grep -q "^Tick 1password-signin on "'
check ":tick: the commit holds only the fleet file" '[ "$(git -C "$source_repo" show --name-only --format= HEAD | grep -vc "^fleet/")" = 0 ]'
check ":tick: the fleet file is left clean" '[ -z "$(git -C "$source_repo" status --porcelain -- fleet)" ]'

key q
sleep 1
check "q: quits" '! pgrep -f "$running" > /dev/null'

echo
[ "$failures" -eq 0 ] && echo "PASS" || echo "$failures FAILED"
exit $(( failures > 0 ))
