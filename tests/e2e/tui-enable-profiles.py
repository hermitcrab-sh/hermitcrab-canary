#!/usr/bin/env python3
"""Turning profiles on from Settings' "Enable profiles", against a real chezmoi, in two repos that have none.

1. template: a spec repo whose .chezmoi.toml.tmpl has [data] (an email) and [diff], but no profile question; chezmoi
   init has written the config from it.
2. config: a spec repo with no config template, and a chezmoi.toml written by hand: a [diff] pager, a [merge] whose args
   are chezmoi's own templates ({{ .Destination }}), and an email under [data].

In each it runs hermitcrab in a pty, and in Settings: "Enable profiles", ↵ alone (standard), i to see what it writes,
y. Then it checks that chezmoi data says standard; that the template is the old one (or the config) with exactly the
question and `profile = …` added; that the config was backed up as it was; that only the template is uncommitted; that
the picker shows standard; and that "Add a profile" adds work. Then it runs a later `chezmoi init` and checks that the
hand-written settings survive it, the merge args still as written, and the profile kept. Nothing outside the temp
folder is touched: HOME points there, so chezmoi's config is its own. First used on a clean macOS 26 VM on 2026-12-05.

Needs: chezmoi, git and Homebrew (HermitCrab asks for it before it opens) on the PATH, and pyte (`pip install pyte`). macOS or Linux.
Usage: tests/e2e/tui-enable-profiles.py path/to/hermitcrab   (exit 0 pass, 1 fail)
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
QUESTION = '{{- $profile := promptChoiceOnce . "profile" "Which profile is this machine" (list "standard") }}\n'
ENTRY = "    profile = {{ $profile | quote }}\n"
EMAIL = "e2e@example.com"
TEMPLATE = '[data]\n    email = "' + EMAIL + '"\n\n[diff]\n    pager = "cat"\n'
CONFIG = (
    "# Written by hand.\n"
    "[diff]\n"
    '    pager = "cat"\n'
    "\n"
    "[merge]\n"
    '    command = "vimdiff"\n'
    '    args = ["-d", "{{ .Destination }}", "{{ .Source }}"]\n'
    "\n"
    "[data]\n"
    '    email = "' + EMAIL + '"\n'
)
UP, DOWN = "k", "j"


def fixture(folder, template):
    home = os.path.join(folder, "home")
    spec = os.path.join(folder, "spec")
    os.makedirs(home)
    os.makedirs(spec)
    os.makedirs(os.path.join(folder, "prefs"))
    files = {".chezmoiignore": "hermitcrab.yaml\n", "hermitcrab.yaml": "items: []\n"}
    if template is not None:
        files[".chezmoi.toml.tmpl"] = template
    for name, text in files.items():
        with open(os.path.join(spec, name), "w") as f:
            f.write(text)
    git = ["git", "-c", "user.name=e2e", "-c", "user.email=e2e@example.com"]
    subprocess.run(["git", "init", "-q"], cwd=spec, check=True)
    subprocess.run(["git", "add", "-A"], cwd=spec, check=True)
    subprocess.run(git + ["commit", "-qm", "fixture"], cwd=spec, check=True)
    return home, spec


class Tui:
    """hermitcrab in a pty, read through pyte."""

    def __init__(self, hermitcrab, spec, env):
        self.pid, self.fd = pty.fork()
        if self.pid == 0:
            os.execvpe(hermitcrab, [hermitcrab, "--source", spec], env)
        fcntl.ioctl(self.fd, termios.TIOCSWINSZ, struct.pack("HHHH", 42, 156, 0, 0))
        self.screen = pyte.Screen(156, 42)
        self.stream = pyte.ByteStream(self.screen)
        self.status = None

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
                self.stream.feed(data)
                for question, answer in ANSWERS:
                    if question in data:
                        os.write(self.fd, answer)

    def shown(self):
        return "\n".join(line.rstrip() for line in self.screen.display)

    def wait(self, text, seconds=30):
        end = time.time() + seconds
        while time.time() < end and not self.exited():
            self.pump(0.2)
            if text in self.shown():
                return True
        print(f"MISS {text!r}\n{self.shown().rstrip()}")
        return False

    def key(self, text):
        os.write(self.fd, text.encode())
        self.pump(0.4)

    def snap(self, label):
        print(f"--- {label} ---\n{self.shown().rstrip()}\n")

    def end(self, up=0):
        for _ in range(20):   # past the last row: the list stops there
            self.key(DOWN)
        for _ in range(up):
            self.key(UP)

    def close(self):
        self.pump(1)
        if not self.exited():
            os.kill(self.pid, signal.SIGKILL)
            os.waitpid(self.pid, 0)


def run_case(hermitcrab, case):
    print(f"===== {case} =====")
    folder = tempfile.mkdtemp(prefix=f"hc-enable-{case}-")
    home, spec = fixture(folder, TEMPLATE if case == "template" else None)
    env = dict(os.environ, HOME=home, TERM="xterm-256color", HERMITCRAB_PREFS_DIR=os.path.join(folder, "prefs"))
    chezmoi = ["chezmoi", "--source", spec, "--no-tty"]
    config_file = os.path.join(home, ".config", "chezmoi", "chezmoi.toml")
    if case == "template":
        subprocess.run(chezmoi + ["init"], env=env, check=True)
    else:
        os.makedirs(os.path.dirname(config_file))
        with open(config_file, "w") as f:
            f.write(CONFIG)
    with open(config_file) as f:
        config_before = f.read()

    def data():
        out = subprocess.run(chezmoi + ["data", "--format=json"], env=env, capture_output=True, text=True)
        return json.loads(out.stdout) if out.returncode == 0 else {"error": out.stderr.strip()}

    before = data().get("profile")
    tui = Tui(hermitcrab, spec, env)
    checks = []
    ok = tui.wait("LOCAL", 90)
    if ok:
        tui.pump(5)   # the first check settles
        tui.key(",")
        ok = tui.wait("Enable profiles", 20)
    if ok:
        tui.end()
        tui.key("\r")
        tui.pump(1)
        tui.key("\r")   # nothing typed: standard
        ok = tui.wait("Enable profiles, with this machine as standard?", 30)
        tui.snap("the question")
    if ok:
        tui.key("i")
        tui.pump(1)
        tui.snap("the question's details")
        shown = tui.shown()
        checks.append(("the details show the question line it adds", "promptChoiceOnce . \"profile\"" in shown))
        if case == "config":
            checks.append(("the details name the email as this machine's value", f'email = "{EMAIL}"' in shown))
        tui.key("y")
        ok = tui.wait("Profiles are on: this machine is the standard profile", 60)
        tui.pump(2)
        tui.snap("after enabling")
    after = data()
    if ok:
        # Settings opens again on its first general row; the profile row is just above "Add a profile", the last.
        tui.end(up=1)
        ok = tui.wait("↵ switch", 10)
    if ok:
        tui.key("\r")
        ok = tui.wait("standard · this machine's", 10)
        tui.snap("the picker")
        tui.key("\x1b")
    if ok:
        tui.end()
        tui.key("\r")
        tui.pump(1)
        tui.key("work\r")
        ok = tui.wait("Added the work profile to .chezmoi.toml.tmpl.", 60)
        tui.pump(2)
    if ok:
        tui.end(up=1)
        ok = tui.wait("↵ switch", 10)
    if ok:
        tui.key("\r")
        ok = tui.wait("standard · this machine's", 10)
        tui.snap("the picker after adding work")
        checks.append(("the picker offers work", any("2" in l and "work" in l and "Added" not in l for l in tui.screen.display)))
        tui.key("\x1b")
    tui.close()

    template_file = os.path.join(spec, ".chezmoi.toml.tmpl")
    template = open(template_file).read() if os.path.exists(template_file) else None
    backup = config_file + ".before-hermitcrab"
    backed_up = open(backup).read() if os.path.exists(backup) else None
    git_status = subprocess.run(["git", "status", "--porcelain", "--", ".", ":!fleet"], cwd=spec, capture_output=True, text=True).stdout.strip()

    # A later init, as on any machine with the repo: the hand-written settings and the profile come through it.
    reinit = subprocess.run(chezmoi + ["init"], env=env, capture_output=True, text=True)
    dumped = subprocess.run(chezmoi + ["dump-config", "--format=json"], env=env, capture_output=True, text=True)
    config = json.loads(dumped.stdout) if dumped.returncode == 0 else {}
    with open(config_file) as f:
        config_after = f.read()

    if case == "template":
        made = QUESTION + "[data]\n" + ENTRY + '    email = "' + EMAIL + '"\n\n[diff]\n    pager = "cat"\n'
        expected_status = "M .chezmoi.toml.tmpl"
    else:
        escaped = CONFIG.replace('"{{ .Destination }}", "{{ .Source }}"', '"{{ "{{" }} .Destination {{ "}}" }}", "{{ "{{" }} .Source {{ "}}" }}"')
        made = QUESTION + escaped.replace("[data]\n", "[data]\n" + ENTRY)
        expected_status = "?? .chezmoi.toml.tmpl"
    checks = [
        ("chezmoi had no profile before", before is None),
        ("the TUI went through every step", ok),
        *checks,
        ("chezmoi data says standard after", after.get("profile") == "standard"),
        ("the email came through", after.get("email") == EMAIL),
        ("the template is exactly the old text plus the question and profile, then work",
         template == made.replace('(list "standard")', '(list "standard" "work")')),
        ("the config was backed up as it was", backed_up == config_before),
        ("only the template is uncommitted", git_status == expected_status),
        ("a later chezmoi init succeeds", reinit.returncode == 0),
        ("the profile survives it", data().get("profile") == "standard"),
        ("the hand-written pager survives it", config.get("diff", {}).get("pager") == "cat"),
    ]
    if case == "config":
        checks += [
            ("the merge command survives it", config.get("merge", {}).get("command") == "vimdiff"),
            ("the merge args are still chezmoi's own templates", config.get("merge", {}).get("args") == ["-d", "{{ .Destination }}", "{{ .Source }}"]),
            ("the comment written by hand is still in the config", "# Written by hand." in config_after),
        ]
    for name, passed in checks:
        print(f"{'ok  ' if passed else 'FAIL'} {name}")
    print(f"     git status {git_status!r}; init: {reinit.stderr.strip()!r}\n     config after init:\n{config_after}")
    return all(passed for _, passed in checks)


def main(hermitcrab):
    results = [run_case(hermitcrab, case) for case in ("template", "config")]
    passed = all(results)
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    sys.exit(main(os.path.abspath(sys.argv[1])))
