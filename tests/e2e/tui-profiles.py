#!/usr/bin/env python3
"""Switching this machine's profile and adding one to the repo, from Settings, against a real chezmoi.

It makes a throwaway HOME and spec repo in a temp folder: a config template asking "Which profile is this machine"
(standard, minimal-dev) and an email address, a Brewfile.<profile> each, committed. chezmoi init answers standard. Then it runs hermitcrab in a
pty there and, in Settings, picks minimal-dev on the profile row (↵, 2, y), and checks chezmoi data says minimal-dev with the email unchanged,
the status bar and the items show the new profile's Brewfile, and nothing was installed (brew isn't run to install,
chezmoi apply isn't run). Then it adds a profile, kiosk, on "Add a profile", and checks the template changed only by
` "kiosk"`, uncommitted, with no Brewfile.kiosk, and that the picker offers it. Nothing outside the temp folder is
touched: HOME points there, so chezmoi's config is its own. First used on a clean macOS 26 VM on 2026-12-05.

Needs: chezmoi and git on the PATH, and pyte (`pip install pyte`). macOS or Linux.
Usage: tests/e2e/tui-profiles.py path/to/hermitcrab   (exit 0 pass, 1 fail)
"""
import fcntl
import json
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

import pyte

ANSWERS = [(b"\x1b[c", b"\x1b[?62;22;52c"), (b"\x1b[0c", b"\x1b[?62;22;52c"), (b"\x1b[6n", b"\x1b[1;1R")]
QUESTION = "Which profile is this machine"
# The email question is there because changing the profile has chezmoi ask every question again (--prompt): HermitCrab
# answers it with this machine's value, and it must come through unchanged.
EMAIL = "e2e@example.com"
TEMPLATE = (
    '{{- $email := promptStringOnce . "email" "Email address" -}}\n'
    '{{- $profile := promptChoiceOnce . "profile" "' + QUESTION + '" (list "standard" "minimal-dev") -}}\n'
    "[data]\n"
    "    profile = {{ $profile | quote }}\n"
    "    email = {{ $email | quote }}\n"
)
UP, DOWN = "k", "j"


def fixture(folder):
    home = os.path.join(folder, "home")
    spec = os.path.join(folder, "spec")
    os.makedirs(home)
    os.makedirs(spec)
    os.makedirs(os.path.join(folder, "prefs"))
    files = {
        ".chezmoi.toml.tmpl": TEMPLATE,
        ".chezmoiignore": "hermitcrab.yaml\nBrewfile\nBrewfile.*\n",
        "hermitcrab.yaml": "items: []\n",
        "Brewfile": 'brew "git"\n',
        "Brewfile.standard": 'brew "cowsay"\n',
        "Brewfile.minimal-dev": 'brew "sl"\n',
    }
    for name, text in files.items():
        with open(os.path.join(spec, name), "w") as f:
            f.write(text)
    git = ["git", "-c", "user.name=e2e", "-c", "user.email=e2e@example.com"]
    subprocess.run(["git", "init", "-q"], cwd=spec, check=True)
    subprocess.run(["git", "add", "-A"], cwd=spec, check=True)
    subprocess.run(git + ["commit", "-qm", "fixture"], cwd=spec, check=True)
    return home, spec


