# Fluent as the system theme

Status: prototype, opt-in, desktop and phone (2026-12-19).

## The problem

WPF's Fluent theme (`ThemeMode`, .NET 9) is applied by `ThemeManager`, which merges `Fluent.*.xaml` into
`Application.Resources` or `Window.Resources`. Those are application resources, not a theme: an implicit
application style without `BasedOn` replaces Fluent's style instead of sitting on top of it, so the control
falls back to the Aero2 template (dotnet/wpf#9889, #8753). In dotnet/wpf#8538 the argument is that Fluent
"is not a proper WPF theme" for this reason.

## What LibreWPF does

With the AppContext switch `LibreWPF.Themes.FluentAsSystemTheme` set, `SystemResources` loads Fluent where it
loads Aero2: as PresentationFramework's themed dictionary, below every application, window and element
dictionary. A phone app, which ships only Fluent (LibreWPF.Sdk), already used it as the fallback.

- `SystemResources.LoadThemedDictionary` loads Fluent before the platform theme when the switch is set
  (`LoadFluentSystemTheme`), and still falls back to it when the platform theme is missing (phone).
- The variant follows the platform: `Fluent.HC.xaml` under high contrast, else `Fluent.Light.xaml` or
  `Fluent.Dark.xaml` (`ThemeManager.IsSystemThemeLight`, so the portable theme source on macOS, iOS and Android).
- `ThemeManager.OnSystemThemeChanged`, and the portable system theme event even without an `Application`, call
  `SystemResources.OnFluentSystemThemeChanged`, which reloads the theme (all UI threads) when the variant, the
  accent color or the high-contrast system colors changed.
- A theme's resources must be frozen to serve every UI thread, but Fluent's dictionaries were written for
  `Application.Resources` and some brushes take their color with `DynamicResource` (the accent color through
  aliases of `SystemColors` keys, and a few constants). `ResourceDictionary.OnGettingValuePrivate` hands each such
  brush made by the Fluent system-theme dictionary to `SystemResources.ResolveFluentDynamicResources`, which gives
  it the current values, so it can be frozen. That is why the theme reloads on an accent change.
- Brushes in `Fluent.Light/Dark/HC.xaml`, `Resources/Theme/Light/Dark.xaml` and `Styles/DataGrid.xaml` whose
  color is a constant of the same file use `StaticResource` instead of `DynamicResource`. Nothing changes for
  `ThemeMode`; `Fluent.xaml` (`ThemeMode="System"`, which swaps its color dictionary) and the shared
  `Styles/ToolBar.xaml` keep their dynamic references.
- The DataGrid check box column's checked and indeterminate states referred to `SystemAccentColorSecondary`, which
  no dictionary defines (upstream too), so they had no fill. Following WinUI (`CheckBox_themeresources.xaml`, where
  `CheckBoxCheckBackgroundFillIndeterminate` is the accent fill, the highlight color under high contrast), they now use
  Fluent's `CheckBoxCheckBackgroundFill{Checked,Indeterminate}[PointerOver]` brushes, and the glyph takes
  `CheckBoxCheckGlyphForeground` as the Fluent `CheckBox` does (unchanged in light and dark; readable on the high
  contrast fills), in every Fluent dictionary including `Fluent.xaml`.
- With the switch set but no Fluent assembly, the platform theme loads as usual. On Windows,
  `WM_SYSCOLORCHANGE` and `WM_DWMCOLORIZATIONCOLORCHANGED` also reload the theme when the system colors changed.

## Checked (`FluentSystemThemeTests`, PresentationFramework.Tests, macOS)

| Case | Result |
|---|---|
| Implicit application style without `BasedOn` | Keeps Fluent's template and adds its setters (the #9889 case) |
| Style `BasedOn` the `Button` type | Keeps Fluent's template |
| Platform goes from dark to light | The dictionary is reloaded: `TextFillColorPrimary` changes |
| A second UI thread | Uses the same theme: brushes are frozen; an accent brush carries `SystemColors.AccentColorDark1` |
| Phone fallback (`SystemResourcesGeneratedDictionaryTests`) | Unchanged |

## Not checked, or open

- A real window: the tests apply styles and templates without a measure pass, and the test host has no Aero2 (the
  switch path is the same either way). No visual comparison with `ThemeMode` yet.
- Windows: the `WM_SETTINGCHANGE`/`WM_THEMECHANGED` path compiles and is wired, but has not been run.
- High contrast was not switched in a test (`SystemParameters.HighContrast` is not settable there).
- `ThemeMode` together with the system theme: `ThemeMode` still merges Fluent into application resources on top,
  which wins as before; not tested.
- A control's own `Generic.xaml` is untouched by this change (only PresentationFramework's themed dictionary is
  replaced), so its styles apply as on Aero2; its `DynamicResource` references to Fluent keys now resolve from the
  system theme. Not tested with a third-party library.
- Fluent sets `OverridesDefaultStyle` in its styles; as a theme style that has no effect (the existing phone change
  suppresses the "OverridesDefaultStyle in a theme style" error).
- Window chrome: `ThemeManager` sets the window style and backdrop for `ThemeMode` only. With the system theme the
  `Window` theme style applies as any theme style; Mica/backdrop on Windows is not set.

## Upstream

The approach could be proposed to dotnet/wpf as an opt-in (for example a `ThemeMode` that installs Fluent as the
theme dictionary, or an AppContext switch), since it answers the precedence complaint without changing `ThemeMode`.
What it needs there: the same freezing of dynamic brushes (or Fluent dictionaries without `DynamicResource` for
system colors), a decision on accent-color updates (a theme reload, as here), and Windows testing. Nothing has been
sent upstream.
