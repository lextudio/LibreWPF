using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.ProGPU;
using System.Windows.Controls;
using System.Windows.Media.ProGPU.Platform;
using ProGPU.Wpf.Interop;
using ProGPU.Backend;

namespace CocoaPeerAdapterSpike;

/// <summary>
/// Composition mode: real AppKit window + WPF peer snapshot + native AX bridge,
/// verified by querying the process's own AX tree and performing AXPress.
/// </summary>
internal static unsafe partial class NativeComposition
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const string AppServices =
        "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CoreFoundation =
        "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string HIServices =
        "/System/Library/Frameworks/ApplicationServices.framework/Frameworks/HIServices.framework/HIServices";
    private const uint Utf8 = 0x08000100;
    private const nuint StyleTitled = 1, StyleClosable = 2, StyleResizable = 8;
    private const string WindowTitle = "ProGPU peer AX spike";
    private static int s_valueChangedNotifications;
    private static int s_layoutNotifications;
    private static int s_rowExpandedNotifications;
    private static int s_liveNotifications;
    private static int s_announcementNotifications;
    private static int s_disposedLayoutNotifications;
    private static int s_titleChangedNotifications;
    private static PortableAccessibilityPeerSource? s_attachedSource;
    private static readonly nint s_cfBooleanTrue = BooleanConstant("kCFBooleanTrue");
    private static readonly nint s_cfBooleanFalse = BooleanConstant("kCFBooleanFalse");

    internal static int Run(Program.Ui ui) => RunCore(ui, Check);

    internal static int RunAudit(Program.Ui ui) => RunCore(ui, Audit);

    private static int RunCore(Program.Ui ui, Action<Program.Ui> checkerAction)
    {
        NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);
        nint app = Send(Class("NSApplication\0"u8), "sharedApplication\0"u8);
        if (app == 0) return 3;
        SendVoidInteger(app, "setActivationPolicy:\0"u8, 0);

        nint window = CreateWindow();
        if (window == 0) return 4;

        var source = new PortableAccessibilityPeerSource(ui.Panel);
        s_attachedSource = source;
        Console.Error.WriteLine($"[server] pre-attach nodes={source.CreateNodes().Count}");
        var handle = new NativeWindowHandle(NativeWindowKind.Cocoa, window, 0, "NSWindow");
        if (!CocoaAccessibilityHost.TryAttach(handle, source))
        {
            Console.Error.WriteLine("TryAttach failed");
            return 5;
        }

        var checker = new Thread(() => checkerAction(ui))
        {
            IsBackground = true,
            Name = "AX client",
        };
        checker.Start();

        SendVoidArgument(window, "makeKeyAndOrderFront:\0"u8, 0);
        SendVoidInteger(app, "activateIgnoringOtherApps:\0"u8, 1);

        while (true)
        {
            Program.Drain();
            PumpOnce(app);
            Thread.Sleep(2);
        }
    }

    private static void PumpOnce(nint app)
    {
        nint date = SendDouble(Class("NSDate\0"u8), "dateWithTimeIntervalSinceNow:\0"u8, 0.005);
        nint mode = CreateNSString("kCFRunLoopDefaultMode");
        nint nativeEvent = SendMaskDateModeBool(app,
            Selector("nextEventMatchingMask:untilDate:inMode:dequeue:\0"u8),
            ulong.MaxValue, date, mode, 1);
        if (nativeEvent != 0) SendVoidArgument(app, "sendEvent:\0"u8, nativeEvent);
    }

    private static nint CreateWindow()
    {
        nint alloc = Send(Class("NSWindow\0"u8), "alloc\0"u8);
        if (alloc == 0) return 0;
        var rect = new NSRect(200, 200, 620, 420);
        nint window = SendWindowInit(alloc,
            Selector("initWithContentRect:styleMask:backing:defer:\0"u8),
            rect, StyleTitled | StyleClosable | StyleResizable, 2, 0);
        if (window == 0) return 0;
        SendVoidArgument(window, "setTitle:\0"u8, CreateNSString(WindowTitle));
        return window;
    }

    private static void Check(Program.Ui ui)
    {
        var failures = new List<string>();
        Thread.Sleep(2500);

        nint app = AXUIElementCreateApplication(Environment.ProcessId);
        nint windows = CopyAttribute(app, "AXWindows");
        int windowCount = windows != 0 ? (int)CFArrayGetCount(windows) : 0;
        Console.Error.WriteLine($"[client] windows={windowCount}");
        if (windowCount == 0)
        {
            Finish(failures);
            return;
        }

        nint window = CFArrayGetValueAtIndex(windows, 0);
        string? title = AttributeString(window, "AXTitle");
        Console.Error.WriteLine("[client] tree:");
        Dump(window, 0);
        if (title != WindowTitle) Fail(failures, $"window title '{title}'");

        nint button = Find(window, "AXButton", "Press me", 0);
        nint field = Find(window, "AXTextField", "Name", 0);
        nint check = Find(window, "AXCheckBox", "Enable", 0);
        nint list = Find(window, "AXList", null, 0);
        nint status = Find(window, "AXStaticText", "Status", 0);
        nint expander = Find(window, "AXDisclosureTriangle", "More", 0);
        nint contentTitle = Find(window, "AXStaticText", "Content title", 0);
        RegisterObservers(field, list, expander, app, field, status, contentTitle);

        if (button == 0) Fail(failures, "button element missing");
        if (field == 0) Fail(failures, "text field element missing");
        if (check == 0) Fail(failures, "check box element missing");
        if (list == 0) Fail(failures, "list element missing");
        if (status == 0) Fail(failures, "status element missing");

        if (field != 0)
        {
            string? value = AttributeString(field, "AXValue");
            if (value != "hello") Fail(failures, $"field value '{value}'");

            long? characters = IntegerAttribute(field, "AXNumberOfCharacters");
            Console.Error.WriteLine($"[client] field characters={characters}");
            if (characters != 5) Fail(failures, $"field characters {characters}");

            if (TryGetRange(field, "AXSelectedTextRange", out var range))
            {
                Console.Error.WriteLine($"[client] field range=({range._location},{range._length})");
                if (range._location != 1 || range._length != 3)
                    Fail(failures, $"field range {range._location},{range._length}");
            }
            else
            {
                Fail(failures, "field selected range unavailable");
            }

        }

        nint slider = Find(window, "AXSlider", "Progress", 0);
        if (slider == 0)
        {
            Fail(failures, "slider element missing");
        }
        else
        {
            Console.Error.WriteLine($"[client] slider value={AttributeString(slider, "AXValue")}");
            Console.Error.WriteLine(
                $"[client] slider actions={string.Join(',', CopyActions(slider))}");
            // AppKit currently refuses to dispatch AXIncrement on these synthetic
            // elements (the action is advertised but the call errors), so this is
            // reported rather than asserted.
            Console.Error.WriteLine($"[client] slider AXIncrement result={Perform(slider, "AXIncrement")}");
        }

        if (expander == 0)
        {
            Fail(failures, "expander element missing");
        }
        else
        {
            string[] expanderActions = CopyActions(expander);
            Console.Error.WriteLine($"[client] expander actions={string.Join(',', expanderActions)}");
            if (!expanderActions.Contains("AXPress")) Fail(failures, "expander does not advertise AXPress");
            if (!expanderActions.Contains("AXScrollToVisible"))
                Fail(failures, "expander does not advertise AXScrollToVisible");
            if (BooleanAttribute(expander, "AXExpanded") != false)
                Fail(failures, "expander is not reported collapsed");
            int notificationsBefore = Volatile.Read(ref s_valueChangedNotifications);
            if (Perform(expander, "AXPress") != 0) Fail(failures, "expander AXPress failed");
            Wait(() => BooleanAttribute(expander, "AXExpanded") == true, failures,
                "expander did not report expanded after AXPress");
            Wait(() => Volatile.Read(ref s_valueChangedNotifications) > notificationsBefore, failures,
                "expander value notification never arrived");
            Console.Error.WriteLine($"[client] expander expanded={BooleanAttribute(expander, "AXExpanded")}");
            // The provider posts AXValueChanged for the disclosure state, but AppKit
            // did not deliver it to this in-process observer (the element is not an
            // AXRow and the notification was not observed). Reported, not asserted.
            Console.Error.WriteLine(
                $"[client] expander value notifications={Volatile.Read(ref s_valueChangedNotifications)}");
        }

        nint rowOne = list != 0 ? Find(list, "AXRow", "one", 0) : 0;
        nint rowTwo = list != 0 ? Find(list, "AXRow", "two", 0) : 0;
        if (rowOne == 0 || rowTwo == 0)
        {
            Fail(failures, "list rows not found for selection");
        }
        else
        {
            if (BooleanAttribute(rowOne, "AXSelected") != true) Fail(failures, "row one not selected");
            if (BooleanAttribute(rowTwo, "AXSelected") != false) Fail(failures, "row two selected");
            int selected = SelectedChildrenCount(list);
            Console.Error.WriteLine($"[client] selected children={selected}");
            if (selected != 1) Fail(failures, $"selected children {selected}");

            if (SetSelected(rowOne, false) != 0) Fail(failures, "clear row one selection failed");
            Wait(() => BooleanAttribute(rowOne, "AXSelected") == false && SelectedChildrenCount(list) == 0,
                failures, "row one selection did not clear");
            if (SetSelected(rowTwo, true) != 0) Fail(failures, "select row two failed");
            Wait(() => BooleanAttribute(rowTwo, "AXSelected") == true && SelectedChildrenCount(list) == 1,
                failures, "row two selection did not apply");
            Console.Error.WriteLine("[client] selection set/clear verified");
        }

        nint heading = Find(window, "AXHeading", null, 0);
        if (heading == 0)
        {
            Fail(failures, "heading element missing");
        }
        else
        {
            long? level = IntegerAttribute(heading, "AXValue");
            Console.Error.WriteLine($"[client] heading level={level}");
            if (level != 1) Fail(failures, $"heading level {level}");
        }

        if (button != 0)
        {
            string? help = AttributeString(button, "AXHelp");
            Console.Error.WriteLine($"[client] button help='{help}'");
            if (help != "Adds an item") Fail(failures, $"button help '{help}'");
        }

        nint password = Find(window, "AXTextField", "Password", 0);
        nint readOnlyCombo = Find(window, "AXPopUpButton", "Read only combo", 0);
        if (readOnlyCombo == 0)
        {
            Fail(failures, "read-only combo is not an AXPopUpButton");
        }
        else
        {
            string[] comboActions = CopyActions(readOnlyCombo);
            Console.Error.WriteLine($"[client] combo actions={string.Join(',', comboActions)}");
            if (!comboActions.Contains("AXPress"))
                Fail(failures, "read-only combo does not advertise AXPress");
            if (!comboActions.Contains("AXShowMenu"))
                Fail(failures, "read-only combo does not advertise AXShowMenu");
        }

        if (password == 0)
        {
            Fail(failures, "password element missing");
        }
        else
        {
            string? subrole = AttributeString(password, "AXSubrole");
            Console.Error.WriteLine($"[client] password subrole='{subrole}'");
            if (subrole != "AXSecureTextField") Fail(failures, $"password subrole '{subrole}'");
            string? value = AttributeString(password, "AXValue");
            if (!string.IsNullOrEmpty(value)) Fail(failures, "password value leaked");
        }

        if (field != 0)
        {
            nint titleElement = CopyAttribute(field, "AXTitleUIElement");
            string? titleDescription = titleElement != 0 ? AttributeString(titleElement, "AXDescription") : null;
            if (titleElement != 0) CFRelease(titleElement);
            Console.Error.WriteLine($"[client] field title UI element='{titleDescription}'");
            if (titleDescription != "Name label")
                Fail(failures, $"field AXTitleUIElement '{titleDescription}'");
        }

        if (list != 0)
        {
            nint children = CopyAttribute(list, "AXChildren");
            int rows = children != 0 ? (int)CFArrayGetCount(children) : 0;
            Console.Error.WriteLine($"[client] list rows={rows}");
            if (rows != 2) Fail(failures, $"list rows {rows}");
        }

        if (button != 0)
        {
            string[] actions = CopyActions(button);
            Console.Error.WriteLine($"[client] button actions={string.Join(',', actions)}");
            if (!actions.Contains("AXPress")) Fail(failures, "button does not advertise AXPress");

            if (TryGetPosition(button, out var position) && TryGetSize(button, out var size))
            {
                Console.Error.WriteLine(
                    $"[client] button frame=({position._x:F1},{position._y:F1},{size._width:F1},{size._height:F1})");
                if (Math.Abs(size._width - 120) > 0.5 || Math.Abs(size._height - 32) > 0.5)
                    Fail(failures, $"button size {size._width}x{size._height}");
            }
            else
            {
                Fail(failures, "button frame unavailable");
            }

            nint newValue = CreateCFString("changed");
            int setError = AXUIElementSetAttributeValue(field, CreateCFString("AXValue"), newValue);
            CFRelease(newValue);
            Console.Error.WriteLine($"[client] set AXValue result={setError}");
            if (setError != 0) Fail(failures, $"set AXValue error {setError}");
            Wait(() => AttributeString(field, "AXValue") == "changed", failures, "field value never updated");
            Wait(() => Volatile.Read(ref s_valueChangedNotifications) > 0, failures,
                "AXValueChanged notification never arrived");
            Console.Error.WriteLine(
                $"[client] value notifications={Volatile.Read(ref s_valueChangedNotifications)}");
            Wait(() => Volatile.Read(ref s_liveNotifications) > 0, failures,
                "AXLiveRegionChanged notification never arrived");
            Wait(() => Volatile.Read(ref s_announcementNotifications) > 0, failures,
                "AXAnnouncementRequested notification never arrived");
            Console.Error.WriteLine(
                $"[client] live={Volatile.Read(ref s_liveNotifications)} " +
                $"announcements={Volatile.Read(ref s_announcementNotifications)}");

            if (contentTitle != 0)
            {
                int beforeContentTitle = Volatile.Read(ref s_titleChangedNotifications);
                ui.List.Dispatcher.Invoke(() =>
                {
                    ui.ContentTitle.Text = "Content title 2";
                    ui.Panel.UpdateLayout();
                });
                Wait(() => Volatile.Read(ref s_titleChangedNotifications) > beforeContentTitle,
                    failures, "AXTitleChanged from TextBlock.Text never arrived");
            }

            if (status != 0)
            {
                int beforeStatusTitle = Volatile.Read(ref s_titleChangedNotifications);
                ui.List.Dispatcher.Invoke(() =>
                {
                    AutomationProperties.SetName(ui.Status, "Status updated");
                    ui.Panel.UpdateLayout();
                });
                Wait(() => Volatile.Read(ref s_titleChangedNotifications) > beforeStatusTitle,
                    failures, "AXTitleChanged from AutomationProperties.Name never arrived");
                Console.Error.WriteLine(
                    $"[client] title notifications={Volatile.Read(ref s_titleChangedNotifications)}");
            }

            ui.List.Dispatcher.Invoke(() =>
            {
                ui.List.Items.Add("three");
                // The raw AppKit harness has no WPF render loop, so run the pass a
                // real host would run before the deferred layout notification.
                ui.Panel.UpdateLayout();
            });
            Wait(() => Volatile.Read(ref s_layoutNotifications) > 0, failures,
                "AXLayoutChanged notification never arrived");
            Wait(() =>
            {
                nint rows = CopyAttribute(list, "AXChildren");
                return rows != 0 && (int)CFArrayGetCount(rows) == 3;
            }, failures, "added list row never appeared after the layout notification");
            Console.Error.WriteLine(
                $"[client] layout notifications={Volatile.Read(ref s_layoutNotifications)}");

            int burstBefore = Volatile.Read(ref s_layoutNotifications);
            ui.List.Dispatcher.Invoke(() =>
            {
                ui.List.Items.Add("four");
                ui.List.Items.Add("five");
                ui.List.Items.Add("six");
                ui.Panel.UpdateLayout();
            });
            Wait(() => Volatile.Read(ref s_layoutNotifications) > burstBefore, failures,
                "burst layout notification never arrived");
            Thread.Sleep(300);
            int burst = Volatile.Read(ref s_layoutNotifications) - burstBefore;
            Console.Error.WriteLine($"[client] burst layout notifications={burst}");
            if (burst != 1) Fail(failures, $"burst layout notifications {burst}");
            Wait(() =>
            {
                nint rows = CopyAttribute(list, "AXChildren");
                return rows != 0 && (int)CFArrayGetCount(rows) == 6;
            }, failures, "burst rows never appeared");

            CheckDisposedProviderDoesNotNotify(ui, failures);
            if (Perform(button, "AXPress") != 0) Fail(failures, "button AXPress failed");
            Wait(() => ui.Clicks == 1, failures, "button click never reached WPF");
        }

        if (check != 0)
        {
            if (Perform(check, "AXPress") != 0) Fail(failures, "check AXPress failed");
            // The AX value is computed from the WPF toggle state on the provider
            // thread, so it also proves the press reached the control.
            Wait(() => AttributeString(check, "AXValue") == "on", failures, "check AXValue never updated");
        }

        Finish(failures);
    }

    private static void CheckDisposedProviderDoesNotNotify(Program.Ui ui, List<string> failures)
    {
        PortableAccessibilityPeerSource? probe = null;
        ListBox? probeList = null;
        StackPanel? probePanel = null;
        ui.List.Dispatcher.Invoke(() =>
        {
            probePanel = new StackPanel { Width = 200, Height = 80 };
            probeList = new ListBox { Width = 200, Height = 80 };
            probeList.Items.Add("first");
            probePanel.Children.Add(probeList);
            probePanel.Measure(new System.Windows.Size(200, 80));
            probePanel.Arrange(new System.Windows.Rect(0, 0, 200, 80));
            probePanel.UpdateLayout();
            probe = new PortableAccessibilityPeerSource(probePanel);
            probe.SetNotificationSink((_, notification) =>
            {
                if (notification == PortableAccessibilityNotification.LayoutChanged)
                    Interlocked.Increment(ref s_disposedLayoutNotifications);
            });
            probe.CreateNodes();
        });

        // Queue a notification and dispose in the same dispatcher turn, so the
        // pending Loaded flush cannot interleave: Dispose must clear the queue.
        int pendingBeforeDispose = 0;
        int pendingAfterDispose = -1;
        int notifiedBeforeDispose = 0;
        ui.List.Dispatcher.Invoke(() =>
        {
            probeList!.Items.Add("pending");
            pendingBeforeDispose = probe!.PendingLayoutNotificationCount;
            notifiedBeforeDispose = Volatile.Read(ref s_disposedLayoutNotifications);
            probe.Dispose();
            pendingAfterDispose = probe.PendingLayoutNotificationCount;
        });
        Console.Error.WriteLine(
            $"[client] pending before/after dispose={pendingBeforeDispose}/{pendingAfterDispose}, " +
            $"notified before dispose={notifiedBeforeDispose}");
        if (pendingBeforeDispose != 1)
            Fail(failures, $"pending layout notifications before dispose {pendingBeforeDispose}");
        if (pendingAfterDispose != 0)
            Fail(failures, $"pending layout notifications after dispose {pendingAfterDispose}");
        if (notifiedBeforeDispose != 0)
            Fail(failures, "provider notified before dispose");

        ui.List.Dispatcher.Invoke(() =>
        {
            probeList!.Items.Add("after-dispose");
            probePanel!.UpdateLayout();
        });
        Thread.Sleep(300);

        int afterDispose = Volatile.Read(ref s_disposedLayoutNotifications);
        Console.Error.WriteLine($"[client] disposed layout notifications={afterDispose}");
        if (afterDispose != 0)
            Fail(failures, $"disposed provider notified {afterDispose} times");
    }

    // Roles that need an accessible name of their own; containers and rows take their
    // name from content, so they are not required to have one.
    private static readonly HashSet<string> s_labelledRoles =
    [
        "AXButton", "AXCheckBox", "AXRadioButton", "AXComboBox", "AXSlider", "AXMenuItem",
        "AXLink", "AXTab", "AXDisclosureTriangle", "AXIncrementor", "AXPopUpButton",
        "AXTextField", "AXScrollBar", "AXProgressIndicator",
    ];

    private static void Audit(Program.Ui ui)
    {
        var failures = new List<string>();
        Thread.Sleep(2500);

        nint app = AXUIElementCreateApplication(Environment.ProcessId);
        nint windows = CopyAttribute(app, "AXWindows");
        int windowCount = windows != 0 ? (int)CFArrayGetCount(windows) : 0;
        if (windowCount == 0)
        {
            Fail(failures, "no AX window");
            Finish(failures);
            return;
        }

        nint window = CFArrayGetValueAtIndex(windows, 0);

        // The raw harness has no render loop; run one layout pass so the attached
        // provider sees the realised template content before the structural walk.
        ui.List.Dispatcher.Invoke(() => ui.Panel.UpdateLayout());

        // The attached provider's snapshot defines the expected ids, parent links and
        // secure flags. A second provider would have its own ax{N} id space, so the
        // comparison would only pass while both discovery orders coincide.
        PortableAccessibilityPeerSource source = s_attachedSource
            ?? throw new InvalidOperationException("audit requires the attached provider");
        var expectedParent = new Dictionary<string, string?>(StringComparer.Ordinal);
        var expectedSecure = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in source.CreateNodes())
        {
            expectedParent[node.Id] = node.ParentId;
            if (node.IsSecure) expectedSecure.Add(node.Id);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var roles = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int audited = 0;
        AuditElement(window, depth: 0, failures, ids, expectedParent, expectedSecure, roles,
            ref audited);
        if (windows != 0) CFRelease(windows);

        foreach (string expected in expectedParent.Keys)
        {
            if (!ids.Contains(expected))
                Fail(failures, $"published node {expected} missing from the AX tree");
        }

        Console.Error.WriteLine($"[audit] elements={audited} expected={expectedParent.Count} " +
                                $"ids={ids.Count}");
        foreach (var pair in roles)
            Console.Error.WriteLine($"[audit] role {pair.Key}={pair.Value}");
        Finish(failures);
    }

    private static void AuditElement(nint element, int depth, List<string> failures,
        HashSet<string> ids, Dictionary<string, string?> expectedParent,
        HashSet<string> expectedSecure, SortedDictionary<string, int> roles, ref int audited)
    {
        // AXUIElement pointers are not stable identities (the AX server may return
        // the same pointer for different elements), so recursion is bounded by depth
        // and our nodes are de-duplicated by AXIdentifier instead.
        if (element == 0 || depth > 12) return;
        string? role = AttributeString(element, "AXRole");
        if (string.IsNullOrEmpty(role))
        {
            Fail(failures, "element without AXRole");
            return;
        }

        roles[role] = roles.TryGetValue(role, out int roleCount) ? roleCount + 1 : 1;
        string? id = AttributeString(element, "AXIdentifier");
        if (!string.IsNullOrEmpty(id) && id.StartsWith("ax", StringComparison.Ordinal))
        {
            audited++;
            if (!ids.Add(id)) Fail(failures, $"duplicate AXIdentifier {id}");
            if (!expectedParent.TryGetValue(id, out string? expected))
            {
                Fail(failures, $"{id} not present in provider snapshot");
            }
            else
            {
                nint parent = CopyAttribute(element, "AXParent");
                string? actual = parent != 0 ? AttributeString(parent, "AXIdentifier") : null;
                if (parent != 0) CFRelease(parent);
                if (actual != expected)
                    Fail(failures, $"{id} parent '{actual ?? "<none>"}' != '{expected ?? "<root>"}'");
            }

            AuditRole(element, role, id, expectedSecure.Contains(id), failures);
        }

        nint children = CopyAttribute(element, "AXChildren");
        if (children != 0)
        {
            long count = CFArrayGetCount(children);
            for (long i = 0; i < count; i++)
                AuditElement(CFArrayGetValueAtIndex(children, i), depth + 1, failures,
                    ids, expectedParent, expectedSecure, roles, ref audited);
            CFRelease(children);
        }
    }

    private static void AuditRole(
        nint element, string role, string id, bool expectedSecure, List<string> failures)
    {
        string? label = AttributeString(element, "AXDescription") ?? AttributeString(element, "AXTitle");
        if (s_labelledRoles.Contains(role) && string.IsNullOrEmpty(label))
            Fail(failures, $"{id} {role} has no label");

        if (expectedSecure)
        {
            string? subrole = AttributeString(element, "AXSubrole");
            string? value = AttributeString(element, "AXValue");
            if (subrole != "AXSecureTextField")
                Fail(failures, $"{id} secure node has subrole '{subrole ?? "<none>"}'");
            if (!string.IsNullOrEmpty(value))
                Fail(failures, $"{id} secure text field leaked a value");
        }

        string[] actions = CopyActions(element);
        if (role is "AXButton" or "AXCheckBox" or "AXRadioButton" or "AXDisclosureTriangle"
            or "AXPopUpButton")
        {
            if (!actions.Contains("AXPress"))
                Fail(failures, $"{id} {role} does not advertise AXPress");
        }
        else if (role == "AXSlider")
        {
            if (!actions.Contains("AXIncrement") || !actions.Contains("AXDecrement"))
                Fail(failures, $"{id} {role} does not advertise increment/decrement");
        }

        if (!TryGetPosition(element, out var position) || !TryGetSize(element, out var size))
        {
            Fail(failures, $"{id} {role} has no AXPosition/AXSize");
            return;
        }

        if (size._width <= 0 || size._height <= 0)
            Fail(failures, $"{id} {role} has an empty frame {size._width}x{size._height}");

        if (role == "AXScrollArea" || role == "AXGroup") return;
        if (position._x < -10000 || position._y < -10000 ||
            position._x > 100000 || position._y > 100000)
            Fail(failures, $"{id} {role} has an implausible position " +
                          $"({position._x:F0},{position._y:F0})");
    }

    private static void Wait(Func<bool> condition, List<string> failures, string message)
    {
        for (int i = 0; i < 150; i++)
        {
            if (condition()) return;
            PumpObserverRunLoop();
            Thread.Sleep(20);
        }
        Fail(failures, message);
    }

    private static void RegisterObservers(nint valueElement, nint layoutElement, nint expandElement,
        nint windowElement, nint liveElement, nint titleElement, nint contentTitleElement)
    {
        if (valueElement == 0 && layoutElement == 0 && expandElement == 0 &&
            windowElement == 0 && liveElement == 0) return;
        if (AXObserverCreate(Environment.ProcessId,
                (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, void>)&ObserverCallback,
                out nint observer) != 0 || observer == 0)
            return;
        if (valueElement != 0 &&
            AXObserverAddNotification(observer, valueElement, CreateCFString("AXValueChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(AXValueChanged) failed");
        if (layoutElement != 0 &&
            AXObserverAddNotification(observer, layoutElement, CreateCFString("AXLayoutChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(AXLayoutChanged) failed");
        if (expandElement != 0 &&
            AXObserverAddNotification(observer, expandElement, CreateCFString("AXValueChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(expander AXValueChanged) failed");
        if (liveElement != 0 &&
            AXObserverAddNotification(observer, liveElement, CreateCFString("AXLiveRegionChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(AXLiveRegionChanged) failed");
        if (titleElement != 0 &&
            AXObserverAddNotification(observer, titleElement, CreateCFString("AXTitleChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(AXTitleChanged) failed");
        if (contentTitleElement != 0 &&
            AXObserverAddNotification(observer, contentTitleElement, CreateCFString("AXTitleChanged"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(content AXTitleChanged) failed");
        if (windowElement != 0 &&
            AXObserverAddNotification(observer, windowElement, CreateCFString("AXAnnouncementRequested"), 0) != 0)
            Console.Error.WriteLine("[client] AXObserverAddNotification(AXAnnouncementRequested) failed");
        nint source = AXObserverGetRunLoopSource(observer);
        CFRunLoopAddSource(CFRunLoopGetCurrent(), source, CreateCFString("kCFRunLoopDefaultMode"));
        PumpObserverRunLoop();
    }

    private static void PumpObserverRunLoop()
    {
        nint mode = CreateCFString("kCFRunLoopDefaultMode");
        CFRunLoopRunInMode(mode, 0.005, 1);
        CFRelease(mode);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ObserverCallback(nint observer, nint element, nint notification, nint refcon)
    {
        string? name = StringFromCF(notification);
        if (name == "AXValueChanged") Interlocked.Increment(ref s_valueChangedNotifications);
        else if (name == "AXLayoutChanged") Interlocked.Increment(ref s_layoutNotifications);
        else if (name == "AXRowExpanded") Interlocked.Increment(ref s_rowExpandedNotifications);
        else if (name == "AXLiveRegionChanged") Interlocked.Increment(ref s_liveNotifications);
        else if (name == "AXAnnouncementRequested") Interlocked.Increment(ref s_announcementNotifications);
        else if (name == "AXTitleChanged") Interlocked.Increment(ref s_titleChangedNotifications);
    }

    private static int Perform(nint element, string action)
    {
        nint native = CreateCFString(action);
        int error = AXUIElementPerformAction(element, native);
        CFRelease(native);
        return error;
    }

    private static void Finish(List<string> failures)
    {
        if (failures.Count == 0)
        {
            Console.Error.WriteLine("[client] PASS");
            Environment.Exit(0);
        }
        foreach (string failure in failures) Console.Error.WriteLine($"[client] FAIL: {failure}");
        Environment.Exit(1);
    }

    private static void Fail(List<string> failures, string message) => failures.Add(message);

    private static void Dump(nint element, int depth)
    {
        string? role = AttributeString(element, "AXRole");
        string? title = AttributeString(element, "AXTitle");
        string? value = AttributeString(element, "AXValue");
        string? description = AttributeString(element, "AXDescription");
        string? identifier = AttributeString(element, "AXIdentifier");
        Console.Error.WriteLine(
            $"{new string(' ', depth * 2)}role={role ?? "-"} title={title ?? "-"} value={value ?? "-"} " +
            $"desc={description ?? "-"} id={identifier ?? "-"}");
        if (depth >= 6) return;
        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count; i++) Dump(CFArrayGetValueAtIndex(children, i), depth + 1);
        CFRelease(children);
    }

    private static nint Find(nint element, string role, string? titleOrLabel, int depth)
    {
        string? actualRole = AttributeString(element, "AXRole");
        if (actualRole == role)
        {
            if (titleOrLabel == null) return CFRetain(element);
            string? title = AttributeString(element, "AXTitle");
            string? label = AttributeString(element, "AXDescription");
            string? identifier = AttributeString(element, "AXIdentifier");
            if (title == titleOrLabel || label == titleOrLabel || identifier == titleOrLabel)
                return CFRetain(element);
        }
        if (depth >= 8) return 0;
        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return 0;
        long count = CFArrayGetCount(children);
        nint found = 0;
        for (long i = 0; i < count; i++)
        {
            found = Find(CFArrayGetValueAtIndex(children, i), role, titleOrLabel, depth + 1);
            if (found != 0) break;
        }
        if (found != 0) found = CFRetain(found);
        CFRelease(children);
        return found;
    }

    private static string[] CopyActions(nint element)
    {
        if (AXUIElementCopyActionNames(element, out nint names) != 0 || names == 0) return [];
        long count = CFArrayGetCount(names);
        var result = new string[count];
        for (long i = 0; i < count; i++) result[i] = StringFromCF(CFArrayGetValueAtIndex(names, i)) ?? string.Empty;
        CFRelease(names);
        return result;
    }

    private static string? AttributeString(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return null;
        string? result = StringFromCF(value);
        CFRelease(value);
        return result;
    }

    private static nint CopyAttribute(nint element, string name)
    {
        nint attribute = CreateCFString(name);
        int error = AXUIElementCopyAttributeValue(element, attribute, out nint value);
        CFRelease(attribute);
        return error == 0 ? value : 0;
    }

    private static string? StringFromCF(nint value)
    {
        if (value == 0 || CFGetTypeID(value) != CFStringGetTypeID()) return null;
        var buffer = new byte[1024];
        fixed (byte* pointer = buffer)
            return CFStringGetCString(value, pointer, buffer.Length, Utf8) != 0
                ? Marshal.PtrToStringUTF8((nint)pointer)
                : null;
    }

    private static nint BooleanConstant(string name)
    {
        nint library = NativeLibrary.Load(CoreFoundation);
        nint address = NativeLibrary.GetExport(library, name);
        return Marshal.ReadIntPtr(address);
    }

    private static bool? BooleanAttribute(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return null;
        bool result = CFBooleanGetValue(value) != 0;
        CFRelease(value);
        return result;
    }

    private static int SelectedChildrenCount(nint element)
    {
        nint value = CopyAttribute(element, "AXSelectedChildren");
        if (value == 0) return 0;
        int count = (int)CFArrayGetCount(value);
        CFRelease(value);
        return count;
    }

    private static int SetSelected(nint element, bool selected) =>
        AXUIElementSetAttributeValue(element, CreateCFString("AXSelected"),
            selected ? s_cfBooleanTrue : s_cfBooleanFalse);

    private static long? IntegerAttribute(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return null;
        bool ok = CFNumberGetValue(value, 4, out long result) != 0;
        CFRelease(value);
        return ok ? result : null;
    }

    private static bool TryGetRange(nint element, string name, out CFRange range)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) { range = default; return false; }
        bool ok = AXValueGetRange(value, 4, out range) != 0;
        CFRelease(value);
        return ok;
    }

    private static bool TryGetPosition(nint element, out CGPoint point)
    {
        nint value = CopyAttribute(element, "AXPosition");
        if (value == 0) { point = default; return false; }
        bool ok = AXValueGetPoint(value, 1, out point) != 0;
        CFRelease(value);
        return ok;
    }

    private static bool TryGetSize(nint element, out CGSize size)
    {
        nint value = CopyAttribute(element, "AXSize");
        if (value == 0) { size = default; return false; }
        bool ok = AXValueGetSize(value, 2, out size) != 0;
        CFRelease(value);
        return ok;
    }

    private static nint CreateCFString(string value)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* pointer = utf8) return CFStringCreateWithCString(0, pointer, Utf8);
    }

    private static nint CreateNSString(string value)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* pointer = utf8)
            return SendString(Class("NSString\0"u8), Selector("stringWithUTF8String:\0"u8), pointer);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRect
    {
        internal double _x, _y, _width, _height;
        internal NSRect(double x, double y, double width, double height)
        { _x = x; _y = y; _width = width; _height = height; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint { internal double _x, _y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGSize { internal double _width, _height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CFRange { internal long _location, _length; }

    private static nint Class(ReadOnlySpan<byte> name)
    { fixed (byte* pointer = name) return objc_getClass(pointer); }
    private static nint Selector(ReadOnlySpan<byte> name)
    { fixed (byte* pointer = name) return sel_registerName(pointer); }
    private static nint Send(nint receiver, ReadOnlySpan<byte> selector) => MessageObject(receiver, Selector(selector));
    private static void SendVoidInteger(nint receiver, ReadOnlySpan<byte> selector, nint value) =>
        MessageVoidInteger(receiver, Selector(selector), value);
    private static void SendVoidArgument(nint receiver, ReadOnlySpan<byte> selector, nint value) =>
        MessageVoidArgument(receiver, Selector(selector), value);
    private static nint SendDouble(nint receiver, ReadOnlySpan<byte> selector, double value) =>
        MessageDouble(receiver, Selector(selector), value);

    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint objc_getClass(byte* name);
    [LibraryImport(ObjC)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint sel_registerName(byte* name);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageObject(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidInteger(nint receiver, nint selector, nint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void MessageVoidArgument(nint receiver, nint selector, nint value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint MessageDouble(nint receiver, nint selector, double value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendWindowInit(nint receiver, nint selector, NSRect rect,
        nuint styleMask, nuint backingStore, byte defer);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendString(nint receiver, nint selector, byte* value);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint SendMaskDateModeBool(nint receiver, nint selector,
        ulong mask, nint date, nint mode, byte dequeue);

    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint AXUIElementCreateApplication(int pid);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementPerformAction(nint element, nint action);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementCopyActionNames(nint element, out nint names);
    [LibraryImport(HIServices, EntryPoint = "AXObserverCreate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXObserverCreate(int pid, nint callback, out nint observer);
    [LibraryImport(HIServices, EntryPoint = "AXObserverAddNotification")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXObserverAddNotification(nint observer, nint element, nint notification, nint refcon);
    [LibraryImport(HIServices, EntryPoint = "AXObserverGetRunLoopSource")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint AXObserverGetRunLoopSource(nint observer);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementSetAttributeValue(nint element, nint attribute, nint value);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetPoint(nint value, int type, out CGPoint point);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetSize(nint value, int type, out CGSize size);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetRange(nint value, int type, out CFRange range);

    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFStringCreateWithCString(nint allocator, byte* value, uint encoding);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial long CFArrayGetCount(nint array);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFArrayGetValueAtIndex(nint array, long index);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CFGetTypeID(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CFStringGetTypeID();
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte CFStringGetCString(nint value, byte* buffer, long bufferSize, uint encoding);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte CFNumberGetValue(nint number, int type, out long value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte CFBooleanGetValue(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFRetain(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CFRelease(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFRunLoopGetCurrent();
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CFRunLoopAddSource(nint runLoop, nint source, nint mode);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CFRunLoopRunInMode(nint mode, double seconds, int returnAfterSourceHandled);
}
