#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 3 ]]; then
  echo "Usage: $0 <binary_path> <version> <output_app_dir>" >&2
  exit 1
fi

BINARY_PATH="$1"
VERSION="$2"
APP_DIR="$3"

if [[ ! -f "$BINARY_PATH" ]]; then
  echo "Binary not found: $BINARY_PATH" >&2
  exit 1
fi

CONTENTS_DIR="$APP_DIR/Contents"
MACOS_DIR="$CONTENTS_DIR/MacOS"
RESOURCES_DIR="$CONTENTS_DIR/Resources"

rm -rf "$APP_DIR"
mkdir -p "$MACOS_DIR" "$RESOURCES_DIR"

cp "$BINARY_PATH" "$MACOS_DIR/Relay"
chmod 755 "$MACOS_DIR/Relay"

cat > "$CONTENTS_DIR/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleExecutable</key>
  <string>Relay</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundleIdentifier</key>
  <string>com.listentothesoloist.relay</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>Relay</string>
  <key>CFBundleDisplayName</key>
  <string>Relay</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${VERSION}</string>
  <key>CFBundleVersion</key>
  <string>${VERSION}</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>LSUIElement</key>
  <false/>
</dict>
</plist>
EOF

ICON_TMP="$(mktemp -d)"
trap 'rm -rf "$ICON_TMP"' EXIT

cat > "$ICON_TMP/gen_icon.swift" <<'SWIFT'
import AppKit

let outPath = CommandLine.arguments[1]
let size = 1024
let rep = NSBitmapImageRep(
    bitmapDataPlanes: nil,
    pixelsWide: size,
    pixelsHigh: size,
    bitsPerSample: 8,
    samplesPerPixel: 4,
    hasAlpha: true,
    isPlanar: false,
    colorSpaceName: .deviceRGB,
    bytesPerRow: 0,
    bitsPerPixel: 0
)!

NSGraphicsContext.saveGraphicsState()
let ctx = NSGraphicsContext(bitmapImageRep: rep)!
NSGraphicsContext.current = ctx
let cg = ctx.cgContext

// Graphite rounded square background
let rect = CGRect(x: 64, y: 64, width: 896, height: 896)
let bgPath = CGPath(roundedRect: rect, cornerWidth: 200, cornerHeight: 200, transform: nil)
cg.addPath(bgPath)
cg.clip()

let grad = CGGradient(
    colorsSpace: CGColorSpaceCreateDeviceRGB(),
    colors: [
        NSColor(calibratedRed: 0.16, green: 0.17, blue: 0.20, alpha: 1.0).cgColor,
        NSColor(calibratedRed: 0.09, green: 0.10, blue: 0.12, alpha: 1.0).cgColor
    ] as CFArray,
    locations: [0.0, 1.0]
)!
cg.drawLinearGradient(grad, start: CGPoint(x: 512, y: 960), end: CGPoint(x: 512, y: 64), options: [])

cg.resetClip()
cg.addPath(bgPath)
cg.setStrokeColor(NSColor(calibratedWhite: 1.0, alpha: 0.14).cgColor)
cg.setLineWidth(12)
cg.strokePath()

// Platinum shield silhouette
let shield = CGMutablePath()
shield.move(to: CGPoint(x: 512, y: 780))
shield.addLine(to: CGPoint(x: 720, y: 695))
shield.addCurve(to: CGPoint(x: 512, y: 235), control1: CGPoint(x: 720, y: 470), control2: CGPoint(x: 635, y: 310))
shield.addCurve(to: CGPoint(x: 304, y: 695), control1: CGPoint(x: 389, y: 310), control2: CGPoint(x: 304, y: 470))
shield.closeSubpath()

cg.addPath(shield)
cg.setFillColor(NSColor(calibratedRed: 0.91, green: 0.93, blue: 0.94, alpha: 1.0).cgColor)
cg.fillPath()

// Inner graphite cutout representing relay switch
let inner = CGMutablePath()
inner.move(to: CGPoint(x: 512, y: 675))
inner.addLine(to: CGPoint(x: 622, y: 625))
inner.addCurve(to: CGPoint(x: 512, y: 345), control1: CGPoint(x: 622, y: 495), control2: CGPoint(x: 575, y: 395))
inner.addCurve(to: CGPoint(x: 402, y: 625), control1: CGPoint(x: 449, y: 395), control2: CGPoint(x: 402, y: 495))
inner.closeSubpath()

cg.addPath(inner)
cg.setFillColor(NSColor(calibratedRed: 0.12, green: 0.13, blue: 0.16, alpha: 1.0).cgColor)
cg.fillPath()

// Vertical platinum bar
let bar = CGPath(roundedRect: CGRect(x: 492, y: 425, width: 40, height: 175), cornerWidth: 20, cornerHeight: 20, transform: nil)
cg.addPath(bar)
cg.setFillColor(NSColor(calibratedRed: 0.91, green: 0.93, blue: 0.94, alpha: 1.0).cgColor)
cg.fillPath()

NSGraphicsContext.restoreGraphicsState()

let png = rep.representation(using: .png, properties: [:])!
try png.write(to: URL(fileURLWithPath: outPath))
SWIFT

if swift "$ICON_TMP/gen_icon.swift" "$ICON_TMP/icon_1024.png" 2>/dev/null; then
  ICONSET="$ICON_TMP/AppIcon.iconset"
  mkdir -p "$ICONSET"
  for s in 16 32 128 256 512; do
    sips -z "$s" "$s" "$ICON_TMP/icon_1024.png" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null 2>&1 || true
    s2=$((s * 2))
    sips -z "$s2" "$s2" "$ICON_TMP/icon_1024.png" --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null 2>&1 || true
  done
  iconutil -c icns "$ICONSET" -o "$RESOURCES_DIR/AppIcon.icns" >/dev/null 2>&1 || true
fi

if command -v codesign >/dev/null 2>&1; then
  codesign --force --deep --sign - "$APP_DIR" >/dev/null 2>&1 || true
fi

echo "Bundled $APP_DIR (v$VERSION)"
