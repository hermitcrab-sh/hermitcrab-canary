#!/usr/bin/env bash
# Publishes a signed library file as the one asset of the rolling GitHub prerelease tagged `library`, which installed
# copies of HermitCrab download once a day (docs/releasing.md#library-updates). Each publish replaces the one before,
# under the same asset name, so .../releases/download/library/hermitcrab-library.signed is always the newest. It is
# always a prerelease and never latest, so .../releases/latest/... and the installers never see it.
#
# Usage: publish-library.sh <signed file>
# Environment (library.yml sets them; never interpolated into the script):
#   REPO        owner/name    SHA       the commit it's published from    RUN_NUMBER, RUN_URL    the workflow run
#   GH_TOKEN    for gh, with contents: write
#
#   REPLACE_UNTRUSTED  true only when ticked on a run by hand: go over a published file no trusted key verifies
#
# In this order, the one publish-preview.sh uses, which keeps the old library whole until the new one is uploaded and
# makes a re-run safe:
#   1. Stop unless main's tip has this same signed file, so re-running an old commit can never put back an older
#      library. The file is compared, not the commit: a push of something else to main doesn't block a publish.
#   2. Check the file against the keys in this commit's LibraryKeys.cs. Nothing signed by a key HermitCrab doesn't
#      know is uploaded, though HermitCrab would refuse it anyway.
#   3. If a library is published already: when it's this same file, run the final checks of step 8 and stop, having
#      changed nothing; fail when this one's
#      serial isn't higher, since HermitCrab would refuse it; fail when the published one doesn't verify, unless
#      REPLACE_UNTRUSTED. Only a release or asset GitHub confirms isn't there skips the comparison; any other failure
#      to ask stops the run.
#   4. Delete any draft an earlier, failed run left (tag library-staging-<run>).
#   5. Create a draft under the tag library-staging-<run> with the file, and check GitHub holds it whole.
#   6. Point the `library` tag at SHA, creating it the first time.
#   7. Delete the published library release. Its tag stays.
#   8. Publish the draft as `library`: prerelease, not latest. Then check that's what GitHub has, byte for byte.
# Between 7 and 8, two API calls apart, the download is a 404; HermitCrab counts that as a failed check and tries
# again the next day. A run that fails anywhere is fixed by running it again: the leftover draft goes at step 4, and with
# no published release there's nothing to compare against.
#
# GitHub can take a few seconds to show a release it has just made or published, so steps 5 and 8 ask again, for about
# half a minute, before giving up.
set -euo pipefail

file=${1:?usage: publish-library.sh <signed file>}
: "${REPO:?}" "${SHA:?}" "${RUN_NUMBER:?}" "${RUN_URL:?}"
replace_untrusted=${REPLACE_UNTRUSTED:-false}
[[ "$replace_untrusted" == true || "$replace_untrusted" == false ]] || { echo "::error::REPLACE_UNTRUSTED is '$replace_untrusted', not true or false"; exit 1; }
[ -f "$file" ] || { echo "::error::missing $file"; exit 1; }

tag=library
asset=hermitcrab-library.signed
staging="library-staging-$RUN_NUMBER"
[ "$(basename "$file")" = "$asset" ] || { echo "::error::the file must be named $asset, the name HermitCrab downloads"; exit 1; }

signing() { dotnet run --file tools/library-signing.cs -- "$@"; }

# The seconds to wait before each time GitHub is asked for something just written.
pauses=(0 1 2 4 8 16)

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# GET from GitHub's API, printing the body. Exits 44 when GitHub answers 404, the one failure that means "isn't there";
# any other failure stops the run.
get_or_404() {
    local err status=0
    err=$(mktemp)
    gh api "$@" 2>"$err" || status=$?
    if [ "$status" -ne 0 ]; then
        if grep -q '(HTTP 404)' "$err"; then rm -f "$err"; return 44; fi
        cat "$err" >&2; rm -f "$err"
        echo "::error::gh api $1 failed"; exit 1
    fi
    rm -f "$err"
}

# 1. main's tip must have this same file.
git fetch --quiet --no-tags --depth=1 origin main
git cat-file blob "FETCH_HEAD:$file" >"$work/tip" 2>/dev/null || { echo "::error::main's tip has no $file: nothing of this commit's may be published"; exit 1; }
cmp -s "$file" "$work/tip" || {
    echo "::error::$file at $SHA isn't the one on main's tip; publishing it could put back an older library. Run the workflow on main's tip instead."; exit 1; }

# 2. The signature, against the keys in this commit.
signing verify "$file"

# Every release, drafts included: id, tag, draft, name, one per line. A failure stops the run (set -e), so what it
# doesn't list isn't there.
releases() { gh api --paginate "repos/$REPO/releases?per_page=100" --jq '.[] | [.id, .tag_name, .draft, .name] | @tsv'; }

