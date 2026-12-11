# LibreWPF.Sdk

`LibreWPF.Sdk` is the custom MSBuild SDK surface for running WPF applications on the ProGPU/Silk.NET platform. It is intended to let existing WPF applications move from the WindowsDesktop SDK to the portable LibreWPF platform by changing the project SDK while preserving normal WPF XAML, BAML, resource, theme, and code-behind behavior.

This initial package skeleton layers on the existing WindowsDesktop SDK so WPF markup compilation remains owned by the real `PresentationBuildTasks` implementation. It then selects the portable ProGPU/Silk.NET platform and redirects WPF framework references through either package references or local artifact roots while the port is still source-built.

Package mode is the intended delivery path. It references the ported managed WPF bundle through `ProGpuWpfManagedPackageId`/`ProGpuWpfManagedPackageVersion`, references the ProGPU runtime packages, injects portable activation on non-Windows hosts and for explicit native MIL selection on Windows, and copies resolved managed and native runtime assets to the application output. Local-artifact mode remains available for source-tree validation by setting `ProGpuWpfManagedReferenceRoot` and `ProGpuReferenceRoot`.

An explicit Windows `RuntimeIdentifier` uses Windows system libraries even when
the application is built on macOS or Linux. The SDK does not compile or copy the
build host's Win32 compatibility shims into that output. Clean output directories
created by an older SDK before rebuilding a Windows target. Ordinary portable
macOS/Linux apps still receive their native compatibility library, including apps
whose managed target framework is `net10.0-windows`.

The portable `user32.dll` shim exports `GetDoubleClickTime` for third-party
P/Invoke callers. On macOS it reads the current AppKit `NSEvent.doubleClickInterval`
even before a window host exists, converts seconds to integer milliseconds with
nearest-even rounding, and applies the Win32 maximum of 5,000 milliseconds. Linux
and unavailable/invalid native queries use the existing portable 500 ms default.
Windows targets continue using the operating system's `user32.dll`. This export
resolves the initialization failure reported in #298; complete DevExpress
rendering and interaction remain separate application qualification.

