# Using the LibreWPF XAML Source Generator (XSG)

## Status

Preview. Default remains the BAML/`PresentationBuildTasks` path. Opt in per project.

## Opt-in

```xml
<PropertyGroup>
  <UseLibreWpfXamlSourceGenerator>true</UseLibreWpfXamlSourceGenerator>
</PropertyGroup>
```

Or via environment variable (no project edit):

```bash
LIBREWPF_USE_XSG=1 dotnet build
```

A C# or VB project on XSG gets the default `App.xaml` (`ApplicationDefinition`) and `**/*.xaml` (`Page`) items whether or not
`ProGpuWpfUseWpfMarkup` is on; `EnableDefaultPageItems=false` / `EnableDefaultApplicationDefinition=false` turn them off. An F#
project globs its own in `ProGPU.Wpf.Sdk.XamlSourceGeneratorFSharp.targets`.

### The entry point

As with BAML, an `Application` root in a C# or Visual Basic executable that declares no entry point gets one:

```csharp
[STAThread] public static void Main() { var app = new App(); app.InitializeComponent(); app.Run(); }
```

A project with its own `Main` (or top-level statements, or a `StartupObject`) keeps it, and then has to call
`InitializeComponent()` itself before the application's resources are used, exactly as with BAML:

```csharp
public partial class App : Application { public App() => InitializeComponent(); }
```

Forgetting it shows up only at run time, as a missing `StaticResource` from `App.xaml`.

## Switches

| Property | Default | Meaning |
|---|---|---|
| `UseLibreWpfXamlSourceGenerator` | `false` | **Overall switch.** Off: the project is compiled by the BAML compiler, exactly as upstream WPF, and the feature switches below do nothing. On: XAML is compiled by the generator. (`LIBREWPF_USE_XSG=1` sets it without a project edit.) |
| `LibreWpfSimplerXaml` | follows the overall switch | Simpler XAML: a root element without `xmlns` gets the default WPF presentation and `x` namespaces. Off: such a document is an error, `LWXSG0003`. |
| `LibreWpfCSharpExpressions` | follows the overall switch | C# expressions, `{cs: <expression>}`. Off: a `{cs:}` value is an error, `LWXSG0004`, reported at its line. |
| `LibreWpfCompiledBindings` | follows the overall switch | Compiled bindings: under an `x:DataType`, `{Binding Path}` is compiled to typed accessors (no reflection, trim/NativeAOT safe) and a wrong path is a build error. Off: every binding is the reflective stock `Binding` and `x:DataType` is ignored. See below. |

`UseLibreWpfXamlSourceGenerator=true` alone turns every feature on; any feature can then be turned off on its own:

```xml
<PropertyGroup>
  <UseLibreWpfXamlSourceGenerator>true</UseLibreWpfXamlSourceGenerator>
  <LibreWpfCSharpExpressions>false</LibreWpfCSharpExpressions>   <!-- XSG, but no {cs:} -->
</PropertyGroup>
```

