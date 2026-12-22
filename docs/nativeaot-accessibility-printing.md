# NativeAOT, accessibility and printing support

LibreWPF does not currently provide a qualified end-to-end NativeAOT WPF
application configuration. Its normal SDK/application validation runs managed
WPF assemblies on .NET. A reflection-free rendering bridge, a successful native
renderer test, or an assembly copied into a package does not establish full
application support.

This answers [#256](https://github.com/wieslawsoltes/LibreWPF/issues/256).
Implementation and application qualification remain tracked in
[#261](https://github.com/wieslawsoltes/LibreWPF/issues/261).

| Area | Current boundary |
| --- | --- |
| ProGPU native renderer | ProGPU's Build/release workflows publish and execute explicit NativeAOT package consumers. Those consumers exercise their recorded renderer/interop scenarios, not the complete WPF application stack. |
| LibreWPF application | Full XAML, binding, resources, controls, platform services and third-party application NativeAOT compatibility remain unqualified. Switching to `LibreWPF.Sdk` does not make these paths AOT-compatible automatically. |
| Accessibility | macOS: the portable Cocoa host publishes the WPF automation peer tree through AppKit (`NSAccessibility`): roles, actions, values, focus, selection, expansion, tables/outlines, tabs, popups, menus, ToolTips and change notifications. An out-of-process `AXUIElement` audit covers it (see below). Windows: a `WM_GETOBJECT` route reaches the source-built UIA providers, with a UIA audit lane in CI whose results are advisory until hosted evidence exists. iOS and Android: the single-project heads publish the same peer tree to VoiceOver and TalkBack (see "Phones" below). None of them is qualified with a real screen reader (VoiceOver, Narrator, TalkBack); text/IME ranges, virtualized lists, `AXColumns`/`AXHeader`, and Linux are not covered. |
| Printing | Public printing signatures remain available, with an incomplete portable runtime surface. On iOS and Android `PrintDialog` prints through the system's print screen. On macOS and Linux it shows a dialog of its own and prints to the queues of CUPS. |

## COM migration

The source retains upstream Windows COM interop. The presence of some generated
WinRT wrappers does not mean the remaining COM boundaries have been migrated.
Microsoft documents that NativeAOT excludes built-in COM and C++/CLI;
`ComWrappers` or generated COM interop provide an alternative for suitable
interfaces. Migration still requires matching interface identity, marshalling,
reference ownership, callbacks and apartment/thread behavior, rather than a
mechanical attribute replacement. See the
[NativeAOT limitations](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#limitations-of-native-aot-deployment)
and [COM source-generation documentation](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/comwrappers-source-generation).

There is a useful distinction in this repository's own dialog adapter:
[`ProcessWpfFileDialogService`](../src/ProGPU.Wpf/Platform/ProcessWpfFileDialogService.cs)
contains `ComImport` declarations inside a C# **source string** compiled by
PowerShell's `Add-Type` in a separate helper process for multi-folder selection.
These are not compiled COM declarations in the bridge assembly itself. Open/save
and ordinary folder selection also use the external PowerShell/WinForms route.
The platform services no longer select it on Windows: `WindowsWpfFileDialogService`
calls the common item dialogs through generated COM interfaces (`GeneratedComInterface`),
which needs no helper process and no built-in COM. It has not been run on Windows, or
in a fully AOT-published application, yet.

The [roadmap](../roadmap.md#engineering-priorities) calls for typed or generated
metadata for trimming and NativeAOT. Delivery requires an inventory of the
reachable application/COM paths, bounded migrations of those paths, and full
publish-and-run application gates. No completion date is promised.

## UIAutomation and assistive technology

The source contains WPF's UIAutomation assemblies, control peers and Windows
provider code. Portable host and popup paths need their own native accessibility
integration; peer properties tested inside a managed process are only one part
of that contract. Current rendering/input or Showcase tests do not establish
Narrator, VoiceOver or Linux screen-reader compatibility.

### Phones

`LibreWPF.Sdk.Accessibility.cs` and its iOS and Android parts are compiled into an app with the generated entry point. They
read the window on top and its popups, only after a client has asked for the first time.

- A phone's screen reader moves through one flat list, so containers are no stops, and the text in a button or list item is
  its label. An element that is scrolled out of sight can still be reached and is then scrolled into view.
- iOS: `UIAccessibilityElement` objects with press, adjust, scroll and focus actions. Changed live regions are announced.
- Android: an `AccessibilityNodeProvider` with virtual views, which also serves touch exploration, text and range actions.
- A live region is announced when its value or text changes. `RaiseAutomationEvent(LiveRegionChanged)` alone reaches
  Windows UI Automation clients only.

Checked in simulators: TalkBack itself with real gestures on Android 15, and on iOS 26.5 the tree as a UI test sees it and the
actions through their Objective-C selectors. Not checked: VoiceOver itself, real devices, NativeAOT builds, text
navigation by character or word, and DataGrid.

### What is verified today

| Check | macOS | Windows |
| --- | --- | --- |
| In-process peer-to-platform contract | `tools/CocoaPeerAdapterSpike`, ProGPU `CocoaAccessibility` tests | `tools/WindowsAccessibilityAudit.Tests` (classification only) |
| Real external client over the running Showcase | `tools/CocoaAccessibilityAudit`: tree, every tab, table/outline rows, context menu, menu bar with a nested submenu, ToolTip | `tools/WindowsAccessibilityAudit`: tree and every tab (menus, popups and ToolTips are not yet audited) |
| CI | Run `eng/progpu-wpf-macos-accessibility.sh` locally with Accessibility permission | `eng/progpu-wpf-windows-accessibility.ps1` in the Windows native MIL Showcase job |

The Windows Showcase job treats the audit as advisory until
`PROGPU_WPF_A11Y_ENFORCE` is set to `1`. The separate
`eng/progpu-wpf-published-accessibility.ps1` script can audit a specified published OpenAvalon
package version on Windows. Workflow integration and hosted Windows UIA verification are pending.
The audits check the mechanical platform contract. They do not hear speech, rotor order
or verbosity, which still need a manual assistive-technology pass.

Qualification must cover a real external client observing the provider tree,
stable element identity, focus and structure/property events, actions and text
patterns, popup/modal ownership, and provider retirement. Windows UIA and the
macOS/Linux accessibility bridges require separate implementation and evidence.
Applications that require accessibility should treat this as unfinished product
work, not infer support from the `UIAutomation*.dll` package entries.

## System.Printing

The portable transport includes reference contracts and API-cycle runtime stubs
to preserve WPF public signatures. It does not replace the complete upstream
C++/CLI printing implementation with a portable print engine. The current
[`PrintDialog`](../src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Controls/PrintDialog.cs)
has a way to print for each kind of platform, described below. Windows-specific paths remain dependent on their Windows
printing services and require their own qualification.

On iOS and Android the platform offers no print queues, only a print screen of its own. The SDK's phone host
registers an `IPortablePrintService` (`PortableWpfServiceRegistry.PrintService`) for it, and then:

- `PrintDialog.ShowDialog()` shows nothing. It returns `true` if the device can print, so the application goes on and
  prints.
- `PrintVisual`, `PrintDocument` and an `XpsDocumentWriter` render the pages (at 200 dpi) into a PDF and hand it to the
  system, which shows a preview and lets the user choose printer, pages and copies, or save the PDF. The call does not
  wait, and does not tell whether the user printed.
- There is one print queue. Its paper is A4, or Letter where that is usual, until the application chooses another size in
  the `PrintTicket`. The page range and the number of copies of the application are not passed on.

On macOS and Linux there is no print service of that kind, and `PrintDialog` uses the print queues of CUPS (IPP, at
`CUPS_SERVER` or `localhost:631`):

- `PrintDialog.ShowDialog()` shows a dialog drawn by WPF
  ([`PortablePrintDialog`](../src/Microsoft.DotNet.Wpf/src/PresentationFramework/MS/Internal/Printing/PortablePrintDialog.cs)):
  printer, paper, orientation, colour, two-sided, copies and pages. It offers what the chosen queue can do. `PrintQueue`,
  `PrintTicket`, `PageRange` and `PageRangeSelection` have the choices afterwards, as on Windows. It is not the print
  panel of the system, its texts are English, and without a printer it says so and returns `false`.
- `PrintVisual`, `PrintDocument` and an `XpsDocumentWriter` render the pages (at 200 dpi) into a PDF and send it to the
  queue. They also work without the dialog, on the default queue; without one they throw `PrintDialogException`.
- As on Windows the application applies the page range itself.
- A landscape page is sent as a wide page with `orientation-requested` 4, and the filters of CUPS turn it.

Checked on macOS with a test print server that keeps the PDFs, and on Ubuntu 24.04 (X11) with CUPS and its PDF printer.
Not checked: a job on a real printer.

The [existing printing plan](../reports/progpu-wpf-progpu-branch-plan.md) keeps
the WPF API and moves printer discovery, settings/dialog UI, document delivery,
submission, cancellation and errors behind typed per-OS services. Keep unavailable
print commands explicit until those services exist; a stub or successful compile
must not be reported as a completed print job.

## Required delivery gates

- Publish and launch an ordinary SDK-switched WPF application with NativeAOT,
  preserving XAML, resources, bindings, templates, input and window lifetime;
  review every trimming/AOT warning and exercise reachable platform services.
- Migrate remaining required COM/platform boundaries with exact ABI, ownership,
  callback and thread controls, including the external dialog-helper dependency.
- Qualify accessibility using actual external assistive-technology clients on
  each supported OS, including text editing, popups, modality and teardown.
- Implement real printing services and verify discovery, settings, page output,
  cancellation and failure handling on each admitted platform.

These are open deliverables in #261. This documentation change does not admit
new NativeAOT, accessibility or printing capabilities.
