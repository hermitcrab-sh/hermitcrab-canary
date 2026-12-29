#!/usr/bin/env bash
# The first-run welcome against real chezmoi and Homebrew: the real `hermitcrab` in tmux, in a throwaway HOME with
# nothing set up, starting a new repo drafted from this machine as the minimal-dev profile; then a second throwaway
# HOME clones what it pushed and chooses a profile from the repo's list. Reads what's installed; installs nothing.
#
# Needs: macOS or Linux with tmux, chezmoi, brew and the .NET 10 SDK.
# Usage: tests/e2e/tui-welcome.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
for tool in tmux chezmoi brew dotnet; do
  command -v "$tool" > /dev/null || { echo "SKIP: $tool isn't installed"; exit 0; }
done

home="$(mktemp -d)"
home2="$(mktemp -d)"
source_repo="$home/.local/share/chezmoi"
session="hermitcrab-tui-welcome-$$"
trap 'tmux kill-session -t "$session" 2> /dev/null; rm -rf "$home" "$home2"' EXIT
printf 'export TOKEN=not-to-be-copied\n' > "$home/.zshrc"
# A chezmoi config of the user's own, which the draft's init would otherwise replace with the template's.
mkdir -p "$home/.config/chezmoi"
printf '[diff]\n    pager = "less"\n' > "$home/.config/chezmoi/chezmoi.toml"
# Both machines were asked whether to keep the setup on GitHub before, so neither start stops at it: neither has a gh sign-in.
for prefs in "$home/prefs" "$home2/prefs"; do
  mkdir -p "$prefs" && printf 'github\n' > "$prefs/first-run.txt"
done

log="$(mktemp)"
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$log" 2>&1 || { cat "$log"; echo "FAIL: build"; exit 1; }
tui="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

failures=0
screen() { tmux capture-pane -p -t "$session"; }
check() { # check DESCRIPTION CONDITION
  if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; screen | sed 's/^/      | /'; failures=$((failures + 1)); fi
}
key() { tmux send-keys -t "$session" "$@"; sleep 0.4; }
wait_for() { for _ in $(seq 1 ${2:-120}); do screen | grep -qF -- "$1" && return 0; sleep 0.25; done; return 1; }

# No GitHub account here, so the guide asks for a URL and can't create anything real.
tmux new-session -d -s "$session" -x 156 -y 42 "env -u GH_TOKEN -u GITHUB_TOKEN HOME='$home' HERMITCRAB_PREFS_DIR='$home/prefs' PATH='$PATH' dotnet '$tui'; sleep 30"

check "welcome: offers the three choices" 'wait_for "Clone my dotfiles repo" && screen | grep -qF "Start a new repo from this machine" && screen | grep -qF "Use a folder"'
key j
check "welcome: j highlights the next choice" 'wait_for "› Start a new repo from this machine"'
key Enter
check "draft: asks for this machine's profile, standard unless changed" 'wait_for "↵ go · esc back" && screen | grep -qF "standard"'
sleep 1   # the field takes focus a moment after it opens; keys before that go nowhere
for _ in 1 2 3 4 5 6 7 8; do tmux send-keys -t "$session" BSpace; done
check "draft: backspace clears the suggested profile" 'sleep 0.4; ! screen | grep -qE "│ standard +│"'

tmux send-keys -t "$session" -l "minimal-dev"; sleep 0.4
key Enter
check "draft: says what it found, as the profile named" 'wait_for "Drafted from this machine, as the minimal-dev profile"'
check "draft: chezmoi keeps the profile in this machine's config" 'HOME="$home" chezmoi data --format=json | grep -qE "\"profile\": *\"minimal-dev\""'
check "draft: the chezmoi config there before is kept aside, as it was" 'grep -qxF "    pager = \"less\"" "$home/.config/chezmoi/chezmoi.toml.before-hermitcrab"'
check "draft: and chezmoi's config is now the template's" 'grep -qF "profile = \"minimal-dev\"" "$home/.config/chezmoi/chezmoi.toml" && ! grep -qF pager "$home/.config/chezmoi/chezmoi.toml"'
check "draft: the config template asks for it once" 'grep -qF "promptChoiceOnce . \"profile\"" "$source_repo/.chezmoi.toml.tmpl"'
check "draft: the profile's Brewfile lists packages" 'grep -qE "^(brew|cask) " "$source_repo/Brewfile.minimal-dev"'
check "draft: and there's no shared Brewfile, so a new profile starts with none of them" '[ ! -e "$source_repo/Brewfile" ]'
check "draft: chezmoi knows the repo" '[ -d "$source_repo/.git" ]'
check "draft: the spec names the dotfile" 'grep -qF "chezmoi add ~/.zshrc" "$source_repo/hermitcrab.yaml"'
check "draft: the dotfile's contents stayed out of the repo" '! grep -rqF "not-to-be-copied" "$source_repo" --exclude-dir=.git'
check "draft: nothing was committed" '! git -C "$source_repo" rev-parse --verify HEAD > /dev/null 2>&1'
check "draft: chezmoi leaves its own files alone" '! HOME="$home" chezmoi --source "$source_repo" managed | grep -qE "^(hermitcrab.yaml|Brewfile(\..+)?)$"'

