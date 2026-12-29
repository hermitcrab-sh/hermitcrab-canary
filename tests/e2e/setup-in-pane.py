#!/usr/bin/env python3
"""The TUI's "Set up this machine", run in its terminal pane through a real pty, its screen read back with pyte.

It builds a throwaway spec repo in a temp folder (its own HOME and prefs: nothing outside it is written but Homebrew's
packages): two Brewfile packages not yet installed (hello, tree) and a package script named the old way, so setup asks
to rename it; a dotfile with a different copy already in HOME, so setup asks to replace it; and a setting whose apply
script runs `sudo -k` and then sudo, so a real password prompt comes up in the pane. Then two runs of hermitcrab:

1. stop: S, every y/N answered y, and at the sudo password prompt ^] and y. The pane says it is stopping and then
   exited, the status line says it failed, nothing of the run is left running (chezmoi, brew, sudo, --run-in-pane),
   closing the pane says it stopped, and the TUI loads again with the setting still not applied.
2. full: S again, every y/N answered y, the password typed into the pane. The output streams while the caption says
   running; the caption and the status line then say exited 0 / Done; closing the pane reloads the TUI with setup's own
   summary. Afterwards chezmoi has nothing left to apply, both packages are installed, the dotfile and the setting's
   marker are the repo's, and nothing is left running.

Throughout, the password is never on screen, and never in anything written to the pty.

Run it as a standard user whose sudo asks for a password (the lease account's doesn't), with its password in
HC_E2E_PASSWORD; first used on a clean macOS 26.6.2 VM on 2026-12-05 as `hctest`,
made with `sysadminctl -addUser hctest -password ...`, `hctest ALL=(ALL) ALL` in /etc/sudoers.d/hctest, and
/opt/homebrew chowned to it so its brew bundle can install.

Needs: chezmoi, git and Homebrew on the PATH, and pyte (`pip3 install --user pyte`). macOS.
Usage: HC_E2E_PASSWORD=... python3 -u tests/e2e/setup-in-pane.py path/to/hermitcrab < /dev/null   (exit 0 pass, 1 fail)
It stops itself after HC_E2E_TIMEOUT seconds (480), saying where it was.
"""
import fcntl
import os
import pty
import select
import signal
import struct
import subprocess
import sys
import tempfile
import termios
import time
import traceback

import pyte

ANSWERS = [(b"\x1b[c", b"\x1b[?62;22;52c"), (b"\x1b[0c", b"\x1b[?62;22;52c"), (b"\x1b[6n", b"\x1b[1;1R")]
COLS, ROWS = 156, 42
PACKAGES = ["hello", "tree"]
DOTFILE = ".hc-e2e-rc"
REPO_DOTFILE = "# from the spec repo\nexport HC_E2E=repo\n"
LOCAL_DOTFILE = "# edited on this machine\nexport HC_E2E=local\n"
MARKER = ".hc-e2e-sudo-done"
STOP = "\x1d"   # ^]
# What setup asks on the first run; every y/N it asks is answered y.
QUESTIONS = ["Rename them, so packages install first?", "Start one in the repo with just this line?",
             "with the repo's version?", "Run chezmoi apply for all of it?"]
LEFT_RUNNING = r"chezmoi|brew bundle|sudo /usr/bin/true|--run-in-pane"
# Both runs take about a minute and a half on a VM, with Homebrew's downloads; past this the script stops itself.
TIME_LIMIT = int(os.environ.get("HC_E2E_TIMEOUT", "480"))


