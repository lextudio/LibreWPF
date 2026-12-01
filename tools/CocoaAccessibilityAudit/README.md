# Cocoa accessibility audit

Process-external audit for a running macOS application. It connects through
`AXUIElement`, the API VoiceOver itself consumes, and checks the contract an
assistive client relies on. It does not read speech, so it complements - rather
than replaces - a short manual VoiceOver pass for wording and rotor order.

`eng/progpu-wpf-macos-accessibility.sh` runs all scenarios (builds the `.app`, launches a fresh
process per scenario, retries until the AX tree is readable, keeps logs and failure screenshots).
It is not wired into CI because hosted macOS runners are scarce; run it locally. Pass `--grant-tcc`
only on a disposable machine, since it edits the system TCC database.

## Usage

```bash
dotnet build tools/CocoaAccessibilityAudit -c Debug

# by process name (exact first, then substring) or pid
DOTNET_ROLL_FORWARD=LatestMajor dotnet \
  artifacts/bin/CocoaAccessibilityAudit/Debug/net10.0/CocoaAccessibilityAudit.dll \
  ProGPU.Wpf.ShowcaseApp

dotnet .../CocoaAccessibilityAudit.dll 12345 --verbose
```

Options:

| Option | Meaning |
| --- | --- |
| `--menus` | Also audit `AXMenuBar`. Off by default because AppKit-owned menu items use action-method identifiers and separators that are warning noise for a WPF tree. |
| `--tabs` | Press every tab of every tab group in turn (AXPress) and audit the window after each switch. |
| `--context-menu` | Right-click the first `AXList` with real pointer events, require a popup window with an `AXMenu` to open, audit every window including the popup, then press Escape and warn if it stays open. Needs a list that has a `ContextMenu`. |
| `--menu-bar` | Press each top-level item of the in-window WPF `AXMenuBar`, require a popup window with an `AXMenu`, audit every window including the popup, then collapse. Every top-level item is pressed, so the bar must hold menus, not direct commands. |
| `--submenu <label>` | With `--menu-bar`: inside the popup that holds a menu item with that label, press it, require a second popup window with its own `AXMenu`, audit it, and collapse. Named explicitly because every `AXMenuItem` reports `AXExpanded` through AppKit, so a submenu parent cannot be told from a command. |
| `--tooltip <label>` | Hover the first `AXButton` with that label (switching tabs to find it) with a real pointer, require a tooltip popup window with text, audit every window, move away and warn if it stays. |
| `--strict` | Treat warnings as failures (exit 1). |
| `--verbose` | Print every visited element (role, identifier, label). |

Exit codes:

| Code | Meaning |
| --- | --- |
| `0` | pass |
| `1` | contract failures (or warnings under `--strict`); also used when the AX tree is empty/unreadable |
| `2` | usage error or process not found |
| `3` | AX query failed (permission/TCC, no window, unreadable menu bar) |

Environment:

| Variable | Meaning |
| --- | --- |
| `AUDIT_SHOT_DIR` | Directory for a diagnostic screenshot (`tooltip-missing.png`) saved when a tooltip popup does not appear, to see why (wrong tab, pointer position, nothing rendered). |

## What fails

- an element without `AXRole`, or with no `AXParent` below the root;
- a duplicate `ax*` identifier (the published WPF tree's identity);
- an enabled `AXButton`/`AXCheckBox`/`AXRadioButton`/`AXDisclosureTriangle`/
  `AXPopUpButton`/`AXMenuItem` that does not advertise `AXPress`, or a slider
  without increment/decrement (disabled controls legitimately omit actions);
- a secure text field exposing an `AXValue`;
- an `AXTable`/`AXList` whose `AXRows` does not match its direct `AXRow` children (an `AXOutline`
  must list every nested `AXRow`), or
  whose `AXSelectedRows` exceeds `AXRows`; an `AXRow` without `AXIndex`; an `AXOutlineRow`
  without `AXDisclosureLevel`;
- an interactive element in a window without `AXPosition`/`AXSize`, with an
  empty frame, or at an implausible coordinate. Menu-bar elements are exempt:
  items of a closed menu legitimately report a 0x0 frame.

## What warns

- a control without an accessible label (a checkbox inside a data-grid cell or a
  progress indicator may take context from its container, so this is a warning).
  Standard window buttons (`AXCloseButton`, `AXMinimizeButton`, `AXFullScreenButton`,
  `AXZoomButton`) are exempt: AppKit names them through their subrole even when
  `AXDescription` is empty;
- a duplicate non-`ax` identifier (AppKit chrome/menu items often reuse
  action-method names);
- with `--menus`, AppKit-owned separators and action-named menu items.

The warning list is deliberately actionable: fix labels in the application, not
in the bridge.

## Relation to the other checkers

| Tool | Scope |
| --- | --- |
| `tools/CocoaPeerAdapterSpike --audit` | in-process, exact snapshot: every published id, parent link, secure flag and frame must appear in the AX tree. |
| this tool | any running process: generic AX contract and identity/label/action/frame invariants. |
| XCUITest `performAccessibilityAudit` | Apple's official audit, needs an `.app` bundle and an XCUITest host; covers contrast/hit-region/dynamic type in addition to labels. |

`AXUIElement` pointers are not stable identities (the AX server can hand out the
same pointer for different elements), so both tools bound recursion by depth and
identify published nodes by `AXIdentifier`.