# The install script, rendered by real chezmoi (rendered only, never run): this machine's profile's Brewfile, which the
# draft wrote, and the shared one once the repo has one. Taken away again, so the rest of the run sees the draft as written.
script="$source_repo/.chezmoiscripts/run_onchange_before_install-packages.sh.tmpl"
render() { HOME="$home" chezmoi --source "$source_repo" execute-template < "$script"; }
check "script: the profile's Brewfile only, while there's no shared one" 'render | grep -qF "/Brewfile.minimal-dev\" --no-upgrade" && ! render | grep -qF "/Brewfile\" --no-upgrade"'
printf 'brew "hermitcrab-e2e-never-installed"\n' > "$source_repo/Brewfile"
check "script: then the shared Brewfile as well" 'render | grep -qF "/Brewfile\" --no-upgrade"'
check "script: chezmoi leaves the shared Brewfile alone" '! HOME="$home" chezmoi --source "$source_repo" managed | grep -qxF "Brewfile"'
# Run as rendered, against a stand-in brew (never the real one): either install failing must fail the script, or
# chezmoi would record it as done and not run it again.
mkdir -p "$home/fails-shared" "$home/works"
printf '#!/bin/sh\ncase "$*" in *Brewfile.minimal-dev*) exit 0;; *) exit 1;; esac\n' > "$home/fails-shared/brew"
printf '#!/bin/sh\nexit 0\n' > "$home/works/brew"
chmod +x "$home/fails-shared/brew" "$home/works/brew"
render > "$home/install.sh"
check "script: a failed shared install fails it, even when the profile's works" '! PATH="$home/fails-shared:$PATH" sh "$home/install.sh" > /dev/null 2>&1'
check "script: both installs working, it succeeds" 'PATH="$home/works:$PATH" sh "$home/install.sh" > /dev/null 2>&1'
rm "$source_repo/Brewfile"

# Offer a second profile, so the clone below has a choice to make.
sed -i.bak 's/(list "minimal-dev")/(list "minimal-dev" "standard")/' "$source_repo/.chezmoi.toml.tmpl" && rm "$source_repo/.chezmoi.toml.tmpl.bak"

# The guide opens by itself: pick a dotfile, commit, stop before pushing; then come back from What's next and push.
git -C "$source_repo" config user.name "HermitCrab test"
git -C "$source_repo" config user.email "test@example.invalid"
git init -q --bare "$home/remote.git"
type_in() { tmux send-keys -t "$session" -l "$1"; sleep 0.4; }

first="$(grep -m1 -E '^(brew|cask) "' "$source_repo/Brewfile.minimal-dev")"
check "guide: opens on the packages, all ticked" 'wait_for "Step 1 of 3 · Your packages" && wait_for "[x] $(echo "$first" | sed -E "s/^(brew|cask) \"([^\"]+)\".*/\1 \2/")"'
key Space
key Enter
check "guide: the unticked package left the profile's Brewfile, the rest stayed" '! grep -qxF "$first" "$source_repo/Brewfile.minimal-dev" && grep -qE "^(brew|cask) " "$source_repo/Brewfile.minimal-dev"'
check "guide: then the dotfiles, unticked" 'wait_for "Step 2 of 3" && wait_for "[ ] ~/.zshrc"'
check "guide: warns that adding copies secrets" 'screen | grep -qF "token or password"'
key Space
check "guide: space ticks it" 'wait_for "[x] ~/.zshrc"'
key Enter
check "guide: then saving" 'wait_for "Step 3 of 3"'
check "guide: chezmoi has the dotfile in the repo" '[ -f "$source_repo/dot_zshrc" ]'
key Enter
check "save: asks where to push" 'wait_for "↵ push to this URL"'
check "save: committed" 'git -C "$source_repo" log --name-only --format= | grep -q "^dot_zshrc$"'
check "save: not pushed yet" '[ -z "$(git -C "$home/remote.git" for-each-ref)" ]'
key Escape
check "guide: esc stops short of pushing" 'wait_for "Nothing was pushed"'
key Enter
check "what's next: on the status screen, with what's left" 'wait_for "What'"'"'s next" && wait_for "not pushed anywhere"'
check "status: it reloaded with the new dotfile" 'wait_for "Added 1 dotfile"'
key g
check "what's next: g goes back to where it left off" 'wait_for "↵ push to this URL"'
type_in "$home/remote.git"
key Enter
check "save: pushed when asked" 'wait_for "You'"'"'re set up" && [ -n "$(git -C "$home/remote.git" for-each-ref)" ]'
check "save: what was pushed has the dotfile" 'git -C "$home/remote.git" log --all --name-only --format= | grep -q "^dot_zshrc$"'
check "guide: says how to set up another machine" 'screen | grep -qF "Clone my dotfiles repo"'
key Enter
check "status: back, and what's next has gone" 'wait_for "[3] Items" && ! screen | grep -qF "What'"'"'s next"'
check "status: the status bar names the profile" 'screen | grep -qF "minimal-dev profile"'

