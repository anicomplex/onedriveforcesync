#!/bin/bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "$0")" && pwd)"
TASK_CACHE="$HOME/Library/Caches/OneDriveForceSync"
TASK_APP="$TASK_DIR/dist/OneDrive Force Sync.app"
TASK_INSTALL=false
if [[ "${1:-}" == "--install" ]]; then
    TASK_INSTALL=true
elif [[ $# -ne 0 ]]; then
    printf 'Usage: build.sh [--install]\n' >&2
    exit 2
fi

if [[ "$(uname -s)" != "Darwin" ]]; then
    printf '请在 macOS 上构建。\n' >&2
    exit 1
fi
mkdir -p "$TASK_CACHE"
cd "$TASK_DIR"
TASK_STAGE="$(mktemp -d "$TASK_CACHE/package.XXXXXX")"
trap 'rm -rf "$TASK_STAGE"' EXIT
mkdir -p "$TASK_STAGE/source"
cp "$TASK_DIR/Package.swift" "$TASK_STAGE/source/Package.swift"
ditto "$TASK_DIR/Sources" "$TASK_STAGE/source/Sources"
# OneDrive can update source metadata while Swift is compiling. Build the local snapshot.
swift build -c release --package-path "$TASK_STAGE/source" --scratch-path "$TASK_CACHE/swift-build"
TASK_BIN="$(swift build -c release --package-path "$TASK_STAGE/source" --scratch-path "$TASK_CACHE/swift-build" --show-bin-path)"
mkdir -p "$TASK_STAGE/OneDrive Force Sync.app/Contents/MacOS" "$TASK_STAGE/OneDrive Force Sync.app/Contents/Resources"
cp "$TASK_BIN/OneDriveForceSync" "$TASK_STAGE/OneDrive Force Sync.app/Contents/MacOS/OneDriveForceSync"
cp "$TASK_DIR/Assets/Info.plist" "$TASK_STAGE/OneDrive Force Sync.app/Contents/Info.plist"
# Icon PNGs are rendered from branding/icon.svg (see branding/build-icons.mjs).
iconutil -c icns "$TASK_DIR/Assets/AppIcon.iconset" -o "$TASK_STAGE/OneDrive Force Sync.app/Contents/Resources/AppIcon.icns"
codesign --force --sign - "$TASK_STAGE/OneDrive Force Sync.app"
codesign --verify --strict "$TASK_STAGE/OneDrive Force Sync.app"
mkdir -p "$TASK_DIR/dist"
# Only replace our own build output.
if [[ -e "$TASK_APP" ]]; then
    TASK_EXISTING_ID="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$TASK_APP/Contents/Info.plist" 2>/dev/null || true)"
    if [[ "$TASK_EXISTING_ID" != "local.dragon.OneDriveForceSync" ]]; then
        printf '构建目标已存在，且不是同步助手：%s\n' "$TASK_APP" >&2
        exit 1
    fi
    rm -rf "$TASK_APP"
fi
ditto "$TASK_STAGE/OneDrive Force Sync.app" "$TASK_APP"
printf '已构建：%s\n' "$TASK_APP"

if $TASK_INSTALL; then
    TASK_INSTALLED="$HOME/Applications/OneDrive Force Sync.app"
    mkdir -p "$HOME/Applications"
    if [[ -e "$TASK_INSTALLED" ]]; then
        TASK_EXISTING_ID="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$TASK_INSTALLED/Contents/Info.plist" 2>/dev/null || true)"
        if [[ "$TASK_EXISTING_ID" != "local.dragon.OneDriveForceSync" ]]; then
            printf '安装目标已存在，且不是同步助手：%s\n' "$TASK_INSTALLED" >&2
            exit 1
        fi
        rm -rf "$TASK_INSTALLED"
    fi
    ditto "$TASK_APP" "$TASK_INSTALLED"
    printf '已安装：%s\n' "$TASK_INSTALLED"
fi
