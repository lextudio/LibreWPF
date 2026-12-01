# Windows accessibility audit

Process-external UIA audit for a running Windows application. It mirrors
`tools/CocoaAccessibilityAudit`: the same severity model and exit codes, but
walks the UIA raw tree instead of the AppKit AX tree.

> Status: code-only verification (C). The tool compiles for
> `net10.0-windows` with Windows targeting, but no Narrator/UIA run has been
> executed in this repository's macOS development environment. Add a Windows
> job before treating a PASS as release evidence.

## Usage

```powershell
dotnet build tools/WindowsAccessibilityAudit -c Debug

# by process name (exact first, then substring) or pid
dotnet artifacts\bin\WindowsAccessibilityAudit\Debug\net10.0-windows\WindowsAccessibilityAudit.dll <pid|name> [--strict] [--verbose]
```

Options:

| Option | Meaning |
| --- | --- |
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
