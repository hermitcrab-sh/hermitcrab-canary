# Consolonia findings

What building HermitCrab's TUI on Consolonia `12.1.4.14-alpha.2913` (Avalonia 12.1.4) turned up: gaps in Consolonia,
each with HermitCrab's workaround and where it lives, and notes on things that weren't Consolonia's. Measured on
macOS 27; Windows Terminal and SSH are still to try.

HermitCrab moved to Consolonia `12.1.4.21` (still Avalonia 12.1.4) on 2026-12-05. The table's last column says what
that build does for each finding, from its source (commit b47a39d, the one the package names) and, where it says
so, from a run: a raw pty here and on a clean macOS 26.6.2 VM, or the tests. "Not re-checked" means neither.

The TUI is built entirely from Consolonia's controls (`src/HermitCrab.Tui/Views/README.md`). The hand-drawn cell
renderer it started with was deleted at the cut-over (2026-11-06), so nothing here is worked around by drawing by
hand, and every workaround below is small and labelled in the code with its finding's number.

## The findings at a glance

| # | Finding | Upstream | Workaround in HermitCrab | In 12.1.4.21 |
| --- | --- | --- | --- | --- |
| 0 | A resize during startup crashes the app | https://github.com/Consolonia/Consolonia/issues/703 | None now; the `_ = Dispatcher.UIThread;` claim before `AppBuilder.Configure` is gone from `src/HermitCrab.Tui/Program.cs` (the tests' `XamlHost` keeps its own, for a test thread) | **Fixed** (#717): SIGWINCH is handled only once the window exists. `tui-answering-terminal.py` passed 5 of 5 without the claim on a clean macOS VM; the old build without it crashed 5 of 5 |
| 1 | ☑ is measured and drawn as a two-cell emoji (a question) | https://github.com/Consolonia/Consolonia/issues/706 | ☑ + U+FE0E for the state glyph (`Theme.TextPresentation`, `Styles/Converters.cs`); `[ ]`/`[x]` check boxes (`Views/Settings/SettingsView.axaml`) | Not re-checked; the workaround is right either way |
| 2 | Unknown keys arrive as typed text; Ctrl/Alt+arrows are misdecoded | https://github.com/Consolonia/Consolonia/issues/704 | `LeakedEscapeFilter` (`src/HermitCrab.Ui/Shell/`) and `KeyTranslator` (`src/HermitCrab.Tui/Host/`), in front of every key (`Views/Shell/ShellWindow.axaml.cs`) | **Partly.** Shift/Ctrl/Alt+arrows decode under `tmux-256color` now; Shift+End, Shift+Home and Shift+F5 still leak there, `[` included. Ctrl+Up and Alt+Up are still misdecoded under `xterm-256color`. Keep both guards |
| 3 | Esc takes a second; Esc then an arrow is misread | https://github.com/Consolonia/Consolonia/issues/705 | None now: the host no longer sets `ESCDELAY=25` (`EscDelay.cs` is gone); a person's own `ESCDELAY` still wins. The filter and translator keep a misread chord from acting | **Fixed** (#714): Consolonia sets 50 ms unless `ESCDELAY` is set. Esc then a key within 50 ms is still Alt+key |
| 4 | A border's partial thickness and corner radius are ignored | https://github.com/Consolonia/Consolonia/issues/707 | None needed: panes and cards have square corners (`Controls/Pane.cs`, `Views/Board/BoardColumnView.axaml`) | Not re-checked |
| 5 | A `Resized` with no size change leaves the frame blank but for what repaints | not filed | The test console resizes only through `Size`, which raises `Resized` once and only on a change (`tests/HermitCrab.Tui.Tests/Xaml/TestConsole.cs`) | Unchanged in the source: every `Resized` still swaps in a blank buffer |
| 6 | `ConsoleBase`'s constructor sets `Console.TreatControlCAsInput` | not filed | None needed | Unchanged |
| 7 | No theme for `TabStrip` / `TabStripItem` | not filed | Our own control themes (`Styles/HermitCrab.axaml`, "Tabs") | Unchanged: still no theme for either |
| 8 | A `ScrollViewer` theme of your own loses ↑↓ scrolling; the stock one gives a row and a column to its focus corner | not filed | `HcPaneScroller`, `BasedOn` Consolonia's theme (`Styles/HermitCrab.axaml`) | Unchanged: `ScrollViewerExtensions` is still internal, and the corner still shows when focusable |
| 9 | `ThemeTransparentBrush` is used by Modern but defined only by TurboVision | not filed | `Transparent` backgrounds in our list, tab and scroller themes (`Styles/HermitCrab.axaml`) | Unchanged |
| 10 | No dashed line style for a border | not filed | A can't-check card's border is solid and dimmer (`Views/Board/BoardColumnView.axaml`) | Unchanged: the same five `LineStyle`s |
| 11 | `LineSeparator` doesn't redraw when its `Brush` changes | not filed | `Rule.InvalidateVisual()` (`Views/Board/NarrowDetail.axaml.cs`) | Unchanged: only `Orientation` affects render |
| 12 | `TextBox` draws its placeholder in `BorderBrush`, not `PlaceholderForeground` | not filed | `BorderBrush` set to the placeholder's colour (`Views/Settings/SettingsView.axaml`, `Views/Overlays/OverlayStyles.axaml`) | Unchanged |
| 13 | A combining mark is dropped: e + U+0301 renders as a plain e | not filed | None; `TestConsoleTests` asserts what Consolonia draws | Unchanged: `TestConsoleTests` still passes |
| 14 | The TUI's thread keeps Avalonia's synchronization context after the TUI closes | not filed | `TuiHost.KeepingContext` (`src/HermitCrab.Tui/Program.cs`) | Not re-checked (it may be Avalonia's) |
| 15 | After the TUI closes, the curses reader takes the next key and goes back into curses mode | not filed; drafted in `docs/consolonia-issue-draft-reader-thread.md` | The TUI runs as a child process that exits before any handoff (`src/HermitCrab.Tui/Host/HandoffLoop.cs`, `src/HermitCrab.Cli/TuiCommand.cs`) | Unchanged in the source: the reader still checks `Disposed` only after `get_wch` returns, and `RestoreConsole` still turns echo on before `endwin` |
| 16 | Text drawn before its glyphs were freed draws as nothing on a repaint: a virtualized list blanks while scrolling fast | not filed | `OwnedGlyphRenderInterface` copies each glyph run's glyphs (`src/HermitCrab.Tui/Host/`) | **Not fixed**: `GlyphRunImpl` still keeps the list it's given. `GlyphRunLifetimeTests` fails without the workaround |
| 17 | ESC + Space in one read (Alt+Space) crashes the app | https://github.com/Consolonia/Consolonia/issues/718 | None possible: it threw inside Consolonia's input loop | **Fixed**: it's Alt+Space now. Shown in a raw pty, together and 20 ms apart |
| 18 | Ctrl+\, Ctrl+], Ctrl+^ and Ctrl+_ arrive as a key with no name, modifiers or symbol | not filed | `TerminalKeys.IsStop` takes that key as the terminal pane's `^]` (`src/HermitCrab.Tui/Views/Pty/`) | Found in 12.1.4.21; 12.1.4.14-alpha.2913 is the same |

