# The views

HermitCrab's TUI is built from Consolonia's controls and XAML: "the whole point of switching to Consolonia is to use
its tools and capabilities". `Views/Shell/ShellWindow` is the one window, and there is no other way to draw the
screen: the cell renderer it replaced, and the `HERMITCRAB_TUI` switch between them, were deleted at the cut-over
(2026-11-06).

## How the views work

Every screen is built from Consolonia's controls: a `ListBox` for `[1] States` and `[3] Items`, a `TreeView` for
`[2] Repo`, focusable `ScrollViewer`s for `[4]` and `[5]`, `TabStrip`s for the machines and views, a `TextBox` for
the `:` and `/` lines, `Popup`s for the overlays, `CheckBox`es, `Button`s, a `ProgressBar` and a `LineSeparator`. The
controls own keyboard focus, moving, scrolling and typing; the view models own what the screen means (which item is
selected, which groups are folded, the filter, every command).

### View models that controls can bind to (`HermitCrab.Ui`)

- **Collections are updated in place, never replaced.** `StatusViewModel.Rows` is one `ReadOnlyObservableCollection`
  for the screen's life; `SyncRows` brings it up to date with removes, moves and inserts, never a reset, so a
  `ListBox` keeps its containers, focus and selection. `RepoTreeViewModel.Nodes` (and `RepoNode.Children`) work the
  same way, keyed by file. Do the same for any list a control shows (the Log's lines already are).
- **A selection is bound both ways, and what a control sets is the user's choice.** `ListBox.SelectedItem` binds
  `Status.Selected` `TwoWay`. A write from the control ends the screen's own "stay on the first row" pick (the
  spike's bug), exactly as `j` did. But a list clears its selection while the row under it moves, and that isn't a
  choice: `Selected` refuses writes made during `SyncRows` and raises `Selected` again afterwards, so the control
  re-selects the row (`ControlBindingTests`). `SelectedGroup` (the States list) and `RepoTreeViewModel.Selected`
  (the tree) are settable the same way: choosing a state selects its header, choosing a file selects its item.
- **The focused pane follows keyboard focus, both ways.** `ShellViewModel.Focus` stays the pane that has focus:
  `WideStatusView` sets it when a control in a pane gets focus (a click, a list moving between rows), and focuses the
  pane's control (the selected row's container, for a list or tree) when the view model changes it (Tab, 1–5, ↵,
  Esc). The pane's accent border binds to `Focus`, so it stays on the pane while the `:` line has the keys.
- **Scrolling belongs to the controls.** The panes' `ScrollViewer`s own their offsets (`Controls/ScrollCaption`
  reads one for the `3–10/24` caption), and so do the narrow split's, the compact detail's and the Log's.
- **Settings' rows are observable too.** `SettingsViewModel.Rows` is one collection for the screen's life (the
  backends are inserted above the general settings once probed), `Selected` and `SelectedSection` are settable both
  ways, and each `SettingRow` is an `ObservableObject`: a `CheckBox` binds `IsOn` (setting it saves the preference),
  and the Spec repo's `TextBox` binds `Field`, which takes typing only while the row is being edited (`Draft`,
  mirrored as `SettingsViewModel.Editing`).
- **`ShellViewModel` keeps every command.** `HandleKeyAsync` does what each of the shell's keys means; the controls
  take the rest (below).

### Key routing (`Views/Shell/ShellWindow.axaml.cs`)

```mermaid
graph LR
  T[terminal key] --> W[ShellWindow tunnel handler<br/>marks it handled]
  W --> K[KeyTranslator]
  K --> F[LeakedEscapeFilter<br/>holds or drops a leaked sequence]
  F -->|each released key| O{ShellViewModel.OwnerOf}
  O -->|Shell: commands, Tab, 1-5, Enter, Esc| H[HandleKeyAsync]
  O -->|Control: moving, scrolling, typing| D[Deliver: our own KeyDown or TextInput<br/>to the focused control; j/k as Down/Up]
```

- **Every key is caught first**, in the window's tunnel handler, and marked handled, so Consolonia raises no text
  input of its own (it only does for an unhandled `KeyDown`). The workarounds stay in front: `KeyTranslator` and
  `LeakedEscapeFilter` (findings 2, 3). Those, and every other workaround, are listed with where they live in
  `docs/consolonia-findings.md`.
