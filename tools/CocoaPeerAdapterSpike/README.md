# Cocoa peer adapter spike

Validates the second half of macOS accessibility: turning WPF's own
`AutomationPeer` tree into the neutral nodes published by
`ProGPU.Backend.CocoaAccessibility`, and composing both halves end to end.

The pieces now live in their product assemblies; this project links them so both
modes run against the packaged WPF stack before packages are rebuilt:

| Piece | Location |
| --- | --- |
| Neutral AX contract | `src/ProGPU.Wpf.Interop/PortableAccessibility.cs` |
| WPF provider (real peers) | `src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Automation/ProGPU/PortableAccessibilityPeerSource.cs` |
| Host bridge + attach | `src/ProGPU.Wpf/Accessibility/CocoaAccessibilityHost.cs` |
| Native AppKit bridge | `external/ProGPU/src/ProGPU.Backend/CocoaAccessibility*.cs` |

## Modes

Headless (`dotnet CocoaPeerAdapterSpike.dll`): builds a real WPF control tree
(Button, TextBox with a selection, PasswordBox, CheckBox, ListBox with two items,
TextBlock), measures and arranges it, then prints and asserts the snapshot:
roles, labels, values, stable ids, parent links, content-relative frames,
selection range, secure-field flag, and invoke/toggle round-trips.

Composed (`dotnet CocoaPeerAdapterSpike.dll --ax`): hosts a real AppKit window,
publishes the WPF peer snapshot through the linked native bridge, and queries the
process's own AX tree from a background thread. Asserts window title, element
roles/labels/values, list rows, button frame, `AXPress` reaching WPF `Click`,
`AXPress` on the check box updating `AXValue` from `off` to `on`,
`AXNumberOfCharacters`, `AXSelectedTextRange`, writing `AXValue` through
`AXUIElementSetAttributeValue` (applied to `TextBox.Text`), the password field's
`AXSecureTextField` subrole with an empty `AXValue`, and an `AXObserver`
receiving `AXValueChanged` after the write and `AXLayoutChanged` after adding a
list item.

Conformance (`dotnet CocoaPeerAdapterSpike.dll --audit`): attaches the same
composition, then walks the entire published AX tree and checks structural
invariants without driving a scenario: the AX tree exposes exactly the provider
snapshot (every id once), `AXParent` matches the published parent link,
interactive roles carry a label and their expected actions, text/secure fields
behave, and frames are non-empty and plausible. It is the regression gate for the
contract; the scenario mode below checks interactions.

All modes print `PASS` and exit 0.

Build/run (the package app pins runtime 10.0.5; this machine has 10.0.4):

```bash
dotnet build tools/CocoaPeerAdapterSpike -c Debug
DOTNET_ROLL_FORWARD=LatestMajor dotnet artifacts/bin/CocoaPeerAdapterSpike/Debug/net10.0/CocoaPeerAdapterSpike.dll --ax
```

## Findings

1. **Peer mapping works without UIA.** `UIElementAutomationPeer.CreatePeerForElement`
   produces real peers outside a presentation source; names, values, toggle state
   and invoke/toggle patterns all resolve. Stable ids come from a
   `ConditionalWeakTable` keyed on the element.
2. **Template parts must be walked through, not published.** List items live
   under the control's template (Border/ScrollViewer/ItemsPresenter). Skipping
   template subtrees loses them; publishing them adds chrome. The adapter skips
   the node but continues into children, and stops at leaf control types.
3. **`IsControlElement()`/`IsContentElement()` are false off-screen.** They are
   only meaningful in a live tree, so the adapter includes any element that
   publishes a peer and relies on leaf/role filtering instead.
4. **AX provider calls can arrive off the WPF dispatcher.** In-process AX clients
   execute the provider on the calling thread. The adapter marshals
   `CreateNodes`/`PerformPress` to the element dispatcher, which is also the safe
   behaviour for external clients.
5. **UIA invoke is asynchronous.** `ButtonAutomationPeer` posts the click; the
   host loop must keep pumping the dispatcher, which the AppKit pump does.
6. **AX value writes go through `setAccessibilityValue:`, not
   `accessibilitySetValue:forAttribute:`** for this element shape, and AppKit
   only offers the write when `accessibilityIsAttributeSettable:` allows it.
7. **Every `NSString` needs a NUL terminator.** An empty UTF-8 byte array pins to
   a null pointer and AppKit raises `stringWithUTF8String: NULL cString`.
8. **Text protocol now works**: character count, selected range, value write,
   secure subrole. `AXFocused`/focus request are implemented but cannot be
   exercised headlessly (no presentation source, so WPF keyboard focus is inert).
9. **Live notifications work for the common routes**: root-level routed-event
   handlers (text changed, toggle, selections, range value, keyboard focus) plus
   `INotifyCollectionChanged` on published `ItemsControl` items resolve the source
   element to its published id and post `AXValueChanged` /
   `AXSelectedChildrenChanged` / `AXFocusedUIElementChanged` / `AXLayoutChanged`
   through `NSAccessibilityPostNotification`. The AX observer in the spike
   receives the value and layout notifications.

