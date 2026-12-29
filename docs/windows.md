# Windows

HermitCrab builds as a Native AOT `hermitcrab.exe` for `win-x64` and `win-arm64`, and is released for both as
`hermitcrab-win-x64.zip` and `hermitcrab-win-arm64.zip` (docs/releasing.md), which `install/install.ps1` installs
(`irm https://hermitcrab.sh/install.ps1 | iex`, docs/installing.md).

## Building it

On Windows, with the .NET SDK from `global.json` and Visual Studio's C++ build tools, which Native AOT links with
(the "Desktop development with C++" workload, or Build Tools with `Microsoft.VisualStudio.Workload.VCTools`; GitHub's
`windows-latest` runners have them):

```powershell
dotnet publish src/HermitCrab.Cli -c Release -r win-x64
```

`-r win-arm64` also needs the "C++ ARM64 build tools" component (`Microsoft.VisualStudio.Component.VC.Tools.ARM64`),
or a build on an Arm64 machine. Native AOT compiles only for the OS it runs on, so a Mac can't make the `.exe`.

The publish folder, `src/HermitCrab.Cli/bin/Release/net10.0/win-x64/publish/`, is not one file as on macOS. The
terminal pane's ConPTY comes with it, from Porta.Pty's `Microsoft.Windows.Console.ConPTY` dependency, and all of it
ships together:

```
hermitcrab.exe          the AOT binary (about 28 MB)
conpty.dll              ConPTY, loaded from beside the exe
x64\OpenConsole.exe     the console host conpty.dll starts for an x64 process
arm64\OpenConsole.exe   the same for an Arm64 process (an x64 hermitcrab runs on Arm64 Windows under emulation)
```

Without `conpty.dll` and the host beside it, Porta.Pty falls back to the console host built into Windows without saying
so.

## Releasing it

