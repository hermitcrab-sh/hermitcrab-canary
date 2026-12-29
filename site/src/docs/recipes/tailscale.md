---
title: "Set up Tailscale"
navTitle: "Tailscale"
order: 9.1
parent: "/docs/recipes/"
templateEngineOverride: njk,md
description: "Install Tailscale on a Mac or Windows PC, sign in, and have HermitCrab check that it's done."
---

Install [Tailscale](https://tailscale.com) with your other packages, and have setup walk you through signing in.

`recipe:` needs HermitCrab 0.3.0 or later. With an older one, [write the check out](#write-your-own-check) instead.

## 1. Add the package

Press `a` on the status screen and search for `tailscale`. On a Mac, pick the cask `tailscale-app`; on Windows,
`Tailscale.Tailscale`. The form offers the Tailscale recipe under the package, already on: leave it on and press `↵`.
Press `i` on the recipe's row first to see the commands it runs on each OS. If you also add the other OS's package, it
gets the recipe too.

The form writes the package to your `Brewfile` or `configuration.dsc.yaml`, and one line on its entry in your
`hermitcrab.yaml`. Already have Tailscale in your repo? Press `c` on it to edit it, and turn the recipe on there.

## 2. Or write it by hand

On a Mac, in your `Brewfile`:

```ruby
cask "tailscale-app"
```

On Windows, under `resources` in your `configuration.dsc.yaml`:

```yaml
    - resource: Microsoft.WinGet.DSC/WinGetPackage
      id: tailscale
      directives:
        description: Tailscale
      settings:
        id: Tailscale.Tailscale
        source: winget
```

Then copy the entry for each OS you use into the `items` list in your `hermitcrab.yaml`:

{% example "tailscale.yaml" %}

`tailscale@1` is version 1 of the recipe. A published version never changes, so the same check runs on every machine
until you move to another one.

## 3. Set up the machine

Press `S`, or run `hermitcrab setup`. Once Tailscale is installed, HermitCrab offers to open it. Sign in there, then
answer yes to check again.

- **On a Mac**, macOS first asks you to allow Tailscale's network extension and its VPN configuration.
  [Tailscale's guide](https://tailscale.com/docs/concepts/macos-sysext) shows where to find both.
- **On Windows**, choose **Log in** from the Tailscale icon in the taskbar's notification area.

If your tailnet needs an admin to approve new devices, the item stays **manual** and says so until someone does.

## What counts as set up

The check reads `tailscale status --json`. Being signed in is enough, even while Tailscale is turned off, so
disconnecting for a while doesn't make the machine look unfinished.

## When later steps need your tailnet

By default you can leave the sign-in for later and setup carries on. If something after it is only reachable over
Tailscale, make setup wait by adding two lines to the entry:

```yaml
    stage: 20
    setup-wait: true
```

Everything in a later stage, and everything with no stage, then waits until you're signed in. See
[Adding packages](/docs/adding-packages/) for how stages are numbered.

## When the library has a newer version

HermitCrab never moves `tailscale@1` by itself. When its library has a newer version of the recipe, the item's details
say so: press `↵` on the item, then `v`, to see what changes on each OS: each line of the check and of what it opens, taken out or put in.
Only `y` moves your repo to it. Until then the item keeps checking with the version it names, and looks the same.
Once you've moved, a machine whose HermitCrab hasn't got the new version yet shows the item as **check failed** until
its library or HermitCrab updates.

## Write your own check

To change what counts as set up, write the check on the entry instead of naming the recipe. A `setup-check` or
`setup-launch` on the entry always wins over a recipe's, so you can also keep `recipe:` and replace just one of them.
This is the recipe written out, which works with any HermitCrab that has setup checks:

{% example "tailscale-own-check.yaml" %}

`setup-check` runs in `/bin/sh` on a Mac and PowerShell on Windows. Exit 0 means it's set up; exit 1 shows the item as
**manual**, with the first line the check printed. `setup-launch` is what setup offers to open.
