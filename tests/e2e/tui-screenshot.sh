#!/usr/bin/env bash
# Screenshots of the TUI for comparing by eye: the real `hermitcrab` in tmux against the e2e fixture
# (tests/e2e/tui-fixture.sh), captured with colour, turned into HTML (tests/e2e/ansi2html.py) and rendered to PNG
# by headless Chrome. Needs no desktop. Not a pass/fail test.
#
# It writes NAME.png, NAME.html, NAME.ansi and NAME.txt (plain text, for diffing); NAME defaults to `tui`.
#
# Needs: macOS or Linux with tmux, chezmoi, brew, python3, Google Chrome (or CHROME=path) and the .NET 10 SDK.
# Usage: tests/e2e/tui-screenshot.sh OUT_DIR [NAME] [-- COLSxROWS]   (default: tui at 156x42)
# HERMITCRAB=path/to/hermitcrab screenshots that executable (a Native AOT publish, say) instead of building.
# KEYS='C-p f i x' sends those tmux keys once the screen has loaded, to screenshot an overlay (the palette, here).
#
# The app shows the machine's real hostname (macOS: `scutil --get LocalHostName`) in the tab bar, the status bar and
# the fleet/ file name, so shoot anything public on a machine with a neutral one. docs/screenshots/xaml-wide-status/
# came from a throwaway macOS VM set to `demo-mac` (sudo scutil --set LocalHostName demo-mac), at the default size:
#   01-open (no KEYS), 02-command-line KEYS=': f i x Space', 03-repo-focused KEYS='2 k k', 04-diff-focused KEYS='j j 5'
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
[ $# -ge 1 ] || { echo "usage: $0 OUT_DIR [NAME] [-- COLSxROWS]"; exit 2; }
out="$1"; shift
name=tui; size=156x42
while [ $# -gt 0 ]; do
  case "$1" in
    --) size="${2:-$size}"; shift $#;;
    *) name="$1"; shift;;
  esac
done
cols="${size%x*}"; rows="${size#*x}"

chrome="${CHROME:-}"
for candidate in "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" google-chrome chromium; do
  [ -n "$chrome" ] && break
  command -v "$candidate" > /dev/null 2>&1 && chrome="$candidate"
done
tools=(tmux chezmoi brew python3)
[ -n "${HERMITCRAB:-}" ] || tools+=(dotnet)   # a prebuilt binary needs no SDK
for tool in "${tools[@]}"; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done
[ -n "$chrome" ] || { echo "SKIP: no Chrome; set CHROME=path"; exit 0; }

mkdir -p "$out"
out="$(cd "$out" && pwd)"
home="$("$repo/tests/e2e/tui-fixture.sh")" || { echo "FAIL: fixture"; exit 1; }
session="hermitcrab-tui-screenshot-$$"
trap 'tmux kill-session -t "$session" 2> /dev/null; rm -rf "$(dirname "$home")"' EXIT

if [ -n "${HERMITCRAB:-}" ]; then
  tui="'$HERMITCRAB'"
else
  log="$(mktemp)"
  dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
  tui="dotnet '$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll'"
fi

tmux new-session -d -s "$session" -x "$cols" -y "$rows" \
  "HOME='$home' HERMITCRAB_PREFS_DIR='$home/prefs' TERM=xterm-256color COLORTERM=truecolor $tui 2> '$out/$name.stderr'; sleep 30"
# Once loaded, the wide layout titles the Items pane with its count, and the narrow ones show the list's group
# headers; then give the checks a moment to stream in.
loaded=false
for _ in $(seq 1 80); do tmux capture-pane -p -t "$session" | grep -qE "\[3\] Items · |^ ▾ " && { loaded=true; break; }; sleep 0.25; done
$loaded && sleep 4
if $loaded && [ -n "${KEYS:-}" ]; then
  # shellcheck disable=SC2086 # one tmux key per word
  tmux send-keys -t "$session" $KEYS
  sleep 1
fi
tmux capture-pane -e -p -t "$session" > "$out/$name.ansi"
tmux capture-pane -p -t "$session" > "$out/$name.txt"
tmux send-keys -t "$session" q
sleep 1
tmux kill-session -t "$session" 2> /dev/null

python3 -I "$repo/tests/e2e/ansi2html.py" "$out/$name.ansi" "$out/$name.html" "hermitcrab $name"
# 13px/20px cells are about 7.8 wide, plus 8px padding each side.
width=$(( cols * 78 / 10 + 16 )); height=$(( rows * 20 + 16 ))
rm -f "$out/$name.png"   # so a failed render can't pass on an earlier run's screenshot
"$chrome" --headless=new --disable-gpu --hide-scrollbars --window-size="$width,$height" \
  --screenshot="$out/$name.png" "file://$out/$name.html" > /dev/null 2>&1
[ -s "$out/$name.stderr" ] || rm -f "$out/$name.stderr"
if ! $loaded; then
  echo "FAIL  $name: the Items pane never appeared $( [ -f "$out/$name.stderr" ] && echo "(see $out/$name.stderr)")"
  exit 1
elif [ -f "$out/$name.png" ]; then
  echo "ok    $name → $out/$name.png"
else
  echo "FAIL  $name: no screenshot"
  exit 1
fi
