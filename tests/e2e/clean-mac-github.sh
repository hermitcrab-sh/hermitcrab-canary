#!/usr/bin/env bash
# End-to-end test of the GitHub step on a CLEAN Mac: nothing but the OS. It installs for real (Homebrew, the Command Line
# Tools, chezmoi, the GitHub CLI) and the .NET 10 SDK per user into a temp directory, so run it only on a throwaway VM,
# never on a machine you use. It starts gh's sign-in and cancels it with Ctrl+C once gh shows its one-time code: it never
# signs in to GitHub.
#
# What it does, from this checkout:
#   1. Builds HermitCrab, then runs `hermitcrab setup --yes`, which installs the prerequisites and asks nothing: there's
#      no spec repo, so it stops there (exit 2). Asserts it didn't install gh or keep a GitHub answer.
#   2. In a terminal (expect), runs `hermitcrab`: asserts it asks whether to keep the setup on GitHub; answers y;
#      asserts gh's sign-in shows a one-time code; sends Ctrl+C; asserts HermitCrab carries on
#      ("Not signed in to GitHub") and opens.
#   3. Asserts brew installed gh (in the setup log), nothing wrote ~/.gitconfig or a credential helper, the code and the
#      sign-in's output are in no HermitCrab log, and nothing was kept:
#      a cancelled sign-in is offered again.
#   4. Runs `hermitcrab` again in a terminal: asserts it asks about GitHub again; answers n; asserts it opens.
#   5. Runs it a third time: asserts the no was kept, and it opens without asking.
#
# Needs: macOS 14+, curl, expect (both in /usr/bin), network access, and passwordless sudo for Homebrew's installer
# (or run by hand and type the password when setup asks). A runner that fetches the checkout with git needs the Command
# Line Tools first; on a headless VM, `softwareupdate -i "Command Line Tools for Xcode …"` installs them, and Homebrew's
# installer then finds them.
# Usage: tests/e2e/clean-mac-github.sh   (exit 0 pass, 1 fail)
set -uo pipefail

[ "$(uname -s)" = Darwin ] || { echo "macOS only." >&2; exit 1; }
repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d -t hc-github-e2e)"
export SHELL=/bin/zsh TERM=xterm-256color HERMITCRAB_PREFS_DIR="$work/prefs" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
failures=0
pass() { echo "PASS: $*"; }
fail() {
    echo "FAIL: $*"
    failures=$((failures + 1))
}

echo "== Building HermitCrab"
curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$work/dotnet-install.sh" || { echo "FAIL: couldn't fetch dotnet-install.sh"; exit 1; }
bash "$work/dotnet-install.sh" --channel 10.0 --install-dir "$work/dotnet" > "$work/dotnet-install.log" 2>&1 \
    || { tail -20 "$work/dotnet-install.log"; echo "FAIL: .NET SDK"; exit 1; }
export DOTNET_ROOT="$work/dotnet" PATH="$work/dotnet:$PATH"
dotnet build "$repo/src/HermitCrab.Cli" -v q -nologo > "$work/build.log" 2>&1 || { tail -40 "$work/build.log"; echo "FAIL: build"; exit 1; }
dll="$repo/src/HermitCrab.Cli/bin/Debug/net10.0/hermitcrab.dll"

echo "== 1. setup --yes: the prerequisites, asking nothing new"
dotnet "$dll" setup --yes < /dev/null > "$work/setup-yes.log" 2>&1
status=$?
[ "$status" -eq 2 ] && pass "setup --yes stopped at the missing spec repo (exit 2)" || { tail -30 "$work/setup-yes.log"; fail "setup --yes exited $status"; }
export PATH="/opt/homebrew/bin:$PATH"
command -v chezmoi > /dev/null && pass "chezmoi is installed" || fail "chezmoi isn't installed"
command -v gh > /dev/null && fail "gh was installed by setup --yes" || pass "setup --yes didn't install gh"
[ -e "$work/prefs/first-run.txt" ] && fail "setup --yes kept an answer: $(cat "$work/prefs/first-run.txt")" || pass "setup --yes kept no answer"
grep -q "GitHub" "$work/setup-yes.log" && fail "setup --yes mentioned GitHub" || pass "setup --yes said nothing about GitHub"