Contracts: [GetDoubleClickTime](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getdoubleclicktime)
and [NSEvent.doubleClickInterval](https://developer.apple.com/documentation/appkit/nsevent/doubleclickinterval).

For locally rebuilt development feeds, the SDK clears known WPF and ProGPU runtime assemblies from the app output before recopying package assets. This prevents an incremental app rebuild from launching stale bridge/compositor DLLs after a local package refresh while preserving normal incremental copy behavior for stable package versions. Set `ProGpuWpfClearMutablePackageOutputs=false` to disable this development safeguard.

The SDK owns the package dependency closure. `LibreWPF.Transport` supplies the real managed WPF assembly identities and runtime payload, while `LibreWPF.ProGPU` is the adapter/runtime bridge package and does not publish dependencies on the ProGPU shim `PresentationCore` package.

Projects with `UseWindowsForms=true`, including mixed WPF/WinForms projects and projects with `UseWPF=false`, use the published source-built `LibreWinForms.System.Windows.Forms`, `LibreWinForms.ProGPU`, and `LibreWinForms.WindowsFormsIntegration` packages by default. Their versions follow the LibreWPF SDK version unless explicitly overridden for coordinated package testing. No additional selection property is required. The legacy `ProGpuWpfUseCanonicalLibreWinForms=false` option requires a matching compatibility runtime and bridge from a private feed; that compatibility runtime is not published on NuGet.org.

Automatic startup belongs to the application's entry assembly. Loading an SDK
executable as another application's dependency does not register desktop services.
Forms-only applications register LibreWinForms without WPF activation, clipboard,
or interop calls. Mixed applications keep both startup paths. Web SDK projects
and projects with both desktop flags disabled receive no automatic bootstrap.
An SDK project with unspecified desktop flags retains the WPF default.
Set `ProGpuWpfEnablePortableBootstrap=false` to own startup explicitly. Explicit
`NativeMilWgpu` selection requires a WPF executable with the bootstrap enabled.

C# programs run the bootstrap from a module initializer. Visual Basic has none:
PresentationFramework's own module initializer calls the Visual Basic form, so a
Visual Basic WPF program needs no start-up code either. A Visual Basic program with
Windows Forms only registers the platform itself, first in `Main`:
`LibreWinForms.ProGPU.ProGpuPlatform.Register()`. NativeAOT is not supported for
Visual Basic.

The bootstrap checks exact entry-assembly identity once, before any desktop
dependency is used. A NativeAOT executable has no entry assembly
(`Assembly.GetEntryAssembly()` returns null); the bootstrap then treats the
executable as the application and starts. On Windows, before the platform starts,
it also registers the portable glyph-outline provider, so the Windows renderer can
draw fonts that have no DirectWrite face (fonts outside the system collection) as
outline geometry. Separate non-inlined methods keep WPF framework type
resolution behind platform selection; the existing startup-option parser still
validates requested modal policy before startup. This identity check does not
scan types or invoke application members.

In that portable package mode, Forms-only project and NuGet dependencies may keep
their original SDK and `UseWPF=false` / `UseWindowsForms=true` settings. The app
replaces their transitive `Microsoft.WindowsDesktop.App.WindowsForms` requirement
with its selected portable Forms package closure. Disabling portable Forms,
opting out of portable framework references, or selecting local-artifact mode
does not remove that Windows Forms requirement. Restore the app after upgrading
the SDK; rebuilding with an old assets file and `--no-restore` is not sufficient.

Canonical Forms package consumers select `System.Drawing.Common.dll` from the
resolved `ProGPU.System.Drawing.Common` package, even when a dependency also
requests Microsoft's package. The Forms runtime supplies
`System.Private.Windows.Core.dll`; the WPF transport copy must not overwrite it
during publish. Build, publish, and the dependency manifest use the same selected
assemblies. This selection does not make a precompiled component using a
different drawing ABI compatible with the portable implementation.

Existing WPF application projects should keep their normal WPF project shape and switch only the project SDK, whether the original project used `Microsoft.NET.Sdk.WindowsDesktop` or the newer `Microsoft.NET.Sdk` plus `UseWPF=true`. The SDK treats `UseWPF=true` as the app's markup intent, keeps the normal `net*-windows` target-framework shape, and internally redirects framework references to the portable WPF transport and ProGPU/Silk.NET package graph.

`UseWPF` and `UseWindowsForms` retain the project's values during item evaluation
and target execution, so application and package conditions can depend on them.
In portable mode, both `net10.0` and `net10.0-windows` use the real WPF markup
compiler without importing implicit WindowsDesktop framework references or a
second set of XAML items. `ProGpuWpfUseWpfMarkup=false` remains the explicit
markup opt-out. Setting `ProGpuWpfUsePortableFrameworkReferences=false` retains
the native WindowsDesktop SDK imports and Windows-targeting validation; it is
not a portable runtime configuration. Public desktop flags do not qualify
trimming or NativeAOT, and their existing SDK restrictions remain in force.

The same policy applies when LibreWPF is a secondary SDK, including
`<Project Sdk="Microsoft.NET.Sdk.Web">` with a child
`<Sdk Name="LibreWPF.Sdk" Version="0.1.0-preview.73" />`.
`UseWindowsForms=true` selects portable Forms while the Web SDK retains its
ASP.NET Core framework reference. The portable desktop policy runs before the
first .NET SDK targets import, after project properties have been read; existing
`BeforeMicrosoftNETSdkTargets` hooks and the explicit native opt-out are retained.
Upgrade and restore the SDK to apply this fix; suppressing `LWFDRAW001` would
leave incompatible Drawing assemblies selected.

Windows, macOS, and Linux are supported runtime targets. A Windows RID restores the same platform-independent `LibreWPF.Transport` payload as the other hosts; no `runtime.win-*` LibreWPF companion package is required or published.

The SDK also supplies the WPF markup compiler defaults and portable runtime-framework default needed by the current build lane, so applications do not need ProGPU-specific item includes, PresentationBuildTasks compatibility properties, or runtime-version pins.

Cryptography support defaults to `System.Security.Cryptography.Xml` 10.0.13 for
.NET 10 and 11.0.0-rc.2.26504.105 for the .NET 11 lane, including the corresponding
transitive PKCS fix. These replace versions affected by the October 2026
[XML](https://github.com/dotnet/runtime/security/advisories/GHSA-7hqp-7c5m-4vq6)
and [PKCS](https://github.com/dotnet/runtime/security/advisories/GHSA-846f-f764-76mx)
advisories. Ordinary and central package references use the same defaults;
an explicit `ProGpuWpfSystemSecurityCryptographyXmlVersion` override remains honored.

```xml
<Project Sdk="LibreWPF.Sdk/0.1.0-preview.73">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
  </PropertyGroup>
</Project>
```

## Shipping Fluent as the only theme

A desktop app carries every in-box theme, and Aero2 is the system theme under `ThemeMode`. To ship Fluent alone, set:

```xml
<LibreWpfFluentOnly>true</LibreWpfFluentOnly>
```

The other six theme assemblies then leave the build output, the publish folder and a NativeAOT image, and WPF uses Fluent as
the system theme, with or without `ThemeMode`. Do not set it when:

- the app has windows on several UI threads: some Fluent brushes have dynamic colors and cannot be shared between threads;
- the app or a library uses types of another theme assembly, such as `Microsoft.Windows.Themes` in `PresentationFramework.Aero2`:
  it still compiles, but fails at run time.

Set it in the project. A later switch through `-p:` alone does not rewrite an existing dependency file, so clean first.
iOS and Android ship Fluent only by default; `LibreWpfMobileFluentOnly=false` turns that off.

## Single project: desktop, iOS, Android and browser heads

One LibreWPF.Sdk project can list several platforms, and each inner build gets the SDK that platform needs
(`targets/LibreWPF.Sdk.SingleProject.props`):

| Target framework | Platform (`LibreWpfPlatform`) | SDK used |
|---|---|---|
| `net10.0`, `net10.0-windows`, `net10.0-desktop` | `desktop` | this SDK's desktop host (WindowsDesktop + portable LibreWPF), as before |
| `net10.0-ios` | `ios` | `Microsoft.NET.Sdk` with the iOS workload |
| `net10.0-android` | `android` | `Microsoft.NET.Sdk` with the Android workload |
| `net11.0-browser` | `browser` | `Microsoft.NET.Sdk.WebAssembly` |

`net10.0-desktop` is a name only, like Uno's: the build is net10.0 and restores net10.0 assets. The heads reference their WPF
libraries (plain `net10.0`, like the LibreWPF packages) as projects and host them on a native surface; a phone head does not use
WPF build tasks itself.

Conditions in the project can use `LibreWpfPlatform` or `IsLibreWpfDesktop`, `IsLibreWpfIOS`, `IsLibreWpfAndroid`,
`IsLibreWpfBrowser` and `IsLibreWpfMobile`. In a project whose target frameworks name a head platform (`-desktop`, `-ios`,
`-android` or `-browser`), `Platforms/Desktop`, `Platforms/iOS`, `Platforms/Android` and `Platforms/Browser` hold sources for
that platform only (`EnableLibreWpfPlatformsFolder` sets this either way). iOS and Android heads also drop what the desktop
packages carry for a desktop: the macOS Win32 shims (`kernel32.dll`, ...; `LibreWpfMobileExcludedReference` lists them) and, on
Android, the `runtimes/linux-*` native libraries the RID graph (`android-arm64` falls back to `linux-arm64`) would pack.

```xml
<Project Sdk="LibreWPF.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>net10.0-desktop;net10.0-ios;net10.0-android</TargetFrameworks>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Ui/MyApp.Ui.csproj" />
  </ItemGroup>
</Project>
```

### The phone window host

Phone and browser heads also compile `LibreWPF.Hosting.LibreWpfSurfaceHost` (`targets/LibreWPF.Sdk.SurfaceHost.cs`; source,
because it needs PresentationFramework types and ProGPU.Wpf sits below PresentationFramework). The head gives it a
`WgpuContext` and swap-chain format, then feeds it the drawable size and scale, safe-area insets, pointer events and a frame
tick (`PumpDispatcher`, then `Render` when `NeedsRender`). Created without content, it registers itself as the portable window
host, so `new Window { Content = ... }.Show()` fills the screen; `PrefersDarkSystemBarIcons` tells the head which status-bar
icon colour suits the window's background. `EnableLibreWpfSurfaceHost=false` leaves it out; `true` adds it to any project
(an offscreen desktop check). Create the host before calling `Application.Run`: it sets the
`LibreWPF.Application.PlatformOwnsRunLoop` AppContext switch, so `Run` raises `Startup`, handles `StartupUri`, shows the main
window and returns (the platform owns the run loop; the frame tick keeps the application running, and `Shutdown` ends it).

Windows stack: the newest shown window is the one on screen and takes input, and closing it uncovers the one below.
`RequestClose()` closes the top window through WPF's own path (`Closing` can cancel, then `Closed`) and is what the generated
Android head calls for the back gesture; `CloseAll()` closes every window and shuts the application down (the head calls it when
the activity finishes or the iOS scene disconnects). A window shown over another one floats when it has an `Owner`, a `Width` or
`Height`, or a `SizeToContent`: it is drawn as a card of the requested size, centred within the safe area, over the dimmed
window below, instead of filling the screen. `ShowDialog` and `MessageBox.Show` block on iOS (the host runs the main run loop nested) and on Android (a nested
`Looper.loop()`, which `targets/android/java/org/librewpf/ModalLoop.java` ends), so rendering and touch go on, and return the
result. In a browser `ShowDialog` throws `PlatformNotSupportedException`: call `Show()` and handle `Closed`.

### Generated platform entry points

An iOS or Android head that is an app (`OutputType` `Exe`) needs no platform code: the SDK compiles its own entry point
(`targets/LibreWPF.Sdk.Entry.iOS.cs`: the UIKit scene and a `CAMetalLayer` view; `targets/LibreWPF.Sdk.Entry.Android.cs`: an
`Activity` with a `SurfaceView`), each hosting `LibreWpfSurfaceHost` on Dawn with the frame clock, touch, safe area and
status-bar colour wired up. The project supplies its `Application`, as on the desktop: `LibreWpfApplication` names the class
(default `$(RootNamespace).App`; an `App.xaml` is initialized first), and its `OnStartup` or `StartupUri` shows the main window.
A build-time file (`obj/.../LibreWpfEntry.g.cs`) carries what depends on the project: the application class, the fonts the
Android head registers from its assets, and the Android `[Activity]` (label `ApplicationTitle`, icon from `LibreWpfAppIcon`,
Java name `$(ApplicationId).LibreWpfActivity`, theme `LibreWpfAndroidTheme`). `LibreWpfAndroidMultiInstance=true`
declares that activity multi-instance (`android.window.PROPERTY_SUPPORTS_MULTI_INSTANCE_SYSTEM_UI`), for launchers that offer
"New window"; the new instance raises `PlatformWindows.NewWindowRequested`, as the iPad's "New Window" does. An iOS head still brings its `Info.plist`
(with a `UIApplicationSceneManifest`). `LibreWpfGenerateEntryPoint=false` keeps the project's own entry code.

`MediaElement`, `MediaPlayer` and `SoundPlayerAction` play local files on both phones: with AVFoundation on iOS (in ProGPU.Wpf) and
with Android's `MediaPlayer` on Android (`targets/LibreWPF.Sdk.Media.Android.cs`, compiled with the generated entry point, so an app
with its own entry code has no sound or video there). An app that should be silent in the background pauses its media itself, in
`AppLifecycle.EnteredBackground`.

Every finger is a WPF `TouchDevice`: `TouchDown`/`TouchMove`/`TouchUp` and the manipulation events reach elements as on a
Windows touch screen (two fingers pinch an element with `IsManipulationEnabled`), and `CompositionTarget.Rendering` ticks, so
animations run and manipulations get their frames. A `ScrollViewer` whose `PanningMode` is not `None` (or the
`ScrollViewer.PanningMode` attached to the control that templates it) pans through its own manipulation handling: along the
axes the mode allows, by `PanningRatio`, with inertia slowed by `PanningDeceleration` and boundary feedback. A `ScrollViewer`
with nothing to scroll (the Fluent theme sets `PanningMode` on the one inside a `TextBox`) passes the touch to the next one out.

The first finger is also the left mouse button. It presses at once in a `ScrollViewer`, so a `Button` or a caret responds under
the finger; once the `ScrollViewer` scrolls with it (or the finger lifts past the slop along an axis it pans), the press is
released without a click. A drag that begins on a `Thumb` (a `Slider`, a `ScrollBar`) stays the `Thumb`'s. A touch taken by
another element's manipulation, or one that stops a coasting `ScrollViewer`, presses nothing, as in WPF; when that manipulation
is cancelled, the press is replayed from where the touch began.

Popups (a `Popup`, a `ComboBox` drop-down, a `ContextMenu`) are drawn on the surface of the window that owns
them, above its content, where WPF places them; the screen and work area WPF places them in are the surface less its safe
area and the on-screen keyboard. A touch on a popup goes to the popup, and a touch elsewhere is the click outside that
closes a light-dismiss popup or a drop-down. A long press on an element with a `ContextMenu` (not in a text box, which shows
the platform's edit menu) opens that menu at the finger, as a right click does.

### Fonts, app icon, native engine and metadata

- **Fonts.** Package fonts (`Content` linked under `LibreWPF/Fonts/`) and the project's `LibreWpfFont` items go where each
  platform reads them: desktop `Content` under `LibreWPF/Fonts`, iOS `BundleResource` with that logical name, Android
  `AndroidAsset` under `Assets/`.
- **App icon.** `<LibreWpfAppIcon Include="Assets/icon.svg" ForegroundFile="Assets/icon_foreground.svg" />` renders the
  iOS and Android icons with Uno.Resizetizer (`LibreWpfResizetizerVersion`, default 1.12.1, build-time only). Its window
  title generator and window-icon extensions need Uno types, so the SDK turns both off. The iOS `AppIcon` is set for you;
  on Android, put `Icon = "@mipmap/<name>"` on the `Activity`.
- **Native engine.** `LibreWpfMobileNativeRoot` names the folder holding `dawn-ios/webgpu_dawn.xcframework`,
  `progpu-native/mobile/ios/progpu_native_dawn.xcframework` and the Android `libwebgpu_dawn.so` / `libprogpu_native_dawn.so`
  (`LibreWpfAndroidAbi`, default `arm64-v8a`); the SDK adds the references and the engine's exported symbols, and reports a
  missing file.
- **Metadata.** On the desktop, `ApplicationTitle` and `ApplicationDisplayVersion` default `AssemblyTitle`, `Product` and
  `Version`, so one set of properties names every head.

`openavalon/samples/XsgApp` is a complete example.

## Renderer selection

`ProGpuWpfRendererMode` selects the SDK-created window renderer at build time:
`ManagedPortable` is the unchanged default; `NativeMilWgpu` selects canonical MIL
compilation and ProGPU C++ rendering through the typed host factory. Application
XAML/code-behind does not need a custom host or bootstrap:

```xml
<ProGpuWpfRendererMode>NativeMilWgpu</ProGpuWpfRendererMode>
<ProGpuWpfNativeMilHitTesting>true</ProGpuWpfNativeMilHitTesting>
```

For the current native input development lane, use
`dotnet build -p:ProGpuWpfRendererMode=NativeMilWgpu -p:ProGpuWpfNativeMilHitTesting=true`.
Rebuild with `ManagedPortable` to return to the established portable renderer.
This is independent of `ProGpuWpfRenderingBackend=ProGPU`; it does not select a
different compute/SIMD fallback policy. The executable runtime configuration
records `LibreWPF.RequestedRendererMode` for diagnostics, not as proof of the
active renderer. Editing that record at runtime does not change the compiled
bootstrap. Unknown values fail the build; native
executables cannot disable portable references/bootstrap and silently use another
renderer. Failure to register typed source-built activation is a startup error.

Native SDK activation is wired for macOS/Linux/Windows x64 and ARM64 desktop
processes, **not runtime-qualified**.
It requires the matching `ProGPU.Backend.Native` package and its RID-native assets,
and inherits the current native host's full-surface/uniform-DPI restrictions.
Native selection rejects other process architectures before WPF initialization;
in particular, Windows x86 transport assets do not supply a native MIL backend.
On Windows too, the bootstrap selects frozen portable media and lazy typed
providers before source startup, then registers the explicit native host factory.
Source window/input/media ownership and popup desktop/DPI routing use the shared
portable contracts. Missing host registration or native resources fail rather
than silently selecting Windows MIL or managed replay. This connects application
startup but does not establish complete API coverage or application fidelity.
The direct native host harness remains a separate Windows integration path, not
proof that package-mode application activation works there. The default Windows
SDK bootstrap behavior remains unchanged. Windows runtime, popup/input/mixed-DPI
and package application qualification remain required for core delivery.

The final SDK qualification matrix uses the same applications in both modes:

```bash
./eng/progpu-wpf-sdk-ci.sh
PROGPU_WPF_SDK_CI_RENDERER_MODE=NativeMilWgpu ./eng/progpu-wpf-sdk-ci.sh
```

The native lane also requires the direct native host/recovery gate. It retains
Toolkit/AvalonDock, license-controlled paid Xceed and the existing SDK coverage;
unsupported required paths are failures, not permission to skip them. These
commands are qualification work, not an assertion that either lane has passed.

The current repo Showcase validation is intentionally apphost-based, because that is how users run a built SDK-switched WPF application. From the repository root:

```bash
./eng/run-progpu-wpf-hello.sh
./eng/run-progpu-wpf-showcase.sh
```

For a fast validation pass that exercises the external no-source-change SDK smoke, the SDK-switch smoke apphost live geometry probe, Hello and Showcase `Application.Run` apphost self-tests, and both Hello/Showcase live ProGPU/Silk.NET apphost geometry probes:

```bash
./eng/progpu-wpf-showcase-quickcheck.sh
```

The quickcheck expects the local `0.1.0-preview.73` LibreWPF package feed and its ProGPU `0.1.0-preview.73` runtime dependencies to be current. Use the full SDK CI gate when package contents need to be rebuilt from source:

```bash
./eng/progpu-wpf-sdk-ci.sh
```

## Native input qualification

For the native-MIL development lane, select `ProGpuWpfRendererMode=NativeMilWgpu`
and `ProGpuWpfNativeMilHitTesting=true`. The latter requests a complete native
GPU input index; unsupported application coverage fails explicitly. Native host
input without admission does not borrow the managed renderer's index.

The normal SDK default remains managed portable. Native input admission is still
opt-in while core coverage is completed; the native SDK qualification gate enables
it mandatorily. Use freshly built, matching LibreWPF/ProGPU packages: older native
payloads do not export the completion and metadata APIs used by this lane.
