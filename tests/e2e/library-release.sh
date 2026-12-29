#!/bin/bash
# shellcheck disable=SC2016 # check() evals its test, written in single quotes on purpose
# Tests .github/scripts/publish-library.sh without GitHub: a stub `gh` keeps releases, assets and the `library` tag in a
# folder and can take a while to show a release it has just made, as GitHub does. The signature check
# (tools/library-signing.cs, tested in LibrarySigningTests) is a stub that says yes, and `sleep` only notes the seconds.
#
#   a. the first library, with GitHub slow to list the draft and slow to show the published release: publishes;
#   b. the same file again: changes nothing;
#   c. a newer file whose draft never shows: fails, with the published library whole; the re-run deletes the leftover
#      draft and publishes.
#
# Needs: bash, git, awk. Runs in a temporary folder; changes nothing else.
# Usage: tests/e2e/library-release.sh   (exit 0 pass, 1 fail)
set -uo pipefail

repo_root=$(cd "$(dirname "$0")/../.." && pwd)
script="$repo_root/.github/scripts/publish-library.sh"
failures=0
pass() { echo "PASS: $*"; }
fail() {
    echo "FAIL: $*"
    failures=$((failures + 1))
}
# check '<shell test>' <what>: the test is eval'd here, so it is written in single quotes.
check() { if eval "$1"; then pass "$2"; else fail "$2"; fi; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/bin" "$work/gh/assets" "$work/repo/library"

# ---- The stubs -----------------------------------------------------------------------------------------------------
printf '#!/bin/sh\necho "verifies: serial 3."\n' >"$work/bin/dotnet"
printf '#!/bin/sh\necho "$1" >>"$GH_STATE/slept"\n' >"$work/bin/sleep"
# State in $GH_STATE: releases.tsv (id, tag, draft, name, prerelease), assets/<id>, tag (the sha `library` points at),
# next-id, calls.log. STUB_LAG=<n>: a new draft is missing from the first n listings, and a release just published from
# the first n lookups by tag.
cat >"$work/bin/gh" <<'STUB'
#!/bin/bash
set -uo pipefail
s=$GH_STATE
printf '%s\n' "$*" >>"$s/calls.log"
die() { echo "gh: $*" >&2; exit 1; }
lagging() {  # lagging <what>: true for the first STUB_LAG times it's asked since that was written
    [ -f "$s/lag-$1" ] || return 1
    n=$(cat "$s/lag-$1"); [ "$n" -gt 0 ] || return 1
    echo $((n - 1)) >"$s/lag-$1"
}
published() { awk -F'\t' '$2 == "library" && $3 == "false"' "$s/releases.tsv"; }
if [ "$1 $2" = "release create" ]; then
    id=$(cat "$s/next-id"); echo $((id + 1)) >"$s/next-id"
    printf '%s\t%s\ttrue\tHermitCrab library\ttrue\n' "$id" "$3" >>"$s/releases.tsv"
    cp "$4" "$s/assets/$id"
    echo "${STUB_LAG:-0}" >"$s/lag-draft"
    exit 0
fi
if [ "$1 $2" = "release download" ]; then
    while [ "$1" != --dir ]; do shift; done
    cp "$s/assets/$(published | cut -f1)" "$2/hermitcrab-library.signed"
    exit 0
fi
[ "$1" = api ] || die "stub: unexpected command $*"
shift
method=GET endpoint='' fields=' '
while [ $# -gt 0 ]; do
    case "$1" in
        -X) method=$2; shift ;;
        --jq | -H) shift ;;
        -f | -F) fields+="$2 "; shift ;;
        --paginate) ;;
        *) endpoint=${1#"repos/$REPO/"} ;;
    esac
    shift
done
case "$method $endpoint" in
    "GET releases?per_page=100")
        if lagging draft; then awk -F'\t' '$3 == "false"' "$s/releases.tsv"; else cat "$s/releases.tsv"; fi | cut -f1-4 ;;
    "GET releases/tags/library")
        line=$(published)
        if [ -z "$line" ] || lagging published; then die "Not Found (HTTP 404)"; fi
        cut -f1,3,5 <<<"$line" ;;
    "GET releases/latest") echo v0.2.1 ;;
    "GET releases/assets/"*) cat "$s/assets/${endpoint##*/}" ;;
    "GET releases/"*"/assets?per_page=100")
        id=${endpoint#releases/}; id=${id%%/*}
        # The published one is asked for its asset's id, a draft for its asset's name, size and state.
        if [ "$(published | cut -f1)" = "$id" ]; then echo "$id"
        else printf 'hermitcrab-library.signed\t%s\tuploaded\n' "$(wc -c <"$s/assets/$id" | tr -d ' ')"; fi ;;
    "DELETE releases/"*)
        id=${endpoint##*/}
        awk -F'\t' -v id="$id" '$1 != id' "$s/releases.tsv" >"$s/r.tmp" && mv "$s/r.tmp" "$s/releases.tsv"
        rm "$s/assets/$id" ;;
    "PATCH releases/"*)
        [ "$fields" = " tag_name=library draft=false prerelease=true make_latest=false " ] || die "stub: unexpected fields $fields"
        awk -F'\t' -v OFS='\t' -v id="${endpoint##*/}" '$1 == id { $2 = "library"; $3 = "false" } 1' "$s/releases.tsv" >"$s/r.tmp"
        mv "$s/r.tmp" "$s/releases.tsv"
        echo "${STUB_LAG:-0}" >"$s/lag-published" ;;
    "GET git/ref/tags/library") [ -f "$s/tag" ] || die "Not Found (HTTP 404)"; cat "$s/tag" ;;
    "PATCH git/refs/tags/library" | "POST git/refs")
        sha=${fields##* sha=}; echo "${sha%% *}" >"$s/tag" ;;
    "GET contents/"*) git show "${endpoint##*ref=}:library/hermitcrab-library.signed" ;;
    *) die "stub: unexpected call $method $endpoint" ;;
