#!/usr/bin/env bash
# For a Windows-only preview (release.yml run with `preview` ticked and platforms=windows, which builds nothing on
# macOS): carries the two Mac archives over from the preview published now, so the new preview still has all five
# assets and the Mac install line keeps working. Each archive is checked against the published SHA256SUMS before it is
# reused, and its line goes into <dist>/SHA256SUMS.macos, as the macOS build job would have written it, for
# check-release-assets.sh to join and check.
#
# Usage: carry-macos-assets.sh <dist folder>
# Environment: REPO (owner/name), RUN_NUMBER, GH_TOKEN for gh. GITHUB_OUTPUT, when set, gets `from=<notes line>`: the line
# publish-preview.sh adds to the notes (MACOS_FROM) to say which earlier preview built the Mac archives. When the
# preview carried them over itself, its line is kept, so it always names the run that built them.
#
# With no published preview, it takes them from this run's own draft (preview-staging-<run>) instead: that is a re-run
# of a run that failed after deleting the old preview (publish-preview.sh, steps 5 and 6), and the draft holds the
# archives and notes line this run carried the first time.
set -euo pipefail

dist=${1:?usage: carry-macos-assets.sh <dist folder>}
: "${REPO:?}" "${RUN_NUMBER:?}"

tag=preview
mac=(hermitcrab-osx-arm64.tar.gz hermitcrab-osx-x64.tar.gz)
for name in "${mac[@]}" SHA256SUMS.macos; do
    [ ! -e "$dist/$name" ] || { echo "::error::$dist/$name is there already; this run built for macOS"; exit 1; }
done

# found <tag>: the release's name, or nothing when GitHub has no such release; any other gh failure stops the script.
found() {
    local out
    if out=$(gh release view "$1" --repo "$REPO" --json name --jq .name 2>&1); then printf '%s' "$out"; return; fi
    [[ "$out" == *"release not found"* ]] || { echo "::error::gh release view $1: $out" >&2; exit 1; }
}
name=$(found "$tag")
if [ -z "$name" ]; then
    tag="preview-staging-$RUN_NUMBER"
    name=$(found "$tag")
    [ -n "$name" ] || {
        echo "::error::there is no published preview to carry the Mac archives from. Run with platforms=all to build them."
        exit 1
    }
    echo "There is no published preview; this is a re-run, so the Mac archives come from its own draft ($tag)."
fi
body=$(gh release view "$tag" --repo "$REPO" --json body --jq .body | tr -d '\r')
echo "Carrying the Mac archives over from '$name' ($tag)"

from=$(mktemp -d)
trap 'rm -rf "$from"' EXIT
gh release download "$tag" --repo "$REPO" --dir "$from" \
    --pattern "${mac[0]}" --pattern "${mac[1]}" --pattern SHA256SUMS

sums=''
for archive in "${mac[@]}"; do
    [ -f "$from/$archive" ] || { echo "::error::the preview '$name' has no $archive"; exit 1; }
    line=$(grep -E "^[0-9a-f]{64}  $archive\$" "$from/SHA256SUMS" || true)
    [ "$(grep -c . <<<"$line")" = 1 ] || {
        echo "::error::the preview's SHA256SUMS has no single line for $archive"; exit 1; }
    sums+="$line"$'\n'
done
printf '%s' "$sums" >"$from/SHA256SUMS.macos"
(cd "$from" && sha256sum -c SHA256SUMS.macos) || {
    echo "::error::the preview's Mac archives don't match its SHA256SUMS"; exit 1; }

cp "$from/${mac[0]}" "$from/${mac[1]}" "$from/SHA256SUMS.macos" "$dist/"

# The notes line: the earlier preview's own, when it carried them too, else one naming it.
line=$(grep -m 1 '^- Mac archives: ' <<<"$body" || true)
if [ -z "$line" ]; then
    built_by=$(sed -n 's/^- Built by \(.*\)$/\1/p' <<<"$body" | head -n 1)
    line="- Mac archives: not built by this run; carried over from the earlier preview \`${name#HermitCrab }\`${built_by:+, built by $built_by}"
fi
echo "$line"
if [ -n "${GITHUB_OUTPUT:-}" ]; then printf 'from=%s\n' "$line" >>"$GITHUB_OUTPUT"; fi