key a
check "add item: a opens its own screen, on packages" 'wait_for "Add a package" && ! screen | grep -qF "Group status by"'
# Package, Toolchain, Setting, Folder, Font, Manual, Wish: five to the right is a manual step.
key l
key l
key l
key l
key l
wait_for "(•) Manual" > /dev/null
key Tab
type_in "signin"
key Enter
check "add item: written and loaded" 'wait_for "Added signin to hermitcrab.yaml" && grep -qF "id: \"signin\"" "$source_repo/hermitcrab.yaml"'
check "add item: it's on the status screen" 'wait_for "☐ manual                 1"'

# A setting with a set command: real chezmoi renders the script, and f runs it through the fixer.
key a
wait_for "Add a package" > /dev/null
key l
key l
wait_for "Add a setting" > /dev/null
# To Write your own's Id: past Pick from the library first where this OS has one (Linux has none).
key Tab
if screen | grep -qF "Pick from the library"; then key Tab; fi
type_in "marker"
key Tab
key Tab
type_in "test -f '$home/marker'"
key Tab
type_in "touch '$home/marker'"
key Enter
check "setting: added with a script" 'wait_for "with a chezmoi script" && [ -f "$source_repo/.chezmoiscripts/run_onchange_marker.sh.tmpl" ]'
check "setting: the spec points at it" 'grep -qF "apply: \".chezmoiscripts/run_onchange_marker.sh.tmpl\"" "$source_repo/hermitcrab.yaml"'
check "setting: it's drifted until set" 'wait_for "Drifted (1)"'
check "setting: chezmoi renders the script" 'HOME="$home" chezmoi --source "$source_repo" execute-template < "$source_repo/.chezmoiscripts/run_onchange_marker.sh.tmpl" | head -1 | grep -qF "#!/bin/sh"'
key f
check "setting: f runs the set command" 'for _ in $(seq 1 80); do [ -f "$home/marker" ] && break; sleep 0.25; done; [ -f "$home/marker" ]'

# The settings library, macOS only: Linux has none yet.
if [ "$(uname)" = Darwin ]; then
  # The settings library. Added but never fixed from here: f would really change this Mac's Dock.
  key a
  wait_for "Add a package" > /dev/null
  key l
  key l
  check "library: offered first on a setting" 'wait_for "Pick from the library" && wait_for "ready-made macOS settings" && wait_for "Write your own"'
  key Tab
  key Enter
  check "library: lists the catalog" 'wait_for "Settings library" && wait_for "Finder"'
  type_in "autohide"
  check "picker: search narrows it and shows the command" 'wait_for "defaults write com.apple.dock"'
  key Enter
  check "picker: fills in the form" 'wait_for "(•) Setting" && wait_for "dock-autohide"'
  check "picker: nothing written yet" '! grep -qF "dock-autohide" "$source_repo/hermitcrab.yaml"'
  key Enter
  check "picker: added with its script" 'wait_for "with a chezmoi script" && grep -qF "dock-autohide" "$source_repo/hermitcrab.yaml" && ls "$source_repo"/.chezmoiscripts/run_onchange_dock-autohide*.sh.tmpl > /dev/null'
  sleep 1
fi

key q
sleep 0.5
key q
sleep 1
check "q: quits" '! screen | grep -qF "[3] Items"'
tmux kill-session -t "$session" 2> /dev/null

# Another machine: a fresh HOME clones what was pushed. chezmoi clones it, then stops at the profile question, which
# the welcome asks instead.
tmux new-session -d -s "$session" -x 156 -y 42 "env -u GH_TOKEN -u GITHUB_TOKEN HOME='$home2' HERMITCRAB_PREFS_DIR='$home2/prefs' PATH='$PATH' dotnet '$tui'; sleep 30"
check "clone: welcome again on the new machine" 'wait_for "› Clone my dotfiles repo"'
key Enter
type_in "$home/remote.git"
key Enter
check "clone: offers the repo's profiles" 'wait_for "› minimal-dev" && screen | grep -qF "standard" && screen | grep -qF "Which kind of machine is this?"'
key j
check "clone: j highlights the next profile" 'wait_for "› standard"'
key Enter
check "clone: saved and loaded" 'wait_for "This machine is the standard profile"'
check "clone: chezmoi keeps the profile chosen" 'HOME="$home2" chezmoi data --format=json | grep -qE "\"profile\": *\"standard\""'
check "clone: the status bar names it" 'wait_for "standard profile"'
check "clone: nothing was applied" '[ ! -f "$home2/.zshrc" ]'
key q
sleep 0.5
key q

echo
[ "$failures" -eq 0 ] && echo "PASS" || echo "$failures FAILED"
exit $(( failures > 0 ))