esac
STUB
chmod +x "$work"/bin/*
export PATH="$work/bin:$PATH" GH_STATE="$work/gh" REPO=hermitcrab-sh/hermitcrab
echo 100 >"$GH_STATE/next-id"
printf '1\tv0.2.1\tfalse\tHermitCrab 0.2.1\tfalse\n' >"$GH_STATE/releases.tsv"

# A repository whose origin is itself, so the script's fetch of main's tip is real.
cd "$work/repo" || exit 1
git init -q -b main . && git config user.name test && git config user.email test@example.invalid && git remote add origin "$work/repo"
file=library/hermitcrab-library.signed
# commit_library <content>: main's tip has this signed file.
commit_library() { echo "$1" >"$file" && git add "$file" && git commit -q --no-gpg-sign -m "$1"; }
# publish <run>: runs the script as library.yml does; its output goes to $work/out.
publish() {
    : >"$GH_STATE/calls.log"
    : >"$GH_STATE/slept"
    SHA=$(git rev-parse HEAD) RUN_NUMBER=$1 RUN_URL="https://example.invalid/runs/$1" "$script" "$file" >"$work/out" 2>&1
}
releases() { cut -f1-3,5 "$GH_STATE/releases.tsv" | tr '\t\n' ' ;'; }

# a. The first library, GitHub taking three looks to show each thing.
commit_library three
if STUB_LAG=3 publish 1; then pass "first: publishes, though GitHub is slow to show it"; else fail "first: exited non-zero"; cat "$work/out"; fi
check '[ "$(releases)" = "1 v0.2.1 false false;100 library false true;" ]' "first: one published prerelease, no draft left ($(releases))"
check 'cmp -s "$file" "$GH_STATE/assets/100" && [ "$(cat "$GH_STATE/tag")" = "$(git rev-parse HEAD)" ]' "first: it holds the file, and the tag is at the commit"

# b. The same file again.
if publish 2; then pass "same file: succeeds"; else fail "same file: exited non-zero"; cat "$work/out"; fi
check '! grep -q "DELETE\|PATCH\|POST\|release create" "$GH_STATE/calls.log"' "same file: nothing created, deleted or moved"

# c. A draft that never shows, then a re-run.
# shellcheck disable=SC2034 # used by a check below
old_sha=$(cat "$GH_STATE/tag")
commit_library four
if STUB_LAG=99 publish 3; then fail "draft never shows: exited 0"; else pass "draft never shows: fails"; fi
check 'grep -q "isn.t among the releases after creating it" "$work/out"' "draft never shows: says why"
check '[ "$(awk "{ s += \$1 } END { print s + 0 }" "$GH_STATE/slept")" -le 60 ]' "draft never shows: gives up within a minute"
check '[ "$(releases)" = "1 v0.2.1 false false;100 library false true;101 library-staging-3 true true;" ] && [ "$(cat "$GH_STATE/tag")" = "$old_sha" ]' \
    "draft never shows: the published library and its tag are untouched"
rm -f "$GH_STATE"/lag-*
if publish 3; then pass "re-run: publishes"; else fail "re-run: exited non-zero"; cat "$work/out"; fi
check '[ "$(releases)" = "1 v0.2.1 false false;102 library false true;" ] && cmp -s "$file" "$GH_STATE/assets/102"' \
    "re-run: the new library alone, the leftover draft gone ($(releases))"

echo
if [ "$failures" -eq 0 ]; then echo "All passed."; else echo "$failures failed."; fi
[ "$failures" -eq 0 ]
