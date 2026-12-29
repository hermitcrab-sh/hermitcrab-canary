#!/usr/bin/env python3
"""Fails when a change edits or removes a library entry version that's already published on the base branch.

A spec pins an entry (`recipe: tailscale@1`, `tweak: id@2`), so a published version never changes and never goes away
(src/HermitCrab.Engine/Library/README.md). PublishedLibraryTests holds library.json to published.lock in one tree; this
holds both to the base branch, so changing an entry and its lock line together doesn't get through.

Usage: python3 -I tools/check-library-published.py origin/main   (the base must be fetched: git fetch origin main)
"""
import hashlib
import json
import pathlib
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
LIBRARY = "src/HermitCrab.Engine/Library/library.json"
LOCK = "src/HermitCrab.Engine/Library/published.lock"
KINDS = ("settings", "recipes")


def at(ref, path):
    run = subprocess.run(["git", "-C", str(ROOT), "show", f"{ref}:{path}"], capture_output=True, text=True, encoding="utf-8")
    return run.stdout if run.returncode == 0 else None


def lines(text):
    return [line for line in (text or "").splitlines() if line and not line.startswith("#")]


def entries(text):
    library = json.loads(text) if text else {}
    return {(kind, f"{e['id']}@{e['version']}"): e for kind in KINDS for e in library.get(kind, [])}


def fingerprint(entry):
    # As tools/update-tweaks.py and PublishedLibraryTests compute it.
    text = json.dumps(entry, sort_keys=True, separators=(",", ":"), ensure_ascii=True)
    return hashlib.sha256(text.encode("ascii")).hexdigest()


def main():
    if len(sys.argv) != 2:
        sys.exit("usage: check-library-published.py <base ref>")
    base = sys.argv[1]
    if subprocess.run(["git", "-C", str(ROOT), "rev-parse", "--verify", "--quiet", base], capture_output=True).returncode != 0:
        sys.exit(f"{base} isn't fetched, so there's nothing to compare with. Run: git fetch origin main")

    problems = []
    published, now = lines(at(base, LOCK)), lines((ROOT / LOCK).read_text(encoding="utf-8"))
    if now[:len(published)] != published:
        changed = [line for line in published if line not in now]
        problems += [f"published.lock lost or changed: {line}" for line in changed] or ["published.lock's lines were reordered; only add lines at the end"]

    before, after = entries(at(base, LIBRARY)), entries((ROOT / LIBRARY).read_text(encoding="utf-8"))
    for key, entry in before.items():
        if key not in after:
            problems.append(f"{key[0]} {key[1]} is published on {base} and was removed. Put it back.")
        elif fingerprint(after[key]) != fingerprint(entry):
            problems.append(f"{key[0]} {key[1]} is published on {base} and was changed. Put it back and add a new version.")

    for problem in problems:
        print(problem)
    if problems:
        sys.exit(1)
    print(f"no published library version changed since {base} ({len(before)} were published there)")


if __name__ == "__main__":
    main()
