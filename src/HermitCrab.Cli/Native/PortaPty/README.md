# Porta.Pty's native shim, linked into the binary

`porta_pty.c` is Porta.Pty's native shim, from https://github.com/tomlm/Porta.Pty at tag `2.2.4` (commit
5fd8cc38428b345e252327bf6b438bee6c6a62a6, `src/Porta.Pty.Native/porta_pty.c`), **with two HermitCrab changes**: the fork-safe spawn (below) and five macOS
stubs for 2.2.6's Linux-only exports.
HermitCrab.Tui now references Porta.Pty 2.2.6, whose macOS code calls only the 14 exports this copy has, with the same
signatures and `PTY_SPAWN_CLEAR_ENV` flag: 2.2.6's new exports (`pty_spawn_gated_ready`, `pty_request_ready`,
`pty_check_ready`, `pty_release_exec`, `pty_deny_exec`) are used on Linux only, and its `pty_spawn_ex` changed only
inside, taking up the same fork-safety idea as the change below. Their managed declarations are still compiled into
the macOS Native AOT binary, and linking `libporta_pty` statically needs every symbol, so the end of the file adds the
five as stubs with 2.2.6's signatures that fail with `ENOSYS` (`#if !defined(__linux__)`). Check the exports again
before the next Porta.Pty bump: `dotnet publish src/HermitCrab.Cli -c Release -r osx-arm64` fails at the link on any
that's missing. MIT, with two notices, Microsoft's (in the file's header, kept) and Tom
Laird-McConnell's (Porta.Pty's LICENSE), both reproduced in `LICENSE` beside it. It does the `forkpty()` and `exec` in C,
so no managed code runs in the forked child.

## How our copy differs from 2.2.4

2.2.4's forked child called `getenv`, `setenv` and `unsetenv` to build its environment (TERM, then each `KEY=VALUE`
given, an empty value unsetting), then `execvp`, whose `PATH` search allocates. None of those is async-signal-safe, and
the child of a multithreaded process (any .NET process) may call only async-signal-safe functions until it execs:
`setenv` takes libc's environment lock and may `malloc`, so if another thread held either lock at the moment of
`fork`, the child waits for ever and the spawn hangs before the program starts. (cubic's review of #34; John decided to
fix our copy, 2026-12-05.)

Our copy prepares everything in the parent, before `fork` (`pty_build_env`, `pty_build_candidates`,
`pty_build_sh_argv`):

- the child's environment array: the parent's `environ`, then `TERM=xterm-256color` if it has no TERM, then each
  `KEY=VALUE` of `envp` in order, an empty value removing the key, as 2.2.4's `setenv` calls did; with
  `PTY_SPAWN_CLEAR_ENV`, `envp` itself, as before. This reads the live `environ`, so a host that changes its native
  environment from other threads should pass a complete environment with `PTY_SPAWN_CLEAR_ENV` (.NET's
  `Environment.SetEnvironmentVariable` never touches `environ` on Unix);
- every path `execvp` would try, in order, in one allocation: the file itself when it names a `/`, otherwise the file in
  each element of that environment's `PATH` (`_PATH_DEFPATH` without one), an empty element becoming `./file`, since
  the child has already `chdir`'d to the working directory. Nothing is checked in the parent;
- the `/bin/sh` argv for `execvp`'s fallback when the kernel won't run a file (`ENOEXEC`), its path slot left for the
  child to fill.

The child then only resets signal dispositions and the mask, marks or closes inherited descriptors, `chdir`s and tries
the candidates with `execve` as `execvp` does (`pty_exec_candidates`, allocation-free): `ENOEXEC` hands the file to
`/bin/sh`; `EACCES` is remembered and the search goes on; `ENOENT`, `ENOTDIR`, `ESTALE`, `ENODEV` and `ETIMEDOUT` move to
the next; anything else stops with that error. With nothing run it exits with `EACCES` if it saw one, else the last
error. So a script whose interpreter is missing falls through to a later `PATH` entry, a directory exits 13 (EACCES), and
a program that isn't there forks and exits 2 (ENOENT), all as with `execvp`.

The changes are marked "HermitCrab change" in the source. On macOS it exports the package dylib's 14 `_pty_*`
functions plus the five stubs, 19 in all. Apart from the marked changes (the stubs at the end of the file included),
the file is Porta.Pty's branch `fork-safe-spawn` at commit c9b7e0e (John's PR there; the first attempt, 82b78aa, chose one candidate in the parent with `stat`/`access` and
didn't preserve `execvp`, as Copilot's review found).

## How it's built

The NuGet package ships the shim as `runtimes/osx-*/native/libporta_pty.dylib`. `PortaPty.targets` replaces that with
this source, in two ways.

For a Native AOT publish to `osx-arm64` or `osx-x64` (imported by HermitCrab.Cli.csproj), so the tool stays one file:

- compiles this file with clang for the link's own target triple (`arm64-apple-macos12.0`, `x86_64-apple-macos12.0`)
  into `obj/.../porta_pty/libporta_pty.a`;
- puts that archive on the native link line through `LinkerArg`. It is added to `NativeLibrary` too, but only so
  `LinkNative`'s up-to-date check sees it: ILCompiler copies `NativeLibrary` into `LinkerArg` in `SetupOSSpecificProps`,
  before the archive can exist (it needs that target's `$(TargetTriple)`), so `NativeLibrary` alone never reaches the
  linker;
- names `libporta_pty` in `DirectPInvoke`, so the AOT compiler binds Porta.Pty's `[DllImport("libporta_pty")]` calls at
  link time instead of loading a library at run time;
- drops `libporta_pty.dylib` from the publish output, and so from the RID tool package.

For every other build on a Mac (Debug, `dotnet run`, and HermitCrab.Tui.Tests, which imports the targets too), which
loads a dylib at run time: builds this file as a universal dylib and copies it over the package's wherever the build
put that. So the tests run the same shim the AOT binary links (`PortaPtyShimTests` checks it's ours).

Porta.Pty loads the library only through those `DllImport`s (no `NativeLibrary.Load`; its one import resolver is for
`conpty.dll` on Windows), so nothing else looks for the package's dylib.

When Porta.Pty is updated: if it has taken this change, copy its shim unchanged and drop this section; if not, carry the
"HermitCrab change" parts onto its new shim, the macOS stubs included (drop any it now defines on macOS itself).
Either way, check the exports against the `[DllImport("libporta_pty")]` declarations in Porta.Pty's managed code, Linux's
and Mac's both, not against the package's dylib, which leaves out the Linux-only ones: the AOT link needs every one, and
`dotnet publish src/HermitCrab.Cli -c Release -r osx-arm64` fails on any that's missing.
