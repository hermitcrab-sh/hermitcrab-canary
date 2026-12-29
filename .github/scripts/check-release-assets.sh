#!/usr/bin/env bash
# Checks the downloaded build artifacts against the asset contract (docs/releasing.md#what-a-release-carries), for a
# release and a preview alike: joins each build job's SHA256SUMS.<os> lines into the one SHA256SUMS the installers
# read, then checks that all four archives are there, each has its line, and every line matches what was built.
#
# Usage: check-release-assets.sh <dist folder>   (exit 0 when the folder holds exactly what a release publishes)
set -euo pipefail

dist=${1:?usage: check-release-assets.sh <dist folder>}

ls -l "$dist"
for name in SHA256SUMS.macos SHA256SUMS.windows; do
    [ -f "$dist/$name" ] || { echo "::error::missing $name"; exit 1; }
done
cat "$dist/SHA256SUMS.macos" "$dist/SHA256SUMS.windows" > "$dist/SHA256SUMS"
rm "$dist/SHA256SUMS.macos" "$dist/SHA256SUMS.windows"
cat "$dist/SHA256SUMS"
for name in hermitcrab-osx-arm64.tar.gz hermitcrab-osx-x64.tar.gz hermitcrab-win-x64.zip hermitcrab-win-arm64.zip; do
    [ -f "$dist/$name" ] || { echo "::error::missing $name"; exit 1; }
    grep -q "  $name\$" "$dist/SHA256SUMS" || { echo "::error::SHA256SUMS has no line for $name"; exit 1; }
done
(cd "$dist" && sha256sum -c SHA256SUMS)
