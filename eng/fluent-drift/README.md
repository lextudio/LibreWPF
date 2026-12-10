# Fluent theme drift

Microsoft keeps changing the Fluent design. This tool shows what changed and where our Fluent theme differs from it.
It needs Python 3 and Git, nothing else.

```
python3 eng/fluent-drift/fluent_drift.py check            # download both upstreams and compare
python3 eng/fluent-drift/fluent_drift.py check --offline  # only check local theme edits
python3 eng/fluent-drift/fluent_drift.py update           # accept the current state as the baseline
```

`check` exits with 0 when nothing moved, 1 when something did, and 2 when the comparison could not be made.
The `Fluent theme drift` workflow runs it every Monday and keeps one issue open while there is drift. It runs the
offline check when the theme or this folder changes.

## What is compared

| Side | Source |
|---|---|
| WinUI, the specification | `*.xaml` under `controls/dev` in microsoft/microsoft-ui-xaml, then `generic.xaml` for what those leave out |
| dotnet/wpf, our origin | the generated `Themes/Fluent.{Light,Dark,HC}.xaml` |
| This repository | the same three generated files, so run `ThemeGenerator.Fluent.ps1` after a theme edit |

Each resource and each style setter is followed to its final value in Light, Dark and HighContrast. An alias, another
color notation or a moved definition is therefore not a difference. The files in `baseline/` hold the result:

| File | Content |
|---|---|
| `sources.json` | the upstream commits of the baseline |
| `winui.txt`, `dotnet-wpf.txt` | the final values, so a Git diff shows what Microsoft changed; WinUI controls that this theme does not have are left out |
| `differences.txt` | same name in both frameworks, different value |
| `elements.txt` | the pairs of `mappings.json`, equal or not |
| `fork-changes.txt` | what this repository changed relative to dotnet/wpf |
| `high-contrast.txt` | colors in our HighContrast styles and templates that ignore the system's contrast theme |

A template (`xaml:` and a hash) cannot be compared between the frameworks, but a changed hash is reported.

## mappings.json

`elements` pairs things that have no common name, such as `DataGrid` with WinUI's `TableView`, or the parts of
`Calendar` with `CalendarView`. A side is one of:

- `{"resource": key}`
- `{"style": key, "setter": property}`
- `{"style": key, "find": ElementTree path without namespaces, "attribute": name}`
- `{"value": text}` for a value that is set in code
- `null` when that side has no such thing

`watch` lists WinUI styles whose every change is reported. An element that can no longer be found is reported as
`lost`, and `update` refuses to accept it: correct the mapping first.

`TableView` is a preview control, so expect its values to move.

## When something moved

1. Read the report. It links to the upstream comparison.
2. Change the theme, or decide to differ. Use `note` in `mappings.json` to say why.
3. Run `update` and commit the baseline together with the theme change.

A recorded difference is known, not approved: many are in dotnet/wpf itself.
