#!/bin/bash
set -euo pipefail
TASK_DIR="$(cd "$(dirname "$0")" && pwd)"
TASK_CACHE="$HOME/Library/Caches/OneDriveForceSync/checks"
mkdir -p "$TASK_CACHE"
TASK_SNAPSHOT="$(mktemp -d "$TASK_CACHE/source.XXXXXX")"
trap 'rm -rf "$TASK_SNAPSHOT"' EXIT
# Compile an immutable local snapshot; File Provider can change source metadata mid-build.
ditto "$TASK_DIR/Sources" "$TASK_SNAPSHOT/Sources"
ditto "$TASK_DIR/Tests" "$TASK_SNAPSHOT/Tests"
xcrun swiftc -parse-as-library -swift-version 5 -target "$(uname -m)-apple-macos14.0" \
    -module-cache-path "$TASK_CACHE/module-cache" \
    "$TASK_SNAPSHOT/Sources/OneDriveForceSync/OneDriveService.swift" \
    "$TASK_SNAPSHOT/Sources/OneDriveForceSync/StalledItemService.swift" \
    "$TASK_SNAPSHOT/Sources/OneDriveForceSync/MacCleanupService.swift" \
    "$TASK_SNAPSHOT/Sources/OneDriveForceSync/CleanupAdvice.swift" \
    "$TASK_SNAPSHOT/Tests/OneDriveForceSyncTests/OneDriveServiceTests.swift" \
    "$TASK_SNAPSHOT/Tests/OneDriveForceSyncTests/StalledItemTests.swift" \
    "$TASK_SNAPSHOT/Tests/OneDriveForceSyncTests/MacCleanupTests.swift" \
    "$TASK_SNAPSHOT/Tests/OneDriveForceSyncTests/CleanupAdviceTests.swift" \
    -lsqlite3 \
    -o "$TASK_CACHE/OneDriveServiceChecks"
"$TASK_CACHE/OneDriveServiceChecks"
