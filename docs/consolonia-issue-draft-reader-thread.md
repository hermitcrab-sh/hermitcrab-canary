# Draft issue for Consolonia: the curses reader outlives the app and takes the next key

**A draft, not filed.** Finding 15 in `docs/consolonia-findings.md`. HermitCrab no longer needs
it fixed (the TUI runs as a child process that exits before any handoff), so this is for Consolonia's sake. A separate
`PauseIO` problem (it can't hand the terminal to a child process) is related and might go in the same
conversation, or be referenced from it.

Read against the `12.1.4.14-alpha.2913` package, decompiled; worth checking against `main` before posting. The repro
below is HermitCrab's, through a real pseudo-terminal; a minimal Consolonia app that closes and then calls
`Console.ReadLine()` should show the same, but I haven't built that one, and it would be the better repro to post.

---

## Title

`CursesConsole`: after the app closes, the input thread stays blocked in `wget_wch`, takes the next key, and puts the terminal back into curses mode

## What happens

An app built with `UseAutoDetectedConsole()` on macOS or Linux (so `CursesConsole`) closes, and the process goes on
using the terminal: it runs a command with the terminal (`brew`, `sudo`, `$EDITOR`) or reads a line from
`Console.In`. The first key typed after that doesn't reach the command:

- it's read by Consolonia's input thread, which is still blocked in `get_wch` from before the app closed;
- ncurses echoes it, because `RestoreConsole` turned `echo()` on, and the echo refreshes the screen, which takes the
  terminal back into program mode after `endwin()`: `ESC[?1049h`, a scroll region, `ESC[H ESC[2J`, with raw and
  `-onlcr` termios. The screen goes blank, and later output is stair-stepped.

Seen on macOS 26.6.2 (system ncurses 5.4) and Ubuntu 26.04 (ncurses 6.6), in a Native AOT build and in a JIT build.

## Steps (as measured)

1. Start the app in a terminal; close it with its lifetime's shutdown (`Close()` on the main window).
2. In the same process, run `sudo -v` with the terminal (stdin, stdout and stderr inherited), and type the password.
3. sudo gets all of the password but its first character. That character is echoed on the screen in clear, between
   sudo's own masking, and authentication fails.

With `Console.ReadLine()` instead of sudo: the first ↵ blanks the screen and returns nothing; only a second ↵ reaches
`ReadLine`. A `y` typed at a `[y/N]` question is lost, and the question reads No.

`sample` on macOS while it waits: a .NET thread pool worker in `wget_wch` → `_nc_wgetch` → `read`.

## What the source shows

- `FastBuffer.StartReading` runs `ReadInputFunction` on a thread pool thread, which calls `Curses.get_wch` with
  `timeout(-1)`, so it blocks in `read()` on the tty. The loop checks `Disposed` only after `get_wch` returns, so
  disposing the console doesn't stop it until a key arrives.
- `PauseIO` pushes a key with `unget_wch(1048601)`. That reaches a later `wgetch`, but it doesn't interrupt one already
  blocked in `read()`.
- `RestoreConsole` calls `Curses.echo()`, then `noraw()` and `endwin()`. With a `wgetch` still pending, the key it
  finally reads is echoed, and the echo's refresh undoes the `endwin()`.

## What would fix it

Either would do; both would be better:

1. Make the reader stoppable: read with a timeout (`timeout(50)` or `halfdelay`) and check `Disposed` each time round,
   or wait on the tty and a wake-up pipe together (`poll`) and call `get_wch` only when the tty is readable. Dispose
   then waits for the reader to finish before `RestoreConsole`.
2. In `RestoreConsole`, leave echo off (`noecho()`) while the reader may still be blocked. The terminal's own echo
   comes back with the termios `endwin()` restores, so ncurses' echo isn't needed after the app has closed.

A flush of pending input (`flushinp()` or `tcflush(TCIFLUSH)`) after stopping the reader would also drop anything it
had half-read.

## Workaround for apps that hand the terminal over

Run the Consolonia app in a child process and hand the terminal over from the parent once the child has exited: the
reader thread dies with the child. Pushing a byte with `ioctl(TIOCSTI)` to wake the reader works where TIOCSTI is
allowed, but recent Linux kernels can turn it off (`dev.tty.legacy_tiocsti=0`).
