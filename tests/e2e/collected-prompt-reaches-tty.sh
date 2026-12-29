#!/usr/bin/env bash
# Does a password prompt still reach the terminal from an installer whose output HermitCrab collects? Installs nothing.
#
# The prerequisite step runs `sudo -v` with the terminal and every installer after it with its output collected for the
# screen and the log (CliRunner.RunAsync with a line listener, stdin closed). sudo, and anything else that asks for a
# password, asks on /dev/tty, the controlling terminal, which a collected child keeps; sudo's cached password is keyed to
# that terminal too. This runs a fake installer that asks on /dev/tty through HermitCrab's own CliRunner, inside a pty
# from script(1), types an answer there, and checks the prompt reached the terminal, the answer reached the installer,
# and the installer's controlling terminal is the pty.
#
# Needs: macOS or Linux, the .NET 10 SDK, script(1). Takes about ten seconds once built.
# Usage: tests/e2e/collected-prompt-reaches-tty.sh
set -uo pipefail

repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

cat > "$work/check.cs" <<EOF
#:project $repo/src/HermitCrab.Engine
using HermitCrab.Engine.Processes;

var fake = """
    printf 'fake installer: some output\n'
    printf 'Password (fake, on /dev/tty): ' > /dev/tty
    IFS= read -r answer < /dev/tty
    printf 'fake installer: read [%s] from the terminal\n' "\$answer"
    printf 'fake installer: its controlling tty is %s\n' "\$(ps -o tty= -p \$\$)"
    """;
var run = await CliRunner.RunAsync("/bin/sh", null, ["-c", fake], timeout: TimeSpan.FromSeconds(20),
    onLine: line => Console.WriteLine(\$"[collected] {line}"));
Console.WriteLine(\$"[exit {run.ExitCode}]");
EOF

(cd "$work" && dotnet build check.cs -v q -nologo > "$work/build.log" 2>&1) || { cat "$work/build.log"; echo "FAIL: build"; exit 1; }

# The answer is typed once the prompt has had time to appear; BSD and util-linux script take their arguments differently.
if script --version >/dev/null 2>&1; then
  (sleep 6; printf 'typed-secret\n'; sleep 5) | (cd "$work" && script -q -c "dotnet run check.cs" "$work/tty.typescript") > /dev/null 2>&1
else
  (sleep 6; printf 'typed-secret\n'; sleep 5) | (cd "$work" && script -q "$work/tty.typescript" dotnet run check.cs) > /dev/null 2>&1
fi
screen="$(tr -d '\r' < "$work/tty.typescript")"
printf '%s\n' "$screen"

failures=0
check() { if eval "$2"; then echo "ok    $1"; else echo "FAIL  $1"; failures=$((failures + 1)); fi; }
check "the prompt reached the terminal, not the collected output" \
  'grep -q "Password (fake, on /dev/tty)" <<< "$screen" && ! grep -q "\[collected\].*Password" <<< "$screen"'
check "the answer typed in the terminal reached the installer" 'grep -q "read \[typed-secret\] from the terminal" <<< "$screen"'
check "the installer's controlling terminal is the pty" 'grep -Eq "controlling tty is (tty|pts/)" <<< "$screen"'
check "it exited 0" 'grep -q "\[exit 0\]" <<< "$screen"'
exit $((failures > 0))
