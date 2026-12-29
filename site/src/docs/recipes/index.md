---
title: "Recipes"
navTitle: "Recipes"
order: 9
description: "Library entries for apps that need a person to finish setting them up, named in one line of your spec."
---

Some apps aren't ready when they're installed: someone still has to sign in, or approve something. A recipe from
HermitCrab's library tells it how to check for that, and what to open so you can do it, in one line of your
`hermitcrab.yaml`.

- [Tailscale](/docs/recipes/tailscale/): install it, sign in, and check that this machine is on your tailnet.
- [Safari extensions](/docs/recipes/safari-extensions/): install one from the App Store, and check that it's turned on in
  Safari.

`recipe:` needs HermitCrab 0.3.0 or later.

## How a recipe works

The package itself stays in your Brewfile or WinGet configuration. Its entry in `hermitcrab.yaml` names the recipe and
the version it uses:

```yaml
  - id: tailscale-app
    kind: package
    backend: brew
    os: macos
    recipe: tailscale@1
```

You don't have to write it yourself. When you add a package the library has a recipe for, the Add screen offers it under
the package, already on, with what it checks; `i` shows the commands it runs. Turn it off and the package is added as any
other. For a package already in your repo, press `c` to edit it and turn the recipe on there.

A published version of a recipe never changes, and nothing moves your repo to a newer one by itself. When the library has
one, the item's details say so, and `↵` then `v` shows what changes on each OS before you decide.

## Writing your own

A recipe fills in these fields. You can write them on the entry instead, and any you write win over the recipe's:

| Field | What it does |
| --- | --- |
| `setup-check` | Runs once the package is installed, in `/bin/sh` on a Mac and PowerShell on Windows. Exit 0 means it's set up. Exit 1 shows the item as **manual**, with the first line the check printed. |
| `setup-launch` | Optional. A command that opens the app. **Set up this machine** (`S`) and `hermitcrab setup` offer to run it, then check again when you say you're done. |
| `setup-wait: true` | Optional. Setup stops here until the check passes, for an app that later steps need. It works with a recipe too. |

HermitCrab asks before it opens anything, and never signs in for you. With `--yes`, over SSH or without a desktop, it says
what's left to do instead.