def fixture(folder):
    home = os.path.join(folder, "home")
    spec = os.path.join(folder, "spec")
    os.makedirs(os.path.join(spec, ".chezmoiscripts"))
    os.makedirs(home)
    os.makedirs(os.path.join(folder, "prefs"))
    files = {
        ".chezmoiignore": "hermitcrab.yaml\nBrewfile\nfleet/**\n",
        "Brewfile": "".join(f'brew "{p}"\n' for p in PACKAGES),
        "dot_" + DOTFILE[1:]: REPO_DOTFILE,
        # Named as repos drafted before ScriptOrder were: setup offers to make it run_onchange_before_.
        ".chezmoiscripts/run_onchange_install-packages.sh":
            '#!/bin/sh\nset -e\necho "e2e: installing packages"\nbrew bundle --no-upgrade --file="$CHEZMOI_SOURCE_DIR/Brewfile"\n',
        ".chezmoiscripts/run_onchange_after_e2e-sudo.sh":
            '#!/bin/sh\nset -e\nsudo -k\necho "e2e: sudo next"\nsudo /usr/bin/true\ntouch "$HOME/' + MARKER + '"\necho "e2e: sudo done"\n',
        "hermitcrab.yaml": "items:\n"
            + "".join(f"  - id: {p}\n    kind: package\n    backend: brew\n" for p in PACKAGES)
            + f"  - id: {DOTFILE}\n    kind: dotfile\n    path: ~/{DOTFILE}\n"
            + "  - id: e2e-sudo\n    kind: setting\n"
            + f'    check: test -f "$HOME/{MARKER}"\n'
            + "    apply: .chezmoiscripts/run_onchange_after_e2e-sudo.sh\n"
            + "    expected: the marker file exists\n",
    }
    for name, text in files.items():
        path = os.path.join(spec, name)
        with open(path, "w") as f:
            f.write(text)
        if name.endswith(".sh"):
            os.chmod(path, 0o755)
    git = ["git", "-c", "user.name=e2e", "-c", "user.email=e2e@example.com"]
    subprocess.run(["git", "init", "-q"], cwd=spec, check=True)
    subprocess.run(["git", "add", "-A"], cwd=spec, check=True)
    subprocess.run(git + ["commit", "-qm", "fixture"], cwd=spec, check=True)
    with open(os.path.join(home, DOTFILE), "w") as f:
        f.write(LOCAL_DOTFILE)
    return home, spec


class Tui:
    """hermitcrab in a pty, read through pyte. Every byte written to it is kept, to check the password never is."""

    def __init__(self, hermitcrab, spec, env, password):
        self.pid, self.fd = pty.fork()
        if self.pid == 0:
            os.execvpe(hermitcrab, [hermitcrab, "--source", spec], env)
        fcntl.ioctl(self.fd, termios.TIOCSWINSZ, struct.pack("HHHH", ROWS, COLS, 0, 0))
        self.screen = pyte.Screen(COLS, ROWS)
        self.stream = pyte.ByteStream(self.screen)
        self.status = None
        self.password = password
        self.raw = bytearray()
        self.password_drawn = False

    def exited(self):
        if self.status is None:
            done, code = os.waitpid(self.pid, os.WNOHANG)
            if done:
                self.status = code
        return self.status is not None

    def pump(self, seconds):
        end = time.time() + seconds
        while time.time() < end and not self.exited():
            if select.select([self.fd], [], [], 0.02)[0]:
                try:
                    data = os.read(self.fd, 65536)
                except OSError:
                    return
                self.raw.extend(data)
                self.stream.feed(data)
                for question, answer in ANSWERS:
                    if question in data:
                        os.write(self.fd, answer)
                if self.password in self.shown():
                    self.password_drawn = True

    def shown(self):
        return "\n".join(line.rstrip() for line in self.screen.display)

    def wait(self, text, seconds=30):
        return self.wait_for(lambda: text in self.shown(), repr(text), seconds)

    def wait_for(self, pred, what, seconds):
        end = time.time() + seconds
        while time.time() < end and not self.exited():
            self.pump(0.2)
            if pred():
                return True
        print(f"MISS {what}\n{self.shown().rstrip()}")
        return False

    def key(self, text):
        os.write(self.fd, text.encode())
        self.pump(0.4)

    def type(self, text):
        for ch in text:
            os.write(self.fd, ch.encode())
            self.pump(0.05)

    def snap(self, label):
        print(f"--- {label} ---\n{self.shown().rstrip()}\n")

    def close(self):
        """Kill it and reap it without blocking. The pty's master is closed first: a process whose output nobody reads
        can't finish exiting (macOS drains the tty on close), and a blocking waitpid then hangs the script for good."""
        self.pump(1)
        if not self.exited():
            os.kill(self.pid, signal.SIGKILL)
        os.close(self.fd)
        end = time.time() + 10
        while not self.exited() and time.time() < end:
            time.sleep(0.1)
        if not self.exited():
            print(f"WARN pid {self.pid} still hadn't exited 10 s after SIGKILL")


