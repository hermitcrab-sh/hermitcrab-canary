#!/usr/bin/env bash
# Publishes a checked dist folder (check-release-assets.sh) as the rolling GitHub prerelease tagged `preview`, which
# the installers' --preview installs (docs/releasing.md#preview-builds). Each preview replaces the one before, under
# the same five asset names a release has, so .../releases/download/preview/<name> is always the newest preview. It is
# always a prerelease and never latest, so .../releases/latest/... and an ordinary install never see it.
#
# Usage: publish-preview.sh <dist folder>
# Environment (release.yml's preview job sets them; never interpolated into the script):
#   REPO        owner/name          SHA         the commit built      REF_NAME    the branch (or tag) it was built from
#   VERSION     0.2.2-preview.57    RUN_NUMBER  57                    RUN_URL     the workflow run's page
#   GH_TOKEN    for gh, with contents: write
#   MACOS_FROM  optional: for a Windows-only preview, carry-macos-assets.sh's one line naming the earlier preview the
#               Mac archives come from, added to the notes
#
# In this order, which keeps the gap small and makes a re-run safe:
#   1. Delete any draft an earlier, failed run left (tag preview-staging-<run>).
#   2. Stop if the published preview comes from a later run, so a slow older run never replaces a newer one.
#   3. Create a draft under the tag preview-staging-<run> with all five assets, and check GitHub holds each one, whole.
#      A draft creates no tag and nobody downloads it, so this can take as long as it takes.
#   4. Point the `preview` tag at SHA, creating it the first time.
#   5. Delete the published preview release. Its tag stays.
#   6. Publish the draft as `preview`: tag preview, prerelease, not latest. Then check that is what GitHub has.
# Until step 5 the old preview serves in full. Between 5 and 6, two API calls apart, .../download/preview/... is a 404,
# which the installers report as "no preview build". An install that straddles the swap gets the new SHA256SUMS and an
# old archive (or the reverse), which fails its checksum check and installs nothing. A failure at any step leaves either
# the old preview whole or no preview, and the next run (or a re-run of this one) starts again at step 1.
set -euo pipefail

dist=${1:?usage: publish-preview.sh <dist folder>}
: "${REPO:?}" "${SHA:?}" "${REF_NAME:?}" "${VERSION:?}" "${RUN_NUMBER:?}" "${RUN_URL:?}"
macos_from=${MACOS_FROM:-}
[[ "$macos_from" != *$'\n'* ]] || { echo "::error::MACOS_FROM is more than one line"; exit 1; }

tag=preview
staging="preview-staging-$RUN_NUMBER"
title="HermitCrab $VERSION"
# The asset contract, as check-release-assets.sh checks it.
assets=(hermitcrab-osx-arm64.tar.gz hermitcrab-osx-x64.tar.gz hermitcrab-win-x64.zip hermitcrab-win-arm64.zip SHA256SUMS)
files=()
for name in "${assets[@]}"; do
    [ -f "$dist/$name" ] || { echo "::error::missing $dist/$name"; exit 1; }
    files+=("$dist/$name")
done

# Every release, drafts included: id, tag, draft, name, one per line.
releases() { gh api --paginate "repos/$REPO/releases?per_page=100" --jq '.[] | [.id, .tag_name, .draft, .name] | @tsv'; }

# 1. Drafts a failed run left behind. Only one preview job runs at a time (release.yml's concurrency group), so none of
# them is still being filled.
listing=$(releases)
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$draft" = true ] && [[ "$release_tag" == preview-staging-* ]]; then
        echo "Deleting the draft '$name' ($release_tag) an earlier run left"
        gh api -X DELETE "repos/$REPO/releases/$id" >/dev/null
    fi
done <<<"$listing"

# 2. The preview there now, if any, and the run it came from (its title ends -preview.<run>).
old_id='' old_name=''
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$tag" ] && [ "$draft" = false ]; then old_id=$id old_name=$name; fi
done <<<"$listing"
if [ -n "$old_id" ]; then
    old_run=$(printf '%s' "$old_name" | sed -n 's/.*-preview\.\([0-9][0-9]*\)$/\1/p')
    echo "The preview now: '$old_name'"
    if [ -n "$old_run" ] && [ "$old_run" -gt "$RUN_NUMBER" ]; then
        echo "::error::the preview is already '$old_name', from run $old_run, later than this run ($RUN_NUMBER); it was left as it is. To publish this commit as the preview, run the workflow again."
        exit 1
    fi
