#!/usr/bin/env bash
# Wraps the built Showcase output in a minimal .app bundle so XCUITest can launch it by URL.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
source_dir="${SHOWCASE_OUTPUT:-$root/artifacts/bin/ProGPU.Wpf.ShowcaseApp/Debug/net10.0-windows}"
app="${SHOWCASE_APP:-$root/artifacts/xcui-showcase/ProGPU.Wpf.ShowcaseApp.app}"

case "$app" in
  *.app) ;;
  *) echo "SHOWCASE_APP must end with .app: $app" >&2; exit 2 ;;
esac
case "$app" in
  *..*) echo "SHOWCASE_APP must not contain '..': $app" >&2; exit 2 ;;
esac

mkdir -p "$(dirname "$app")"
app_parent="$(cd "$(dirname "$app")" && pwd -P)"
root_canonical="$(cd "$root" && pwd -P)"
artifacts_root="$root_canonical/artifacts"
app="$app_parent/$(basename "$app")"
case "$app" in
  "$artifacts_root"/*) ;;
  *) echo "refusing to replace an app outside $artifacts_root: $app" >&2; exit 2 ;;
esac

if [[ ! -x "$source_dir/ProGPU.Wpf.ShowcaseApp" ]]; then
  echo "Showcase output not found at $source_dir" >&2
  echo "Build it first, or set SHOWCASE_OUTPUT." >&2
  exit 2
fi

rm -rf "$app"
mkdir -p "$app/Contents/MacOS"
ditto "$source_dir" "$app/Contents/MacOS"

cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>ProGPU.Wpf.ShowcaseApp</string>
<key>CFBundleIdentifier</key><string>com.lextudio.progpu.wpf.showcase</string>
<key>CFBundleName</key><string>ProGPU WPF Showcase</string>
<key>CFBundleDisplayName</key><string>ProGPU WPF Showcase</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>1.0</string>
<key>CFBundleVersion</key><string>1</string>
<key>LSMinimumSystemVersion</key><string>14.0</string>
<key>NSHighResolutionCapable</key><true/>
<key>NSPrincipalClass</key><string>NSApplication</string>
<key>LSEnvironment</key><dict><key>DOTNET_ROLL_FORWARD</key><string>LatestMajor</string></dict>
</dict></plist>
PLIST

if ! codesign --force --deep --sign - "$app" >/dev/null 2>&1; then
  # The payload contains .NET assemblies codesign does not treat as signable code;
  # local XCUITest launches still work, so report instead of failing the preparation.
  echo "warning: ad-hoc codesign failed for $app (continuing unsigned)" >&2
fi
echo "bundle: $app"