def pending_question(tui):
    """The pane's question that ends in an unanswered [y/N], if any (an answered one ends in `[y/N] y`), with the line
    above it, which a long question wraps from."""
    rows = [line.strip().strip("│").strip() for line in tui.screen.display]
    for i, text in enumerate(rows):
        if text.endswith("[y/N]"):
            return (rows[i - 1] if i > 0 else "") + text
    return None


def answer_until(tui, until, answered, seconds):
    """Answer each of setup's y/N questions y as it comes up, until `until` is on screen. False if it never is."""
    end = time.time() + seconds
    while time.time() < end and not tui.exited():
        tui.pump(0.2)
        if (q := pending_question(tui)) is not None:
            tui.pump(0.5)
            tui.snap(f"asked: {q}")
            tui.key("y\r")
            answered.append(q)
            tui.wait_for(lambda: pending_question(tui) != q, "the answer to show", 10)
        if until in tui.shown():
            return True
    print(f"MISS {until!r}\n{tui.shown().rstrip()}")
    return False


def left_running(user):
    out = subprocess.run(["pgrep", "-lf", "-u", user, LEFT_RUNNING], capture_output=True, text=True).stdout
    return [line for line in out.splitlines() if "pgrep" not in line]


def start_setup(tui):
    ok = tui.wait("LOCAL", 90)
    if ok:
        tui.pump(5)   # the first check settles
        tui.key("S")
        ok = tui.wait("Setting up this machine in the pane. ^] stops it.", 20)
        tui.snap("setup started")
    return ok


def run_stop(hermitcrab, spec, env, user, password):
    print("===== stop: ^] at the password prompt =====")
    tui = Tui(hermitcrab, spec, env, password)
    answered = []
    checks = []
    ok = start_setup(tui)
    ok = ok and answer_until(tui, "Password:", answered, 300)
    if ok:
        tui.snap("the password prompt")
        tui.key(STOP)
        ok = tui.wait("stop it? y stops it", 10)
        tui.snap("asked to stop")
    if ok:
        tui.key("y")
        ok = tui.wait_for(lambda: "exited " in tui.shown() and "↵ closes" in tui.shown(), "the pane to say exited", 30)
        tui.snap("stopped")
    shown = tui.shown()
    checks.append(("the status line says it failed, with the exit code", "Failed, exit " in shown and "esc closes the pane." in shown))
    tui.pump(1)
    checks.append(("nothing of the run is left running", left_running(user) == []))
    if ok:
        tui.key("\r")
        ok = tui.wait("LOCAL", 60)
        tui.pump(5)
        tui.snap("after closing the stopped pane")
        shown = tui.shown()
        checks.append(("the TUI says it stopped", "It stopped with exit code" in shown or "It was stopped before it finished." in shown))
    tui.close()
    checks.insert(0, ("the TUI went through every step", ok))
    checks.append(("each of setup's questions was asked in the pane", all(any(q in a for a in answered) for q in QUESTIONS)))
    checks.append(("the setting wasn't applied", not os.path.exists(os.path.join(env["HOME"], MARKER))))
    checks.append(("the password was never on screen", not tui.password_drawn))
    checks.append(("the password was never written to the pty", password.encode() not in tui.raw))
    print(f"     answered: {answered}; left running: {left_running(user)}")
    return checks