- **`ShellViewModel.OwnerOf` decides who has each key.** On the Status list in every layout: ↑↓ j/k Home/End are
  the focused control's, plus ←→ h/l in the Repo tree and PgUp/PgDn in the detail and diff (and the narrow split);
  everything else is the shell's, PgUp/PgDn on a list included (Avalonia's lists don't page;
  docs/consolonia-findings.md). On the board, ↑↓ j/k Home/End are the focused column's list's, and h/l ←→ between
  columns the shell's. The compact layout's full-screen detail scrolls itself; esc, ↵ and q close it. On the `:` and `/` lines: typed
  characters, ←→ Home/End and a Backspace with text are the text box's; Enter, Esc, Tab, ↑↓ and Backspace on an
  empty line are the shell's. On Settings, ↑↓ j/k Home/End are the form list's (␣ ↵ esc and PgUp/PgDn the shell's),
  and while the Spec repo is edited its text box types as the `:` line's does. On the Log, ↑↓ j/k PgUp/PgDn
  Home/End g/G are its scroll viewer's. A new control that takes keys widens `OwnerOf` for it and tests the rule in
  `ControlBindingTests`.
- **The control's keys are delivered as events we raise ourselves** (`Deliver`) on the focused control: a character
  as `TextInput` into a text box, a named key as `KeyDown`, and j/k (h/l in the tree, g/G in the Log) as ↓/↑ (←/→,
  Home/End). So nothing
  reaches a control except through the filter: a leaked `[1;2F` can no more type into a text box than fix a group.
  A control hidden since it took focus gets nothing; the key goes to the shell.
- **Why not `KeyBinding`s:** a gesture matches a `Key`, and a terminal sends `?`, `:` and other punctuation with
  no `Key` at all (only a symbol), with Shift as the symbol's case. And a binding would act before the escape filter
  had decided whether the key was real. The view model's command table, matched on the translated `KeyPress`, does
  both.

### Look (`Styles/HermitCrab.axaml`, `Program.cs`)

- **Consolonia's palette is HermitCrab's tokens.** Consolonia's controls take every colour from a dozen
  `Theme*Brush` keys; `TuiApp.ApplyTheme` defines each as a token in the application's resources, which are found
  before the theme's (`TuiApp.ConsoloniaPalette`). A control nobody restyled is already in HermitCrab's colours.
- **Control themes, keyed by type, for the controls the design shapes**: `ListBox`/`ListBoxItem` (no frame, the
  accent-900 band, a scroll bar only when needed), `TreeView`/`TreeViewItem` (a ▾/▸ fold chevron and a two-cell
  indent), `TabStrip`/`TabStripItem` (Consolonia has none, finding 7),
  `HcPaneScroller` (a pane's `ScrollViewer`, finding 8), and the `TextBox.line` class. Selected text colours are
  styles on `ListBoxItem:selected` and `TreeViewItem:selected`.
- **`Pane` is a `HeaderedContentControl`**: the header in the top border, the caption at its right, the accent
  border while `IsActive`. `Title` sets the header for the panes that only need text.
- **Colours only through tokens**, as before; `Transparent` backgrounds (which make a row's blank cells clickable)
  aren't a colour.

### The screens

- **Overlays are Popups** (`Views/Overlays/`): each view is an `OverlayPopup`, a `UserControl` whose content
  is a `Popup` that `OverlayLayer` opens where the design puts it (`OverlayContentBuilder` gives the cells, and
  `HelpTable` the `?` help's lines).
  Consolonia's window has no native popups, so Avalonia hosts them in the window's overlay layer and every key still
  goes through the window's filter. The palette is a query `TextBox` and a `ListBox` over the palette view model (`HermitCrab.Ui/Palette`, copied from Avalloy); the
  completions are a `ListBox` placed on the `:` line's `TextBox`; the fix confirmation is a focusable
  `ScrollViewer` and two `Button`s bound to `ShellViewModel.ConfirmFixCommand` and `CancelFixCommand`; the help is a
  focusable `ScrollViewer`. The lists in popups never take focus: typing stays in the text box, and ↑↓ move the
  selection through the view model (bound both ways), as Avalloy's palette does. `OwnerOf` gives the palette's
  query box its typing and the confirmation's scroll viewer its scrolling; the overlay's focus target gets focus
  through `ShellWindow.FollowFocus` and gives it back to the pane when it closes. A test that clicks in a popup
  must wait for it to be open and drawn: a frame still showing the last one takes no click.
- **Settings, Log and startup:** Settings is a `ListBox` of Sections and a `ListBox` form whose rows are
  the backends table (a `Grid` of columns per row: one selection runs through the backends, the toggles and the
  field, which a `DataGrid` couldn't share, and the Consolonia package we use has no `DataGrid` theme), `CheckBox`es,
  and a `TextBox` in a frame; under 120 columns the Sections go and the help sits under the form. The Log is a
  focusable `HcPaneScroller` over a virtualized `ItemsControl` that follows the end until scrolled back. Startup
  shows the spinner over Consolonia's indeterminate `ProgressBar`, and the welcome and load error have Try again and
  Quit `Button`s beside r, ↵ and q; their words are `StartupContent`'s. The Status views, Settings and the Log each
  have a `Follow()` that puts keyboard focus in their control, and `ShellWindow.FollowFocus` asks the one showing.
  The Spec view is a `TreeView` of the repo's files (as `[2] Repo` is) beside a focusable `HcPaneScroller` over the chosen
  file's lines; `SpecViewModel.Focus` follows keyboard focus both ways, as the Status panes' does, and `OwnerOf` gives the
  tree ↑↓ j/k Home/End and ←→ h/l, and the file's scroller ↑↓ j/k PgUp/PgDn Home/End g/G.
  The startup screens take no focus: their buttons aren't focusable (a click still presses them), and the window
  handles r, ↵ and q itself.
- **Narrow, compact and board:** the narrow and compact list is `ItemsList` with `ShowKind="False"`; the
  narrow split and the compact full-screen detail are one view (`Views/Board/NarrowDetail`): Consolonia's
  `LineSeparator` over a focusable `HcPaneScroller`. `NarrowStatusView` follows `ShellViewModel.Focus` both ways,
  the way `WideStatusView` does. `BoardView` doesn't use `Focus`: it puts keyboard focus on the selected card in
  the column `ShellViewModel.BoardColumn` names (the column of the selected item's state), or on that column's
  `ListBox` when it has no selected card, whenever the selection,
  the board, the view, an overlay or the layout changes; a card clicked or moved to becomes the selection
  (`BoardColumnView` selects it in the status view model), which moves `BoardColumn` with it. Each board column is a focusable `ListBox` over a
  collection synced in place, its cards `ListBoxItem`s with a bordered theme (`HcCard`; square corners and no
  dashes: findings 4 and 10). A column mirrors the view model's selection in code rather than binding it, since
  the three columns without it would each clear it. The narrow tab bar keeps the views `TabStrip` and shows the
  current view's tab alone; the board's header has the same strip.

The test harness reads focus and selection straight off the window (`WideStatusViewTests.Focused`, `InPane`), clicks
with `TestConsole.Click`, and streams checks into bound controls with `StatusRig.Build(ui: new AvaloniaDispatcher())`.

## Where things go

| Folder | What |
| --- | --- |
| `Host/` | Input workarounds in front of every key: `KeyTranslator` (findings 2), and `AvaloniaDispatcher`, which posts view-model updates to the UI thread |
| `Controls/` | Reusable controls: `Pane` (a `HeaderedContentControl`: the framed pane with an inset title and caption), `ScrollCaption`, `BusySpinner` (and its frames) |
| `Styles/` | `HermitCrab.axaml` (the `Pane` theme, Consolonia's controls restyled, text/row/hint classes), `Tokens.cs` (every colour token's name) and `Converters.cs` |
| `Views/` | `ScreenLayout` (the design's column widths and the narrow split's height) and `Words` (`Fit`, `Wrap`, `Home`: the few strings shaped before a control lays them out) |
| `Views/Shell/` | `ShellWindow` (loading, key routing), `TabBar`, `CommandRow`, `StatusBar` |
| `Views/Status/` | The wide Status screen and its five panes, `ItemsList` (the `ListBox` of `[3] Items`, and the narrow and compact list), `DetailSplit` |
| `Views/Board/` | The board view (`v`), the narrow/compact Status layouts with the compact full-screen detail, and the layout switch (`StatusLayouts`) |
| `Views/Overlays/` | Palette, `:` completions, confirm, help (`HelpTable`); the `/` filter line is `CommandRow`'s |
| `Views/Settings/` | Settings (`,`), wide and narrow: the Sections `ListBox`, the form `ListBox` (backends table, `CheckBox`es, the Spec repo `TextBox`), help |
| `Views/Log/` | The Log (`L`): a focusable scroll viewer that follows the end |
| `Views/Spec/` | The Spec view (`]`): `[1] Files` as a `TreeView`, `[2]` the file's numbered lines in a focusable scroll viewer; wide side by side, narrow stacked, compact one pane at a time |
| `Views/Startup/` | Loading (spinner and `ProgressBar`), the first-run welcome and the load error with their `Button`s, before there's a shell; their words are `StartupContent`'s |

A shared style or converter goes in `Styles/` (small and named by role) and a shared control in `Controls/`: add,
don't fork.

## Testing

`tests/HermitCrab.Tui.Tests/Xaml/` renders the real views into a capturing Consolonia console (`TestConsole`,
a `ConsoleBase` over Consolonia's `DummyConsoleOutput`) on a UI thread of its own (`XamlHost`), and asserts on the
cells (text and colours) and on the controls (focus, selection). Keys and clicks go through the console, so they
take Consolonia's input path. Screens are tested for behaviour and the design: what is where, which control has
focus, and the colours that carry meaning. `EveryScreenTests` draws every view in every layout, and
`ThemeTokenTests` holds every colour on screen to the preset. The tmux scripts (`tests/e2e/tui-smoke.sh`,
`tui-screenshot.sh`) run the real binary in a real terminal, and `tui-answering-terminal.py` runs it in a pty that
resizes during startup (finding 0).