A Windows release ships `conpty.dll` and `x64\OpenConsole.exe` next to `hermitcrab.exe`, keeping the `x64\` folder
(and `arm64\OpenConsole.exe` with it, for an x64 binary run on Arm64 Windows). An archive with `hermitcrab.exe` alone
would run, and its terminal pane would quietly use the console host built into Windows instead. So the release
workflow's `build-windows` job (`.github/workflows/release.yml`) archives the whole publish folder:
`hermitcrab-win-x64.zip` with `hermitcrab.exe`, `conpty.dll`, `x64\OpenConsole.exe`, `arm64\OpenConsole.exe` and
`LICENSE`, and `hermitcrab-win-arm64.zip` the same. Porta.Pty's `buildTransitive` targets stage both hosts for any
RID build, so the Arm64 folder has the x64 host too. Its smoke test checks for exactly those files, and that each is
built for the right processor (the PE header's machine field), before zipping; the installer refuses an archive
without `hermitcrab.exe`, `conpty.dll` and the host for this PC's processor.

The job runs on `windows-latest` and cross-compiles `win-arm64` there with Visual Studio's C++ ARM64 build tools, so
only the x64 exe is run in CI. A `windows-11-arm` job would run the Arm64 one too, at the cost of a second runner.

## Checking a build

- `pwsh tests/e2e/windows-smoke.ps1 -Exe <publish>\hermitcrab.exe` runs the engine's end-to-end checks against the
  binary (status, drift, fix, the fleet file) with real chezmoi and WinGet. Without `-Exe` it builds and runs the
  Debug dll.
- `tests/e2e/pty-drive.cs` runs a program in a pseudo-console and prints its screen, the way the Python pty scripts
  do on a Mac. With a spec repo from `tests/e2e/tui-fixture.ps1` (USERPROFILE and HOME set to the folder it prints):

  ```powershell
  dotnet run tests/e2e/pty-drive.cs -- 120x36 <publish>\hermitcrab.exe -- until:Items:45000 dump send:q exit:20000
  ```

  `send:S` then answering setup's questions (`until:...`, `send:n\r`) runs "Set up this machine" in the terminal pane.
- `dotnet publish tests/e2e/vanara-aot-probe.cs -r win-x64 -o <dir>`, then `<dir>\vanara-aot-probe.exe`, runs the
  Vanara code behind the two warnings below under Native AOT.

## What the build lets through, and why

`TreatWarningsAsErrors` is on for every project, and a Native AOT publish turns trim warnings into errors with it.
A Windows publish compiles in Consolonia.PlatformSupport's Win32 console, which uses
[Vanara](https://github.com/dahall/Vanara) 4.0.4 for its Win32 calls, and ILC finds exactly two trim warnings
there. Nothing comes from Consolonia itself or from HermitCrab, and there are no AOT (IL3xxx) warnings. The list is
the same for `win-x64` and `win-arm64`:

| Code | Where | Reached from | Why it's safe |
| --- | --- | --- | --- |
| IL2075 | `Vanara.PInvoke.HRESULT.GetException(string)` (Vanara.PInvoke.Shared) | `Win32Error.GetException(null)` in Consolonia.GuiCS's `WindowsConsole.set_ConsoleMode`, the only caller compiled in | Only a non-empty message reaches the flagged line, and no Consolonia call passes one |
| IL2070 | `Vanara.Extensions.Reflection.ReflectionExtensions.InheritsFrom(Type, Type)` (Vanara.Core) | `HANDLEConverter.CanConvertFrom`, the `TypeConverter` that Vanara's `HWND` names in `[TypeConverter]` | Only `TypeDescriptor` runs it, to convert to or from a Win32 handle value, and HermitCrab binds none. It works under AOT anyway |

IL2075 is a real break when it's reached: given a message, `GetException` throws a `NullReferenceException` under
Native AOT instead of returning the exception, because the constructor it looks up by reflection is trimmed. With null
it returns the right exception. So HermitCrab must never call Vanara's `GetException` or `ThrowIfFailed` with a
message itself.

`src/HermitCrab.Cli/WindowsAot.targets` lets these two codes through, as warnings that still print in every Windows
publish:

- only for a `win-*` publish, and only on ILC's command line;
- of the packages, only `Vanara.Core` and `Vanara.PInvoke.Shared` have their warnings listed one by one. Every other
  package keeps the SDK's one IL2104 per assembly, which stays an error. Leaving `Vanara.Core` out of the list brings
  its IL2104 error back, which shows the scoping holds;
- ILC can't scope its "not as an error" switch to an assembly, and the SDK already lists HermitCrab's own
  assemblies' warnings one by one, so an IL2070 or IL2075 that only ILC finds in HermitCrab's code would pass too.
  What guards HermitCrab's code is the C# compiler's trim analyzers, which every project runs (`IsAotCompatible`) and
  which still fail on both codes;
- nothing turns `TreatWarningsAsErrors` off, and no IL code goes into `NoWarn`.

After a Vanara or Consolonia update, read a Windows publish's warnings again. A new IL2070 or IL2075 in those two
assemblies would pass as a warning.

### How the list was found

ILC's trim analysis runs cross-OS up to the link, so the list can be read on a Mac:

```bash
dotnet publish src/HermitCrab.Cli -c Release -r win-x64 -p:DisableUnsupportedError=true -p:TrimmerSingleWarn=false
```

That fails at `link`, which only exists on Windows, after ILC has compiled everything and printed every warning.
`-p:IlcGenerateDgmlFile=true` adds ILC's dependency graph (`obj/Release/net10.0/win-x64/native/*.scan.dgml.xml`),
which shows why each flagged method is compiled in:

- `HRESULT.GetException` ← `Win32Error.GetException` ← `WindowsConsole.set_ConsoleMode` (Consolonia.GuiCS) ←
  `Win32Console.Dispose`.
- `InheritsFrom` ← `HANDLEConverter.CanConvertFrom` ← `HANDLEConverter`'s constructor, kept by
  `[TypeConverter(typeof(HANDLEConverter))]` on `HWND`, whose metadata Consolonia's `GetConsoleWindow` call keeps.

On Windows the publish prints the same two, as warnings, and succeeds.

## What was run on Windows

On Windows Server 2025 x64 (2026-12-26), from the `win-x64` publish:

- `--version` and `info` print and exit 0. `--help` prints the usage and exits 2, as on macOS: there is no `--help`
  command, so it falls through to the usage.
- `windows-smoke.ps1 -Exe`: 10 of 13 checks pass. The three that fail are the WinGet items, and they fail the same way
  with the JIT build: `winget configure test` itself fails on that machine (`0x80004002`, an unpackaged winget).
- The TUI draws in a pseudo-console (`pty-drive.cs`), with every pane, and `q` quits with exit 0 and leaves nothing
  running.
- "Set up this machine" runs in the terminal pane over ConPTY: setup's questions and chezmoi's conflict prompt are
  answered in the pane, `chezmoi apply` writes the files and runs the PowerShell script, the pane says it exited, and
  Enter goes back to the status screen.
- `windows-exclusions.ps1 -Exe`: `hermitcrab exclude` against the real Windows Search passes, as an administrator and as
  a standard user. Only the administrator's run checks that files come back after `remove`, as that takes a restart of
  the Windows Search service.
- `vanara-aot-probe` (as a project, the same code): the null-message calls return the right exceptions, the message
  call throws `NullReferenceException`, and `HWND`'s converter answers correctly.

## Tests on Windows

`HermitCrab.Tui.Tests` has Windows-only failures that don't come from the AOT build:

- Run with no console (redirected stdin, as a CI job or a remote runner has), 177 tests fail at once with
  `IOException: The handle is invalid` from `Console.TreatControlCAsInput`, which Consolonia's `ConsoleBase` sets in its
  constructor (docs/consolonia-findings.md, finding 6) when `Xaml/TestConsole.cs` makes one.
- Run inside a pseudo-console instead (`pty-drive.cs` around `dotnet test`), that error goes away, but the project
  doesn't finish in a minute: 161 of its 269 tests had run when the 60-second limit stopped it. 153 passed, 2 were
  skipped, and 6 failed, all in `PortaPtyShimTests`.
- `PortaPtyShimTests` test the macOS pty shim: they start `sh`, expect `execvp`'s ENOENT and EACCES, and read `$HOME`.
  On Windows they fail and need to skip there. Without a console, 4 more pty tests failed (those around a session's
  exit); they weren't among the tests the pseudo-console run reached.
