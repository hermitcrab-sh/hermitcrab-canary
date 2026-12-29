#!/usr/bin/env python3
"""The TUI in a pseudo-terminal that behaves like a GUI terminal: it resizes during startup and answers queries.

tmux does neither, so tests/e2e/tui-smoke.sh can't see bugs that need them: the TUI crashed at startup in Ghostty on
2026-11-01 (SIGWINCH during startup) while every tmux run passed. This needs no window or desktop.

It starts `hermitcrab` in a throwaway HOME, resizes it for the first two seconds, answers the device attributes
and kitty queries, and passes if the TUI is still running, and has drawn its screen, after a few seconds; q must
then quit it.

Usage: tests/e2e/tui-answering-terminal.py path/to/hermitcrab.dll   or   path/to/hermitcrab (a Native AOT publish)
(exit 0 pass, 1 fail)
"""
import fcntl
import os
import pty
import re
import select
import shutil
import signal
import struct
import sys
import tempfile
import termios
import time

# What a modern terminal answers. Each query is matched in what the TUI writes.
ANSWERS = [
    (b"\x1b[?u", b"\x1b[?0u"),                         # kitty keyboard flags
    (b"\x1b[c", b"\x1b[?62;22;52c"),                   # primary device attributes
    (b"\x1b[0c", b"\x1b[?62;22;52c"),
    (b"\x1b[6n", b"\x1b[1;1R"),                        # cursor position
]
KITTY_GRAPHICS_QUERY = re.compile(rb"\x1b_G[^\x1b]*i=(\d+)[^\x1b]*\x1b\\")


def main(app):
    home = tempfile.mkdtemp(prefix="hermitcrab-answering-")
    env = dict(os.environ, HOME=home, HERMITCRAB_PREFS_DIR=os.path.join(home, "prefs"),
               TERM="xterm-256color", COLORTERM="truecolor", TERM_PROGRAM="ghostty")
    env.pop("TMUX", None)
    pid, fd = pty.fork()
    if pid == 0:
        # An empty spec repo is enough: the bug is in starting up, and the welcome screen proves it drew.
        args = ["--source", os.path.join(home, "no-such-repo")]
        command = ["dotnet", app] if app.endswith(".dll") else [app]
        os.execvpe(command[0], command + args, env)

    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 42, 156, 0, 0))
    started = time.time()
    resizes = 0
    seen = bytearray()
    answered = set()
    prompts = set()
    status = None
    quit_at = time.time() + 6
    deadline = quit_at + 6
    quit_sent = False
    try:
        while time.time() < deadline:
            # A GUI terminal settles its window size while the program starts, so the program gets SIGWINCH
            # during startup; a tmux session is already at its final size and never sends one.
            if time.time() - started < 2.0:
                resizes += 1
                fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", 42 - resizes % 2, 156, 0, 0))
            ready, _, _ = select.select([fd], [], [], 0.01 if time.time() - started < 2.0 else 0.1)
            if ready:
                try:
                    data = os.read(fd, 65536)
                except OSError:
                    data = b""
                if not data:
                    break
                seen += data
                for query, answer in ANSWERS:
                    if query in data:
                        answered.add(query)
                        os.write(fd, answer)
                for match in KITTY_GRAPHICS_QUERY.finditer(data):
                    answered.add(b"kitty-graphics")
                    os.write(fd, b"\x1b_Gi=" + match.group(1) + b";OK\x1b\\")
                # On a machine without HermitCrab's prerequisites (a clean Mac) the host offers to install them first:
                # no, then Enter to open the TUI anyway. The TUI starts only then, so the resizes and the quit start
                # again from there.
                text = seen.decode("utf-8", "replace")
                for prompt, answer in (("[y/N]", b"n\r"), ("Press ↵ to open HermitCrab", b"\r")):
                    if prompt in text and prompt not in prompts:
                        prompts.add(prompt)
                        os.write(fd, answer)
                        started = time.time()
                        quit_at = started + 6
                        deadline = quit_at + 6
            done, code = os.waitpid(pid, os.WNOHANG)
            if done:
                status = code
                break
            if not quit_sent and time.time() >= quit_at:
                os.write(fd, b"q")
                quit_sent = True
        # The pty closes as the app exits, a moment before the process can be reaped: give it until the deadline.
        while status is None and time.time() < deadline:
            done, code = os.waitpid(pid, os.WNOHANG)
            if done:
                status = code
            else:
                time.sleep(0.05)
    finally:
        if status is None:
            os.kill(pid, signal.SIGKILL)
            os.waitpid(pid, 0)
        shutil.rmtree(home, ignore_errors=True)

    text = seen.decode("utf-8", "replace")
    names = sorted(a.decode("latin1").replace("\x1b", "ESC") for a in answered)
    print(f"queries answered: {names}")
    crashed = "Unhandled exception" in text
    failures = []
    if crashed:
        failures.append("crashed:\n" + text[text.index("Unhandled exception"):][:900])
    if not answered:
        failures.append("no query was seen, so this run proved nothing")
    if not crashed and "HermitCrab" not in text and "spec repo" not in text.replace("\x1b", ""):
        failures.append("never drew its screen")
    if not quit_sent:
        failures.append("it exited before q was sent")
    elif status is None:
        failures.append("q didn't quit it")
    for failure in failures:
        print("FAIL ", failure)
    print("PASS" if not failures else f"{len(failures)} FAILED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
