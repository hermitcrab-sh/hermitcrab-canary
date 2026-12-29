#!/bin/sh
# The version a preview build is stamped with (docs/releasing.md#preview-builds): the csproj's <Version> with its patch
# raised by one, then -preview.<run number>. 0.2.1 and run 57 give 0.2.2-preview.57, which sorts after the release it
# was built on and before the next one. Nothing is committed: release.yml passes it to every publish as -p:Version.
#
# Usage: preview-version.sh <csproj version> <run number>   (prints the version)
set -eu

version=${1:-}
run=${2:-}

case "$run" in
    '' | *[!0-9]*)
        echo "preview-version: the run number must be digits, not '$run'" >&2
        exit 1
        ;;
esac
# A plain major.minor.patch, as shiprig writes it. One with a suffix already (1.2.0-beta.1) has no clear "next patch".
printf '%s\n' "$version" | grep -Eq '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' || {
    echo "preview-version: <Version> must be major.minor.patch to stamp a preview, not '$version'" >&2
    exit 1
}

major=${version%%.*}
rest=${version#*.}
minor=${rest%%.*}
patch=${rest#*.}
printf '%s.%s.%s-preview.%s\n' "$major" "$minor" "$((patch + 1))" "$run"
