#!/bin/bash
# shellcheck disable=SC2016 # check() evals its test, written in single quotes on purpose
# Tests which release install/install.sh downloads for each option and HERMITCRAB_VERSION, the preview build above
# all, without GitHub: a fake curl first on PATH serves https://github.com/hermitcrab-sh/hermitcrab/releases/... from a
# local folder (a 404 for what isn't there, as GitHub answers) and records each URL and the protocols it was allowed.
# Everything after the download (the checksum check, unpacking, installing, --version) is the installer's own. Into a
# throwaway HOME and install folder; it changes nothing else.
#
#   1. HERMITCRAB_VERSION=preview: downloads from releases/download/preview, over https only, installs that build and
#      says it's a preview and how to go back.
#   2. No preview there: exit 1, says there's no preview build and how to install the release; nothing installed.
#   3. A preview whose archive doesn't match SHA256SUMS (as one being replaced can): exit 1, nothing installed.
#   4. No HERMITCRAB_VERSION: releases/latest/download, and no preview note. 1.2.3 and v1.2.3: releases/download/v1.2.3.
#   5. HERMITCRAB_RELEASE_BASE with HERMITCRAB_VERSION=preview: the base wins, as documented.
#   6. Going back: the plain install over a preview installs the release.
#   7. sh -s -- --preview: the preview, as 1, with the plain line to go back; and it wins over HERMITCRAB_VERSION.
#      --version 1.2.3 and v1.2.3, as 4, winning over HERMITCRAB_VERSION=preview.
#   8. An unknown option, --version with no version, and --preview with --version: exit 1, says why, downloads
#      nothing and leaves the installed build alone.
#
# Needs: macOS (the installer is for Macs), tar, shasum.
# Usage: tests/e2e/install-preview.sh [hermitcrab binary to pack as the preview]   (exit 0 pass, 1 fail)
#        Without one, a stand-in script that prints a preview version is packed.
set -uo pipefail

repo_root=$(cd "$(dirname "$0")/../.." && pwd)
installer="$repo_root/install/install.sh"
failures=0
pass() { echo "PASS: $*"; }
fail() {
    echo "FAIL: $*"
    failures=$((failures + 1))
}
# check '<shell test>' <what>: the test is eval'd here, so it is written in single quotes.
check() { if eval "$1"; then pass "$2"; else fail "$2"; fi; }

[ "$(uname -s)" = Darwin ] || { echo "macOS only." >&2; exit 1; }
rid=osx-arm64
[ "$(/usr/sbin/sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ] || rid=osx-x64
asset="hermitcrab-$rid.tar.gz"

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/bin" "$work/github"

# The fake curl. It understands the options install.sh passes: -o FILE, -w '%{http_code}', --proto, --proto-redir.
cat >"$work/bin/curl" <<'FAKE'
#!/bin/bash
out='' proto='' url=''
while [ $# -gt 0 ]; do
    case "$1" in
        -o) out=$2; shift ;;
        -w | --retry | --connect-timeout | --proto-redir) shift ;;
        --proto) proto=$2; shift ;;
        -*) ;;
        *) url=$1 ;;
    esac
    shift
done
printf '%s %s\n' "$proto" "$url" >>"$FAKE_LOG"
case "$url" in
    https://github.com/hermitcrab-sh/hermitcrab/releases/*) path="$FAKE_ROOT/${url#https://github.com/hermitcrab-sh/hermitcrab/releases/}" ;;
    file://*)
        path=${url#file://}
        [ -f "$path" ] || { echo "curl: (37) Couldn't open file $path" >&2; exit 37; }
        cp "$path" "$out"; exit 0 ;;
    *) echo "curl: (6) Could not resolve host" >&2; exit 6 ;;
esac
if [ -f "$path" ]; then cp "$path" "$out"; printf 200; else printf 404; fi
FAKE
chmod +x "$work/bin/curl"
export FAKE_ROOT="$work/github" FAKE_LOG="$work/curl.log"

# pack <folder> <hermitcrab binary>: an archive and SHA256SUMS, as the release workflow makes them.
pack() {
    mkdir -p "$1" "$work/stage"
    cp "$2" "$work/stage/hermitcrab" && chmod 755 "$work/stage/hermitcrab"
    COPYFILE_DISABLE=1 tar -czf "$1/$asset" -C "$work/stage" hermitcrab
    (cd "$1" && shasum -a 256 "$asset" >SHA256SUMS)
}
# stand_in <version>: a script that answers --version as hermitcrab does.
stand_in() {
    printf '#!/bin/sh\necho "hermitcrab %s"\n' "$1" >"$work/stand-in-$1"
    chmod +x "$work/stand-in-$1"
    printf '%s' "$work/stand-in-$1"
}

