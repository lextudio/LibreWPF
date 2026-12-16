# `{x:Bind}` in the LibreWPF XAML Source Generator (XSG) — Plan

Status: phase 1 step 1 (parser compiled in) and step 2 (recognition, root/item source, OneTime default, dotted-path compilation, `LWXSG0014`/`LWXSG0015`), the cast and indexer steps and function binds and event binds (also in templates, against the item) are done. Read [XamlSourceGeneratorPlan.md](XamlSourceGeneratorPlan.md) and the "Compiled bindings"
section of [XamlSourceGeneratorUsage.md](XamlSourceGeneratorUsage.md) first.

## Decisions

- `{x:Bind}` works **only** when `UseLibreWpfXamlSourceGenerator` is on (and its feature switch, below). The BAML path and the shared
  run-time `System.Xaml` are not touched; there, `x:Bind` stays an unknown markup extension, as `{cs: ...}` is.
- Reuse Microsoft's WinUI compiler pieces where they fit: the **BindingPath ANTLR grammar and parser**, and the **semantics** of
  `BindAssignment` / `BoundEventAssignment`. The WinUI run time (`CompiledBindingOperations`) is not reusable, because it binds WinUI
  `DependencyObject`s; the WPF side keeps its existing typed-`PropertyDescriptor` + stock `Binding` approach.

## What is reused, and from where

Source: `LibreWPF/external/ProGPU/external/microsoft-ui-xaml/src/src/XamlCompiler/BuildTasks` (MIT).

| Piece | File(s) | Use |
|---|---|---|
| Path grammar | `BindingPath/BindingPath.g4`, `CSharpIdentifier.g4` | The grammar of `{x:Bind Path}`: member steps, `(ns:Type)` casts, `[index]`, attached `(ns:Type.Prop)`, function calls with arguments, literals. |
| Generated parser | `BindingPath/BindingPath{Lexer,Parser,Listener,BaseListener}.cs` (ANTLR 4.5.1) | Parsing without writing a new path parser. |
| ANTLR runtime | `Antlr4.Runtime/` (source) | Needed by the parser. |
| Semantics | `Microsoft/Xaml/XamlCompiler/BindAssignment*.cs`, `BoundEventAssignment.cs` | Default mode, root-object default source, function binds, event binds, error cases. Read as the specification; not copied wholesale (they sit on the WinUI XamlDom and reflection helper). |
| Generated shape | `ProGPU.Xaml.SourceGenerator` output (path-segment array + options) | The model "list of typed steps + options" maps onto what XSG already builds for `{Binding}` under `x:DataType`. |

Not available: the sources of ProGPU's own WinUI source generator are not in this checkout (only `bin`/`obj`), so its output is
reference material only.

### Packaging the parser

