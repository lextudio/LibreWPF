# Windows accessibility audit

Process-external UIA audit for a running Windows application. It mirrors
`tools/CocoaAccessibilityAudit`: the same severity model and exit codes, but
walks the UIA raw tree instead of the AppKit AX tree.

> Status: the tool compiles and its classification logic is unit-tested, but a UIA run
> against a LibreWPF window has not been observed yet. The branch Showcase audit in CI is advisory
> until `PROGPU_WPF_A11Y_ENFORCE=1`. The published-package audit script is available for Windows;
> its OpenAvalon workflow integration is pending. Treat the first PASS as release evidence and a
> failure as a product finding.

## Usage

```powershell
dotnet build tools/WindowsAccessibilityAudit -c Debug

# by process name (exact first, then substring) or pid
dotnet artifacts\bin\WindowsAccessibilityAudit\Debug\net10.0-windows\WindowsAccessibilityAudit.dll <pid|name> [--tabs] [--strict] [--verbose]
```

Options:

| Option | Meaning |
| --- | --- |
| `--tabs` | Select every `TabItem` through the SelectionItem pattern and audit the windows after each switch. Fails if no tab is exposed or none can be selected. |
| `--strict` | Treat warnings as failures (exit 1). |
| `--verbose` | Print every visited UIA element (control type, AutomationId, name). |

Exit codes: `0` pass, `1` contract failures (or warnings under `--strict`),
`2` usage/process not found, `3` UIA unavailable, no top-level window, or an empty/unreadable tree (retry-safe).

## What fails

- an element without a `ControlType`;
- an enabled pressable control (`Button`/`CheckBox`/`RadioButton`/`MenuItem`/
  `Hyperlink`/`SplitButton`) with no Invoke, Toggle or SelectionItem pattern;
- an enabled slider without RangeValue;
- a password edit that exposes a non-empty Value pattern;
- a control of a labelled type (`Button`, `CheckBox`, `RadioButton`, `ComboBox`,
  `Edit`, `Slider`, `MenuItem`, `Hyperlink`, `TabItem`, `ListItem`) that is not
  offscreen but has an empty, negative or absent bounding rectangle;
- a duplicate non-empty AutomationId (warning only, matching the macOS tool's
  non-`ax` rule; duplicate IDs are often framework chrome).

## What warns

- a control with neither a name nor `LabeledBy`;
- an element, child list, pattern query or property (`LabeledBy`, bounding rectangle) that the
  provider failed to read, so part of the tree was not audited (`--strict` turns
  this into a failure);
- duplicate AutomationIds;
- depth/element-cap truncation (`MaxDepth = 32`, `MaxElements = 20000`).

The checks intentionally cover the mechanical UIA contract; speech, Narrator
verbosity and text-pattern behaviour still need a real assistive-technology
run.
