#!/bin/sh
# Installs the newest HermitCrab preview build on a Mac:
#
#   curl -fsSL https://hermitcrab.sh/preview.sh | sh
#
# The short form of `curl -fsSL https://hermitcrab.sh/install.sh | sh -s -- --preview`: it downloads install.sh and
# runs it with --preview, and does nothing else. install.sh asks its questions on /dev/tty, so they still reach the
# terminal. Everything is in one function, run on the last line, so a download cut short runs nothing.

main() {
    installer=$(curl -fsSL https://hermitcrab.sh/install.sh) || installer=
    if [ -z "$installer" ]; then
        echo "hermitcrab preview: couldn't download https://hermitcrab.sh/install.sh" >&2
        return 1
    fi
    printf '%s\n' "$installer" | sh -s -- --preview
}

main