else
    echo "There is no preview yet."
fi

# 3. The new preview, as a draft with every asset.
notes=$(mktemp)
trap 'rm -f "$notes"' EXIT
server=${GITHUB_SERVER_URL:-https://github.com}
cat >"$notes" <<EOF
**An untested preview build, not a release.** It may be broken. Each new preview build replaces this one.

- Version: \`$VERSION\` (\`hermitcrab --version\` says it)
- Built from \`$REF_NAME\` at commit $server/$REPO/commit/$SHA
- Built by $RUN_URL${macos_from:+
$macos_from}

To install it, on a Mac:

\`\`\`sh
curl -fsSL https://hermitcrab.sh/preview.sh | sh
\`\`\`

On Windows, in PowerShell:

\`\`\`powershell
irm https://hermitcrab.sh/preview.ps1 | iex
\`\`\`

To go back to the released version, run the ordinary install line from https://hermitcrab.sh/docs/install/.
EOF

echo "Creating the draft '$title' ($staging) at $SHA"
gh release create "$staging" "${files[@]}" --draft --prerelease --latest=false --target "$SHA" \
    --title "$title" --notes-file "$notes"

draft_id=''
listing=$(releases)
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$staging" ] && [ "$draft" = true ]; then draft_id=$id; fi
done <<<"$listing"
[ -n "$draft_id" ] || { echo "::error::the draft $staging isn't among the releases after creating it"; exit 1; }

uploaded=$(gh api "repos/$REPO/releases/$draft_id/assets?per_page=100" --jq '.[] | [.name, .size, .state] | @tsv')
for name in "${assets[@]}"; do
    size=$(wc -c <"$dist/$name" | tr -d ' ')
    line=$(awk -F'\t' -v n="$name" '$1 == n' <<<"$uploaded")
    [ "$line" = "$name"$'\t'"$size"$'\t'uploaded ] || {
        echo "::error::the draft's $name is '${line:-missing}', not $size bytes uploaded"; exit 1; }
done
echo "The draft holds all ${#assets[@]} assets."

# 4. The tag, at the commit built. A lightweight tag, moved by force: it is only ever "the newest preview".
if gh api "repos/$REPO/git/ref/tags/$tag" >/dev/null 2>&1; then
    gh api -X PATCH "repos/$REPO/git/refs/tags/$tag" -f sha="$SHA" -F force=true >/dev/null
else
    gh api -X POST "repos/$REPO/git/refs" -f ref="refs/tags/$tag" -f sha="$SHA" >/dev/null
fi
echo "Tag $tag is at $SHA."

# 5 and 6. The swap.
if [ -n "$old_id" ]; then
    gh api -X DELETE "repos/$REPO/releases/$old_id" >/dev/null
    echo "Deleted the old preview, '$old_name'."
fi
gh api -X PATCH "repos/$REPO/releases/$draft_id" -f tag_name="$tag" -F draft=false -F prerelease=true \
    -f make_latest=false >/dev/null

# What GitHub now says.
published=$(gh api "repos/$REPO/releases/tags/$tag" --jq '[.id, .draft, .prerelease, .name] | @tsv')
[ "$published" = "$draft_id"$'\t'false$'\t'true$'\t'"$title" ] || {
    echo "::error::the $tag release is '$published', not the published prerelease '$title' (id $draft_id)"; exit 1; }
at=$(gh api "repos/$REPO/git/ref/tags/$tag" --jq '.object.sha')
[ "$at" = "$SHA" ] || { echo "::error::tag $tag is at $at, not $SHA"; exit 1; }
latest=$(gh api "repos/$REPO/releases/latest" --jq '.tag_name' 2>/dev/null || true)
[ "$latest" != "$tag" ] || { echo "::error::GitHub marks the preview as the latest release"; exit 1; }
echo "Published '$title' as the $tag prerelease, at $SHA. The latest release is still ${latest:-none}."
