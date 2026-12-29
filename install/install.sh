#!/bin/sh
# Installs HermitCrab on a Mac, with nothing but what a new Mac has (curl, tar and shasum):
#
#   curl -fsSL https://hermitcrab.sh/install.sh | sh
#
# or, for the newest preview build, an untested build from before a release:
#
#   curl -fsSL https://hermitcrab.sh/preview.sh | sh
#
# which runs the longer form, `curl -fsSL https://hermitcrab.sh/install.sh | sh -s -- --preview`.
#
# It downloads the archive for this Mac (hermitcrab-osx-arm64.tar.gz or hermitcrab-osx-x64.tar.gz) from HermitCrab's
# GitHub Releases, checks it against the release's SHA256SUMS, puts its `hermitcrab` binary in ~/.local/bin, adds that
# folder to PATH if it isn't on it, and offers to set the Mac up (opening HermitCrab, or `hermitcrab setup` with
# HERMITCRAB_SETUP_ARGS). Running it again upgrades in place. See docs/installing.md.
#
# Options:
#   --preview                  install the newest preview build instead of the latest release
#   --version VERSION          install this version (1.2.3, or v1.2.3) instead of the latest release
#
# Environment:
#   HERMITCRAB_VERSION         a version to install, as --version, or preview, as --preview; an option wins over it
#   HERMITCRAB_INSTALL_DIR     where to put the binary (default ~/.local/bin)
#   HERMITCRAB_SETUP           1: run `hermitcrab setup` without asking; 0: don't offer to set the Mac up
#   HERMITCRAB_SETUP_ARGS      arguments for `hermitcrab setup`, e.g. the spec repo to clone; without them, a yes
#                              opens HermitCrab, whose first run asks for the repo
#   HERMITCRAB_NO_MODIFY_PATH  1: don't touch shell startup files
#   HERMITCRAB_RELEASE_BASE    for testing: a folder URL (http:, https: or file:) holding the archives and SHA256SUMS
#                              directly, used instead of GitHub; --preview, --version and HERMITCRAB_VERSION are
#                              then ignored
#
# Everything is inside main, called on the last line, so a download cut short runs nothing.

set -u

RELEASES='https://github.com/hermitcrab-sh/hermitcrab/releases'

say() { printf '%s\n' "$*"; }
fail() {
    printf 'hermitcrab install: %s\n' "$*" >&2
    exit 1
}

host_of() { printf '%s' "$1" | sed -E 's#^[a-z]+://([^/]*).*#\1#'; }

# fetch URL FILE: downloads URL to FILE. Returns 4 when it isn't there; fails saying why otherwise.
fetch() {
    code=$(curl -sS -L --proto "$protocols" --proto-redir "$protocols" --retry 2 --connect-timeout 20 \
        -o "$2" -w '%{http_code}' "$1" 2>"$work/curl.err")
    status=$?
    case "$1" in
        file:*)
            # No HTTP status for a file; curl's exit 37 is a file it couldn't read.
            [ "$status" -eq 0 ] && return 0
            [ "$status" -eq 37 ] && return 4
            fail "couldn't read $1: $(sed 's/^curl: ([0-9]*) //' "$work/curl.err")"
            ;;
    esac
    [ "$status" -eq 0 ] ||
        fail "couldn't reach $(host_of "$1"): $(sed 's/^curl: ([0-9]*) //' "$work/curl.err"). Check the network connection."
    case "$code" in
        2??) ;;
        404) return 4 ;;
        *) fail "$(host_of "$1") answered HTTP $code for $1." ;;
    esac
}

rid() {
    case "$(uname -s)" in
        Darwin) ;;
        MINGW* | MSYS* | CYGWIN*)
            fail "this is Windows: install HermitCrab from PowerShell instead, with: irm https://hermitcrab.sh/install.ps1 | iex"
            ;;
        *) fail "HermitCrab is released for macOS and Windows; this is $(uname -s)." ;;
    esac
    # A shell running under Rosetta says x86_64; on Apple silicon the arm64 binary is the one to have.
    # By full path: sysctl is in /usr/sbin, which a minimal PATH leaves out.
    if [ "$(/usr/sbin/sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ]; then
        printf 'osx-arm64'
    else
        case "$(uname -m)" in
            arm64) printf 'osx-arm64' ;;
            x86_64) printf 'osx-x64' ;;
            *) fail "this Mac's $(uname -m) processor isn't supported." ;;
        esac
    fi
}