A feature set to `true` while the overall switch is off does nothing, and the build says so (warning `LWXSG5001`). A document that
declares its namespaces needs no switch; only the feature a document actually uses has to be on. The switches reach the generator as
`build_property.*` (`CompilerVisibleProperty`, from the SDK's `ProGPU.Wpf.Sdk.XamlSourceGeneratorFeatures.targets`); a host that passes
none keeps every feature on. A new XSG feature is one more property, one more `CompilerVisibleProperty` and one more row in that file.

| Diagnostic | Severity | When |
|---|---|---|
| `LWXSG0003` | error | the root declares no `xmlns` and `LibreWpfSimplerXaml` is off |
| `LWXSG0004` | error | a `{cs:}` value is present and `LibreWpfCSharpExpressions` is off |
| `LWXSG0005` | error | an `x:DataType` names no type the compilation can see |
| `LWXSG0006` | error | a compiled binding path names a property its type does not have (or cannot be read from the generated code) |
| `LWXSG0007` | warning | a binding that stays reflective at run time: inside an `x:DataType` scope or behind a `RelativeSource` / `ElementName` it could not be compiled (an indexer, a type that cannot be named, a member that exists only on the run-time type of a base-typed value such as `TemplatedParent.View`) |
| `LWXSG0008` | warning | a construct the generator cannot generate is left out, or a value is left as text: an `EventSetter`, a resource without `x:Key` or `TargetType`/`DataType`, a binding property it cannot write (`Source` that is not `{StaticResource}`/`{x:Static}`, an unparsable `Delay`, an unknown property), or a text for a value whose type has a `TypeConverter` the generator does not know |
| `LWXSG0009` | info | a top-level resource of a loose dictionary is left out because `LibreWpfXsgExcludeTargetTypes` names its type |
| `LWXSG0010` | info | `x:Shared="false"` on a resource of a generated dictionary: the resource is created once and shared |
| `LWXSG0011` | error | an `async` lambda as an event expression |
| `LWXSG0012` | error | a name exists on both the page and the DataContext (`x:DataType`) |
| `LWXSG0013` | error | a leading dot (the DataContext) that is not a simple binding path or compound expression |
| `LWXSG0014` | error | an `{x:Bind}` while `LibreWpfCompiledBindings` is off (only the generator understands `x:Bind`) |
| `LWXSG0015` | error | an `{x:Bind}` the generator cannot build: a path the WinUI grammar rejects, `ElementName` / `RelativeSource` / `Source` / `XPath`, a function or event bind that does not resolve, a `BindBack` that does not fit, a template without `x:DataType`, or no `x:Class` root |
| `LWXSG5001` | warning | a feature switch is `true` while `UseLibreWpfXamlSourceGenerator` is off |

## Compiled bindings

```xml
<Window x:Class="Sample.MainWindow" xmlns:vm="clr-namespace:Sample.Vm" x:DataType="vm:MainVm">
  <TextBox Text="{Binding Person.Name, Mode=TwoWay}" />
</Window>
```

- **Scope.** `x:DataType` on any element types the DataContext its bindings and its descendants' bindings read. A `DataTemplate`
  (any `*Template`) starts a new scope from its own `DataType` (or `x:DataType`); a template without one ends the scope. An element
  that sets its own `DataContext` without an `x:DataType` ends the scope too; its `DataContext="{Binding ...}"` itself still reads the
  parent's type. `x:CompileBindings="False"` turns compilation off for an element and its subtree.
- **What compiles.** A dotted path of instance properties (`A.B.C`), with no `ElementName`, `RelativeSource`, `Source` or `XPath`
  (those do not read the DataContext). Indexers and attached-property steps stay reflective with `LWXSG0007`.
- **How.** Each step becomes a generated `PropertyDescriptor` with typed getter/setter delegates, passed to a stock `Binding` as an
  early-bound `PropertyPath("(0).(1)", ...)` parameter. WPF's binding engine already accepts a descriptor there: it reads and writes
  through it, listens to `INotifyPropertyChanged` by its name, and treats a get-only (or init-only) property as read-only, exactly as
  for reflection. Mode, converters, validation, `StringFormat` and templates are unchanged, and no runtime change was needed.
- `Binding` markup properties now generated: `Path`, `Mode`, `UpdateSourceTrigger`, `StringFormat`, `ElementName`, `RelativeSource`
  (`Self`, `TemplatedParent`, `FindAncestor` with `AncestorType`/`AncestorLevel`), `Converter`/`ConverterParameter`/`FallbackValue`/
  `TargetNullValue` (`{StaticResource}` or text), `Delay` and the `Validates*`/`Notify*`/`IsAsync` flags.

## `{x:Bind}`

```xml
<Window x:Class="Sample.MainWindow" ...>
  <TextBlock Text="{x:Bind Title}" />                          <!-- MainWindow.Title, OneTime -->
  <TextBox   Text="{x:Bind Vm.Person.Name, Mode=TwoWay}" />
</Window>
```

Only the generator understands `x:Bind`; it follows `LibreWpfCompiledBindings` (so `UseLibreWpfXamlSourceGenerator`). With that switch off it is
error `LWXSG0014`. The BAML path rejects it as an unknown markup extension.

- **Source.** Outside a template the source is the root object (the `x:Class` instance), not the DataContext (`Source = this`); inside a
  `DataTemplate` it is the template's `x:DataType` item, as for a compiled `{Binding}`. **Mode** defaults to `OneTime`, as in WinUI.
- **How.** The same generated `PropertyDescriptor` path as a compiled `{Binding}`. Unlike `{Binding}`, a member the source type does not
  have is always an error (`LWXSG0006`), never a reflective fallback.
- **Path syntax** is checked with Microsoft's WinUI BindingPath grammar (`LWXSG0015` on a syntax error). Dotted property paths, attached properties,
  indexers (`Items[0]`, `Map['key']`: one `int` or `string` parameter; the step is named `Item[]`, the name collections raise) and casts
  (`(local:Base)Item`, `((local:Derived)Item).Member`) compile.
- **Function binds** (`{x:Bind Greet(Title)}`, `{x:Bind Title.ToUpper()}`, `{x:Bind local:Util.Join(Name, 3)}`) become a `MultiBinding` over the
  receiver and the path arguments, with a generated method that makes the call, so the result follows any of them (`Mode=OneWay`; the
  default `OneTime` evaluates once). Arguments are paths or literals (`x:True`, numbers, quoted strings, `x:Null`); a nested call is not
  supported. The method must be one accessible, non-generic, non-overloaded (for that parameter count) member that returns a value; there
  must be at least one path to re-evaluate on. A static method is called as `ns:Type.Method(...)`, never unqualified. `FallbackValue`, `TargetNullValue` and `StringFormat` apply; `Converter` does not.
- **Event binds** (`Click="{x:Bind Save}"`, `Click="{x:Bind Vm.Save}"`, also on the root element) attach a lambda that calls the method of the root
  object, through the properties before the last name (null-tolerant). The method takes no arguments, the event's last argument, or all of
  its arguments, and must be unambiguous. Inside a template the method is one of the `x:DataType` item (read from the node's DataContext, null-tolerant), on a routed event; without `x:DataType` it is `LWXSG0015`.
- **Named elements.** `{x:Bind slider.Value}` where `slider` is an `x:Name` element of the same file (outside a template; a member of the root type of the
  same name wins) becomes an `ElementName` binding on the rest of the path. It resolves like any `ElementName` binding: once the element is in the tree (verified on the real binding engine). Inside a template, `x:Bind` needs an `x:DataType` (`LWXSG0015`
  otherwise).
- **Languages.** C# gets everything. Visual Basic has compiled bindings off, so `x:Bind` is `LWXSG0014` there. F# supports `x:Bind` only inside
  a template whose `x:DataType` comes from a referenced assembly (the F# tool cannot see the project's own types, so the root object and an `x:DataType` of the
  project are unknown): path, indexer, cast, function and routed-event binds work there (verified with a real F# project); elsewhere it is `LWXSG0015`.
- **Binding properties.** `ElementName`, `RelativeSource`, `Source` and `XPath` are not accepted (WinUI has none of them). `BindBack=Method` names a void method of the root that takes the bound value and receives it instead of the property setter (path binds outside templates only). `Mode`, `Converter`,
  `ConverterParameter`, `FallbackValue`, `TargetNullValue`, `StringFormat` and `UpdateSourceTrigger` work as for `{Binding}` (a function bind takes
  only `Mode`, `FallbackValue`, `TargetNullValue` and `StringFormat`).
- **Directives.** `x:DefaultBindMode` (`OneTime`, `OneWay`, `TwoWay`) on an element or an ancestor changes the default `Mode`; `x:Phase` is accepted and has no effect (WPF has no phased rendering). `x:Load` is not supported.
- The design is in [XamlSourceGeneratorXBindPlan.md](XamlSourceGeneratorXBindPlan.md).

## Themes and other loose ResourceDictionaries

The XSG path produces no BAML, so a `ResourceDictionary` file without `x:Class` (`Themes/Generic.xaml`, `Themes/Aero2.NormalColor.xaml`,
any loose dictionary) is always compiled to a `ResourceDictionary` subclass and registered, from a module initializer, with
`System.Windows.Markup.XamlSourceGeneratedResources` under its resource path: project-relative (or the item's `Link`), lower-case,
`/`-separated, e.g. `themes/generic.xaml`. WPF's theme lookup (`SystemResources`) asks that registry before it looks for BAML, so
`ThemeInfo`/`DefaultStyleKey` styles of a control library built with XSG load with neither BAML nor System.Xaml. There is no switch:
before this, such a file was passed to the generator and silently produced nothing.

What a generated theme does not contain yet is reported, not skipped quietly (`LWXSG0008`, a warning with the file and line): `MultiTrigger`,
`DataTrigger`, `MultiDataTrigger`, `EventTrigger`, `EventSetter`, `Style.Resources`, template resources, storyboards and `VisualStateManager`
groups. The in-box themes use all of them, which is why a full `PresentationFramework.Aero2` built by the generator is not possible yet; see
[NativeAotPlan.md](NativeAotPlan.md).

Registration is by **assembly name**. `LibreWpfXsgResourceAssemblyName` makes a project register its dictionaries under another assembly's
name, so an XSG-compiled theme can stand in for `PresentationFramework.Aero2` (`themes/aero2.normalcolor.xaml`): `SystemResources`
asks the registry by name before it loads the theme assembly, which is what makes themes work under NativeAOT, where that load fails.

`LibreWpfXsgExcludeTargetTypes` (comma-separated type names, simple or full; a `;` would start an `.editorconfig` comment and truncate the list)
leaves out the top-level resources whose `TargetType` / `DataType` / `x:Key="{x:Type ...}"` names one of them (info `LWXSG0009`). A theme for a
platform that lacks a control does not style it: the document viewers (`DocumentViewer`, `FlowDocumentReader`, `FlowDocumentScrollViewer`,
`FlowDocumentPageViewer`, and the `FlowDocument` / `FixedDocument` / `FixedDocumentSequence` templates that create them) need `System.Printing`,
which is Windows-only, and NativeAOT cannot even compile a method that needs a type the assembly does not have. Empty (the default): nothing is left out.

## NativeAOT

A prototype that publishes and runs with `PublishAot=true` on macOS is in openavalon's `samples/XsgNativeAot` (README there). It needs
compiled bindings (no reflection over view models), an XSG theme registered as `PresentationFramework.Aero2` and rooted with
`TrimmerRootAssembly` (NativeAOT runs module initializers only of assemblies in the image), and `_SuppressWpfTrimError=true`. Since `XamlSourceGeneratorNativeAot.targets` the SDK does both for an XSG project with `PublishAot` (it roots every project reference); only a package that carries XSG output must root itself.

What a NativeAOT application has to know (found with a gallery of Menu, ToolBar, TabControl, TreeView, ListView, DataGrid, Calendar, ...):

- Bindings without a compiled path are reflection over the run-time type, and NativeAOT removes members nothing references. Give every
  scope its `x:DataType`: the root, and the row type for a `GridViewColumn`, `DataGridTextColumn` and so on (`x:DataType` is accepted on any element).
- The SDK targets add an rd.xml (`ProGPU.Wpf.Sdk.XamlSourceGeneratorNativeAotRoots.rd.xml`) that keeps the two internal switch classes the in-box themes read by name
  (see the parenthesized-path item below). The themes' `TemplatedParent.View.Columns` bindings need nothing: they are compiled. A path of your own that the generator cannot type (LWXSG0007: a member of the run-time type of a base-typed source such as `TemplatedParent.View` alone, which several classes declare)
  is reflection at run time: keep the types it reaches with an rd.xml entry of your own.
- A `DataGrid` over a collection does not offer the new-row placeholder under NativeAOT (it needs the item type's default constructor by reflection):
  set `CanUserAddRows="False"` for the same behaviour in JIT and AOT.
- With `PublishAot` the SDK sets `LibreWpfXsgAotStrict=true`: a binding the generator cannot compile (LWXSG0007) and a construct it leaves out (LWXSG0008) are build **errors**,
  since nothing falls back to reflection or BAML there. Set `LibreWpfXsgAotStrict=false` to keep them warnings.
- `CollectionView` sorts, groups and filters by property name (`SortDescription.PropertyName`, `GroupDescription`) with reflection over the item type, which
  NativeAOT has trimmed: without help the list is silently unsorted. Keep the item type with an rd.xml entry (`<Type Name="App.Item" Dynamic="Required All" />` in an
  `RdXmlFile`), as `samples/XsgNativeAot/rd.xml` does. A `ValidationRule` needs nothing (it is called through its virtual method). `<Binding.ValidationRules>` of a `<Binding>` element is generated; inside a data condition (`DataTrigger.Binding`) it is still reported as LWXSG0008.
- A parenthesized path to an internal type of another assembly (`(base:AccessibilitySwitches.X)`, what the in-box themes read) is resolved by the type's name when
  the binding is created (`__XsgStaticPath`), because the run-time path parser knows no XML prefix. The SDK's rd.xml keeps the two such types the themes use.
- A member that exists only on a subclass of the declared type (`View.Columns`: `ViewBase` has no `Columns`, `GridView` does) is compiled against the
  one class of that assembly that has it.

### Application, `StartupUri` and `Source`

With no BAML, nothing can be loaded from a resource at run time, so what BAML resolves at run time is resolved at build time:

- **`<ResourceDictionary Source="Styles/Brushes.xaml"/>`** (also inside `MergedDictionaries`): the dictionary file is a project item compiled by the
  generator and registered under its resource path, so the reference becomes a lookup of that path in the generated registry
  (`XamlSourceGeneratedResources.TryCreateDictionary`). The path is resolved at build time: relative to the referencing file's folder,
  rooted (`/Styles/a.xaml`), `pack://application:,,,/a.xaml`, or `pack://application:,,,/Other;component/a.xaml` (another assembly, a version in
  the assembly part is ignored). A dictionary that is not compiled in fails when it is created with a `FileNotFoundException` that names it.
- **The root object of every `x:Class` XAML file** with a (public or internal) parameterless constructor in its code-behind is registered under its
  assembly name and resource path by a module initializer (`XamlSourceGeneratedResources.RegisterComponent`); the `Application` is not. At run time
  `Application.LoadComponent(Uri)` asks that registry first, and with it `Application.StartupUri="MainWindow.xaml"` creates the window with no
  BAML resource. The registry is empty in an application that does not use the generator: `LoadComponent` then returns to the resource path at once.
  A library registers with the first use of its code. When a URI is the first use (`LoadComponent`, `Frame.Source`, `ResourceDictionary.Source`) and
  names no resource, WPF loads the assembly, lets it register and asks again. Visual Basic and F# have no module initializer: their generated code
  registers from `LibreWPF.Xaml.Generated.XsgSupport.registerComponents`, which the first generated class (F#) or the `Application` (Visual Basic)
  calls, and WPF for a library.
- A `Uri`-typed value is generated as `new Uri("...", UriKind.RelativeOrAbsolute)`; an `ImageSource`-typed text (`<Image Source="Assets/logo.png"/>`)
  as `new BitmapImage(new Uri(...))`.
- **`<Resource Include="..."/>` items** (images, fonts, any file read through `pack://application:,,,/path`): the BAML path embeds them in
  `<AssemblyName>.g.resources` (`Microsoft.WinFX.targets`), which the XSG path does not import, so a `Resource` item was silently not in the assembly.
  `ProGPU.Wpf.Sdk.XamlSourceGeneratorResources.targets` writes the same `.g.resources` (an inline `ResourceWriter` task: no `GenerateResource`, no BAML;
  keys are the lower-case relative paths with `/`, a `Link` metadata overrides the path) and embeds it, when `UseLibreWpfXamlSourceGenerator` is on.
- **Parenthesized binding paths**, `(Owner.Member)` and `(prefix:Owner.Member)`, are resolved at build time whatever the source of the binding: a
  dependency property is passed as the `DependencyProperty`, a static property as a static `PropertyInfo` (`typeof(T).GetProperty("M", Public | Static)`, which
  ILC keeps). At run time such a text is resolved with the default XAML namespace only, by reflection, and a prefix (`base:`, `framework:`) cannot be
  resolved at all. A type or member the generated code cannot reach (an `internal` type of another assembly, such as
  `AccessibilitySwitches` / `FrameworkAppContextSwitches`, visible only to the in-box theme assemblies) is reported as `LWXSG0008`.

Not yet: the in-box theme assemblies (`PresentationFramework.Aero2`, `.Fluent`, ...) are still built with the BAML compiler; `Frame.Source` /
`NavigationService` navigation to a XAML file and `Image Source` pack URIs are not resolved at build time.

## Which XAML works where

BAML and XSG are two separate compile paths; a project uses exactly one. Simpler XAML is a feature of the XSG path only.

| Project | XAML style | Compiled by | Result |
|---|---|---|---|
| 1. `UseLibreWpfXamlSourceGenerator` off (default) | old style (xmlns declared) | BAML (`PresentationBuildTasks`) | exactly upstream WPF |
| 2. XSG enabled | old style (xmlns declared) | the generator | same generated code as the Simpler XAML form of the same document |
| 3. XSG enabled | new style (no `xmlns`) | the generator | works while `LibreWpfSimplerXaml` is on (the default): the generator supplies the default WPF presentation and `x` namespaces |
| (not supported) XSG off | new style | BAML | the BAML compiler does not accept a root without `xmlns` |

Run-time XAML (`XamlReader.Load/Parse`, `ResourceDictionary.Source`) is the same stock `System.Xaml` for every project: it never
adds implicit namespaces, and the `XmlReader` a caller passes to `XamlXmlReader` is used as given.

## What works (B2–B3)

- Element construction, property assignment, nested content
- `x:Name` typed fields
- Simpler XAML (implicit namespaces) — no `xmlns` declarations required
- C# expressions in the .NET MAUI syntax: `{Member}`, `{= expr}`, `{$'text {Member}'}`, and an event lambda
  `{(s, e) => Count++}`. An expression is evaluated **once**, when `InitializeComponent` builds the tree, against the
  generated class (code-behind members, not the DataContext); it does not update. Use `{Binding}` for a value that changes.
  Whatever an expression reads must be set before `InitializeComponent` runs.
- Common markup extensions: `{Binding}`, `{StaticResource}`, `{DynamicResource}`,
  `{x:Type}`, `{x:Static}`, `{x:Null}`, `{x:Reference}`

## Limitations (B5–B6 pending)

- Hot Reload: not yet supported on the source-gen path; use BAML path for
  iterative UI development
- Visual Studio / OpenDevelop XAML designer: expects BAML; source-gen projects may
  show limited designer support
- `ResourceDictionary` `MergedDictionaries`, `DataTemplate`/`ControlTemplate` inner
  graphs, and complex markup extensions are partially supported
- Localization (`x:Uid`) not yet supported
- Generation is not incremental across the compilation: the generator combines the whole `Compilation` with every XAML file (it needs the
  compilation for type resolution and compiled bindings), so any edit of the C# code regenerates all XAML. Acceptable for builds, costly for
  the IDE with many XAML files; resolving only the symbols a document names, and caching them, is future work.
- NativeAOT/trimming: compiled bindings and generated dictionaries remove the reflection the generator itself introduces; the framework assemblies are not yet annotated or AOT-tested

## Generated code

Generated files appear under `obj/<config>/<tfm>/generated/.../*.g.cs` when
`EmitCompilerGeneratedFiles` is enabled:

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)generated</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
```

## Mixing XSG-compiled and BAML-compiled assemblies

The generator is a per-project switch, and assemblies of both kinds can be used in one solution, in either direction (an XSG application with
BAML libraries, a BAML application with XSG libraries, libraries merging each other's dictionaries):

- Types (controls, `x:Class` dictionaries, `Themes/Generic.xaml`, pages through `Application.LoadComponent`) work as always: they are CLR types.
- `ResourceDictionary Source="/Lib;component/X.xaml"` (XAML or code, any URI form) finds a generated dictionary through the registry and a BAML
  one through the resource stream. The generated loader falls back to the stock `Source`, and `ResourceDictionary.Source` asks the registry first,
  loading and initializing the named assembly when nothing has touched it yet (a resources-only library has no other reason to run its module initializer).
  A BAML application that never loads a generated dictionary pays nothing for this.
- Entries of a generated dictionary are `XamlSourceGeneratedResources.LazyEntry` markers that `ResourceDictionary` itself creates on first use, so the
  dictionary a `Source` loads shares the markers: it stays lazy (nothing is created while loading), and `x:Shared="False"` is honoured (a lazy entry is never cached).
- That holds for loose dictionaries and for `x:Class` root dictionaries (which also get a `FindResource` for `StaticResource` inside them). With
  `LibreWpfLazyDictionaries=false` the entries are eager: shared, and `x:Shared="False"` is reported as LWXSG0010.

The solution `samples/XsgMixed` (`gen.sh`, then build `AppXsg` and `AppBaml` and run them; `MIX_TOUCH=1` pre-initializes the libraries) checks 49 cases in both directions.

## Switching back to BAML

Set `UseLibreWpfXamlSourceGenerator=false` (or unset `LIBREWPF_USE_XSG`) and rebuild.
No source changes required.

## Debugging

- Generated code is compiled directly; C# compiler errors point at the generated
  `.g.cs` file. Use `#line` directives (planned) to improve mapping.
- Set `LIBREWPF_USE_XSG=0` to fall back to BAML for comparison.

## The in-box themes (decision D1, option A)

LibreWPF compiles its own theme assemblies (`PresentationFramework.Aero2`, `.Aero`, `.AeroLite`, `.Classic`, `.Luna`, `.Royale`, `.Fluent`) with the generator
instead of the BAML compiler (`LibreWpfXsgThemes`, default true; `src/Microsoft.DotNet.Wpf/src/Themes/Shared/LibreWPF.XsgThemes.targets`, imported by each
theme project; `-p:LibreWpfXsgThemes=false` builds the BAML themes). The theme XAML goes to the generator as `AdditionalFiles`, **no BAML** is produced, and the assembly registers its dictionaries under its own name from a
module initializer; `SystemResources` asks that registry first, so the same assembly serves JIT and NativeAOT applications. The generated code is compiled *inside* the theme
assembly, so it can use what only that assembly sees (internal types and switches of PresentationFramework and WindowsBase through `InternalsVisibleTo`, private dependency properties by
name). With `-p:LibreWpfXsgThemes=false` the projects build exactly as before (the same BAML: the 244736-byte Aero2 assembly with its `g.resources`).

Nothing in an application references a theme assembly (WPF loads it by name), so for a NativeAOT publish (`PublishAot` with the generator on) the SDK roots every
in-box theme assembly the app references (`_LibreWpfXsgRootThemeAssemblies` in `ProGPU.Wpf.Sdk.XamlSourceGeneratorNativeAot.targets`); without that ILC would drop
them with their registering module initializers and the app would start unstyled. `LibreWpfXsgRootThemes=false` leaves rooting to the app.

Under the switch `LibreWpfXsgAotStrict` is true: a binding that cannot be compiled or a construct that is left out fails the theme build (`Royale` sets it to false: its
the `TopLevelHeaderTemplateKey` template of `Royale.NormalColor.xaml` binds `ElementName=SubMenuBorder`, which that template's namescope does not declare, in BAML too). The document viewers' styles are kept (the theme assembly is shared by all
platforms; printing itself is Windows-only); `-p:LibreWpfXsgExcludeTargetTypes=...` still leaves types out of a theme build.

The gate for switching the default is the equivalence harness in openavalon's `samples/XsgNativeAot/ThemeEquivalence`: it loads the BAML dictionary and the XSG one in one JIT
process and compares keys, styles, templates (the trees they instantiate), triggers, bindings and resource references. Measured (macOS arm64): every in-box theme file is
equivalent except one understood difference: a `MenuItem` made as a `FrameworkElementFactory` node has no `LogicalParent`, so `MenuItem.Role` is `SubmenuItem` where BAML gives
`TopLevelItem` (the menus in the `NavigationWindow`/`Frame` chrome). Still to do before the default changes: the full OpenDevelop CI on a closure built this way, and the
regression run of the JIT theme lookup on Windows.


### Lazy resource dictionaries

A generated `ResourceDictionary` (a loose one such as a theme or `Generic.xaml`, or one with `x:Class`) creates each top-level keyed entry the first time it is asked for, in a method of its own.
The dictionary holds a `XamlSourceGeneratedResources.LazyEntry` marker until then, and `ResourceDictionary` itself resolves the marker (and caches the value, or not for `x:Shared="False"`),
so the marker travels with the dictionary, for example through `ResourceDictionary.Source`. Building a theme eagerly was one huge method whose JIT cost
dominated startup. Measured first load of the dictionary, macOS arm64 JIT: Aero2 49 ms (eager XSG 463-635 ms, BAML 220 ms), Luna 66 ms (BAML 205 ms); all 7 in-box themes stay
equivalent to BAML. `LibreWpfLazyDictionaries=false` restores the eager form. Merged dictionaries stay eager.
