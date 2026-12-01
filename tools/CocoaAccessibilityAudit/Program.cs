using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CocoaAccessibilityAudit;

/// <summary>
/// Process-external accessibility audit. Connects to a running macOS application through the
/// same AX API VoiceOver consumes and checks the invariants an assistive client relies on:
/// element identity, parent links, labels, role actions, secure fields and frames.
/// Usage: CocoaAccessibilityAudit &lt;pid|process-name&gt; [--menus] [--tabs] [--context-menu] [--menu-bar] [--strict] [--verbose]
/// </summary>
internal static unsafe partial class Program
{
    private const string AppServices =
        "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string CoreFoundation =
        "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;
    private const int MaxDepth = 16;
    private const int MaxElements = 20000;
    private const int MaxReportedFailures = 50;
    private const int AxErrorApiDisabled = -25211;

    // Controls that must carry an accessible name of their own. Containers, rows and
    // static text take their name from content.
    private static readonly HashSet<string> s_labelledRoles =
    [
        "AXButton", "AXCheckBox", "AXRadioButton", "AXComboBox", "AXSlider", "AXMenuItem",
        "AXLink", "AXTab", "AXDisclosureTriangle", "AXIncrementor", "AXPopUpButton",
        "AXTextField", "AXScrollBar", "AXProgressIndicator",
    ];

    private static readonly HashSet<string> s_pressRoles =
    [
        "AXButton", "AXCheckBox", "AXRadioButton", "AXDisclosureTriangle", "AXPopUpButton",
        "AXMenuItem",
    ];

