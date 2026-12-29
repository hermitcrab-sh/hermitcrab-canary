# Contributing

Thanks for your interest. HermitCrab is early and its design still moves, so **please open an issue before a pull
request** for anything beyond a small fix, so we can agree on the approach first.

## Building and testing

See [Building from source](README.md#building-from-source). In short: the .NET 10 SDK, `dotnet build`, and
`dotnet test --project <test project>`. Tests use MSTest with AwesomeAssertions on Microsoft Testing Platform, so
runner options such as `--filter` go after `--`.

The build treats warnings as errors and checks the code is Native AOT compatible, so a change that builds with
warnings won't build here.

Every pull request, and every push to `main`, is built and tested on Linux by `.github/workflows/ci.yml`. The suite is
developed on macOS, and `release.yml` runs it there again before each release.

## Conventions

- **Fixes go through chezmoi.** HermitCrab checks with each tool and fixes drift with `chezmoi apply`.
  [docs/how-it-works.md](docs/how-it-works.md) covers direct prerequisite installs and opt-in Windows app cleanup.
- **Colours only through theme tokens.** Views name a token, never a hex value; the theme presets are the one place
  colours are defined (`src/HermitCrab.Tui/Themes/`). `ThemeTokenTests` checks it.
- **Tests come with the change**, next to the tests already there for that code. Prefer tests that drive the logic
  directly; where the behaviour is the real thing (a process, a pty, the file watcher), keep one test on it and the
  rest on the logic, so the suites stay fast.
- Match the style around your change; `.editorconfig` has the formatting rules.

## Licence

By contributing, you agree that your contributions are licensed under the [MIT License](LICENSE).
