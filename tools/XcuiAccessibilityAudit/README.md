# XCUITest accessibility audit for the Showcase

Runs Apple's `XCUIApplication.performAccessibilityAudit` (macOS 14+/Xcode 15+) against a minimal
`.app` wrapper of the built Showcase. It complements `tools/CocoaAccessibilityAudit`: Apple's
audit adds hit-region, element-detection, action and parent/child checks, while the AX tool
covers the WPF-specific identity/label/action contract for any running app.

## Prerequisites

- Xcode 15 or later with the macOS SDK. The bundle is ad-hoc signed on a best-effort basis:
  the bundled .NET assemblies are not all signable code, so preparation warns and continues
  unsigned when `codesign` rejects them; local XCUITest launches still work.
- Developer Mode and Accessibility permission for the generated UI-test runner. Without them
  `xcodebuild` fails with "Timed out while enabling automation mode":

  ```bash
  sudo DevToolsSecurity -enable
  open "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
  ```

  Add the `ShowcaseUITests-Runner` that Xcode generates under
  `~/Library/Developer/Xcode/DerivedData/ShowcaseUITests-*/Build/Products/Debug/` to the
  Accessibility list, then rerun.

## Usage

```bash
# 1. Build the Showcase (local feed DLLs already patched into its output)
dotnet build samples/ProGPU.Wpf.ShowcaseApp -c Debug

# 2. Wrap it as a .app (copies the 169 MB output into artifacts/xcui-showcase)
tools/XcuiAccessibilityAudit/prepare-app.sh

# 3. Run Apple's audit
tools/XcuiAccessibilityAudit/run-audit.sh
```

`SHOWCASE_OUTPUT` overrides the built output directory; `SHOWCASE_APP` overrides the bundle path
(it must end in `.app` and live under `artifacts/`, so the replacement cannot delete anything else).
The test also requires at least one published `ax*` node before running the audit, so a broken
export cannot produce a green run.
The driver writes the bundle path to the scheme and to the UI-test runner's container
(`~/Library/Containers/com.lextudio.ShowcaseUITests.xctrunner/Data/Library/Caches/...`), because
scheme environment variables do not reach the sandboxed runner on every Xcode version. The generated scheme, `result.xcresult` and the
`xcodebuild.log` are git-ignored.

## What is kept

The test runs `.elementDetection`, `.hitRegion`, `.sufficientElementDescription`, `.action` and
`.parentChild`, prints each finding, and records only findings whose element identifier starts
with `ax` (the published WPF tree). AppKit chrome and contrast/dynamic-type audits are excluded
because the portable host owns the former and WPF composites text for the latter.

## Why a project and not `xctest`

`xcrun xctest` runs a unit-test bundle and rejects `XCUIApplication` ("Device is not configured
for UI testing"). A UI-testing bundle and the XCTest runner from `xcodebuild test` are required
for automation mode.
