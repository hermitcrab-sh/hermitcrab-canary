#!/usr/bin/env python3
"""A lone Esc closes the ^p palette well under a second (docs/consolonia-findings.md, finding 3).

ncurses waits ESCDELAY ms after an ESC byte to see whether a sequence follows, 1000 by default. Consolonia sets 50 since
12.1.4.21, unless ESCDELAY is set. This runs hermitcrab in a pty here against a one-item spec folder it makes in a temp
folder, with no ESCDELAY of its own, opens the palette with ^p, sends a lone ESC and times how long the palette takes to
leave the screen, several times. It passes when the slowest is under LIMIT_MS. With ncurses' default delay that can't
pass; the limit is well above ^p's own time to open the palette, which it prints too. On a clean macOS 26.6.2 VM
(2026-12-05, 20 Escs each) a lone Esc took a median 112 ms at Consolonia's 50 and 94.5 ms with ESCDELAY=25, against
34 to 95 ms for ^p.

Needs: pyte (`pip install pyte`). macOS or Linux.
Usage: tests/e2e/tui-esc-delay.py path/to/hermitcrab [ESCDELAY]   (exit 0 pass, 1 fail)
With ESCDELAY, hermitcrab starts with it set, as a person's own would be, to compare delays.
"""
import fcntl
import os
import pty
import re
import select
import shutil
import signal
import struct
import subprocess
import sys
import tempfile
import termios
import time

import pyte

# What a modern terminal answers; the TUI asks for device attributes and the cursor position.
ANSWERS = [(b"\x1b[c", b"\x1b[?62;22;52c"), (b"\x1b[0c", b"\x1b[?62;22;52c"), (b"\x1b[6n", b"\x1b[1;1R")]
PALETTE = re.compile(r"\b\d+ of \d+\b")  # the palette's "6 of 41"
TRIES = 5
LIMIT_MS = 600


def fixture(folder):
    spec = os.path.join(folder, "spec")
    os.makedirs(spec)
    os.makedirs(os.path.join(folder, "prefs"))
    with open(os.path.join(spec, "hermitcrab.yaml"), "w") as f:
        f.write("items:\n  - id: jq\n    kind: package\n    backend: mise\n")
    # A repo when git works; a clean Mac's git is only the Command Line Tools stub, and the palette doesn't need one.
    if subprocess.run(["git", "--version"], capture_output=True).returncode == 0:
        git = ["git", "-c", "user.name=e2e", "-c", "user.email=e2e@example.com"]
        subprocess.run(["git", "init", "-q"], cwd=spec, check=True)
        subprocess.run(["git", "add", "-A"], cwd=spec, check=True)
        subprocess.run(git + ["commit", "-qm", "fixture"], cwd=spec, check=True)
    return spec


def main(hermitcrab, escdelay=None):
    folder = tempfile.mkdtemp(prefix="hc-esc-")
    spec = fixture(folder)
    env = dict(os.environ, TERM="xterm-256color", HERMITCRAB_PREFS_DIR=os.path.join(folder, "prefs"))
    env.pop("ESCDELAY", None)
    if escdelay is not None:
        env["ESCDELAY"] = escdelay
    pid, fd = pty.fork()
    if pid == 0:
        os.execvpe(hermitcrab, [hermitcrab, "--source", spec], env)
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 42, 156, 0, 0))

    screen = pyte.Screen(156, 42)
    stream = pyte.ByteStream(screen)
    status = [None]

    def exited():
        if status[0] is None:
            done, code = os.waitpid(pid, os.WNOHANG)
            if done:
                status[0] = code
        return status[0] is not None

    def pump(seconds, step=0.02):
        end = time.time() + seconds
        while time.time() < end and not exited():
            if select.select([fd], [], [], step)[0]:
                try:
                    data = os.read(fd, 65536)
                except OSError:
                    return
                stream.feed(data)
                for question, answer in ANSWERS:
                    if question in data:
                        os.write(fd, answer)

    def shown():
        return "\n".join(line.rstrip() for line in screen.display)

    def until(predicate, seconds):
        """Pump until predicate(screen) holds; the time it took in ms, or None."""
        start = time.monotonic()
        end = start + seconds
        while time.monotonic() < end and not exited():
            pump(0.005, step=0.002)
            if predicate(shown()):
                return (time.monotonic() - start) * 1000
        return None

    timings, opens = [], []
    answered = set()

    def opened(s):
        # On a machine without HermitCrab's prerequisites (a clean Mac), the host offers to install them first: no, and
        # then Enter to open HermitCrab anyway.
        for prompt, answer in (("[y/N]", b"n\r"), ("Press ↵ to open HermitCrab", b"\r")):
            if prompt in s and prompt not in answered:
                answered.add(prompt)
                os.write(fd, answer)
        return "[3] Items" in s

    ok = until(opened, 60) is not None
    if not ok:
        print(f"MISS the TUI\n{shown()}")
    if ok:
        pump(6)  # the first check settles; keys before then can land on a screen that's about to change
        ok = not PALETTE.search(shown())
        if not ok:
            print(f"the screen matches the palette pattern before ^p\n{shown()}")
    for _ in range(TRIES if ok else 0):
        os.write(fd, b"\x10")  # ^p
        took = until(lambda s: PALETTE.search(s) is not None, 10)
        if took is None:
            print(f"MISS the palette\n{shown()}")
            ok = False
            break
        opens.append(took)
        pump(0.5)
        os.write(fd, b"\x1b")
        took = until(lambda s: PALETTE.search(s) is None, 5)
        if took is None:
            print(f"MISS the palette closing\n{shown()}")
            ok = False
            break
        timings.append(took)
        pump(0.5)

    if not exited():
        os.kill(pid, signal.SIGKILL)
        os.waitpid(pid, 0)
    shutil.rmtree(folder, ignore_errors=True)

    # ^p involves no ESC: how long the TUI takes to answer a key and redraw, the floor under the Esc timings.
    print(f"ESCDELAY: {escdelay or 'not set'}")
    print("^p to palette shown (ms):          " + ", ".join(f"{t:.0f}" for t in opens))
    print("lone Esc to palette closed (ms):   " + ", ".join(f"{t:.0f}" for t in timings))
    passed = ok and len(timings) == TRIES and max(timings) < LIMIT_MS
    if timings:
        print(f"median {sorted(timings)[len(timings) // 2]:.0f} ms, slowest {max(timings):.0f} ms, limit {LIMIT_MS} ms")
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1]), sys.argv[2] if len(sys.argv) == 3 else None))