def main(hermitcrab):
    folder = tempfile.mkdtemp(prefix="hc-profiles-")
    home, spec = fixture(folder)
    env = dict(os.environ, HOME=home, TERM="xterm-256color", HERMITCRAB_PREFS_DIR=os.path.join(folder, "prefs"))
    chezmoi = ["chezmoi", "--source", spec, "--no-tty"]
    subprocess.run(chezmoi + ["init", "--promptChoice", f"{QUESTION}=standard", "--promptString", f"Email address={EMAIL}"], env=env, check=True)

    def data(key):
        out = subprocess.run(chezmoi + ["data", "--format=json"], env=env, capture_output=True, text=True)
        return json.loads(out.stdout).get(key) if out.returncode == 0 else f"(chezmoi data failed: {out.stderr.strip()})"

    def profile():
        return data("profile")

    before = profile()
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

    def shown():
        return "\n".join(line.rstrip() for line in screen.display)

    def wait(text, seconds=30):
        end = time.time() + seconds
        while time.time() < end and not exited():
            pump(0.2)
            if text in shown():
                return True
        print(f"MISS {text!r}\n{shown().rstrip()}")
        return False

    def key(text):
        os.write(fd, text.encode())
        pump(0.4)

    def snap(label):
        print(f"--- {label} ---\n{shown().rstrip()}\n")

    def settings_end(up):
        key(",")
        if not wait("Add a profile", 20):
            return False
        for _ in range(20):   # past the last row: the list stops there
            key(DOWN)
        for _ in range(up):
            key(UP)
        return True

    checks = []
    ok = wait("standard profile", 90)
    if ok:
        pump(8)   # the first check settles
        ok = settings_end(1) and wait("↵ switch", 10)
    if ok:
        key("\r")
        ok = wait("standard · this machine's", 10)
        snap("the picker")
    if ok:
        key("2")
        ok = wait("Make this machine the minimal-dev profile?", 10)
        snap("the question")
        checks.append(("the question names what stops and starts", "Stops checking cowsay; starts checking sl." in shown()))
    if ok:
        key("y")
        ok = wait("This machine is the minimal-dev profile now.", 60)
        pump(3)
        snap("after the switch")
        checks.append(("the status bar shows the new profile", "minimal-dev profile" in shown()))
        checks.append(("the new profile's package is listed", " sl" in shown()))
    switched = profile()
    email = data("email")
    if ok:
        ok = settings_end(0)
    if ok:
        key("\r")
        pump(1)
        key("kiosk\r")
        ok = wait("Added the kiosk profile to .chezmoi.toml.tmpl.", 60)
        pump(2)
        snap("after adding kiosk")
    if ok:
        # Settings opens again on its first general row: down to the end, then up to the profile.
        for _ in range(20):
            key(DOWN)
        key(UP)
        ok = wait("↵ switch", 10)
    if ok:
        key("\r")
        ok = wait("minimal-dev · this machine's", 10)
        pump(1)
        snap("the picker after adding kiosk")
        checks.append(("the picker offers kiosk", any("3" in l and "kiosk" in l and "Added" not in l for l in screen.display)))
        key("\x1b")
    pump(1)
    if not exited():
        os.kill(pid, signal.SIGKILL)
        os.waitpid(pid, 0)

    with open(os.path.join(spec, ".chezmoi.toml.tmpl")) as f:
        template = f.read()
    # The launch check writes this machine's fleet file, which saving leaves out too.
    git_status = subprocess.run(["git", "status", "--porcelain", "--", ".", ":!fleet"], cwd=spec, capture_output=True, text=True).stdout
    try:
        brew_list = subprocess.run(["brew", "list", "--formula"], capture_output=True, text=True).stdout.split()
    except FileNotFoundError:
        brew_list = []   # no Homebrew here at all, so nothing can have been installed with it
    checks = [
        ("chezmoi had standard before", before == "standard"),
        ("the TUI went through every step", ok),
        *checks,
        ("chezmoi data says minimal-dev after the switch", switched == "minimal-dev"),
        ("the other question's answer came through the switch", email == EMAIL),
        ("the template changed only by the new choice",
         template == TEMPLATE.replace('"minimal-dev")', '"minimal-dev" "kiosk")')),
        ("only the template is uncommitted", git_status.strip() == "M .chezmoi.toml.tmpl"),
        ("no Brewfile.kiosk was made", not os.path.exists(os.path.join(spec, "Brewfile.kiosk"))),
        ("nothing was installed (sl, cowsay)", "sl" not in brew_list and "cowsay" not in brew_list),
    ]
    for name, passed in checks:
        print(f"{'ok  ' if passed else 'FAIL'} {name}")
    print(f"     chezmoi profile before {before!r}, after {switched!r}; git status {git_status.strip()!r}")
    passed = all(passed for _, passed in checks)
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1])))