def run_full(hermitcrab, spec, env, user, password):
    print("===== full: every question answered, the password typed in the pane =====")
    tui = Tui(hermitcrab, spec, env, password)
    answered = []
    checks = []
    ok = start_setup(tui)
    ok = ok and answer_until(tui, "Password:", answered, 300)
    if ok:
        shown = tui.shown()
        # Still running, with the apply's output in the pane above the prompt.
        checks.append(("the output streams while the caption says running", "e2e: sudo next" in shown and "running" in shown and "exited " not in shown))
        tui.snap("the password prompt")
        tui.type(password)
        tui.key("\r")
        ok = tui.wait_for(lambda: "exited " in tui.shown() and "↵ closes" in tui.shown(), "the pane to say exited", 300)
        tui.pump(1)
        tui.snap("exited")
    shown = tui.shown()
    checks.append(("the script ran past sudo", "e2e: sudo done" in shown))
    checks.append(("the caption says exited 0", "exited 0 · ↵ closes" in shown))
    checks.append(("the status line says done", "Done, exit 0. ↵ or esc closes the pane." in shown))
    checks.append(("nothing of the run is left running", left_running(user) == []))
    if ok:
        tui.key("\r")
        ok = tui.wait("LOCAL", 60)
        tui.pump(5)
        tui.snap("after closing the pane")
        shown = tui.shown()
        checks.append(("the TUI reloads with setup's summary", "Set up. " in shown))
        checks.append(("the TUI no longer offers to set the machine up", "Set up this machine" not in shown))
    tui.close()
    checks.insert(0, ("the TUI went through every step", ok))
    checks.append(("the apply question was asked and answered", any("Run chezmoi apply for all of it?" in a for a in answered)))
    checks.append(("the password was never on screen", not tui.password_drawn))
    checks.append(("the password was never written to the pty", password.encode() not in tui.raw))
    print(f"     answered: {answered}; left running: {left_running(user)}")
    return checks


def timed_out(signum, frame):
    print(f"FAIL the whole run took longer than {TIME_LIMIT} s (HC_E2E_TIMEOUT); stopped where it was:")
    traceback.print_stack(frame)
    os._exit(1)


def main(hermitcrab):
    sys.stdout.reconfigure(line_buffering=True)
    signal.signal(signal.SIGALRM, timed_out)
    signal.alarm(TIME_LIMIT)
    password = os.environ.get("HC_E2E_PASSWORD", "")
    if not password:
        sys.exit("Set HC_E2E_PASSWORD to this user's password.\n\n" + __doc__)
    if subprocess.run(["sudo", "-k", "-n", "/usr/bin/true"], capture_output=True).returncode == 0:
        sys.exit("This user's sudo asks for no password, so no prompt would come up: run as a standard user whose does.")
    user = subprocess.run(["id", "-un"], capture_output=True, text=True).stdout.strip()
    folder = tempfile.mkdtemp(prefix="hc-setup-in-pane-")
    home, spec = fixture(folder)
    env = dict(os.environ, HOME=home, TERM="xterm-256color", COLORTERM="truecolor",
               HERMITCRAB_PREFS_DIR=os.path.join(folder, "prefs"))
    env.pop("HC_E2E_PASSWORD")
    print(f"fixture in {folder}")

    checks = run_stop(hermitcrab, spec, env, user, password)
    checks += run_full(hermitcrab, spec, env, user, password)

    chezmoi = ["chezmoi", "--source", spec, "--no-tty"]
    status = subprocess.run(chezmoi + ["status"], env=env, capture_output=True, text=True)
    verify = subprocess.run(chezmoi + ["verify"], env=env, capture_output=True, text=True)
    installed = subprocess.run(["brew", "list", "--formula", "-1"], capture_output=True, text=True).stdout.split()
    with open(os.path.join(home, DOTFILE)) as f:
        dotfile = f.read()
    checks += [
        ("chezmoi has nothing left to apply", status.returncode == 0 and status.stdout.strip() == ""),
        ("chezmoi verify passes", verify.returncode == 0),
        ("both packages are installed", all(p in installed for p in PACKAGES)),
        ("the dotfile is the repo's", dotfile == REPO_DOTFILE),
        ("the setting's marker is there", os.path.exists(os.path.join(home, MARKER))),
        ("the package script was renamed to run first",
         os.path.exists(os.path.join(spec, ".chezmoiscripts", "run_onchange_before_install-packages.sh"))),
    ]
    for name, passed in checks:
        print(f"{'ok  ' if passed else 'FAIL'} {name}")
    print(f"     chezmoi status {status.stdout.strip()!r} {status.stderr.strip()!r}; verify {verify.returncode}")
    passed = all(passed for _, passed in checks)
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1])))