if [ -n "${1:-}" ]; then
    preview_bin=$1
else
    preview_bin=$(stand_in 0.2.2-preview.57)
fi
preview_version=$("$preview_bin" --version) || { echo "$preview_bin doesn't run" >&2; exit 1; }
echo "Preview build: $preview_version"
release_bin=$(stand_in 0.2.1)

# install_with <out file> [VAR=value...] [-- option...]: runs the installer as `curl ... | sh` would, or with options
# as `curl ... | sh -s -- option...` would, with a fresh log of URLs.
dir="$work/home/.local/bin"
install_with() {
    out=$1; shift
    vars=()
    while [ $# -gt 0 ] && [ "$1" != -- ]; do vars+=("$1"); shift; done
    sh_args=()
    if [ $# -gt 0 ]; then shift; sh_args=(-s -- "$@"); fi
    : >"$FAKE_LOG"
    env -u HERMITCRAB_VERSION -u HERMITCRAB_RELEASE_BASE PATH="$work/bin:/usr/bin:/bin:/usr/sbin" HOME="$work/home" \
        HERMITCRAB_INSTALL_DIR="$dir" HERMITCRAB_SETUP=0 HERMITCRAB_NO_MODIFY_PATH=1 ${vars[@]+"${vars[@]}"} \
        sh ${sh_args[@]+"${sh_args[@]}"} <"$installer" >"$out" 2>&1
}
installed() { "$dir/hermitcrab" --version 2>/dev/null; }
# shellcheck disable=SC2034 # used by the checks below
releases=https://github.com/hermitcrab-sh/hermitcrab/releases

pack "$work/github/latest/download" "$release_bin"
pack "$work/github/download/v1.2.3" "$(stand_in 1.2.3)"

# 2 first, before any preview exists.
mkdir -p "$work/home"
if install_with "$work/out-none" HERMITCRAB_VERSION=preview; then fail "no preview: exited 0"; else pass "no preview: exits non-zero"; fi
check 'grep -q "there.s no preview build to install right now" "$work/out-none" && grep -qF "curl -fsSL https://hermitcrab.sh/install.sh | sh" "$work/out-none"' \
    "no preview: says so plainly, with the line that installs the release"
check '[ ! -e "$dir/hermitcrab" ]' "no preview: nothing installed"

# 1.
pack "$work/github/download/preview" "$preview_bin"
if install_with "$work/out-preview" HERMITCRAB_VERSION=preview; then pass "preview: exits 0"; else fail "preview: exited non-zero"; cat "$work/out-preview"; fi
check '[ "$(installed)" = "$preview_version" ]' "preview: installs the preview build ($(installed))"
check '[ "$(cat "$FAKE_LOG")" = "=https $releases/download/preview/SHA256SUMS
=https $releases/download/preview/$asset" ]' "preview: downloads SHA256SUMS and $asset from releases/download/preview, https only"
check 'grep -q "Downloading the newest HermitCrab preview build" "$work/out-preview" && grep -q "This is a preview build, not a release" "$work/out-preview"' \
    "preview: says it's a preview and how to go back"

# 6. Going back.
if install_with "$work/out-back"; then pass "going back: exits 0"; else fail "going back: exited non-zero"; cat "$work/out-back"; fi
check '[ "$(installed)" = "hermitcrab 0.2.1" ]' "going back: the plain install puts the release back ($(installed))"
check '[ "$(cat "$FAKE_LOG")" = "=https $releases/latest/download/SHA256SUMS
=https $releases/latest/download/$asset" ]' "no variable: downloads from releases/latest"
check '! grep -q "preview" "$work/out-back"' "no variable: no preview note"

# 7. The preview by option, then back to the release for 3.
if install_with "$work/out-opt-preview" -- --preview; then pass "--preview: exits 0"; else fail "--preview: exited non-zero"; cat "$work/out-opt-preview"; fi
check '[ "$(installed)" = "$preview_version" ] && [ "$(cat "$FAKE_LOG")" = "=https $releases/download/preview/SHA256SUMS
=https $releases/download/preview/$asset" ]' "--preview: installs the preview from releases/download/preview, https only"
check 'grep -qxF "This is a preview build, not a release. To go back to the latest release: curl -fsSL https://hermitcrab.sh/install.sh | sh" "$work/out-opt-preview"' \
    "--preview: says to go back with the plain line"
install_with "$work/out-back"
install_with "$work/out-opt-wins" HERMITCRAB_VERSION=1.2.3 -- --preview
check '[ "$(installed)" = "$preview_version" ] && ! grep -q v1.2.3 "$FAKE_LOG"' "--preview wins over HERMITCRAB_VERSION=1.2.3"
install_with "$work/out-back"
check '[ "$(installed)" = "hermitcrab 0.2.1" ]' "the plain line after --preview installs the release again"

# 3. A preview being replaced: the new SHA256SUMS beside an old archive.
mkdir -p "$work/github/download/preview-old"
pack "$work/github/download/preview-old" "$release_bin"
cp "$work/github/download/preview-old/$asset" "$work/github/download/preview/$asset"
if install_with "$work/out-mismatch" HERMITCRAB_VERSION=preview; then fail "checksum mismatch: exited 0"; else pass "checksum mismatch: exits non-zero"; fi
check 'grep -q "doesn.t match the release.s SHA256SUMS" "$work/out-mismatch" && grep -q "try again in a minute" "$work/out-mismatch" && grep -q "Nothing was installed" "$work/out-mismatch"' \
    "checksum mismatch: says why, and to try again"
check '[ "$(installed)" = "hermitcrab 0.2.1" ]' "checksum mismatch: the installed release is untouched"

# 4. A version, with and without its v.
for v in 1.2.3 v1.2.3; do
    install_with "$work/out-$v" HERMITCRAB_VERSION=$v
    check '[ "$(installed)" = "hermitcrab 1.2.3" ] && [ "$(head -n 1 "$FAKE_LOG")" = "=https $releases/download/v1.2.3/SHA256SUMS" ]' \
        "HERMITCRAB_VERSION=$v: installs from releases/download/v1.2.3"
    install_with "$work/out-opt-$v" -- --version "$v"
    check '[ "$(installed)" = "hermitcrab 1.2.3" ] && [ "$(head -n 1 "$FAKE_LOG")" = "=https $releases/download/v1.2.3/SHA256SUMS" ]' \
        "--version $v: installs from releases/download/v1.2.3"
done
install_with "$work/out-opt-version-wins" HERMITCRAB_VERSION=preview -- --version 1.2.3
check '[ "$(installed)" = "hermitcrab 1.2.3" ] && ! grep -q preview "$FAKE_LOG" "$work/out-opt-version-wins"' \
    "--version 1.2.3 wins over HERMITCRAB_VERSION=preview"

# 5. A release base for testing wins over the variable.
pack "$work/local" "$(stand_in 9.9.9)"
install_with "$work/out-base" HERMITCRAB_VERSION=preview HERMITCRAB_RELEASE_BASE="file://$work/local"
check '[ "$(installed)" = "hermitcrab 9.9.9" ] && ! grep -q preview "$FAKE_LOG"' \
    "HERMITCRAB_RELEASE_BASE with HERMITCRAB_VERSION=preview: the base is used"

# 8. Refused before anything is downloaded.
refused() { # refused <name> <message> option...
    name=$1 message=$2; shift 2
    if install_with "$work/out-refused" -- "$@"; then fail "$name: exited 0"; else pass "$name: exits non-zero"; fi
    if grep -qxF "hermitcrab install: $message" "$work/out-refused"; then pass "$name: says '$message'"; else fail "$name: says '$message' (said: $(cat "$work/out-refused"))"; fi
    check '[ ! -s "$FAKE_LOG" ] && [ "$(installed)" = "hermitcrab 9.9.9" ]' "$name: downloads nothing, installs nothing"
}
refused "an unknown option" "unknown option --bogus. The options are --preview and --version VERSION." --bogus
refused "a value with no option" "unknown option 1.2.3. The options are --preview and --version VERSION." 1.2.3
refused "--version with no version" "--version needs a version, e.g. --version 1.2.3." --version
refused "--version followed by an option" "--version needs a version, e.g. --version 1.2.3." --version --preview
refused "--preview with --version" "--preview and --version can't be used together." --preview --version 1.2.3

echo
if [ "$failures" -eq 0 ]; then echo "All passed."; else echo "$failures failed."; fi
[ "$failures" -eq 0 ]
