#!/usr/bin/env bash
# Checks this Mac has what release.yml's macOS jobs need before they start: the Xcode command line tools, found through
# xcrun. clang compiles the PortaPty shim on every macOS build (src/HermitCrab.Cli/Native/PortaPty/PortaPty.targets) and
# links the Native AOT binary; libtool archives the shim for that link; lipo and otool are what the smoke test reads
# the binaries with; the SDK is what clang links against. GitHub's macOS images have all of them. An Owlwatch image
# that lacks one fails here, in one line, rather than deep in ILCompiler's output (docs/releasing.md#owlwatch-runners).
set -euo pipefail

missing=()
for tool in clang libtool lipo otool; do
  xcrun --find "$tool" >/dev/null 2>&1 || missing+=("$tool")
done
xcrun --show-sdk-path >/dev/null 2>&1 || missing+=("the macOS SDK")

if [ "${#missing[@]}" -gt 0 ]; then
  list="$(IFS=,; echo "${missing[*]}")"
  echo "::error::${RUNNER_NAME:-this runner} has no Xcode command line tools for this build: xcrun cannot find ${list//,/, }"
  exit 1
fi
echo "clang: $(xcrun --find clang), SDK: $(xcrun --show-sdk-path)"
