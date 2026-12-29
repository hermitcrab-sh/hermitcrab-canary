#!/usr/bin/env python3
"""Keys a terminal's terminfo doesn't define do nothing, and ESC + Space doesn't crash (docs/consolonia-findings.md,
findings 2 and 3).

Under TERM=tmux-256color, Consolonia delivers Shift+End (ESC [ 1 ; 2 F) and Shift+F5 (ESC [ 15 ; 2 ~) as loose typed
keys, and LeakedEscapeFilter has to drop them. This runs hermitcrab in a raw pty here (no tmux) against a one-item spec
folder it makes in a temp folder, opens the ^p palette, sends both keys' bytes and checks the query box is still empty;
then types a letter there to show typed keys do reach it. Then, on the status screen, it sends ESC + Space in one write
(Alt+Space) and ESC then Space 20 ms apart, which crashed Consolonia before 12.1.4.21, and checks the TUI is still up.

Needs: pyte (`pip install pyte`). macOS or Linux.
Usage: tests/e2e/tui-leaked-keys.py path/to/hermitcrab [TERM]   (TERM defaults to tmux-256color; exit 0 pass, 1 fail)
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

ANSWERS = [(b"\x1b[c", b"\x1b[?62;22;52c"), (b"\x1b[0c", b"\x1b[?62;22;52c"), (b"\x1b[6n", b"\x1b[1;1R")]
PALETTE = re.compile(r"\b\d+ of \d+\b")  # the palette's "6 of 41"
EMPTY_QUERY = "Search commands"
LEAKS = [("Shift+End", b"\x1b[1;2F"), ("Shift+F5", b"\x1b[15;2~")]


def fixture(folder):
    spec = os.path.join(folder, "spec")
    os.makedirs(spec)
    os.makedirs(os.path.join(folder, "prefs"))
    with open(os.path.join(spec, "hermitcrab.yaml"), "w") as f:
        f.write("items:\n  - id: jq\n    kind: package\n    backend: mise\n")
    if subprocess.run(["git", "--version"], capture_output=True).returncode == 0:
        git = ["git", "-c", "user.name=e2e", "-c", "user.email=e2e@example.com"]
        subprocess.run(["git", "init", "-q"], cwd=spec, check=True)
        subprocess.run(["git", "add", "-A"], cwd=spec, check=True)
        subprocess.run(git + ["commit", "-qm", "fixture"], cwd=spec, check=True)
    return spec


def main(hermitcrab, term):
    folder = tempfile.mkdtemp(prefix="hc-leaks-")
    spec = fixture(folder)
    env = dict(os.environ, TERM=term, HERMITCRAB_PREFS_DIR=os.path.join(folder, "prefs"))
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

    def pump(seconds):
        end = time.time() + seconds
        while time.time() < end and not exited():
            if select.select([fd], [], [], 0.02)[0]:
                try:
                    data = os.read(fd, 65536)
                except OSError:
                    return
                stream.feed(data)
                for question, answer in ANSWERS:
                    if question in data:
                        os.write(fd, answer)

    def send(data):
        # Writing to a TUI that has gone would block once the pty's buffer fills, so stop and say so instead.
        if exited():
            raise SystemExit(f"FAIL  the TUI exited (wait status {status[0]})\n{shown()}")
        os.write(fd, data)

    def shown():
        return "\n".join(line.rstrip() for line in screen.display)

    def until(predicate, seconds):
        end = time.time() + seconds
        while time.time() < end and not exited():
            pump(0.02)
            if predicate(shown()):
                return True
        return False

    answered = set()

    def opened(s):
        for prompt, answer in (("[y/N]", b"n\r"), ("Press ↵ to open HermitCrab", b"\r")):
            if prompt in s and prompt not in answered:
                answered.add(prompt)
                os.write(fd, answer)
        return "[3] Items" in s

    results = []

    def check(what, ok):
        results.append(ok)
        print(("ok    " if ok else "FAIL  ") + what)
        if not ok:
            print("\n".join("      | " + line for line in shown().splitlines()))

    check(f"TERM={term}: the TUI opens", until(opened, 60))
    pump(6)  # the first check settles

    send(b"\x10")  # ^p
    check("^p opens the palette with an empty query", until(lambda s: PALETTE.search(s) and EMPTY_QUERY in s, 10))
    for name, data in LEAKS:
        send(data)
        pump(0.6)  # past LeakedEscapeFilter's window and its timer's tick
        check(f"{name} types nothing into the query", PALETTE.search(shown()) is not None and EMPTY_QUERY in shown())
    send(b"q")
    check("a typed letter does reach the query", until(lambda s: EMPTY_QUERY not in s, 3))
    send(b"\x1b")
    check("Esc closes the palette", until(lambda s: PALETTE.search(s) is None, 5))
    pump(0.5)

    send(b"\x1b ")
    pump(1)
    send(b"\x1b")
    time.sleep(0.02)
    send(b" ")
    pump(1.5)
    check("ESC + Space, together and 20 ms apart: still running", not exited() and "[3] Items" in shown())

    if not exited():
        os.kill(pid, signal.SIGKILL)
        # Close the pty first: a process exiting with output still queued for it waits for someone to read it.
        os.close(fd)
        os.waitpid(pid, 0)
    shutil.rmtree(folder, ignore_errors=True)
    passed = all(results)
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1]), sys.argv[2] if len(sys.argv) == 3 else "tmux-256color"))
