#!/usr/bin/env python3
r"""HermitCrab's terminal pane driven through a real pty, its screen read back with pyte.

It runs COMMAND under zsh in a pty here at 156x42, answers DA and DSR as a terminal does, and takes steps:
wait:TEXT:SECS (exit 1, dumping the screen, if TEXT isn't on screen in time), gone:TEXT:SECS, key:ESCAPED (\r, \x10
for ^p, \x1b), type:TEXT (one key at a time), sleep:S and dump:LABEL. The raw output goes to ~/hc/last-raw.bin.
Used on a clean macOS 26.6.2 VM on 2026-12-05, with Homebrew, `brew install
chezmoi`, `pip install --user pyte`, and a spec repo in ~/hc/spec: `brew "hello"` (not installed) in the Brewfile and
hermitcrab.yaml, a .chezmoiscripts/run_onchange_before_install-packages.sh that runs `brew bundle`, and the library
setting desktop-createdesktop added with `dotnet run tests/e2e/tweak-undo.cs add ~/hc/spec desktop-createdesktop`.

Needs: pyte. Usage: tests/e2e/terminal-pane.py 'COMMAND' STEP...   (exit 0 pass, 1 fail)
COMMAND is 'eval "$(/opt/homebrew/bin/brew shellenv)"; HERMITCRAB_PREFS_DIR=~/hc/prefs ~/hc/bin/hermitcrab --source ~/hc/spec'.

Install hello from the Enter menu, in the pane (hello is the third row; ↵ opens its menu, f installs):
  'wait:[3] Items:60' 'sleep:8' 'key:3' 'key:j' 'key:j' 'wait:[4] hello:10' 'key:\r' 'wait:Install ·:10' 'key:f'
  'wait:Install hello:10' 'dump:during' 'wait:exited:300' 'dump:exited' 'key:\r' 'gone:exited:10'
Uninstall it, in the pane (Ok is collapsed: ↵ opens it): ... 'key:u' 'wait:Uninstall hello?:15' 'key:y'
  'wait:exited:120' 'key:\r' 'wait:Also remove hello from the spec?:60' 'key:n'
The same install handed over instead: HERMITCRAB_NO_PANE=1 before the command, then 'key:f'
  'wait:Press ↵ to go back to HermitCrab:300' 'key:\r' 'wait:[3] Items:60'
Install mise: 'key:,' 'sleep:3' 'key:k' 'key:i' 'wait:install:15' 'key:y' 'wait:exited:400' 'key:\r'
A sudo password in the pane, as a standard user whose sudo asks for one (the lease account's doesn't), on a setting
whose apply script runs sudo: "sudo -u hctest -H /bin/zsh -c '...hermitcrab --source /Users/hctest/spec'" (↵ past the
prerequisites) 'key:3' 'key:\r' 'key:f' 'wait:Password:30' 'type:PASSWORD' 'key:\r' 'wait:exited:60'
"""
import fcntl, os, pty, select, struct, sys, termios, time
import pyte

COLS, ROWS = 156, 42
screen = pyte.Screen(COLS, ROWS)
stream = pyte.ByteStream(screen)
raw = bytearray()

pid, fd = pty.fork()
if pid == 0:
    os.environ["TERM"] = "xterm-256color"
    os.environ["COLORTERM"] = "truecolor"
    os.execvp("/bin/zsh", ["/bin/zsh", "-c", sys.argv[1]])
fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", ROWS, COLS, 0, 0))


def pump(timeout):
    end = time.time() + timeout
    while True:
        left = end - time.time()
        if left <= 0:
            return
        r, _, _ = select.select([fd], [], [], min(left, 0.05))
        if not r:
            continue
        try:
            data = os.read(fd, 65536)
        except OSError:
            return
        if not data:
            return
        raw.extend(data)
        if b"\x1b[c" in data or b"\x1b[0c" in data:
            os.write(fd, b"\x1b[?62;22;52c")
        if b"\x1b[6n" in data:
            os.write(fd, b"\x1b[1;1R")
        stream.feed(data)


def text():
    return "\n".join(screen.display)


def dump(label):
    print(f"----- {label} -----")
    print("\n".join(line.rstrip() for line in screen.display).rstrip())
    print("-----")
    sys.stdout.flush()


def until(pred, secs, what):
    end = time.time() + secs
    while time.time() < end:
        pump(0.1)
        if pred():
            return
    dump(f"FAILED waiting for {what}")
    open(os.path.expanduser("~/hc/last-raw.bin"), "wb").write(raw)
    os.kill(pid, 9)
    sys.exit(1)


for step in sys.argv[2:]:
    kind, _, arg = step.partition(":")
    if kind == "wait":
        t, _, s = arg.rpartition(":")
        until(lambda: t in text(), float(s), repr(t))
        print(f"ok: saw {t!r}")
    elif kind == "gone":
        t, _, s = arg.rpartition(":")
        until(lambda: t not in text(), float(s), f"{t!r} to go")
        print(f"ok: {t!r} gone")
    elif kind == "key":
        os.write(fd, arg.encode().decode("unicode_escape").encode("latin-1"))
        pump(0.3)
    elif kind == "type":
        for ch in arg:
            os.write(fd, ch.encode())
            pump(0.05)
        pump(0.3)
    elif kind == "sleep":
        pump(float(arg))
    elif kind == "dump":
        pump(0.5)
        dump(arg)
open(os.path.expanduser("~/hc/last-raw.bin"), "wb").write(raw)
os.kill(pid, 9)
