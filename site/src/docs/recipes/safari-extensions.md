---
title: "Set up Safari extensions"
navTitle: "Safari extensions"
order: 9.2
parent: "/docs/recipes/"
templateEngineOverride: njk,md
description: "Install Safari extensions from the Mac App Store, and have HermitCrab check that each one is turned on."
---

Safari extensions come inside apps from the Mac App Store. HermitCrab can install the app, but only you can turn the
extension on in Safari. A recipe checks for that, and opens the app so you can do it.

| App | App Store id | Recipe |
| --- | --- | --- |
| 1Password for Safari | 1569813296 | `1password-safari@1` |
| Kagi for Safari | 1622835804 | `kagi-safari@1` |
| Save to Raindrop.io | 1549370672 | `raindrop-safari@1` |
| Simplify for Gmail | 1544668450 | `simplify-gmail-safari@1` |

These recipes, and names with spaces in `hermitcrab.yaml`, need HermitCrab 0.3.0 or later.

## 1. Add the app

HermitCrab searches the App Store with [mas](https://github.com/mas-cli/mas): run `brew install mas` first if you don't
have it, and sign in to the App Store app.

Press `a` on the status screen, search for `1password for safari`, and pick the App Store result. The form offers the
recipe under it, already on: leave it on and press `↵`. Already have the app in your repo? Press `c` on it to edit it, and
turn the recipe on there.

## 2. Or write it by hand

In your `Brewfile`:

```ruby
mas "1Password for Safari", id: 1569813296
mas "Kagi for Safari", id: 1622835804
mas "Save to Raindrop.io", id: 1549370672
mas "Simplify for Gmail", id: 1544668450
```

Then copy the entry for each one you use into the `items` list in your `hermitcrab.yaml`:

{% example "safari-extensions.yaml" %}

## 3. Turn it on

Press `S`, or run `hermitcrab setup`. Once the app is installed, HermitCrab offers to open it. Turn the extension on in
**Safari › Settings › Extensions**, allow it on the websites you want, then answer yes to check again. Until it's on, the
item is **manual** and says where to turn it on.

## What counts as set up

The check reads Safari's own list of extensions, in Safari's folder in your Library. It looks at Safari's default
profile, and only at whether the extension is on: signing in to it and the websites it's allowed on are up to you.

macOS may ask whether your terminal can access data from other apps. If you say no, the item stays **manual** and says so.
To allow it later, turn your terminal on in **System Settings › Privacy & Security › Full Disk Access**. If you'd rather
not, turn the recipe off: the app still installs.

## Any other extension

Every other Safari extension in the App Store installs the same way. To have HermitCrab check that it's on, write the
check on its entry. With the app installed, find the extension's bundle id and its path:

```sh
pluginkit -m -v -p com.apple.Safari.web-extension
```

Then find the team id for that path:

```sh
codesign -dv "/Applications/Example.app/Contents/PlugIns/Example Extension.appex" 2>&1 | grep TeamIdentifier
```

Put both in the check, with a backslash before each dot in the bundle id:

```yaml
  - id: Example
    kind: package
    backend: brew
    os: macos
    setup-check: |
      list="$HOME/Library/Containers/com.apple.Safari/Data/Library/Safari/WebExtensions/Extensions.plist"
      on=$(plutil -extract 'com\.example\.app\.extension (TEAMID1234).Enabled' raw "$list" 2>/dev/null)
      [ "$on" = true ] && exit 0
      echo "Turn on Example in Safari › Settings › Extensions."
      exit 1
    setup-launch: open -a Example
```