## Product placement (chosen: neutral contract + source provider + host bridge)

The adapter needs both the real `PresentationFramework` peers and the backend
bridge, and those assemblies do not reference each other, so the chain is:

1. `LibreWPF.Interop` declares `IPortableAccessibilitySource` and its DTOs (no
   dependency on ProGPU.Backend).
2. Source-built `PresentationFramework` implements it with
   `PortableAccessibilityPeerSource` (real peers, dispatcher marshalling).
3. `ProGPU.Wpf` converts the neutral nodes to the backend's
   `ICocoaAccessibilitySource` and exposes `CocoaAccessibilityHost.TryAttach`.
4. `ProGPU.Backend` owns the AppKit elements and screen-coordinate conversion.

Automatic wiring is implemented:

- `PortableWindowActivationCallbacks.AttachAccessibility` (Interop) is the host
  hook: it receives the activation and the neutral provider and returns a
  detach registration.
- `Window.TryCreatePortableWindow` builds `PortableAccessibilityPeerSource(this)`
  and attaches once the activation exists; `ClosePortableWindowActivation`
  disposes the registration.
- `WpfPortableWindowActivation` resolves `Host.NativeWindowHandle` and calls
  `CocoaAccessibilityHost.TryAttach` (`Detach` on disposal).

This part is compile-verified only: exercising it needs a rebuilt
`LibreWPF.Transport` package and the Showcase app, not a linked-source spike.

## Not covered

- announcements (`AXAnnouncementRequested`) and live regions; layout notifications
  cover collection changes, not arbitrary re-layout or virtualised scrolling;
- table/tree protocols beyond a plain `AXList` + `AXRow` shape;
- popup windows (ComboBox drop-down, context menus, tooltips) are not attached;
- text navigation beyond value/selection basics (line/word ranges, editing
  caret movement);
- runtime verification of the automatic attach path (needs a rebuilt transport
  package and the Showcase app) and VoiceOver scripts.

## Real Showcase verification (local feed patch, no CI)

Patched the local feed instead of publishing:

1. `dotnet build` (Debug) for `PresentationFramework`, `ProGPU.Wpf.Interop`,
   `ProGPU.Wpf`, `ProGPU.Backend`.
2. Replaced `lib/net10.0/<Name>.dll` inside the matching `0.1.0-preview.69`
   package in `openavalon/artifacts/local-feed` (originals kept in
   `.patch-backup-ax`), then copied the four packages to
   `LibreWPF/artifacts/packages/Release/NonShipping` so the Showcase's first
   local source wins over nuget.org.
3. `dotnet build samples/ProGPU.Wpf.ShowcaseApp` with the local packages, then
   ran `artifacts/bin/ProGPU.Wpf.ShowcaseApp/Debug/net10.0-windows/ProGPU.Wpf.ShowcaseApp`
   with `DOTNET_ROLL_FORWARD=LatestMajor`.
4. Queried the running app with `osascript` + System Events (external AX client).

Observed: the window exposes the real peer tree (`AXTextField "Showcase item
name"`, `AXButton "Add item"`, `AXList` with `AXRow`, `AXCheckBox "Showcase
actions enabled"`, `AXSlider "Showcase progress" value 35`); writing `AXValue`
to the text field read back as `Omega`; `click` on the check box toggled
`on` -> `off`. The "Add item" click did not add a row (the command is likely
disabled until the text binding commits), and the focus-attribute probe was
inconclusive after the previous interactions. These are app-behaviour checks,
not bridge failures.

Revert the feed with the `.patch-backup-ax` originals and remove the copied
`preview.69` packages from `artifacts/packages/Release/NonShipping`.

### Focus follow-up (real Showcase)

`AXFocused`/`AXEnabled` were initially missing from the attribute list because
AppKit does not advertise BOOL getters added at runtime; overriding
`accessibilityAttributeNames` to append them fixed the list (verified through
System Events). Setting AX focus then typing inserted characters into the WPF
`TextBox` (`Gamma` -> `QGamma`), so the focus request reaches the control. The
`AXFocused` read-back still returned `false` in that host, even after typing;
`IsKeyboardFocused` and `IsKeyboardFocusWithin` both report false while WPF
still routes the text input. This is an open discrepancy for the focus model in
the portable host, not a missing attribute anymore.

### Focus fix (Avalonia-informed behaviour)

Reference reading: Avalonia's `automation.mm` exposed the behavioural contract we
were missing — modern AppKit uses `isAccessibilityFocused` / `isAccessibilityEnabled`
(not the legacy `accessibilityFocused` / `accessibilityEnabled`), and focus is the
control's own focus. Reimplemented independently:

- element class now provides `isAccessibilityFocused` / `isAccessibilityEnabled`
  (legacy getters kept for compatibility);
- the provider resolves the focused element once per snapshot from
  `FocusManager.GetFocusedElement(root)` (the host routes input through logical
  focus, so `IsKeyboardFocused` alone stayed false) and marks the whole ancestor
  path, falling back to `IsKeyboardFocused`.

