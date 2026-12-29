---
title: "HermitCrab docs"
navTitle: "Overview"
order: 0
description: "How HermitCrab checks a machine against its spec and fixes what has drifted."
---

HermitCrab shows, on one screen, whether a machine matches how you want it set up, and fixes what has drifted. Your
machine's spec lives in your chezmoi source repo: one `hermitcrab.yaml` beside your `Brewfile` and WinGet
configuration. HermitCrab asks each tool whether its part of the machine is right, and every fix goes through
`chezmoi apply`.

Outside the fix flow, HermitCrab can run [optional Windows app cleanup](/docs/setup/#optional-windows-app-cleanup)
for the current account (Appx) or all accounts (desktop Microsoft 365 and OneNote). It can also install its own prerequisites directly with your approval, including Homebrew,
git and chezmoi. On Windows it installs git
and chezmoi through WinGet, but can't install WinGet itself; it tells you how to get it. It also offers the GitHub CLI,
to keep your setup on GitHub, and on Windows to turn on WinGet's configuration; setup goes on without either.

## Start here

- [Install](/docs/install/): the one-line installer for macOS, direct downloads, and building from source.
- [Using HermitCrab](/docs/using/): the status screen, its keys and views, and the `hermitcrab` command line.
- [How it works](/docs/how-it-works/): why each tool does its own checking, how a fix gets past chezmoi's
  `run_onchange_` scripts, and the item states.

## Reference

- [The spec repo](/docs/spec-repo/): item kinds, where every file lives, and profiles for different kinds of machine.
- [Adding packages](/docs/adding-packages/): searching Homebrew, WinGet and mise, and what gets written where.
- [Toolchains](/docs/toolchains/): which tool owns each dev runtime (Node, Python, .NET, Rust, Go), and finding the
  other installs.
- [HermitCrab and mise](/docs/mise/): how mise fits in as a backend.
- [Setting up a clean machine](/docs/setup/): from nothing to set up, with one `chezmoi apply`.
- [Removing and undoing](/docs/removing/): how uninstall, undo and optional Windows app cleanup work, and starting over on a computer.
- [Recipes](/docs/recipes/): copy-paste entries for apps that need you to sign in, starting with Tailscale.

## Not built yet

Running checks over SSH against a machine with nothing installed (agentless), apt and dnf backends, and a view of
several machines at once are planned, not built. Today HermitCrab checks the machine it runs on.
