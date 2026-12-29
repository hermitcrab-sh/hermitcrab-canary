# Code from Avalloy

HermitCrab started on [Avalloy](https://github.com/avalloy-dev/avalloy), an application platform for Avalonia apps by
the same author, and took its preferences, theme and command-palette pieces from the `Avalloy.Base` package (0.23.0).
To build from public packages alone, HermitCrab now carries its own copy of exactly the code it used, and references
no Avalloy package. The copied code is MIT, (c) John Campion, and every copied file says where it came from in its
first lines.

## What was copied, and where it lives

| Avalloy type (0.23.0) | Now | Used by |
| --- | --- | --- |
| `PreferencesService<T>`, `IPreferencesModel`, `PreferencesLocation`, `CamelCaseEnumConverter<T>` (with `ContextFormatGuard`), `DebouncedFileWatcher` | `src/HermitCrab.Ui/Settings/` | The Settings screen's `preferences.json`: loaded at start, saved as it changes (debounced), reloaded when edited outside HermitCrab. `HermitCrabPreferences`, `DisplayGroup`, `HermitCrab.Tui/Program.cs`, `ShellWindow`. |
| `CommandPaletteViewModel`, `PaletteItem`, `PaletteOptions`, `PaletteMatching`, `PaletteSearch` | `src/HermitCrab.Ui/Palette/` | The `^p` palette's filtering, selection and run-then-close order (`ShellViewModel`, `OverlayLayer`, `PalettePopup`). Its rows come from HermitCrab's own command table. |
| `PresetCatalog`, `Preset`, `TokenSchema`, `TokenKind`, `ResourceCascade`, `ResourceTokens` | `src/HermitCrab.Tui/Theming/` | Loading the embedded `hermitcrab-nocturne` theme preset and putting every token in the app's resources (`TuiApp.ApplyTheme`). These need Avalonia, so they stay in HermitCrab.Tui, and HermitCrab.Ui has no Avalonia dependency. |

`PreferencesLocation` inlines the one line it needed from Avalloy.Common's `AppPaths` (the platform's config folder).

Left out, because nothing in HermitCrab reached them: the command registry and keyboard dispatcher, keymaps, the
palette's registry and keymap row builders and its Avalonia key handler (`HandleKey`; HermitCrab's shell routes the
palette's keys itself), the recents store, appearance preferences, the other file watchers, and Avalloy's theming
controllers.

Avalloy's own tests for the copied code came with it, trimmed the same way, in `tests/HermitCrab.Ui.Tests`
(`CommandPalette*Tests`, `Preferences*Tests`, `DebouncedFileWatcher*Tests`).

## What stays compatible

- **`preferences.json`**: same location (the platform's config folder, `HermitCrab/`, or `HERMITCRAB_PREFS_DIR`;
  a `.location` file there holding an absolute path, as before) and the same format (camelCase names and enums,
  comments and trailing commas accepted, nulls written). Settings written by earlier HermitCrab builds load unchanged;
  `SettingsViewModelTests` holds a file Avalloy 0.19.2's service wrote.
- **Theme presets**: the same JSON (`name`, `kind`, `variant`, `tokens`), so `src/HermitCrab.Tui/Themes/*.json` is
  read exactly as before.

## Why these pieces, and not the dispatcher

In a terminal, keys don't arrive the way Avalloy's keyboard dispatcher expects: `?` and `:` come with no `Key`, only a
symbol, and `Mod+` resolves to Cmd on macOS, which a terminal never sees. HermitCrab keeps one command table instead
(`ShellCommand`: id, label, key, can-run, run), which feeds the keys, the palette and the `?` help.

The engine's process runner (`src/HermitCrab.Engine/Processes/CliRunner.cs`, `CliResult.cs`) was copied from Avalloy
earlier, for the same reason: the engine must not depend on a UI package.