# What GitHub says and serves: release $1 under the tag, published as a prerelease and not latest, the tag at a commit
# holding this same file (at $2, when given), and the file served byte for byte. Sets latest.
check_published() {
    local release_id=$1 expected_sha=${2:-} published at pause status
    for pause in "${pauses[@]}"; do
        sleep "$pause"
        status=0
        published=$(get_or_404 "repos/$REPO/releases/tags/$tag" --jq '[.id, .draft, .prerelease] | @tsv') || status=$?
        case $status in
            0) ;;
            44) published='' ;;
            *) exit 1 ;;
        esac
        [ "$published" != "$release_id"$'\t'false$'\t'true ] || break
    done
    [ "$published" = "$release_id"$'\t'false$'\t'true ] || { echo "::error::the $tag release is '$published', not the published prerelease $release_id"; exit 1; }
    at=$(gh api "repos/$REPO/git/ref/tags/$tag" --jq '.object.sha')
    [ -z "$expected_sha" ] || [ "$at" = "$expected_sha" ] || { echo "::error::tag $tag is at $at, not $expected_sha"; exit 1; }
    gh api -H 'Accept: application/vnd.github.raw' "repos/$REPO/contents/$file?ref=$at" >"$work/tagged"
    cmp -s "$file" "$work/tagged" || { echo "::error::tag $tag is at $at, whose $file isn't this one"; exit 1; }
    status=0
    latest=$(get_or_404 "repos/$REPO/releases/latest" --jq '.tag_name') || status=$?
    case $status in
        0) ;;
        44) latest='' ;;   # no latest release at all
        *) exit 1 ;;
    esac
    [ "$latest" != "$tag" ] || { echo "::error::GitHub marks the library as the latest release"; exit 1; }
    rm -rf "$work/served" && mkdir "$work/served"
    gh release download "$tag" --repo "$REPO" --pattern "$asset" --dir "$work/served"
    cmp "$file" "$work/served/$asset" || { echo "::error::GitHub serves a different $asset from the one uploaded"; exit 1; }
}

# 3. What's published now, if anything.
listing=$(releases)
old_id=''
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$release_tag" = "$tag" ] && [ "$draft" = false ]; then old_id=$id; fi
done <<<"$listing"
if [ -n "$old_id" ]; then
    asset_id=$(gh api --paginate "repos/$REPO/releases/$old_id/assets?per_page=100" --jq ".[] | select(.name == \"$asset\") | .id")
    if [ -n "$asset_id" ]; then
        gh api -H 'Accept: application/octet-stream' "repos/$REPO/releases/assets/$asset_id" >"$work/published"
        if cmp -s "$file" "$work/published"; then
            check_published "$old_id"
            echo "This library is published already, and GitHub serves it as it should; nothing to do."
            exit 0
        fi
        if [ "$replace_untrusted" = true ]; then
            signing verify "$file" --newer-than "$work/published" --replace-untrusted
        else
            signing verify "$file" --newer-than "$work/published"
        fi
    else
        echo "The $tag release has no $asset to compare with; publishing over it."
    fi
else
    echo "There is no library release yet."
fi

# 4. Drafts a failed run left behind. Only one library job runs at a time (library.yml's concurrency group).
while IFS=$'\t' read -r id release_tag draft name; do
    if [ "$draft" = true ] && [[ "$release_tag" == library-staging-* ]]; then
        echo "Deleting the draft '$name' ($release_tag) an earlier run left"
        gh api -X DELETE "repos/$REPO/releases/$id" >/dev/null
    fi
done <<<"$listing"

# 5. The new release, as a draft holding the file.
summary=$(signing verify "$file" | tail -n 1)
server=${GITHUB_SERVER_URL:-https://github.com}
cat >"$work/notes" <<EOF
**The library of settings and recipes that installed copies of HermitCrab download, not a release of HermitCrab.**
Each new library replaces this one. HermitCrab uses it only when its signature matches a key built into HermitCrab.

- $summary
- Published from commit $server/$REPO/commit/$SHA
- Published by $RUN_URL
EOF
title="HermitCrab library"
gh release create "$staging" "$file" --draft --prerelease --latest=false --target "$SHA" --title "$title" --notes-file "$work/notes"

draft_id=''
for pause in "${pauses[@]}"; do
    sleep "$pause"
    listing=$(releases)
    while IFS=$'\t' read -r id release_tag draft name; do
        if [ "$release_tag" = "$staging" ] && [ "$draft" = true ]; then draft_id=$id; fi
    done <<<"$listing"
    [ -z "$draft_id" ] || break
done
[ -n "$draft_id" ] || { echo "::error::the draft $staging isn't among the releases after creating it"; exit 1; }
size=$(wc -c <"$file" | tr -d ' ')
line=$(gh api "repos/$REPO/releases/$draft_id/assets?per_page=100" --jq '.[] | [.name, .size, .state] | @tsv')
[ "$line" = "$asset"$'\t'"$size"$'\t'uploaded ] || { echo "::error::the draft holds '${line:-nothing}', not $asset at $size bytes, uploaded"; exit 1; }

# 6. The tag, at the commit published from. A lightweight tag, moved by force: it is only ever "the newest library".
if gh api "repos/$REPO/git/ref/tags/$tag" >/dev/null 2>&1; then
    gh api -X PATCH "repos/$REPO/git/refs/tags/$tag" -f sha="$SHA" -F force=true >/dev/null
else
    gh api -X POST "repos/$REPO/git/refs" -f ref="refs/tags/$tag" -f sha="$SHA" >/dev/null
fi

# 7 and 8. The swap.
if [ -n "$old_id" ]; then
    gh api -X DELETE "repos/$REPO/releases/$old_id" >/dev/null
fi
gh api -X PATCH "repos/$REPO/releases/$draft_id" -f tag_name="$tag" -F draft=false -F prerelease=true -f make_latest=false >/dev/null

# What GitHub now says, and serves.
check_published "$draft_id" "$SHA"
echo "Published the library ($summary) as the $tag prerelease, at $SHA. The latest release is still ${latest:-none}."
