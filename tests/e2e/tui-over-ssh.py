#!/usr/bin/env python3
"""The TUI on another machine through a real SSH session, read back as a screen.

It runs the remote command under `ssh -tt` in a pty here, rebuilds the screen with pyte, and checks that the TUI
draws and shows the SSH badge, follows window-size changes both ways, opens and closes Help, and quits on q. The
remote command must start `hermitcrab` against a fixture (tests/e2e/tui-fixture.ps1 or tui-fixture.sh), with
HOME (and USERPROFILE on Windows) and HERMITCRAB_PREFS_DIR pointing into it. First used against a Windows 11
arm64 machine on 2026-11-07.

Needs: key-based ssh to the target (BatchMode), and pyte (`pip install pyte`).
Usage: tests/e2e/tui-over-ssh.py user@host 'remote command'   (exit 0 pass, 1 fail)
  e.g. tests/e2e/tui-over-ssh.py user@mac-laptop.local 'pwsh -NoProfile -File C:\\Users\\me\\hc-run.ps1'
"""
import fcntl
import os
import pty
import select
import signal
import struct
import sys
import termios
import time

import pyte

# What a modern terminal answers; the TUI asks for device attributes and the cursor position.
ANSWERS = [(b"\x1b[c", b"\x1b[?62;22;52c"), (b"\x1b[0c", b"\x1b[?62;22;52c"), (b"\x1b[6n", b"\x1b[1;1R")]


def main(target, command):
    env = dict(os.environ, TERM="xterm-256color")
    pid, fd = pty.fork()
    if pid == 0:
        os.execvpe("ssh", ["ssh", "-tt", "-o", "BatchMode=yes", target, command], env)

    screen = pyte.Screen(156, 42)
    stream = pyte.ByteStream(screen)
    raw = bytearray()
    status = None

    def size(rows, cols):
        screen.resize(rows, cols)
        fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))

    def exited():
        nonlocal status
        if status is None:
            done, code = os.waitpid(pid, os.WNOHANG)
            if done:
                status = code
        return status is not None

    def pump(seconds):
        end = time.time() + seconds
        while time.time() < end and not exited():
            if select.select([fd], [], [], 0.02)[0]:
                try:
                    data = os.read(fd, 65536)
                except OSError:
                    data = b""
                if not data:
                    # The pty closes as ssh exits, a moment before the process can be reaped.
                    time.sleep(0.05)
                    continue
                raw.extend(data)
                stream.feed(data)
                for query, answer in ANSWERS:
                    if query in data:
                        os.write(fd, answer)

    def shown():
        return "\n".join(line.rstrip() for line in screen.display)

    def wait_for(text, seconds, absent=False):
        end = time.time() + seconds
        while time.time() < end and not exited():
            pump(0.2)
            if (text in shown()) != absent:
                return True
        return False

    size(42, 156)
    results = []
    check = lambda name, ok: results.append((name, ok))
    try:
        check("draws its panes", wait_for("[3] Items", 45))
        check("shows the SSH badge", wait_for("\n SSH ", 5))
        size(24, 80)
        check("narrow layout after resizing to 80x24", wait_for("f fix · : cmd · ? keys · c edit", 8))
        size(42, 156)
        check("three panes again after resizing back", wait_for("[1] States", 8))
        os.write(fd, b"?")
        check("? opens Help", wait_for("─ Keys ─", 5))
        os.write(fd, b"\x1b")
        check("Esc closes Help", wait_for("─ Keys ─", 5, absent=True))
        os.write(fd, b"q")
        # While a check is still running (slow package managers), q asks first and a second q quits.
        if wait_for("Press q again", 2):
            print("note  a check was still running, so q asked first")
            os.write(fd, b"q")
        end = time.time() + 10
        while time.time() < end and not exited():
            pump(0.2)
        check("q quits", exited())
    finally:
        if not exited():
            os.kill(pid, signal.SIGKILL)
            os.waitpid(pid, 0)

    crashed = b"Unhandled exception" in raw
    check("no crash", not crashed)
    for name, ok in results:
        print(("ok    " if ok else "FAIL  ") + name)
    failed = [name for name, ok in results if not ok]
    if failed:
        print("---- screen at the end ----")
        print(shown())
    print("PASS" if not failed else f"{len(failed)} FAILED")
    return 1 if failed else 0


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    sys.exit(main(sys.argv[1], sys.argv[2]))