A generator is loaded as an analyzer: it cannot ship extra assemblies reliably. So the ANTLR runtime and the generated parser are
**compiled into** `LibreWPF.Xaml.SourceGenerator.dll` (netstandard2.0, to be verified for ANTLR 4.5.1's sources), with every type
`internal` and in a private namespace (for example `LibreWPF.Xaml.SourceGenerator.Internal.Antlr`), so it cannot collide with another
analyzer that carries ANTLR. Add the license notices (Microsoft MIT; ANTLR BSD) to the package notices. The grammar file and the
`java -jar antlr ...` regeneration steps from the `.g4` header are kept next to the sources.

## Semantics (WinUI → LibreWPF)

| | WinUI `x:Bind` | LibreWPF XSG |
|---|---|---|
| Default source | the root object (page / user control), not DataContext | the generated `this` of the `x:Class` root |
| Inside a `DataTemplate` | the template's `x:DataType` item | the template's `x:DataType` (XSG already scopes this) |
| Default mode | `OneTime` | `OneTime` (same, so WinUI XAML ports unchanged) |
| `Mode=OneWay/TwoWay` | supported | a stock `Binding` with typed descriptors, as for compiled `{Binding}` |
| `Converter`, `ConverterParameter`, `FallbackValue`, `TargetNullValue`, `StringFormat` | supported | forwarded to the stock `Binding` |
| `UpdateSourceTrigger` | supported | forwarded |
| Cast `(ns:Type)Path` | supported | typed cast step (cf. `CompiledBindingCastPathSegment`) |
| Indexer `Items[0]`, `Map['k']` | supported | typed indexer step (cf. `CompiledBindingIndexerPathSegment`); removes today's LWXSG0007 fallback for these |
| Function bind `{x:Bind local:F.Fmt(a, b)}` | supported | a `MultiBinding` + generated call method (done) |
| Event bind `Click="{x:Bind Vm.Save}"` | supported | a lambda calling the root's method (done; not inside templates) |
| `x:Phase`, `x:Load`, `x:DefaultBindMode` | supported | phase 3, if wanted |
| Mismatched or missing member | compile error | build error (new `LWXSG01xx` codes) |

### How a one-time/default-source bind is generated

`{x:Bind A.B, Mode=OneWay}` becomes the same construct XSG already emits for `{Binding A.B}` under `x:DataType`: a stock `Binding` whose
`Path` is an early-bound `PropertyPath("(0).(1)", descriptors...)`, with two differences: `Source` is set to the root object instead of
the DataContext, and `Mode` defaults to `OneTime`. `INotifyPropertyChanged` listening, read-only detection and the `Binding`
properties are unchanged, so no run-time change is needed.

## Work breakdown

Phase 1 — properties only
1. Compile the ANTLR runtime + `BindingPath` parser into the generator project (internal), add notices.
2. `XamlSourceGenerator.MarkupExtensions.cs`: recognize `x:Bind` (and `Bind` with the XAML namespace prefix), parse its positional
   `Path` and named properties into the existing binding model, with a `Source = root` flag and a default mode of `OneTime`.
3. `XamlSourceGenerator.CompiledBindings.cs`: resolve the parsed path against the root `x:Class` (or the template `x:DataType`);
   add cast and indexer steps; reuse the descriptor emission.
4. No new feature switch: `x:Bind` follows `LibreWpfCompiledBindings` (which defaults to the overall XSG switch). With it off, `x:Bind` is
   error `LWXSG0014`.
5. Diagnostics: `x:Bind` used with XSG off (error, explains the switch); path member not found; cast type not found; unsupported
   construct left for phase 2 (warning, like `LWXSG0008`; an error under `LibreWpfXsgAotStrict`).

Phase 2 — function binds (generate a typed call, re-evaluated when any argument changes) and event binds.

Phase 3 — optional `x:Phase`, `x:Load`, `x:DefaultBindMode`.

## Tooling

- **Designer / language service:** accept `x:Bind` (and its attribute form) only when the project enables XSG and the `LibreWpfXBind`
  switch, the same gating rule as `x:DataType` and `{cs:}`. For validation, reuse the WinAppVSCE language server's WinUI `x:Bind`
  path checks where it is practical, or generate the same diagnostics from the generator.
- **Hot Reload:** same limits as the rest of XSG (see [XamlSourceGeneratorHotReload.md](XamlSourceGeneratorHotReload.md)).
- **NativeAOT / trimming:** a gain, since every step is a generated delegate; with `LibreWpfXsgAotStrict` an uncompilable `x:Bind` is
  an error.

## Tests

- Generator tests (`LibreWPF.Xaml.SourceGenerator.Tests`): each construct in phase 1 and each diagnostic, plus the XSG-off error.
- MSBuild tests: the feature switch evaluation, like `XsgFeatureSwitchesMsBuildTests`.
- One real build-and-run test through the whole chain, checking the OneTime default, a OneWay update and a TwoWay write-back.
- Parser tests with path samples taken from the WinUI test corpus (casts, indexers, attached properties).

## Open questions

1. ANTLR 4.5.1 sources targeting netstandard2.0 inside an analyzer: confirm it builds without trimming-related warnings treated as
   errors by `EnforceExtendedAnalyzerRules`; if not, patch the vendored copy minimally and note it.
2. Whether `x:Bind` in a `ControlTemplate` (no `x:DataType`, templated parent as source in WinUI) is in phase 1; WinUI requires
   `x:DataType` there too, so the answer is likely "yes, with the same rule".
3. Visual Basic projects: the generator translates its C# object graph to VB (`XamlSourceGenerator.VisualBasic.cs`); check that the new
   steps translate.