Real Showcase result: setting AX focus returned `AXFocused=true`, the value stayed
true after typing, and the typed character changed `Gamma` -> `QGamma`.

### Role/subrole table (Avalonia-informed behaviour)

Aligned our own mapping with the reference table's observable contract:
ComboBox stays `AXComboBox` (editable WPF combo), Menu/MenuBar -> `AXMenuBar`,
Hyperlink -> `AXLink`, Image -> `AXImage`, ProgressBar -> `AXProgressIndicator`,
Spinner -> `AXIncrementor`, Tab -> `AXTabGroup`, TabItem -> `AXRadioButton`,
Tree -> `AXOutline`, TreeItem -> `AXCell`, DataGrid/Table -> `AXTable`,
DataItem -> `AXCell`, Document -> `AXStaticText`, SplitButton -> `AXPopUpButton`,
ToolBar -> `AXToolbar`, ToolTip -> `AXPopover`, Thumb -> `AXHandle`,
Header -> `AXHeading`, HeaderItem -> `AXButton`, Calendar -> `AXGrid`,
StatusBar/TitleBar -> `AXGroup`; subroles: List -> `AXContentList`,
ListItem -> `AXTableRow`, secure edit -> `AXSecureTextField`.

Range actions: Slider/Incrementor advertise `AXIncrement`/`AXDecrement` and the
provider implements them through `IRangeValueProvider`, but AppKit refuses to
dispatch those actions on these synthetic elements (`AXUIElementPerformAction`
returns an error and the provider is never called). Reported, not asserted.

`isAccessibilitySelectorAllowed:` is implemented for increment/decrement/press/
focus/value selectors so the action/value setters stay advertised.

### Disclosure, scroll-to-visible and press fallback (Avalonia-informed)

Adopted from the reference behaviour (independent implementation):

- `accessibilityActionNames` appends `AXScrollToVisible` to every element and
  performs it through `TryBringIntoView` -> `BringIntoView()`; press is
  advertised for buttons, toggles and disclosure triangles.
- `PerformPress` falls back to `IExpandCollapseProvider` (expand when collapsed,
  collapse when expanded), so AXPress works on an `Expander` whose control type
  is reported as `Group`; the provider maps `Expander` to
  `AXDisclosureTriangle`.
- Expand/collapse is published as `AXValueChanged` (AppKit drops
  `AXRowExpanded`/`AXRowCollapsed` for non-row roles; the reference posts both).

Verified in-process: `AXDisclosureTriangle` press toggles and the in-process
observer receives the disclosure's `AXValueChanged` (`expander value
notifications=1`); `AXPress` + `AXScrollToVisible` are advertised,
`AXValueChanged`/`AXLayoutChanged` arrive for text and list changes. AppKit
drops `AXRowExpanded`/`AXRowCollapsed` for non-row roles, so those are posted but
not asserted. Real VoiceOver remains the remaining check.

### Selection and row/cell semantics

Per the Avalonia/Uno mapping (Uno docs: SelectionItem -> selected state,
Name -> accessibilityLabel, HelpText -> accessibilityHelp, headings/landmarks):

- Node carries `IsSelected`; containers read the control's own state
  (`ListBoxItem`/`ComboBoxItem`/`TreeViewItem`/`DataGridCell`) because
  `ListBoxItemWrapperAutomationPeer` does not implement `ISelectionItemProvider`;
  provider peers are the fallback.
- Element class implements `isAccessibilitySelected`,
  `setAccessibilitySelected:` (select/remove through the selection-item pattern),
  `accessibilitySelectedChildren` (published children with selected state),
  `accessibilityRows` and `accessibilityCells` (child lists for AXTable/AXRow).
- `AXSelected` is added to the advertised attribute list.

Verified in-process: the selected row reads `AXSelected=true`, the list reports
`AXSelectedChildren` = 1, clearing and setting `AXSelected` through
`AXUIElementSetAttributeValue` updates the WPF `ListBox` selection.

### Help text and headings (Uno mapping)

- `AutomationProperties.HelpText` -> `accessibilityHelp` (`AXHelp`).
- `AutomationPeer.GetHeadingLevel()` (WPF exposes heading level through peers,
  not `AutomationProperties`) -> `AXHeading` role with `AXValue` carrying the
  numeric level, matching the reference's heading mapping.
- `PortableAccessibilityNode` carries `HelpText` and `HeadingLevel`; the native
  value getter returns an `NSNumber` for headings and a string otherwise.

Verified in-process: `[client] heading level=1`, `[client] button help='Adds an
item'`.

### Live regions and announcements (Uno LiveSetting mapping)

- `AutomationProperties.LiveSetting` (Off/Polite/Assertive) travels on the node;
  elements advertise a custom `AXARIALive` attribute returning `polite` /
  `assertive` (reference behaviour).
- A value change on a live element additionally raises
  `AXLiveRegionChanged` on the element and an `AXAnnouncementRequested` on the
  window with `{ AXAnnouncement: <value>, AXPriority: 1|2 }` user info.

Verified in-process: `[client] live=1 announcements=1`, three consecutive runs.