expect_script="$work/first-run.exp"
cat > "$expect_script" <<'EOF'
set timeout 900
log_user 0
spawn -noecho dotnet $env(DLL)
stty rows 40 columns 120 < $spawn_out(slave,name)
set code ""
set n 0
expect {
    "Keep your setup on GitHub?" { puts "PASS: asked whether to keep the setup on GitHub"; send "y\r" }
    timeout { puts "FAIL: no GitHub question"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before the GitHub question"; exit 1 }
}
expect {
    -re {one-time code: (?:\033\[[0-9;]*m)*([A-Z0-9]{4}-[A-Z0-9]{4})} { set code $expect_out(1,string); puts "PASS: gh's sign-in showed a one-time code" }
    timeout { puts "FAIL: gh's sign-in never showed a code"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before gh's sign-in"; exit 1 }
}
set f [open $env(CODE_FILE) w]; puts $f $code; close $f
after 1000
send "\003"
expect {
    "Not signed in to GitHub, so setup carries on without it." { puts "PASS: Ctrl+C stopped the sign-in and HermitCrab carried on" }
    timeout { puts "FAIL: nothing after Ctrl+C"; exit 1 }
    eof { puts "FAIL: Ctrl+C ended HermitCrab"; exit 1 }
}
expect {
    "to open HermitCrab" { send "\r"; exp_continue }
    -ex "\033\[6n" { incr n; if {$n == 1} { send "\033\[1;1R" } else { send "\033\[1;3R" }; exp_continue }
    -ex "\033\[14t" { send "\033\[4;800;1200t"; exp_continue }
    -re {\033\[\?([0-9]+)\$p} { send "\033\[?$expect_out(1,string);2\$y"; exp_continue }
    -ex "\033\[c" { send "\033\[?62;22c"; exp_continue }
    "spec repo" { puts "PASS: the TUI opened" }
    timeout { puts "FAIL: the TUI didn't open"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before the TUI"; exit 1 }
}
after 1500
send "q"
expect { eof { } timeout { puts "FAIL: q didn't quit"; exit 1 } }
EOF

echo "== 2. hermitcrab in a terminal: the GitHub step, its sign-in cancelled"
DLL="$dll" CODE_FILE="$work/code" /usr/bin/expect "$expect_script" | tee "$work/first-run.log"
failures=$((failures + $(grep -c '^FAIL' "$work/first-run.log")))

echo "== 3. What it left"
command -v gh > /dev/null && pass "gh is installed: $(gh --version | head -1)" || fail "gh isn't installed"
[ -e "$HOME/.gitconfig" ] && fail "~/.gitconfig was written: $(cat "$HOME/.gitconfig")" || pass "~/.gitconfig wasn't written"
helpers=$(git config --global --get-regexp '^credential\.' 2>/dev/null)
[ -z "$helpers" ] && pass "no global credential helper" || fail "a global credential helper: $helpers"
grep -rqF "GitHub CLI: brew install gh" "$HOME/Library/Logs/hermitcrab" && pass "the setup log has brew install gh" || fail "the setup log has no brew install gh"
code=$(cat "$work/code" 2>/dev/null)
if [ -n "$code" ]; then
    grep -rqF "$code" "$HOME/Library/Logs/hermitcrab" "$work/prefs" 2>/dev/null && fail "the one-time code is in a HermitCrab log" || pass "the one-time code is in no HermitCrab log"
    grep -rqF "one-time code" "$HOME/Library/Logs/hermitcrab" && fail "the sign-in's output is in a HermitCrab log" || pass "the sign-in's output is in no HermitCrab log"
else
    fail "no one-time code to look for in the logs"
fi
grep -qx github "$work/prefs/first-run.txt" 2>/dev/null && fail "a cancelled sign-in was kept as an answer" || pass "a cancelled sign-in wasn't kept as an answer"

# The TUI's terminal queries, answered as a terminal does, then its first-run screen; q quits it.
open_tui='
    -ex "\033\[6n" { incr n; if {$n == 1} { send "\033\[1;1R" } else { send "\033\[1;3R" }; exp_continue }
    -ex "\033\[14t" { send "\033\[4;800;1200t"; exp_continue }
    -re {\033\[\?([0-9]+)\$p} { send "\033\[?$expect_out(1,string);2\$y"; exp_continue }
    -ex "\033\[c" { send "\033\[?62;22c"; exp_continue }'

cat > "$work/again.exp" <<EOF
set timeout 120
log_user 0
spawn -noecho dotnet \$env(DLL)
stty rows 40 columns 120 < \$spawn_out(slave,name)
set n 0
expect {
    "Keep your setup on GitHub?" { puts "PASS: a cancelled sign-in is offered again"; send "n\\r" }
    timeout { puts "FAIL: not asked about GitHub again"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before the GitHub question"; exit 1 }
}
expect {
    "Not signed in to GitHub. HermitCrab offers the sign-in again" { puts "PASS: a no says where the sign-in comes again"; exp_continue }
    "to open HermitCrab" { send "\\r"; exp_continue }
    $open_tui
    "spec repo" { puts "PASS: the TUI opened after the no" }
    timeout { puts "FAIL: the TUI didn't open"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before the TUI"; exit 1 }
}
after 1500
send "q"
expect { eof { } timeout { puts "FAIL: q didn't quit"; exit 1 } }
EOF

cat > "$work/third.exp" <<EOF
set timeout 120
log_user 0
spawn -noecho dotnet \$env(DLL)
stty rows 40 columns 120 < \$spawn_out(slave,name)
set n 0
expect {
    "Keep your setup on GitHub?" { puts "FAIL: asked about GitHub after a no"; exit 1 }
    $open_tui
    "spec repo" { puts "PASS: after a no, the next start opens without asking about GitHub" }
    timeout { puts "FAIL: the TUI didn't open"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before the TUI"; exit 1 }
}
after 1500
send "q"
expect { eof { } timeout { puts "FAIL: q didn't quit"; exit 1 } }
EOF

echo "== 4. hermitcrab again: offered again after the cancelled sign-in, and a no"
DLL="$dll" /usr/bin/expect "$work/again.exp" | tee "$work/again.log"
failures=$((failures + $(grep -c '^FAIL' "$work/again.log")))
grep -qx github "$work/prefs/first-run.txt" 2>/dev/null && pass "the no is kept" || fail "the no isn't kept"

echo "== 5. hermitcrab a third time: not asked after the no"
DLL="$dll" /usr/bin/expect "$work/third.exp" | tee "$work/third.log"
failures=$((failures + $(grep -c '^FAIL' "$work/third.log")))

echo
if [ "$failures" -eq 0 ]; then echo "All passed."; else echo "$failures failed. Logs: $work"; fi
[ "$failures" -eq 0 ]