    private static readonly List<string> s_failures = [];
    private static readonly List<string> s_warnings = [];
    private static int s_failureCount;
    private static int s_warningCount;
    private static readonly HashSet<string> s_ids = new(StringComparer.Ordinal);
    private static readonly SortedDictionary<string, int> s_roles = new(StringComparer.Ordinal);
    private static int s_elements;
    private static int s_maxDepth;

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(
                "usage: CocoaAccessibilityAudit <pid|process-name> [--menus] [--tabs] [--context-menu] [--menu-bar] [--strict] [--verbose]");
            return 2;
        }

        bool auditMenus = args.Contains("--menus");
        bool strict = args.Contains("--strict");
        bool verbose = args.Contains("--verbose");
        bool allTabs = args.Contains("--tabs");
        bool contextMenu = args.Contains("--context-menu");
        bool menuBarPopups = args.Contains("--menu-bar");

        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("CocoaAccessibilityAudit requires macOS.");
            return 2;
        }

        string target = args[0];
        int pid = int.TryParse(target, out int explicitPid) ? explicitPid : FindPid(target);
        if (pid <= 0)
        {
            Console.Error.WriteLine($"process '{target}' not found");
            return 2;
        }

        string name;
        try
        {
            name = Process.GetProcessById(pid).ProcessName;
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine($"process {pid} not found");
            return 2;
        }

        nint application = AXUIElementCreateApplication(pid);
        int windowsError = CopyAttribute(application, "AXWindows", out nint windows);
        if (windowsError != 0)
        {
            Console.Error.WriteLine(
                $"[audit] cannot read AXWindows: {ErrorName(windowsError)}");
            if (windowsError == AxErrorApiDisabled)
                Console.Error.WriteLine(
                    "[audit] grant Accessibility permission to this terminal/auditor and retry");
            return 3;
        }

        int windowCount = windows != 0 ? (int)CFArrayGetCount(windows) : 0;
        if (windowCount == 0)
        {
            Console.Error.WriteLine("[audit] the application exposes no AX window");
            return 3;
        }

        nint menuBar = 0;
        if (auditMenus)
        {
            int menuError = CopyAttribute(application, "AXMenuBar", out menuBar);
            if (menuError != 0)
            {
                // An application may legitimately have no menu bar.
                if (menuError is -25205 or -25208 or -25212)
                {
                    Console.Error.WriteLine("[audit] the application exposes no AXMenuBar");
                }
                else
                {
                    Console.Error.WriteLine(
                        $"[audit] cannot read AXMenuBar: {ErrorName(menuError)}");
                    return 3;
                }
            }
        }
        Console.Error.WriteLine(
            $"[audit] app='{name}' pid={pid} windows={windowCount} " +
            $"menus={(auditMenus ? "yes" : "skipped")} strict={strict}");

        for (int i = 0; i < windowCount; i++)
            AuditElement(CFArrayGetValueAtIndex(windows, i), depth: 0, requireFrame: true, verbose);
        if (allTabs)
            AuditTabs(windows, windowCount, verbose);
        if (contextMenu)
            AuditContextMenu(application, windowCount, verbose);
        if (menuBarPopups)
            AuditMenuBar(application, windowCount, verbose);
        if (menuBar != 0)
            AuditElement(menuBar, depth: 0, requireFrame: false, verbose);

        CFRelease(application);
        if (windows != 0) CFRelease(windows);
        if (menuBar != 0) CFRelease(menuBar);

        if (s_elements == 0)
            Fail("the AX tree is empty or unreadable");

        Console.Error.WriteLine($"[audit] elements={s_elements} ids={s_ids.Count} maxDepth={s_maxDepth}");
        foreach (var pair in s_roles)
            Console.Error.WriteLine($"[audit] role {pair.Key}={pair.Value}");

        foreach (string warning in s_warnings)
            Console.Error.WriteLine($"[audit] WARN: {warning}");
        if (s_warningCount > s_warnings.Count)
            Console.Error.WriteLine($"[audit] ... and {s_warningCount - s_warnings.Count} more warnings");
        foreach (string failure in s_failures)
            Console.Error.WriteLine($"[audit] FAIL: {failure}");
        if (s_failureCount > s_failures.Count)
            Console.Error.WriteLine($"[audit] ... and {s_failureCount - s_failures.Count} more failures");

        bool pass = s_failureCount == 0 && (!strict || s_warningCount == 0);
        Console.Error.WriteLine(
            $"[audit] {(pass ? "PASS" : "FAIL")} ({s_elements} elements, " +
            $"{s_failureCount} failures, {s_warningCount} warnings)");
        return pass ? 0 : 1;
    }

    // Right-clicks the first list (real pointer events, like a user) and requires a popup
    // window to open, then audits every window - the popup included - and dismisses it.
    private static void AuditContextMenu(nint application, int windowsBefore, bool verbose)
    {
        nint list = FindInMainWindow(application, "AXList");
        CGPoint position = default;
        CGSize size = default;
        bool framed = list != 0 && TryGetPosition(list, out position) && TryGetSize(list, out size);
        if (list != 0) CFRelease(list);
        if (!framed)
        {
            Fail("context menu: no AXList with a frame to right-click in the main window");
            return;
        }

        var point = new CGPoint(position.X + 40, position.Y + Math.Min(size.Height / 2, 30));
        MouseEvent(5, point, 0);          // mouse moved
        Thread.Sleep(300);
        MouseEvent(3, point, 1);          // right mouse down
        Thread.Sleep(100);
        MouseEvent(4, point, 1);          // right mouse up
        Thread.Sleep(1500);

        nint after = CopyAttribute(application, "AXWindows");
        int windowsAfter = after != 0 ? (int)CFArrayGetCount(after) : 0;
        if (windowsAfter <= windowsBefore)
        {
            Fail("context menu: right-click did not open a popup window");
            if (after != 0) CFRelease(after);
            return;
        }

        Console.Error.WriteLine($"[audit] context menu opened (windows {windowsBefore} -> {windowsAfter})");
        s_ids.Clear();
        bool sawMenu = false;
        for (int i = 0; i < windowsAfter; i++)
        {
            nint window = CFArrayGetValueAtIndex(after, i);
            sawMenu |= ReleaseIfFound(FindFirstRole(window, "AXMenu", 0));
            AuditElement(window, depth: 0, requireFrame: true, verbose);
        }

        if (!sawMenu) Fail("context menu: popup window has no AXMenu");
        CFRelease(after);

        DismissPopups(application, windowsBefore, "context menu");
    }

    // Escape first, as a user would. If the popup survives, report it and click outside it
    // so the remaining audit steps still run against the main window.
    private static void DismissPopups(nint application, int windowsBefore, string what)
    {
        KeyEvent(53);
        Thread.Sleep(800);
        if (WindowCount(application) <= windowsBefore) return;

        Warn($"{what}: popup window still present after Escape");
        nint main = FindInMainWindow(application, "AXWindow");
        nint mainWindow = main != 0 ? main : 0;
        if (mainWindow != 0 && TryGetPosition(mainWindow, out var position))
        {
            var point = new CGPoint(position.X + 6, position.Y + 14);
            MouseEvent(5, point, 0);
            Thread.Sleep(200);
            MouseEvent(1, point, 0);
            Thread.Sleep(80);
            MouseEvent(2, point, 0);
            Thread.Sleep(800);
        }

        if (mainWindow != 0) CFRelease(mainWindow);
    }

    // The standard (document) window, found by subrole rather than by AXWindows order, which
    // changes while a popup is open. Returns a retained element, or 0.
    private static nint FindInMainWindow(nint application, string role)
    {
        nint windows = CopyAttribute(application, "AXWindows");
        if (windows == 0) return 0;
        nint found = 0;
        long count = CFArrayGetCount(windows);
        for (long i = 0; i < count && found == 0; i++)
        {
            nint window = CFArrayGetValueAtIndex(windows, i);
            if (AttributeString(window, "AXSubrole") != "AXStandardWindow") continue;
            if (role == "AXWindow")
            {
                CFRetain(window);
                found = window;
            }
            else
            {
                found = FindFirstRole(window, role, 0);
            }
        }

        CFRelease(windows);
        return found;
    }

    // Presses every top-level item of the WPF menu bar (an in-window AXMenuBar, not AppKit's),
    // requires a popup window with an AXMenu to open for each one that has a submenu, audits
    // every window and dismisses the popup. Submenu items are audited as part of that popup.
    private static void AuditMenuBar(nint application, int windowsBefore, bool verbose)
    {
        nint bar = FindInMainWindow(application, "AXMenuBar");
        if (bar == 0)
        {
            Fail("menu bar: no AXMenuBar in the main window");
            return;
        }

        try
        {
            AuditMenuBarItems(application, bar, windowsBefore, verbose);
        }
        finally
        {
            CFRelease(bar);
        }
    }

    private static void AuditMenuBarItems(nint application, nint bar, int windowsBefore, bool verbose)
    {

        var items = new List<nint>();
        nint children = CopyAttribute(bar, "AXChildren");
        if (children != 0)
        {
            long count = CFArrayGetCount(children);
            for (long i = 0; i < count; i++)
            {
                nint child = CFArrayGetValueAtIndex(children, i);
                if (AttributeString(child, "AXRole") != "AXMenuItem") continue;
                CFRetain(child);
                items.Add(child);
            }

            CFRelease(children);
        }

        Console.Error.WriteLine($"[audit] menu bar items={items.Count}");
        if (items.Count == 0) Fail("menu bar: no AXMenuItem children");
        foreach (nint item in items)
        {
            try
            {
                AuditMenuBarItem(application, item, windowsBefore, verbose);
            }
            finally
            {
                CFRelease(item);
            }
        }
    }

    private static void AuditMenuBarItem(nint application, nint item, int windowsBefore, bool verbose)
    {
        {
            string name = AttributeString(item, "AXTitle") ?? AttributeString(item, "AXDescription") ?? "?";
            // Only an item with a submenu exposes AXExpanded; pressing a direct command would
            // run it instead of opening a menu, so those are skipped.
            nint expanded = CopyAttribute(item, "AXExpanded");
            if (expanded == 0)
            {
                Console.Error.WriteLine($"[audit] menu bar item '{name}' has no submenu; not pressed");
                return;
            }

            CFRelease(expanded);
            // Compare against the count at this press: a popup that survived an earlier
            // dismissal must not make a later press look as if it opened one.
            int windowsAtPress = WindowCount(application);
            nint action = CreateCFString("AXPress");
            int error = AXUIElementPerformAction(item, action);
            CFRelease(action);
            if (error != 0)
            {
                Warn($"menu bar item '{name}' could not be pressed: {ErrorName(error)}");
                return;
            }

            Thread.Sleep(1000);
            nint after = CopyAttribute(application, "AXWindows");
            int windowsAfter = after != 0 ? (int)CFArrayGetCount(after) : 0;
            if (windowsAfter <= windowsAtPress)
            {
                Fail($"menu bar item '{name}' did not open a popup window");
                if (after != 0) CFRelease(after);
                return;
            }

            Console.Error.WriteLine($"[audit] menu '{name}' opened (windows {windowsBefore} -> {windowsAfter})");
            s_ids.Clear();
            bool sawMenu = false;
            for (int i = 0; i < windowsAfter; i++)
            {
                nint window = CFArrayGetValueAtIndex(after, i);
                sawMenu |= ReleaseIfFound(FindFirstRole(window, "AXMenu", 0));
                AuditElement(window, depth: 0, requireFrame: true, verbose);
            }

            if (!sawMenu) Fail($"menu bar item '{name}': popup window has no AXMenu");
            CFRelease(after);
            // Opened through AXPress, so close the same way (no key focus is guaranteed),
            // then fall back to Escape.
            nint toggle = CreateCFString("AXPress");
            _ = AXUIElementPerformAction(item, toggle);
            CFRelease(toggle);
            Thread.Sleep(800);
            if (WindowCount(application) > windowsBefore)
                DismissPopups(application, windowsBefore, $"menu bar item '{name}'");
        }
    }

    private static bool ReleaseIfFound(nint element)
    {
        if (element == 0) return false;
        CFRelease(element);
        return true;
    }

    private static int WindowCount(nint application)
    {
        nint windows = CopyAttribute(application, "AXWindows");
        int count = windows != 0 ? (int)CFArrayGetCount(windows) : 0;
        if (windows != 0) CFRelease(windows);
        return count;
    }

    // Returns the first descendant-or-self with the role, retained exactly once (the caller
    // releases it), or 0.
    private static nint FindFirstRole(nint element, string role, int depth)
    {
        if (element == 0 || depth > MaxDepth) return 0;
        if (AttributeString(element, "AXRole") == role)
        {
            CFRetain(element);
            return element;
        }

        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return 0;
        nint found = 0;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count && found == 0; i++)
            found = FindFirstRole(CFArrayGetValueAtIndex(children, i), role, depth + 1);
        CFRelease(children);
        return found;
    }

    private static void MouseEvent(int type, CGPoint point, int button)
    {
        nint e = CGEventCreateMouseEvent(0, type, point, button);
        if (e == 0) return;
        CGEventPost(0, e);
        CFRelease(e);
    }

    private static void KeyEvent(ushort keyCode)
    {
        foreach (byte down in new byte[] { 1, 0 })
        {
            nint e = CGEventCreateKeyboardEvent(0, keyCode, down);
            if (e == 0) continue;
            CGEventPost(0, e);
            CFRelease(e);
        }
    }

    // Presses every tab of every AXTabGroup in turn and audits the window after each
    // switch, so one run covers pages that are not selected at startup. Identifiers are
    // reset per pass because a page legitimately reuses ids once it is deselected.
    private static void AuditTabs(nint windows, int windowCount, bool verbose)
    {
        var tabs = new List<nint>();
        for (int i = 0; i < windowCount; i++)
            CollectTabs(CFArrayGetValueAtIndex(windows, i), 0, tabs);

        Console.Error.WriteLine($"[audit] tabs={tabs.Count}");
        int pressed = 0;
        foreach (nint tab in tabs)
        {
            string name = AttributeString(tab, "AXTitle") ?? AttributeString(tab, "AXDescription") ?? "?";
            nint action = CreateCFString("AXPress");
            int error = AXUIElementPerformAction(tab, action);
            CFRelease(action);
            if (error != 0)
            {
                Warn($"tab '{name}' could not be pressed: {ErrorName(error)}");
                continue;
            }

            pressed++;
            Thread.Sleep(700);
            Console.Error.WriteLine($"[audit] tab '{name}'");
            s_ids.Clear();
            for (int i = 0; i < windowCount; i++)
                AuditElement(CFArrayGetValueAtIndex(windows, i), depth: 0, requireFrame: true, verbose);
        }

        if (tabs.Count > 0 && pressed == 0)
            Fail("no tab could be pressed");
    }

    private static void CollectTabs(nint element, int depth, List<nint> tabs)
    {
        if (element == 0 || depth > MaxDepth) return;
        string? role = AttributeString(element, "AXRole");
        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count; i++)
        {
            nint child = CFArrayGetValueAtIndex(children, i);
            if (role == "AXTabGroup" && AttributeString(child, "AXRole") is "AXRadioButton" or "AXTab")
            {
                CFRetain(child);
                tabs.Add(child);
            }
            else
            {
                CollectTabs(child, depth + 1, tabs);
            }
        }

        CFRelease(children);
    }

    private static int FindPid(string name)
    {
        Process[] exact = Process.GetProcessesByName(name);
        if (exact.Length > 0) return exact[0].Id;

        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (process.ProcessName.Contains(name, StringComparison.OrdinalIgnoreCase))
                    return process.Id;
            }
            catch (InvalidOperationException)
            {
                // The process exited while enumerating; ignore it.
            }
            finally
            {
                process.Dispose();
            }
        }

        return -1;
    }

    private static void AuditElement(nint element, int depth, bool requireFrame, bool verbose)
    {
        // AXUIElement pointers are not stable identities: the AX server can hand out the
        // same pointer for different elements. Recursion is depth-bounded instead, and
        // our own nodes are identified by AXIdentifier.
        if (element == 0) return;
        if (depth > MaxDepth)
        {
            Warn($"tree deeper than {MaxDepth}; subtree at depth {depth} was not audited");
            return;
        }

        if (s_elements >= MaxElements)
        {
            Warn($"element cap {MaxElements} reached; the rest of the tree was not audited");
            return;
        }

        s_maxDepth = Math.Max(s_maxDepth, depth);

        string? role = AttributeString(element, "AXRole");
        if (string.IsNullOrEmpty(role))
        {
            Fail("element without AXRole");
            return;
        }

        s_elements++;
        s_roles[role] = s_roles.TryGetValue(role, out int count) ? count + 1 : 1;

        string? id = AttributeString(element, "AXIdentifier");
        if (!string.IsNullOrEmpty(id) && !s_ids.Add(id))
        {
            // Duplicate identifiers in AppKit-provided chrome/menus are common and
            // harmless; duplicated ids from the published WPF tree are structural.
            if (id.StartsWith("ax", StringComparison.Ordinal))
                Fail($"duplicate AXIdentifier '{id}' ({role})");
            else
                Warn($"duplicate AXIdentifier '{id}' ({role})");
        }

        if (verbose)
            Console.Error.WriteLine(
                $"[audit]   {new string(' ', Math.Min(depth, 12) * 2)}{role} " +
                $"id={id ?? "-"} label={AttributeString(element, "AXDescription") ?? AttributeString(element, "AXTitle") ?? "-"} " +
                $"subrole={AttributeString(element, "AXSubrole") ?? "-"}");

        AuditRole(element, role, id, requireFrame);

        if (depth > 0)
        {
            nint parent = CopyAttribute(element, "AXParent");
            if (parent == 0)
                Fail($"{Describe(role, id)} has no AXParent");
            else
                CFRelease(parent);
        }

        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return;
        long childCount = CFArrayGetCount(children);
        for (long i = 0; i < childCount; i++)
            AuditElement(CFArrayGetValueAtIndex(children, i), depth + 1, requireFrame, verbose);
        CFRelease(children);
    }

    private static void AuditRole(nint element, string role, string? id, bool requireFrame)
    {
        string? subrole = AttributeString(element, "AXSubrole");
        // Standard window buttons are named by AppKit through their subrole; raw
        // AXDescription can be empty even though VoiceOver announces them.
        bool systemNamed = subrole is "AXCloseButton" or "AXMinimizeButton"
            or "AXFullScreenButton" or "AXZoomButton";
        string? label = AttributeString(element, "AXDescription") ?? AttributeString(element, "AXTitle");
        if (s_labelledRoles.Contains(role) && !systemNamed && string.IsNullOrEmpty(label))
            Warn($"{Describe(role, id)} has no label");

        string[] actions = CopyActions(element);
        // Disabled controls legitimately omit their actions (the bridge gates them on
        // AXEnabled), so only enabled elements must advertise them.
        bool enabled = BooleanAttribute(element, "AXEnabled") ?? true;
        if (enabled && s_pressRoles.Contains(role) && !actions.Contains("AXPress"))
            Fail($"{Describe(role, id)} does not advertise AXPress");
        if (enabled && role == "AXSlider" &&
            (!actions.Contains("AXIncrement") || !actions.Contains("AXDecrement")))
            Fail($"{Describe(role, id)} does not advertise increment/decrement");

        AuditStructure(element, role, subrole, id);

        if (subrole == "AXSecureTextField" && !string.IsNullOrEmpty(AttributeString(element, "AXValue")))
            Fail($"{Describe(role, id)} secure text field exposes a value");

        bool interactive = s_labelledRoles.Contains(role) ||
            role is "AXList" or "AXRow" or "AXTable" or "AXCell" or "AXOutline" or "AXOutlineRow";
        if (!requireFrame || !interactive) return;

        if (!TryGetPosition(element, out var position) || !TryGetSize(element, out var size))
        {
            Fail($"{Describe(role, id)} has no AXPosition/AXSize");
            return;
        }

        if (size.Width <= 0 || size.Height <= 0)
            Fail($"{Describe(role, id)} has an empty frame {size.Width}x{size.Height}");
        if (position.X < -10000 || position.Y < -10000 ||
            position.X > 100000 || position.Y > 100000)
            Fail($"{Describe(role, id)} has an implausible position ({position.X:F0},{position.Y:F0})");
    }

    // Table/outline/list navigation (VoiceOver's table commands) reads AXRows, AXIndex and
    // AXDisclosureLevel rather than walking AXChildren, so they must agree with the tree.
    private static void AuditStructure(nint element, string role, string? subrole, string? id)
    {
        if (role is "AXTable" or "AXOutline" or "AXList")
        {
            // A table/list reports its direct rows; an outline reports every nested row,
            // since published tree items are nested under their parents.
            int rowChildren = CountRows(element, role == "AXOutline", 0);

            nint rows = CopyAttribute(element, "AXRows");
            long rowCount = rows != 0 ? CFArrayGetCount(rows) : 0;
            if (rows != 0) CFRelease(rows);
            if (rowCount != rowChildren)
                Fail($"{Describe(role, id)} AXRows has {rowCount} rows but {rowChildren} row children");

            nint selected = CopyAttribute(element, "AXSelectedRows");
            long selectedCount = selected != 0 ? CFArrayGetCount(selected) : 0;
            if (selected != 0) CFRelease(selected);
            if (selectedCount > rowCount)
                Fail($"{Describe(role, id)} AXSelectedRows ({selectedCount}) exceeds AXRows ({rowCount})");
        }

        if (role == "AXRow")
        {
            nint index = CopyAttribute(element, "AXIndex");
            if (index == 0) Fail($"{Describe(role, id)} has no AXIndex");
            else CFRelease(index);
            if (subrole == "AXOutlineRow")
            {
                nint level = CopyAttribute(element, "AXDisclosureLevel");
                if (level == 0) Fail($"{Describe(role, id)} has no AXDisclosureLevel");
                else CFRelease(level);
            }
        }
    }

    private static int CountRows(nint element, bool recurse, int depth)
    {
        if (depth > MaxDepth) return 0;
        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return 0;
        int total = 0;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count; i++)
        {
            nint child = CFArrayGetValueAtIndex(children, i);
            if (AttributeString(child, "AXRole") == "AXRow") total++;
            if (recurse) total += CountRows(child, true, depth + 1);
        }

        CFRelease(children);
        return total;
    }

    private static string Describe(string role, string? id) =>
        string.IsNullOrEmpty(id) ? role : $"{role} '{id}'";

    private static void Fail(string message)
    {
        s_failureCount++;
        if (s_failures.Count < MaxReportedFailures)
            s_failures.Add(message);
    }

    private static void Warn(string message)
    {
        s_warningCount++;
        if (s_warnings.Count < MaxReportedFailures)
            s_warnings.Add(message);
    }

    private static string[] CopyActions(nint element)
    {
        if (AXUIElementCopyActionNames(element, out nint names) != 0 || names == 0) return [];
        long count = CFArrayGetCount(names);
        var result = new string[count];
        for (long i = 0; i < count; i++)
            result[i] = StringFromCF(CFArrayGetValueAtIndex(names, i)) ?? string.Empty;
        CFRelease(names);
        return result;
    }

    private static string? AttributeString(nint element, string name)
    {
        int error = CopyAttribute(element, name, out nint value);
        if (error != 0 || value == 0) return null;
        string? result = StringFromCF(value);
        CFRelease(value);
        return result;
    }

    private static nint CopyAttribute(nint element, string name)
    {
        CopyAttribute(element, name, out nint value);
        return value;
    }

    private static int CopyAttribute(nint element, string name, out nint value)
    {
        nint attribute = CreateCFString(name);
        int error = AXUIElementCopyAttributeValue(element, attribute, out value);
        CFRelease(attribute);
        if (error != 0) value = 0;
        return error;
    }

    private static string ErrorName(int error) => error switch
    {
        -25200 => "kAXErrorFailure",
        -25201 => "kAXErrorIllegalArgument",
        -25202 => "kAXErrorInvalidUIElement",
        -25203 => "kAXErrorInvalidUIElementObserver",
        -25204 => "kAXErrorCannotComplete",
        -25205 => "kAXErrorAttributeUnsupported",
        -25206 => "kAXErrorActionUnsupported",
        -25207 => "kAXErrorNotificationUnsupported",
        -25208 => "kAXErrorNotImplemented",
        -25209 => "kAXErrorNotificationAlreadyRegistered",
        -25210 => "kAXErrorNotificationNotRegistered",
        -25211 => "kAXErrorAPIDisabled",
        -25212 => "kAXErrorNoValue",
        -25213 => "kAXErrorParameterizedAttributeUnsupported",
        -25214 => "kAXErrorNotEnoughPrecision",
        _ => $"AXError {error}",
    };

    private static string? StringFromCF(nint value)
    {
        if (value == 0 || CFGetTypeID(value) != CFStringGetTypeID()) return null;

        // Long labels and identifiers are legal; grow until CFString converts.
        for (int size = 1024; size <= 1 << 20; size *= 2)
        {
            var buffer = new byte[size];
            fixed (byte* pointer = buffer)
            {
                if (CFStringGetCString(value, pointer, size, Utf8) != 0)
                    return Marshal.PtrToStringUTF8((nint)pointer);
            }
        }

        return null;
    }

    private static bool? BooleanAttribute(nint element, string name)
    {
        nint value = CopyAttribute(element, name);
        if (value == 0) return null;
        bool result = CFBooleanGetValue(value) != 0;
        CFRelease(value);
        return result;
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
        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(value) + 1];
        System.Text.Encoding.UTF8.GetBytes(value, bytes);
        fixed (byte* pointer = bytes)
            return CFStringCreateWithCString(0, pointer, Utf8);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CGPoint(double X, double Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CGSize(double Width, double Height);

    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint AXUIElementCreateApplication(int pid);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementCopyActionNames(nint element, out nint names);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CGEventCreateMouseEvent(nint source, int type, CGPoint position, int button);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CGEventCreateKeyboardEvent(nint source, ushort keyCode, byte keyDown);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CGEventPost(int tap, nint @event);
    [LibraryImport(AppServices)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AXUIElementPerformAction(nint element, nint action);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetPoint(nint value, int type, out CGPoint point);
    [LibraryImport(AppServices, EntryPoint = "AXValueGetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte AXValueGetSize(nint value, int type, out CGSize size);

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
    private static partial byte CFBooleanGetValue(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CFRelease(nint value);
    [LibraryImport(CoreFoundation)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint CFRetain(nint value);
}
