#!/usr/bin/env python3
"""Every key typed during a terminal handoff reaches the handoff, not the TUI that closed for it.

It runs hermitcrab in a pty here against a one-item spec repo it makes in a temp folder, opens the Spec view (]), and
presses e on its file, with $EDITOR a script that asks for a line, reads it and echoes it back. It types a line there and
checks the script got all of it, and that the TUI came back afterwards. Before the TUI ran as a child process, Consolonia's reader thread, still blocked in read() after
the TUI closed, took the first character: the script read "ello there", and the screen went blank. First used on clean
macOS 26.6.2 and Ubuntu 26.04 VMs on 2026-12-05.

Needs: git, and pyte (`pip install pyte`). macOS or Linux.
Usage: tests/e2e/tui-handoff-keys.py path/to/hermitcrab   (exit 0 pass, 1 fail)
"""
import fcntl
import os
import pty
import re
import select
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
TYPED = "hello there"

EDITOR = """#!/bin/sh
printf 'HANDOFF-START\\n'
printf 'typed: '
read line
printf 'GOT[%s]\\n' "$line"
"""


def fixture(folder):
    spec = os.path.join(folder, "spec")
    os.makedirs(spec)
    os.makedirs(os.path.join(folder, "prefs"))
    with open(os.path.join(spec, "hermitcrab.yaml"), "w") as f:
        f.write("items:\n  - id: jq\n    kind: package\n    backend: mise\n")
    git = ["git", "-c", "user.name=e2e", "-c", "user.email=e2e@example.com"]
    subprocess.run(["git", "init", "-q"], cwd=spec, check=True)
    subprocess.run(["git", "add", "-A"], cwd=spec, check=True)
    subprocess.run(git + ["commit", "-qm", "fixture"], cwd=spec, check=True)
    editor = os.path.join(folder, "editor.sh")
    with open(editor, "w") as f:
        f.write(EDITOR)
    os.chmod(editor, 0o755)
    return spec, editor


def main(hermitcrab):
    folder = tempfile.mkdtemp(prefix="hc-handoff-")
    spec, editor = fixture(folder)
    env = dict(os.environ, TERM="xterm-256color", EDITOR=editor, HERMITCRAB_PREFS_DIR=os.path.join(folder, "prefs"))
    env.pop("VISUAL", None)
    pid, fd = pty.fork()
    if pid == 0:
        os.execvpe(hermitcrab, [hermitcrab, "--source", spec], env)
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 42, 156, 0, 0))

    screen = pyte.Screen(156, 42)
    stream = pyte.ByteStream(screen)
    raw = bytearray()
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
                raw.extend(data)
                stream.feed(data)
                for question, answer in ANSWERS:
                    if question in data:
                        os.write(fd, answer)

    def shown():
        return "\n".join(line.rstrip() for line in screen.display)

    def wait(text, seconds):
        end = time.time() + seconds
        while time.time() < end and not exited():
            pump(0.2)
            if text in shown():
                return True
        print(f"MISS {text!r}\n{shown().rstrip()}")
        return False

    def key(text):
        os.write(fd, text.encode())
        pump(0.3)

    ok = wait("[3] Items", 60)
    if ok:
        pump(6)  # the first check settles; keys before then can land on a screen that's about to change
        key("]")
        ok = wait("e edit", 15)
    if ok:
        key("e")
        ok = wait("typed:", 30)
    if ok:
        key(TYPED + "\r")
        ok = wait("Back from", 30)
    pump(1)
    if not exited():
        os.kill(pid, signal.SIGKILL)
        os.waitpid(pid, 0)

    text = raw.decode("utf-8", "replace")
    got = re.search(r"GOT\[(.*?)\]", text)
    checks = [
        ("the TUI came back after the handoff", ok),
        (f"the handoff read {TYPED!r} whole", got is not None and got.group(1) == TYPED),
    ]
    for name, passed in checks:
        print(f"{'ok  ' if passed else 'FAIL'} {name}")
    if got is not None and got.group(1) != TYPED:
        print(f"     the handoff read {got.group(1)!r}")
    passed = all(passed for _, passed in checks)
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1])))
