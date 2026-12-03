#!/usr/bin/env bash
set -Eeuo pipefail

# Backwards-compatible entry point. The debug/preview APK is no longer built.
SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec bash "$SCRIPT_DIR/build-hvmc-release.sh" "$@"