sha256() {
    if command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$1" | awk '{print $1}'
    else
        sha256sum "$1" | awk '{print $1}'
    fi
}

# The startup file a new shell of the user's reads.
rc_file() {
    case "$(basename "${SHELL:-/bin/zsh}")" in
        bash) printf '%s' "$HOME/.bash_profile" ;;
        fish) printf '%s' "${XDG_CONFIG_HOME:-$HOME/.config}/fish/conf.d/hermitcrab.fish" ;;
        sh) printf '%s' "$HOME/.profile" ;;
        *) printf '%s' "${ZDOTDIR:-$HOME}/.zshrc" ;;
    esac
}

add_to_path() {
    dir=$1
    case ":${PATH:-}:" in *":$dir:"*) return 0 ;; esac
    shown=$dir
    case "$dir" in "$HOME"/*) shown="\$HOME${dir#"$HOME"}" ;; esac
    if [ "${HERMITCRAB_NO_MODIFY_PATH:-0}" = 1 ]; then
        say "$dir isn't on PATH. To use hermitcrab by name, add it: export PATH=\"$shown:\$PATH\""
        return 0
    fi
    file=$(rc_file)
    case "$file" in
        *.fish) line="fish_add_path -g \"$shown\"" ;;
        *) line="export PATH=\"$shown:\$PATH\"" ;;
    esac
    if [ -f "$file" ] && grep -qF "$line" "$file"; then
        say "$file already puts $dir on PATH; a new terminal will find hermitcrab."
        return 0
    fi
    { mkdir -p "$(dirname "$file")" && printf '\n# Added by the HermitCrab installer\n%s\n' "$line" >>"$file"; } ||
        fail "hermitcrab is installed, but $file couldn't be written to put $dir on PATH."
    say "Added $dir to PATH in $file. Open a new terminal, or run: export PATH=\"$shown:\$PATH\""
}

# stdin is this script's pipe, so questions are asked on /dev/tty, when there is one.
has_tty() { (: </dev/tty) 2>/dev/null; }

# The terminal's own device (/dev/ttys003), for what hermitcrab reads from. macOS can't poll /dev/tty, so the TUI opened
# on it never sees the terminal's answers to its startup queries and draws nothing.
tty_device() {
    t=$(ps -o tty= -p $$ 2>/dev/null | tr -d ' ')
    if [ -n "$t" ] && [ -c "/dev/$t" ]; then printf '/dev/%s' "$t"; else printf '/dev/tty'; fi
}

setup() {
    bin=$1
    case "${HERMITCRAB_SETUP:-}" in
        0) return 0 ;;
        1) ;;
        *)
            if ! has_tty; then
                say "Run 'hermitcrab' in a terminal to set this Mac up."
                return 0
            fi
            printf 'Set this Mac up with HermitCrab now? [y/N] ' >/dev/tty
            read -r answer </dev/tty || answer=
            case "$answer" in
                y | Y | yes | Yes) ;;
                *)
                    say "Run 'hermitcrab' when you're ready."
                    return 0
                    ;;
            esac
            # With no repo named, HermitCrab itself does it: it checks its prerequisites, then its first run asks for
            # the spec repo. It needs the terminal for stdin and stdout; stdin here is this script's pipe. exec skips
            # the EXIT trap, so the temporary folder goes first.
            if [ -z "${HERMITCRAB_SETUP_ARGS:-}" ]; then
                terminal=$(tty_device)
                rm -rf "$work"
                trap - EXIT
                # One terminal, read and written: that is the point.
                # shellcheck disable=SC2094
                exec "$bin" <"$terminal" >"$terminal"
            fi
            ;;
    esac
    say ""
    # HERMITCRAB_SETUP_ARGS is a list of arguments, so it is split on purpose.
    # shellcheck disable=SC2086
    if has_tty; then
        "$bin" setup ${HERMITCRAB_SETUP_ARGS:-} <"$(tty_device)"
    else
        "$bin" setup ${HERMITCRAB_SETUP_ARGS:-} </dev/null
    fi
    code=$?
    if [ "$code" -ne 0 ]; then
        say "hermitcrab is installed; hermitcrab setup stopped with exit code $code."
        exit "$code"
    fi
}

main() {
    # Read first, so a mistyped option downloads nothing.
    version=${HERMITCRAB_VERSION:-}
    want_preview=''
    want_version=''
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --preview) want_preview=1 ;;
            --version)
                case "${2:-}" in '' | -*) fail "--version needs a version, e.g. --version 1.2.3." ;; esac
                want_version=$2
                shift
                ;;
            *) fail "unknown option $1. The options are --preview and --version VERSION." ;;
        esac
        shift
    done
    if [ -n "$want_preview" ] && [ -n "$want_version" ]; then
        fail "--preview and --version can't be used together."
    fi
    if [ -n "$want_preview" ]; then
        version=preview
    elif [ -n "$want_version" ]; then
        version=$want_version
    fi

    target=$(rid) || exit 1
    command -v curl >/dev/null 2>&1 || fail "curl isn't installed."
    command -v tar >/dev/null 2>&1 || fail "tar isn't installed."
    [ -n "${HOME:-}" ] || fail "HOME isn't set."

    asset="hermitcrab-$target.tar.gz"
    version=${version#v}
    protocols='=https'
    preview=''
    if [ -n "${HERMITCRAB_RELEASE_BASE:-}" ]; then
        # Only a base given for testing may be plain http or a local folder.
        base=${HERMITCRAB_RELEASE_BASE%/}
        protocols='=https,http,file'
        what="HermitCrab from $base"
    elif [ "$version" = preview ]; then
        # The rolling prerelease tagged preview, which each preview build replaces (docs/releasing.md).
        base="$RELEASES/download/preview"
        what="the newest HermitCrab preview build"
        preview=1
    elif [ -n "$version" ]; then
        base="$RELEASES/download/v$version"
        what="HermitCrab $version"
    else
        base="$RELEASES/latest/download"
        what="the latest HermitCrab"
    fi

    work=$(mktemp -d -t hermitcrab) || fail "couldn't create a temporary folder."
    trap 'rm -rf "$work"' EXIT
    trap 'exit 130' INT TERM

    missing="there's no $asset in $base; see $RELEASES for the releases there are."
    mismatch=''
    if [ -n "$preview" ]; then
        missing="there's no preview build to install right now. To install the latest release instead: curl -fsSL https://hermitcrab.sh/install.sh | sh"
        # Each preview build replaces the last; an install that catches the swap gets one file of each.
        mismatch=' A preview being replaced can do this: try again in a minute.'
    fi
    say "Downloading $what for $target..."
    fetch "$base/SHA256SUMS" "$work/SHA256SUMS" || fail "$missing"
    fetch "$base/$asset" "$work/$asset" || fail "$missing"

    # A line of SHA256SUMS is "<hash>  <name>", or "<hash> *<name>" from a tool in binary mode.
    expected=$(awk -v n="$asset" '$2 == n || $2 == "*" n { print $1; exit }' "$work/SHA256SUMS")
    [ -n "$expected" ] || fail "the release's SHA256SUMS has no line for $asset."
    actual=$(sha256 "$work/$asset")
    [ "$actual" = "$expected" ] ||
        fail "$asset doesn't match the release's SHA256SUMS (expected $expected, got $actual). Nothing was installed.$mismatch"

    { mkdir "$work/package" && tar -xzf "$work/$asset" -C "$work/package"; } || fail "$asset didn't unpack."
    found="$work/package/hermitcrab"
    [ -f "$found" ] || fail "$asset has no hermitcrab binary in it."

    dir=${HERMITCRAB_INSTALL_DIR:-$HOME/.local/bin}
    mkdir -p "$dir" || fail "couldn't create $dir."
    bin="$dir/hermitcrab"
    # Copied beside the old one, then renamed over it, so a hermitcrab that's running keeps its file.
    { cp "$found" "$bin.new" && chmod 755 "$bin.new"; } || fail "couldn't write to $dir."
    # curl sets no quarantine flag, but a copy that came through a browser might carry one.
    xattr -d com.apple.quarantine "$bin.new" 2>/dev/null || true
    mv -f "$bin.new" "$bin" || fail "couldn't replace $bin."

    installed=$("$bin" --version 2>&1) || fail "$bin was installed but doesn't run: $installed"
    say "Installed $installed to $bin"
    if [ -n "$preview" ]; then
        say "This is a preview build, not a release. To go back to the latest release: curl -fsSL https://hermitcrab.sh/install.sh | sh"
    fi
    add_to_path "$dir"
    setup "$bin"
}

main "$@"
