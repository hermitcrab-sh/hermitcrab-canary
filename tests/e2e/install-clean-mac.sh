#!/bin/bash
# End-to-end test of the one-line installer (install/install.sh) on a CLEAN Mac: nothing but the OS. It installs into
# ~/.local/bin and adds a line to ~/.zshrc, so run it only on a throwaway VM, never on a
# machine you use.
#
# What it does, against HermitCrab's GitHub Releases (or HERMITCRAB_RELEASE_BASE), piping the installer into sh as `curl ... | sh` would:
#   1. With no terminal: asserts it exits 0, installs ~/.local/bin/hermitcrab, which reports the expected version, and
#      puts ~/.local/bin on PATH in ~/.zshrc, which a new login zsh then finds.
#   2. Again: asserts it upgrades in place and doesn't add the PATH line twice.
#   3. In a terminal (expect): answers y to its question, which opens HermitCrab from the pipe; asserts its
#      prerequisites screen when they're missing (declining them) and then the TUI's first-run screen, answering the
#      TUI's terminal queries as a real terminal does; q must quit it with exit 0.
#
# Needs: macOS, curl, expect (both in /usr/bin), network access.
# Env:   HERMITCRAB_RELEASE_BASE   a folder URL holding the archives and SHA256SUMS, instead of the latest release
#        HERMITCRAB_EXPECT_VERSION the version step 1 must install (default: whatever is newest)
# Usage: tests/e2e/install-clean-mac.sh [path/to/install.sh]   (exit 0 pass, 1 fail)
set -uo pipefail

installer=${1:-$(cd "$(dirname "$0")/../.." && pwd)/install/install.sh}
bin="$HOME/.local/bin/hermitcrab"
failures=0
pass() { echo "PASS: $*"; }
fail() {
    echo "FAIL: $*"
    failures=$((failures + 1))
}

[ "$(uname -s)" = Darwin ] || { echo "macOS only." >&2; exit 1; }
[ -f "$installer" ] || { echo "No installer at $installer." >&2; exit 1; }
export SHELL=/bin/zsh TERM=xterm-256color

echo "== 1. Piped install, not asking"
# HERMITCRAB_SETUP=0 keeps it from asking when this runs in a terminal.
cat "$installer" | HERMITCRAB_SETUP=0 sh 2>&1 | tee /tmp/hc-install-1.log
status=${PIPESTATUS[1]}
if [ "$status" -eq 0 ]; then pass "installer exited 0"; else fail "installer exited $status"; fi
version=$("$bin" --version 2>&1) && pass "$bin runs: $version" || fail "$bin doesn't run: $version"
case "$version" in "hermitcrab ${HERMITCRAB_EXPECT_VERSION:-}"*) pass "version is ${HERMITCRAB_EXPECT_VERSION:-the newest}" ;; *) fail "expected hermitcrab ${HERMITCRAB_EXPECT_VERSION:-}, got $version" ;; esac
lines=$(grep -c '^export PATH="$HOME/.local/bin:$PATH"$' "$HOME/.zshrc" 2>/dev/null)
[ "$lines" = 1 ] && pass "~/.zshrc puts ~/.local/bin on PATH" || fail "~/.zshrc has the PATH line $lines times"
found=$(env -i HOME="$HOME" USER="$USER" TERM="$TERM" /bin/zsh -l -i -c 'command -v hermitcrab && hermitcrab --version' 2>&1)
case "$found" in "$bin"*hermitcrab*) pass "a new login zsh finds hermitcrab" ;; *) fail "a new login zsh: $found" ;; esac

echo "== 2. Again: upgrade in place"
cat "$installer" | HERMITCRAB_SETUP=0 sh >/tmp/hc-install-2.log 2>&1 && pass "re-run exited 0" || fail "re-run: $(cat /tmp/hc-install-2.log)"
lines=$(grep -c 'Added by the HermitCrab installer' "$HOME/.zshrc")
[ "$lines" = 1 ] && pass "the PATH line wasn't added twice" || fail "the PATH line is in ~/.zshrc $lines times"

echo "== 3. In a terminal: y opens HermitCrab"
expect_script=$(mktemp -t hc-install-e2e)
trap 'rm -f "$expect_script"' EXIT
cat >"$expect_script" <<'EOF'
set timeout 60
log_user 0
spawn -noecho sh -c "cat \"$env(INSTALLER)\" | sh"
stty rows 40 columns 120 < $spawn_out(slave,name)
expect {
    -ex {[y/N]} { puts "PASS: the installer asked on the terminal"; send "y\r" }
    timeout { puts "FAIL: no question from the installer"; exit 1 }
}
# One loop: the prerequisites screen comes only when they're missing, and the only [y/N] left is its question.
# "spec repo" is the TUI's, not the prerequisites screen's ("chezmoi" is in both).
set n 0
expect {
    "What HermitCrab needs first" { puts "PASS: HermitCrab's prerequisites screen, from the pipe"; exp_continue }
    -ex {[y/N]} { send "n\r"; exp_continue }
    -ex "anyway." { send "\r"; exp_continue }
    -ex "\033\[6n" { incr n; if {$n == 1} { send "\033\[1;1R" } else { send "\033\[1;3R" }; exp_continue }
    -ex "\033\[14t" { send "\033\[4;800;1200t"; exp_continue }
    -re {\033\[\?([0-9]+)\$p} { send "\033\[?$expect_out(1,string);2\$y"; exp_continue }
    -ex "\033\[c" { send "\033\[?62;22c"; exp_continue }
    "spec repo" { puts "PASS: the TUI drew its first-run screen" }
    timeout { puts "FAIL: no first-run screen"; exit 1 }
    eof { puts "FAIL: HermitCrab ended before its first-run screen"; exit 1 }
}
after 1500
send "q"
expect {
    eof { }
    timeout { puts "FAIL: q didn't quit"; exit 1 }
}
catch wait result
set code [lindex $result 3]
if {$code == 0} { puts "PASS: HermitCrab exited 0" } else { puts "FAIL: HermitCrab exited $code"; exit 1 }
EOF
INSTALLER="$installer" /usr/bin/expect "$expect_script" | tee /tmp/hc-install-3.log
status=${PIPESTATUS[0]}
failures=$((failures + $(grep -c '^FAIL' /tmp/hc-install-3.log)))
[ "$status" -eq 0 ] || grep -q '^FAIL' /tmp/hc-install-3.log || fail "expect exited $status"

echo
if [ "$failures" -eq 0 ]; then echo "All passed."; else echo "$failures failed."; fi
[ "$failures" -eq 0 ]