Findings 0 to 4 were approved and posted upstream on 2026-11-01; PRs for them are for later. Findings 5 to 16, and 18,
are not filed yet. The issues carry the measurements and what the source shows (`main` at 6e5ed61); the
sections below are the same evidence with what it meant for HermitCrab. Findings 7 to 12 were read against
Consolonia `main` at 00c26a3 and bbd2a09 (2026-11-06).

## 0. A resize during startup crashes the app (the most serious of these)

**What happens:** a terminal resize (`SIGWINCH`) that arrives while the app is starting throws, from `new Window()`:

```
System.InvalidOperationException: The calling thread cannot access this object because a different thread owns it.
   at Avalonia.Threading.Dispatcher.VerifyAccess()
   at Avalonia.Rendering.DefaultRenderLoop.Add(IRenderLoopTask i)
   at Avalonia.Rendering.Composition.Server.ServerCompositor..ctor(...)
   at Consolonia.Core.Infrastructure.ConsoleWindowImpl..ctor()
   at Consolonia.Core.Infrastructure.ConsoloniaPlatform.CreateWindow()
```

**Why (my reading; I haven't seen the source):** Consolonia's resize handler appears to touch
`Dispatcher.UIThread` from a background thread. If that happens before the main thread touches it, the background
thread becomes the dispatcher's owner. I inferred this from the stack and from the fix below working.

**Who hits it:** GUI terminals that settle their window size while the program starts. It crashed every time in
Ghostty on macOS (2 of 2). tmux never showed it, because a tmux session is already at its final size.

**Workaround in HermitCrab:** `_ = Dispatcher.UIThread;` on the main thread before `AppBuilder.Configure`
(`src/HermitCrab.Tui/Program.cs`). Consolonia could do the same itself in `UseConsolonia` or at the start of
`StartWithConsoleLifetime`, which would fix it for every app.

**Repro, no desktop needed:** `tests/e2e/tui-answering-terminal.py` runs the app in a pty and resizes it during
startup. Without the workaround it crashed 3 of 3 runs; with it, it passed 5 of 5. It runs the Native AOT binary too.

**In 12.1.4.21 (#717):** `CursesConsole` registers its SIGWINCH handler in `StartInputLoop`, which
`ConsoloniaLifetime` calls after `MainWindow.Show()` on the main thread, so the main thread owns the dispatcher before
any resize can post to it. The workaround is gone from `Program.cs`. On a clean macOS 26.6.2 VM
(2026-12-05), `tui-answering-terminal.py` passed 5 of 5 with the Native AOT build on 12.1.4.21, while `main` on
12.1.4.14-alpha.2913 with the claim taken out crashed 5 of 5 with the exception above. (The script now answers a clean
Mac's prerequisites prompt first and resizes once the TUI starts; before, its resizes landed on the prompt and proved
nothing there.)

## 1. ☑ is treated as a two-cell emoji (a question for Tom, probably not a bug)

**What happens:** Consolonia measures `☑` (U+2611) as **2 cells** and writes it with U+FE0F (emoji presentation)
appended. Measured 2026-11-01 from `TextBlock.Measure` and the raw bytes in a pty, with no tmux involved:

| Text | Measured cells |
| --- | --- |
| `☐` U+2610, `✓` U+2713, `⊘` U+2298 | 1 |
| `☑` U+2611 | 2 |
| `☑` U+2611 + U+FE0E | 1 |
| `🐚` U+1F41A | 2 |

**This is self-consistent.** Consolonia's measured width matches what it asks the terminal to draw, so its own
layout stays aligned. The bent border first seen in HermitCrab came from its old cell renderer, which assumed one
character is one cell. I first wrote this up as a Consolonia bug; that was wrong, or at least overstated.

**The question worth asking:** U+2611 has the Unicode `Emoji` property, but its default presentation is text
(`Emoji_Presentation=No`). Should a TUI framework promote it to emoji when the app didn't ask? It costs a cell and
changes the glyph's look, and `☐` and `☑` then differ in width, which suits a checklist badly. It may be deliberate.
Consolonia does honor U+FE0E, so an app can opt out.

**In HermitCrab:** a ticked manual step's glyph is written `☑` + U+FE0E (`Theme.TextPresentation`, used by the
`GlyphText` converter in `src/HermitCrab.Tui/Styles/Converters.cs`), the right way to ask for the text form whatever
Tom answers, so the glyph column stays one cell. The test console reads it back as the glyph alone. Settings' check
boxes are `[ ]` / `[x]` for the same reason (see the notes on `CheckBox` below).

## 2. Keys its terminfo doesn't define arrive as typed text, and some modified keys are misdecoded

Tested 2026-11-01 in a raw pty with no tmux, writing the exact bytes a terminal sends. (My first write-up saw this
only through tmux and blamed Shift+arrows in general; that was too broad.)

| Key (bytes) | `TERM=xterm-256color` | `TERM=xterm-ghostty` | `TERM=tmux-256color` |
| --- | --- | --- | --- |
| Up, app mode (`ESC O A`) | Up | Up | Up |
| Shift+Up (`ESC [ 1 ; 2 A`) | Up + Shift | Up + Shift | **`[` `1` `;` `2` `A`** |
| Shift+End (`ESC [ 1 ; 2 F`) | not run | not run | **ends in `F`** (seen through tmux) |
| Ctrl+Up (`ESC [ 1 ; 5 A`) | **Right + Alt, Shift** | **no event** | `[` `1` `;` `5` `A` |
| Alt+Up (`ESC [ 1 ; 3 A`) | **PageUp + Alt, Control** | **no event** | `[` `1` `;` `3` `A` |

**Two separate things:**

1. **Unknown sequences become typed text (the serious one).** On this Mac, `tmux-256color`, `screen-256color` and
   `screen` have no modified-key capabilities in terminfo, so curses doesn't recognize these sequences. That part
   isn't Consolonia's doing. But Consolonia then drops the ESC and delivers the rest as real `KeyDown` and
   `TextInput` events, so an unknown key types `[1;2A` into a text box and fires any key bound to those letters. I'd
   expect it to swallow an unrecognized sequence. **In HermitCrab, Shift+End in tmux ran a fix and overwrote a file.**
2. **Ctrl+Up and Alt+Up decode to the wrong key.** `xterm-256color` defines them correctly (`kUP5=\E[1;5A`,
   `kUP3=\E[1;3A`) and the results are still wrong, and they differ from `xterm-ghostty`'s, which has the same
   sequences. My guess, not verified: curses assigns extended key codes per terminfo entry, and Consolonia's mapping
   assumes fixed numbers.

**Workaround in HermitCrab:** every key is caught first by the window's tunnel handler
(`Views/Shell/ShellWindow.axaml.cs`) and marked handled, so Consolonia raises no text input of its own.
`KeyTranslator` ignores Alt and Ctrl chords on named keys, and `LeakedEscapeFilter` drops a leaked sequence whole;
only the keys it releases reach a control, as events the window raises itself. So a leaked `[1;2F` can no more type
into a text box (the `:` line, the palette's query, the Spec repo field) than fix a group. Covered by
`KeyTranslatorTests`, `LeakedEscapeFilterTests`, the `A_leaked_escape_sequence_…` view tests and
`tests/e2e/tui-smoke.sh` (Shift+End and Shift+F5 in tmux). These are guards on our side; a fix in Consolonia would
protect every app, and it's the reason this one is worth sending.

**On Consolonia `main` in November** the `[` was lost too, and Shift+End arrived as `1` `;` `2` `F`, which
the filter passes through. A rule for that shape (hold a digit like a `[`, drop `digits;digits` and a final byte) was
written and tested, then **deferred** (2026-12-05): it made every digit typed on its own, pane switches
included, arrive up to 200 ms late, and 12.1.4.21 keeps the `[` (below). It can be brought back from
the project's history if a later Consolonia loses the `[` again. `LeakedEscapeFilterTests.Digits_come_out_at_once` pins
that digits aren't held today.

**In 12.1.4.21** (2026-12-05, raw pty with a minimal Consolonia app logging `KeyDown`, here and on a clean macOS 26.6.2
VM through HermitCrab itself, `tests/e2e/tui-leaked-keys.py`):

| Key (bytes) | `TERM=xterm-256color` | `TERM=tmux-256color` |
| --- | --- | --- |
| Shift+Up (`ESC [ 1 ; 2 A`) | Up + Shift | Up + Shift (**fixed**) |
| Ctrl+Up (`ESC [ 1 ; 5 A`) | **Right + Alt, Shift** (unchanged) | Up + Control (**fixed**) |
| Alt+Up (`ESC [ 1 ; 3 A`) | **PageUp + Alt, Control** (unchanged) | Up + Alt (**fixed**) |
| Ctrl+Right (`ESC [ 1 ; 5 C`) | **PageUp + Alt** | Right + Control |
| Shift+End (`ESC [ 1 ; 2 F`) | End + Shift | **`[` `1` `;` `2` `F`** (still leaks, with its `[`) |
| Shift+Home (`ESC [ 1 ; 2 H`) | Home + Shift | **`[` `1` `;` `2` `H`** |
| Shift+F5 (`ESC [ 15 ; 2 ~`) | F5 + Shift | **`[` `1` `5` `;` `2` `~`** |

So the leaks keep the `[` in this build, and the filter's `[` rule catches them. Shift+Up under tmux is a real Up now, so `tui-smoke.sh` sends Shift+F5 in its place. Through
HermitCrab on the VM, Shift+End and Shift+F5 typed nothing into the palette's query under either `TERM` (four runs
each, and again with the `[` rule alone), while a typed letter did.

## 3. Esc takes a second, and Esc then an arrow is misread

Tested 2026-11-01 in a raw pty, `TERM=xterm-256color`:

| Bytes | Arrives as | When |
| --- | --- | --- |
| `ESC` alone | Escape | about 1030 ms later |
| `ESC`, then Up 50 to 1000 ms later | Space + Alt, Control; the Up is lost | when Up arrives |
| `ESC`, then `j` up to 500 ms later | J + Alt | when `j` arrives |

The second matches ncurses' default `ESCDELAY` of 1000 ms, which Consolonia doesn't set. Confirmed 2026-12-05 on a
clean macOS 26.6.2 VM (`tests/e2e/tui-esc-delay.py`, the Native AOT binary): a lone Esc closed the palette in 1192 to
1392 ms without `ESCDELAY` and 114 to 394 ms with it at 25, against 71 to 278 ms for ^p, which has no ESC, to open it.

**Impact on HermitCrab:** closing the palette, the command line or the board with Esc takes a second. Pressing Esc
and then another key within that second loses both, because HermitCrab ignores Alt chords (finding 2).

**Workaround in HermitCrab:** `ESCDELAY=25`, set by the host in the TUI child's start environment
(`TuiHost.ChildEnvironment` in `src/HermitCrab.Tui/Program.cs`, through `src/HermitCrab.Tui/Host/EscDelay.cs`), where
ncurses reads it at initialisation; a person's own `ESCDELAY` is kept. .NET's `Environment.SetEnvironmentVariable`
can't do it from inside the process, since it changes only .NET's copy of the environment, not the native one ncurses
reads (confirmed on the issue). The child then takes the host's value out of .NET's copy, which is what its commands
(installers, the terminal pane's) start from, so it doesn't reach them. The maintainer suggested apps set it for now;
this can go once Consolonia sets the delay itself. `tests/e2e/tui-esc-delay.py` times a lone Esc closing the palette in
the real binary.

**In 12.1.4.21 (#714):** `ConsoloniaPlatformSettings.EscDelay` is 50 ms, applied with `set_escdelay` when the input
loop starts, unless `ESCDELAY` is set. Consolonia checks .NET's copy of the environment, which the TUI child had
already taken the host's 25 out of, so on this build HermitCrab's workaround was silently overridden to 50 anyway.
Measured on a clean macOS 26.6.2 VM with the Native AOT binary, 20 lone Escs each (`tui-esc-delay.py`, which now takes
an `ESCDELAY` to start with):

| Delay | Median | Mean | Range |
| --- | --- | --- | --- |
| 50 ms, Consolonia's (no `ESCDELAY`) | 112 ms | 113 ms | 77 to 185 ms |
| 25 ms (`ESCDELAY=25`) | 94.5 ms | 93 ms | 65 to 119 ms |
| ^p, no ESC (the redraw alone) | | | 34 to 95 ms |

About 20 ms apart, which no one will notice beside the redraw, and 50 ms is kinder to an SSH link that splits a
sequence. So HermitCrab dropped its workaround (`EscDelay.cs` and the host's environment) and uses Consolonia's 50; a
person's own `ESCDELAY` still reaches ncurses and Consolonia leaves it alone. Esc then a key inside the 50 ms is still
read as Alt+key (Esc then Space 20 ms apart arrives as Alt+Space).

## 4. Borders: partial thickness and corner radius are ignored

**What happens:** a `Border` with `BorderThickness = new Thickness(1, 0, 1, 1)` draws no border at all, not three
sides. `CornerRadius` doesn't round the corners (`┌┐└┘` either way).

**Impact on HermitCrab:** small. The design's panes and board cards have rounded corners (`╭─ [3] Items · 147 ───╮`);
on Consolonia's `Border` they're square (`┌─ … ─┐`), and HermitCrab accepts that rather than drawing corners by hand.
The title still sits inside the top border, as the design wants, through the `Pane` control's template
(`Controls/Pane.cs`). It's probably by design, but it's worth a sentence in Consolonia's docs.

## 5. A `Resized` with no size change leaves the frame blank but for what repaints

Consolonia's `DummyConsole` / `ConsoleBase` make a good headless test target: the tests render the real views into a
`ConsoleBase` subclass and read each frame from `EndUpdate(PixelBuffer)` (`EndFrame` before 12.1.4.21; it is now handed
the cells as the terminal shows them, not the buffer drawn into) (`tests/HermitCrab.Tui.Tests/Xaml/TestConsole.cs`).

`ConsoleWindowImpl` answers every `Resized` by replacing its `PixelBuffer` with a new, blank one. When the size really
changed, Avalonia re-lays out and redraws the whole window into it. When it didn't, Avalonia sees no change, so only
the regions that repaint later are drawn into the blank buffer, and every frame after it is blank elsewhere (a status
bar's whole row, in the test that found it). The same goes for a second `Resized` after a real change.

Setting `ConsoleBase.Size` raises `Resized` once, and only when the size changes, so a console that resizes only
through it never gets there. The test console used to set `Size` and then raise the event again by reflection (this
finding once read "a test console can't raise `Resized`", from before `Size` raised it); that second raise, and the one
it made for a resize to the same size, made the TUI tests flaky on a loaded machine. It now only sets
`Size`. A console that raises `Resized` itself without a size change would hit this in the app: `WindowsConsoleBuffer`
raises it when the buffer, not the window, changes size. Not yet tried on Windows.

## 6. `ConsoleBase`'s constructor sets `Console.TreatControlCAsInput = true`

It does so on the process console, even for a console with no terminal behind it (`DummyConsole`). Harmless in
HermitCrab's tests, but it's a side effect a dummy console might not expect.

## 7. No theme for `TabStrip` / `TabStripItem`

**What's missing:** Consolonia's themes (Modern and TurboVision) have control themes for `TabControl` and `TabItem`,
but none for `TabStrip` or `TabStripItem`. Avalonia finds a control's theme by its exact type, so a `TabStrip` gets
no template and draws nothing.

**Minimal repro:** in any Consolonia app with `ModernTheme`,
`<TabStrip><TabStripItem Content="One" /><TabStripItem Content="Two" /></TabStrip>` renders blank.
(`grep -rn TabStrip src/Consolonia.Themes` finds only `TabStripPlacement`.)

**What HermitCrab would use:** a `TabStrip` theme like `TabControl`'s header row, and a `TabStripItem` theme like
`TabItem`'s, so a bar of tabs that isn't a `TabControl` (HermitCrab's machine tabs and view tabs, which switch
the whole screen) looks like Consolonia's.

**Workaround in HermitCrab (temporary):** our own `TabStrip` and `TabStripItem` control themes in
`src/HermitCrab.Tui/Styles/HermitCrab.axaml`, marked with a pointer to this finding. We'd keep restyling the
colours either way; only the templates would go.

## 8. A `ScrollViewer` theme of your own loses ↑↓ scrolling, and the stock one gives up a row and a column to focus

**What's missing:** two things in `Templates/Controls/ScrollViewer.axaml` and
`Helpers/ScrollViewerExtensions.cs`:

1. Avalonia's `ScrollViewer` scrolls only on PgUp/PgDn. Consolonia adds ↑↓←→ through the attached property
   `ScrollViewerExtensions.ScrollOnArrows`, set by its `ScrollViewer` theme, but the class is `internal`. A theme of
   your own can't set it, so it must be `BasedOn` Consolonia's to keep arrow scrolling.
2. When the `ScrollViewer` is focusable, the template's bottom-right corner shows a `+` caret
   (`CaretControl IsVisible="{TemplateBinding Focusable}"` in `PART_Root`'s row 1, column 1). With no horizontal
   scroll bar, that one-cell `TextBlock` still sizes the `Auto` row and column, so a focusable scroll viewer gives up
   its last row and right-hand column to the corner.

**Minimal repro:** `<ScrollViewer Focusable="True" HorizontalScrollBarVisibility="Disabled"><TextBlock Text="…many
lines…" /></ScrollViewer>` in a bordered panel: the text stops one row short of the border, a `+` sits in the
corner, and a style can't hide it (the template binding outranks a style).

**What HermitCrab would use:** `ScrollOnArrows` made public (or arrow scrolling built into the theme's
`ScrollViewer` without the attached property), and the focus corner shown only when both scroll bars are, or
switchable off by a public property.

**Workaround in HermitCrab (temporary):** the `HcPaneScroller` theme in `Styles/HermitCrab.axaml` is `BasedOn`
Consolonia's `ScrollViewer` theme, which keeps `ScrollOnArrows`, and replaces only the template with the content
presenter and the vertical scroll bar. Confirmed in the tests: ↓ and j scroll the diff a line at a time
(`WideStatusViewTests.A_long_diff_scrolls_in_its_scroll_viewer_and_says_where_it_is`).

## 9. `ThemeTransparentBrush` is used by Modern but defined only by TurboVision

**What's missing:** the shared templates (`ListBoxItem`, `Button`, `Popup`, `CalendarItem`) set
`Background="{DynamicResource ThemeTransparentBrush}"`, with the comment "used to make hit test visible". Only the
TurboVision palettes define that key; Modern's `ModernColors.axaml` doesn't. Under `ModernTheme` the background
resolves to nothing, so the blank cells of a list row don't take a click.

**Minimal repro:** a `ListBox` under `ModernTheme` with short items, then click to the right of an item's text:
the row isn't selected. The same thing, seen in HermitCrab's tests: a click on the blank lines of a scroll viewer
with no background went through to the pane behind it, so the pane didn't take focus, until its theme gave it
`Background="Transparent"` (`Clicking_a_pane_focuses_it_and_clicking_a_row_selects_it`).

**What HermitCrab would use:** the key in Modern's palette too.

**Workaround in HermitCrab:** our list, tab and scroller themes use `Transparent` for those backgrounds
(`Styles/HermitCrab.axaml`). It isn't a colour choice, so it doesn't break HermitCrab's rule about colours going
through tokens: `ThemeTokenTests` checks every cell's background on screen is a theme colour.

## 10. No dashed line style for a border

Found rebuilding the board on controls (2026-11-06).

**What's missing:** the design draws a can't-check card with a dashed border (`┄`/`┆`). Consolonia's `LineBrush`
offers `LineStyle` `SingleLine`, `DoubleLine`, `Bold`, `Edge` and `EdgeWide` (read from the package's metadata,
`Consolonia.Controls.Brushes.LineStyle`); there's no dashed style, so a `Border` can't draw one.

**Minimal repro:** none needed: `<Border BorderThickness="1"><Border.BorderBrush><console:LineBrush
LineStyle="…" /></Border.BorderBrush></Border>` has no value that draws `┄┄┄`.

**What HermitCrab would use:** a `Dashed` (and perhaps `DashedBold`) `LineStyle`, drawn with `┄ ┆` (and the
rounded or square corners the other styles use), for a card's border in a `ListBoxItem` theme.

**Workaround in HermitCrab (temporary):** nothing drawn by hand. A can't-check card's border is solid, set apart
by its colour (neutral-700) and the dimmed text the design also asks for (a style beside `HcCard` in
`Views/Board/BoardColumnView.axaml`). When a dashed style exists it's one setter.

## 11. `LineSeparator` doesn't redraw when its `Brush` changes

Found building the narrow split on controls (2026-11-06).

**What happens:** the narrow layout's detail split is Consolonia's `LineSeparator` (a full-width `─` rule), neutral-800,
turning accent when the detail has focus, by a style on a class (`LineSeparator#Rule.active`). The style applies
(`Brush` changes) but the rule keeps its old colour until something else makes it redraw. A brush set before its
first render shows correctly. My guess, not read in the source: `BrushProperty` isn't registered with
`AffectsRender<LineSeparator>`.

**Minimal repro:** a `<console:LineSeparator Name="Rule" Orientation="Horizontal" Brush="Gray" />` in a window, and a
key that runs `Rule.Brush = Brushes.Red`: the line stays gray. Seen in HermitCrab's test console, which captures each
frame: `NarrowStatusViewTests.Tab_focuses_the_split_which_takes_the_accent_and_scrolls_itself` fails without the
workaround (a mutation run removing it: the rule stayed `#3f424d`, neutral-800, with the detail focused).

**What HermitCrab would use:** `AffectsRender<LineSeparator>(BrushProperty, OrientationProperty)` in the control's
static constructor.

**Workaround in HermitCrab (temporary):** `Rule.InvalidateVisual()` after setting the class
(`Views/Board/NarrowDetail.axaml.cs`, labelled with this finding).

## 12. `TextBox` draws its placeholder in `BorderBrush`, not `PlaceholderForeground`

Found building Settings on controls (2026-11-06).

**What's missing:** Consolonia's `TextBox` template (`Templates/Controls/TextBox.axaml`) gives the watermark
`TextBlock` `Foreground="{TemplateBinding BorderBrush}"`. Avalonia's `TextBox` has a `PlaceholderForeground`
property for exactly this, and Consolonia's own `ComboBox` template uses it (`ComboBox.axaml`), but the `TextBox`
template ignores it.

**Minimal repro:** `<TextBox PlaceholderText="hint" PlaceholderForeground="Red" BorderBrush="Blue" />` under
`ModernTheme`: the hint is blue. Change `BorderBrush` and the hint changes colour with it.

**What HermitCrab would use:** `Foreground="{TemplateBinding PlaceholderForeground}"` on the watermark (with the
theme setting a default, as the `ComboBox` theme does), so the placeholder colour and the border colour are separate.
HermitCrab's text boxes have no border of their own, so the two don't clash today; a bordered one would have to
choose.

**Workaround in HermitCrab (temporary):** the Spec repo field's style sets `BorderBrush` to neutral-600, the
placeholder's colour (`Views/Settings/SettingsView.axaml`, `TextBox.field`), and so does the palette's query box
("Search commands…", `Views/Overlays/OverlayStyles.axaml`). Neither draws a border (`BorderThickness="0"`; the frame
round each is ours), so nothing else changes.

## 13. A combining mark is dropped before the frame reaches the console

Found 2026-11-06, answering a review of the test harness.

**What happens:** a `TextBlock` whose text is `e` + U+0301 (a decomposed é, as macOS file names often are) renders as
a plain `e`. Read straight off the `PixelBuffer` Consolonia hands the console at the end of a frame: the cell holds `e`
(U+0065) at width 1, the next cell the following text, and the U+0301 is in no pixel at all. The width is right
(the letter and its mark take one cell); the accent is lost. For comparison, the same frame showed 中 as one pixel
of width 2 with a width-0 pixel after it, and 🐚 as `🐚` + U+FE0F (emoji presentation appended, as with ☑ in
finding 1).

**Minimal repro:** `<TextBlock Text="e&#x301;after" />` in a Consolonia window with a console that records frames
(HermitCrab's `TestConsole`): `buffer[0, 0].Foreground.Symbol.GetText()` is `"e"`.

**What HermitCrab would use:** the whole grapheme (`e` + U+0301) kept in the cell's symbol and written to the
terminal, which composes it. Where it's lost wasn't read in the source; the text shaper or the grapheme split are
the likely places.

**Impact on HermitCrab:** a decomposed accent in a file name or a message shows without its accent. Precomposed
é (U+00E9) wasn't checked. No workaround: HermitCrab doesn't normalise text it shows. The test harness keeps a
cell's whole text, so it will show the mark once Consolonia sends it
(`TestConsoleTests.A_frame_keeps_a_combining_mark_with_its_letter`), and
`A_combining_mark_takes_no_cell_of_its_own` asserts what Consolonia draws today.

## 14. The TUI's thread keeps Avalonia's synchronization context after the TUI closes

Found 2026-12-05, on a clean macOS 26.6.2 VM with a Release AOT build, through a pty.

**What happens:** `StartWithConsoleLifetime` returns with `SynchronizationContext.Current` still Avalonia's
(`Avalonia.Threading.AvaloniaSynchronizationContext`, read by a probe build right after it returns), though the
dispatcher's loop has ended. An `await` on that thread afterwards posts its continuation there, and it never runs.

**Impact on HermitCrab:** after the TUI closed to hand the terminal over, `brew uninstall` finished and nothing came
back: no summary, no "Press ↵", the process idle in `pthread_cond_wait` until Ctrl+C. "Set up this machine" stopped
the same way once setup was done. It's arguably Avalonia's as much as Consolonia's; Avalonia apps rarely go on after
their lifetime ends.

**Workaround in HermitCrab:** `TuiHost.KeepingContext` gives the thread back the context it had
(`src/HermitCrab.Tui/Program.cs`), covered by `TuiHostTests`. Since then the handoffs run in a host process that
never runs the TUI (finding 15), so nothing awaits on the TUI's thread any more; `KeepingContext` stays as a guard for
what the TUI child does after it closes.

## 15. After the TUI closes, the curses reader takes the next key and goes back into curses mode

Found 2026-12-05 with finding 14, same VM; read against the 12.1.4.14-alpha.2913 package, decompiled. Worked around
in HermitCrab by running the TUI as a child process.

**What happens:** `CursesConsole` reads keys on a thread pool thread (`FastBuffer.StartReading` →
`ReadInputFunction` → `Curses.get_wch` with `timeout(-1)`), blocked in `read()` on the terminal. Disposing the console
when the TUI closes doesn't stop it: the loop checks `Disposed` only after `get_wch` returns, and `PauseIO`'s
`unget_wch` doesn't interrupt a blocked `read()`. `RestoreConsole` turns ncurses' `echo()` on before `endwin()`, so
when that read gets the next key, ncurses echoes it, refreshes, and so goes back into program mode after `endwin`:
`ESC[?1049h ESC[1;42r … ESC[H ESC[2J` in the raw output, the alternate screen, cleared, with raw and `nonl` termios.
`sample` shows the thread in `wget_wch` → `_nc_wgetch` → `read` (libncurses.5.4).

**Impact on HermitCrab:** every terminal handoff after the TUI loses the first key or line typed to it. After an
uninstall, the first ↵ blanks the screen and only a second one goes back. In "Set up this machine", a `y` typed at a
question went to the reader, the question got only ↵ and setup went ahead as No, and the lines after it were
stair-stepped. A password typed to sudo there would be split the same way.

On Linux (Ubuntu 26.04, sudo-rs) the same: in a `sudo -v` run from the editor handoff, sudo got all but the first
character of the password, and the reader echoed that one in clear on the screen.

**Workaround in HermitCrab:** the process that hands the terminal over never runs the TUI. The host starts the TUI as a
child process; the child writes what it closed for (a setup, an uninstall or undo plan, a file to edit, installing mise)
to a file the host named and exits, taking the reader thread with it, and the host runs the handoff and starts the child
again (`HandoffLoop`, `HandoffFile`, `TuiCommand`). Covered by `HandoffTests`; shown before and after through a pty on
clean macOS and Linux VMs.

**What would fix it upstream:** a reader that can stop when the console is disposed (polling with a timeout, or a
read it can cancel), and `RestoreConsole` leaving echo off while a `wgetch` may still be pending. Not filed yet: the
draft is `docs/consolonia-issue-draft-reader-thread.md`. A second problem (`PauseIO` can't hand the terminal to a
child process) is related.

## 16. Text drawn before its glyphs were freed draws as nothing on a repaint

Found 2026-11-09 when holding ↓ in the Items pane blanked the list until it settled.

**What happens:** Consolonia's `GlyphRunImpl` keeps the `glyphInfos` list it's given. For shaped text that's Avalonia's
pooled `ShapedBuffer`, which `Dispose` empties. A `TextBlock` frees its shaped runs when its text changes, but the
compositor still holds the old draw commands and replays them when something behind the text repaints, and
`DrawGlyphRun` skips a run with no glyphs. A virtualized list's recycled rows change their text all the time, so a
fast scroll drew frames with the rows gone. Avalonia's Skia run copies its glyphs at construction. Reproduced on
upstream `main` (c8290f5) in a minimal app, where `GlyphInfos = glyphInfos.ToArray()` cures it (the track's log has
the source).

**In 12.1.4.21:** not fixed; `GlyphRunImpl` is unchanged. `GlyphRunLifetimeTests` (free a text's shaped buffer, repaint
behind it) fails on it without the workaround.

**Workaround in HermitCrab:** `OwnedGlyphRenderInterface` (`src/HermitCrab.Tui/Host/`) wraps Consolonia's render
interface and copies each run's glyphs; `UseOwnedGlyphRuns()` installs it after `UseConsolonia()` in the app and the
tests. Implementing `IPlatformRenderInterface` needs `AvaloniaAccessUnstablePrivateApis` on HermitCrab.Tui. Covered by
`GlyphRunLifetimeTests` and `ItemsListScrollTests`; a mutation run removing the copy is killed. Not filed upstream
yet.

## 17. ESC + Space crashes the app

Found 2026-11-06, https://github.com/Consolonia/Consolonia/issues/718.

**What happened:** ESC + Space in one read (Alt+Space from a terminal that sends Alt as an ESC prefix, or Esc then
Space inside the escape delay) became a bare `Key.AltMask`, which `RaiseKeyPressInternal` stripped to `Key.Null` and
then threw `NotImplementedException: We could not recognize the key: Null` from the input loop. HermitCrab couldn't
guard against it: it threw before any key reached the app.

**In 12.1.4.21:** fixed; it maps to Alt+Space (`CursesConsole.cs`). Shown in a raw pty with a minimal Consolonia app
under `xterm-256color` and `tmux-256color`, and through HermitCrab on a clean macOS VM (`tests/e2e/tui-leaked-keys.py`:
together and 20 ms apart, the TUI stays up), four runs per `TERM`.

## 18. Ctrl+\, Ctrl+], Ctrl+^ and Ctrl+_ arrive with no name

Found 2026-12-05, proving "Set up this machine" in the terminal pane on a clean macOS 26.6.2 VM: `^]` at a
`sudo` password prompt never asked to stop the command.

**What happens:** a minimal Consolonia app logging `KeyDown`, in a raw pty, sent the bytes `a`, `0x01`, `0x1c`, `0x1d`,
`0x1e`, `0x1f` and `]`. Under `xterm-256color` and `tmux-256color` alike, and in 12.1.4.21 and 12.1.4.14-alpha.2913
alike:

| Bytes | `KeyDown` |
| --- | --- |
| `a` | A, no modifiers, symbol `a` |
| `0x01` (Ctrl+A) | A + Control, symbol `A` |
| `0x1c` `0x1d` `0x1e` `0x1f` (Ctrl+\ ] ^ _) | **None, no modifiers, no symbol**, all four |
| `]` | OemCloseBrackets, symbol `]` |

So the four can't be told apart, and an app can't bind any of them.

**In HermitCrab:** the terminal pane's stop key is `^]`. `TerminalKeys.IsStop` takes the nameless key as it, besides
the decoded chord it was written for, and loses nothing by it: the pane had nothing to send the command for that key.
`TerminalKeysTests` pins it, `TerminalPaneTests` presses the key as Consolonia reports it, and
`tests/e2e/setup-in-pane.py` stops "Set up this machine" with the real byte.

## Notes on Consolonia's controls

Not gaps; things worth knowing, gathered while building each screen.

- **Theming by palette works as hoped.** Consolonia's controls take every colour from a dozen `Theme*Brush` keys.
  HermitCrab defines each one as one of its own tokens in `Application.Resources` (`TuiApp.ConsoloniaPalette`,
  `src/HermitCrab.Tui/Program.cs`), which are found before the theme's. So the controls not restyled (scroll bars,
  check boxes, buttons, the progress bar) are already in HermitCrab's colours.
- **Text input follows key handling.** Consolonia raises `TextInput` only for a `KeyDown` nobody handled
  (`ConsoleWindow.ConsoleOnKeyEvent`), so the window's tunnel handler can hold every key back through
  `LeakedEscapeFilter` and hand the released ones to the focused control itself (finding 2).
- **Mouse.** A click focuses the control under it (Avalonia's `FocusManager` on pointer press) and selects a list
  row, so clicking a pane moves the focused pane.
- **Popups live in the window's overlay layer.** Consolonia's window has no native popups
  (`ConsoleWindowImpl.CreatePopup` returns null), so Avalonia hosts each `Popup` in the window's `OverlayLayer` (an
  `OverlayPopupHost`). That suits a terminal well: the palette, completions, confirmation and help draw over the
  screen, take clicks and focus, and every key still tunnels through the window's handler, so the leaked-escape
  filter guards the popups' text boxes too. A test that clicks in a popup must wait for it to be open and drawn: a
  frame still showing the previous popup takes no click (it once looked like a click falling through a reopened
  dialog; it was the test, `OverlayViewTests.The_answer_buttons_cancel_and_apply_when_clicked`).
- **No dialog control in this package.** `Consolonia.Controls` has none, so the fix confirmation is a `Popup` with
  the shared `Pane` for its frame and title. If Consolonia has a dialog host on `main`, HermitCrab would use it.
- **`CheckBox` symbols are theme keys, which is the right shape.** Consolonia's `CheckBox` draws its box from
  `ThemeCheckBoxNotSelectedSymbol` / `ThemeCheckBoxSelectedSymbol`: Modern's are `☐` and `🗹`, TurboVision's `[ ]`
  and `[x]`. The design wants `[ ]` / `[x]`, so Settings defines those two keys in its own resources and the stock
  `CheckBox` theme does the rest; a click toggles it through `IsChecked`, bound both ways. (Whether `🗹` takes two
  cells, as `☑` does in finding 1, wasn't measured.)
- **No `ToggleSwitch` theme in the package we use.** `main` has `Templates/Controls/ToggleSwitch.axaml`; the
  `12.1.4.14-alpha.2913` package doesn't, so a `ToggleSwitch` there draws nothing (Avalonia finds a theme by
  exact type, as with `TabStrip` in finding 7). Not needed: the design's settings are check boxes. 12.1.4.21 has it.
- **`DataGrid` is a separate package** (`Consolonia.Controls.DataGrid` on `main`). Not used: the backends table is
  rows of a `ListBox` (a `Grid` of columns in each), because one selection runs through the backends, the toggles
  and the field below them, and `j`/`k` move through all of them.
- **`ProgressBar` with `IsIndeterminate` is Consolonia's busy indicator,** a block sweeping a `░` track, and it
  animates in the terminal as is. The loading screen shows it under the spinner line, coloured through its
  `BorderBrush`.
- **A `Button` click is delayed a quarter second** (`ButtonExtensions.DelayPress`, 0.25 s in the theme), so the
  press shows. Worth knowing in tests: a click on Try again loads a moment later.

## Not Consolonia's

For the record, not for Tom.

- **Avalonia's lists don't page.** `ListBox` and `TreeView` lay out their rows in a `VirtualizingStackPanel`, whose
  keyboard navigation handles ↑↓, Home and End but not PgUp/PgDn (`VirtualizingStackPanel.GetControl` has no case
  for them; the plain `StackPanel` has). HermitCrab keeps PgUp/PgDn as the shell's on its list panes (ten rows;
  `ShellViewModel.OwnerOf`) and lets the detail and diff scroll viewers page themselves. For Avalonia; it may be worth
  raising there anyway.
- **Avalonia's `ScrollViewer` doesn't take Home and End.** `ScrollViewer.OnKeyDown` handles PgUp/PgDn only
  (Consolonia adds the arrows, finding 8). The Log's Home/End (and g/G, delivered as them) are a two-case key
  handler calling `ScrollToHome` and `ScrollToEnd` (`Views/Log/LogView.axaml.cs`), and the fix confirmation does the
  same (`Views/Overlays/ConfirmDialog.axaml.cs`).
- **Word wrap is Unicode line breaking.** Avalonia's text layout breaks a long word after `-` or `/` (`--no-` /
  `tty`, `.chezmoiscripts/` / `run_onchange_…`), not only at spaces. Arguably better than breaking only at spaces,
  as the old renderer did; `WideStatusViewTests.Wrapping_breaks_a_long_word_after_a_hyphen` pins it. It shows in the
  detail pane, the narrow split and the board drawer, on long fix paths.
- **A value set on an element in XAML beats any style**, so a glyph or colour a later style must change has to come
  from a style too.
- **Setting a styled property to its default raises no change.** A board column whose `Group` is `Drifted` (the
  enum's first value) never ran its change handler, so it applies its class once at construction too.
- **A `MultiBinding` re-runs only when one of its own bindings changes.** The "— needs local session" suffix on a
  can't-check group (design 1b) is computed from the group's items, but its binding named only the group and the
  mode, so a brew package that later joined the group over SSH left the suffix saying something untrue. It also
  binds the group's `Count` now (`Views/Status/ItemsList.axaml`), as the header beside it does; found porting the
  old renderer's test at the cut-over
  (`WideStatusViewTests.Over_ssh_a_cant_check_group_says_it_needs_a_local_session_only_when_that_is_why`).
- **Update in the same frame.** An overlay that posts its update to the dispatcher can let Consolonia render a frame
  in between (the new ghost text with the old completions). Updating as the view model changes keeps the two in one
  frame.
- **A list bound both ways clears its selection when its items are replaced, and writes that back.** The `:`
  completions are a new list on every keystroke, so `CommandLineViewModel.Refresh` sets the selection after raising
  the new list, not before; otherwise the ghost text vanished.
- **.NET re-enables terminal echo while a child process runs.** While a child process started with
  `ProcessStartInfo.RedirectStandardInput = false` runs, .NET puts the terminal back in its original mode, with
  echo and line buffering on. Every check HermitCrab ran did that, so keys typed during a check were echoed over
  the screen. Fixed in `CliRunner`, which now always redirects stdin and closes it when there's nothing to send.
  `CliRunnerTests` and `tests/e2e/tui-smoke.sh` both cover it.
