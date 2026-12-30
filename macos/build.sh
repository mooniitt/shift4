#!/usr/bin/env bash
set -euo pipefail

APP_NAME="Shift4"
BUNDLE_DIR="${APP_NAME}.app"
CONTENTS_DIR="${BUNDLE_DIR}/Contents"
MACOS_DIR="${CONTENTS_DIR}/MacOS"
RESOURCES_DIR="${CONTENTS_DIR}/Resources"

echo "==> 清理旧构建..."
rm -rf "${BUNDLE_DIR}"
mkdir -p "${MACOS_DIR}" "${RESOURCES_DIR}"

echo "==> 编译 Swift 源码..."
swiftc \
  -O \
  -target arm64-apple-macosx14.0 \
  -framework AVFoundation \
  -framework Cocoa \
  -framework Carbon \
  -framework CoreMedia \
  -framework CoreVideo \
  -framework ScreenCaptureKit \
  -framework SwiftUI \
  Sources/AppDelegate.swift \
  Sources/ArrowGeometry.swift \
  Sources/HotKeyManager.swift \
  Sources/RecordingOverlay.swift \
  Sources/ScreenCaptureService.swift \
  Sources/SelectionOverlayWindow.swift \
  Sources/ToastHUD.swift \
  Sources/VideoRecorderService.swift \
  Sources/main.swift \
  -o "${MACOS_DIR}/${APP_NAME}"

cp Resources/Info.plist "${CONTENTS_DIR}/Info.plist"
if [ -f "Resources/AppIcon.icns" ]; then
  cp Resources/AppIcon.icns "${RESOURCES_DIR}/AppIcon.icns"
fi

echo "==> 本地签名..."
codesign --force --deep --sign - "${BUNDLE_DIR}"
touch "${BUNDLE_DIR}"

echo "✅ 构建完成: $(pwd)/${BUNDLE_DIR}"
