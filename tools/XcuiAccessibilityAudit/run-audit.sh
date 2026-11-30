#!/usr/bin/env bash
# Runs Apple's XCUITest accessibility audit against the Showcase .app.
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
app="${SHOWCASE_APP:-$root/artifacts/xcui-showcase/ProGPU.Wpf.ShowcaseApp.app}"
source_dir="${SHOWCASE_OUTPUT:-$root/artifacts/bin/ProGPU.Wpf.ShowcaseApp/Debug/net10.0-windows}"

if [[ ! -d "$source_dir" ]]; then
  echo "Showcase output not found at $source_dir" >&2
  exit 2
fi
source_dir="$(cd "$source_dir" && pwd -P)"

if [[ ! -d "$app" ]] || [[ -n "$(find "$source_dir" -newer \
    "$app/Contents/MacOS/ProGPU.Wpf.ShowcaseApp" -print -quit 2>/dev/null)" ]]; then
  "$here/prepare-app.sh"
fi
if [[ ! -d "$app" ]]; then
  echo "application bundle not found at $app" >&2
  exit 2
fi
app="$(cd "$(dirname "$app")" && pwd -P)/$(basename "$app")"

mkdir -p "$HOME/Library/Caches/ProGPU.ShowcaseUITests"
printf '%s' "$app" > "$HOME/Library/Caches/ProGPU.ShowcaseUITests/app-path"
# The UI-test runner is sandboxed: its NSHomeDirectory() is the runner container.
runner_data="$HOME/Library/Containers/com.lextudio.ShowcaseUITests.xctrunner/Data"
if [[ -d "$runner_data" ]]; then
  mkdir -p "$runner_data/Library/Caches/ProGPU.ShowcaseUITests"
  printf '%s' "$app" > "$runner_data/Library/Caches/ProGPU.ShowcaseUITests/app-path"
fi

scheme_dir="$here/ShowcaseUITests.xcodeproj/xcshareddata/xcschemes"
mkdir -p "$scheme_dir"
python3 - "$scheme_dir/ShowcaseUITests.xcscheme.in" \
  "$scheme_dir/ShowcaseUITests.xcscheme" "$app" <<'PY'
import html
import sys

source, destination, app = sys.argv[1], sys.argv[2], sys.argv[3]
text = open(source, encoding="utf-8").read().replace(
    "__SHOWCASE_APP__", html.escape(app, quote=True))
open(destination, "w", encoding="utf-8").write(text)
PY

mkdir -p "$root/artifacts/xcui-showcase"
rm -rf "$root/artifacts/xcui-showcase/result.xcresult"
set +e
xcodebuild test \
  -project "$here/ShowcaseUITests.xcodeproj" \
  -scheme ShowcaseUITests \
  -destination 'platform=macOS' \
  -resultBundlePath "$root/artifacts/xcui-showcase/result.xcresult" 2>&1 | tee "$root/artifacts/xcui-showcase/xcodebuild.log"
status=${PIPESTATUS[0]}
set -e

if [[ $status -ne 0 ]] && grep -q "Timed out while enabling automation mode" "$root/artifacts/xcui-showcase/xcodebuild.log"; then
  cat >&2 <<'MSG'
XCUITest could not enable automation mode. This is a machine permission issue, not a test
failure: enable Developer Mode and grant Accessibility to the generated ShowcaseUITests-Runner:
  sudo DevToolsSecurity -enable
  open "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
Then rerun this script.
MSG
fi
exit "$status"
