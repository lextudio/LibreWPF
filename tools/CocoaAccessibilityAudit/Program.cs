using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CocoaAccessibilityAudit;

/// <summary>
/// Process-external accessibility audit. Connects to a running macOS application through the
/// same AX API VoiceOver consumes and checks the invariants an assistive client relies on:
/// element identity, parent links, labels, role actions, secure fields and frames.
/// Usage: CocoaAccessibilityAudit &lt;pid|process-name&gt; [--menus] [--tabs] [--context-menu] [--menu-bar] [--submenu <label>] [--tooltip <label>] [--strict] [--verbose]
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
    private static string? s_submenuLabel;
    private static bool s_submenuPressed;
    private static int s_elements;
    private static int s_maxDepth;

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(
                "usage: CocoaAccessibilityAudit <pid|process-name> [--menus] [--tabs] [--context-menu] [--menu-bar] [--submenu <label>] [--tooltip <label>] [--strict] [--verbose]");
            return 2;
        }

        bool auditMenus = args.Contains("--menus");
        bool strict = args.Contains("--strict");
        bool verbose = args.Contains("--verbose");
        bool allTabs = args.Contains("--tabs");
        bool contextMenu = args.Contains("--context-menu");
        bool menuBarPopups = args.Contains("--menu-bar");
        int submenuIndex = Array.IndexOf(args, "--submenu");
        s_submenuLabel = submenuIndex >= 0 && submenuIndex + 1 < args.Length ? args[submenuIndex + 1] : null;
        int tooltipIndex = Array.IndexOf(args, "--tooltip");
        string? tooltipLabel = tooltipIndex >= 0 && tooltipIndex + 1 < args.Length ? args[tooltipIndex + 1] : null;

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
        if (contextMenu || menuBarPopups || tooltipLabel != null)
            BringToFront(pid);
        if (allTabs)
            AuditTabs(windows, windowCount, verbose);
        if (contextMenu)
            AuditContextMenu(application, windowCount, verbose);
        if (s_submenuLabel != null && !menuBarPopups)
            Fail("--submenu needs --menu-bar (the item is looked up in the popups it opens)");
        if (menuBarPopups)
        {
            AuditMenuBar(application, windowCount, verbose);
            if (s_submenuLabel != null && !s_submenuPressed)
                Fail($"--submenu '{s_submenuLabel}': no open menu popup contained an item with that label");
        }
        if (tooltipLabel != null)
            AuditToolTip(application, tooltipLabel, verbose);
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
            // Every top-level item is pressed and must open a menu; a bar that holds a direct
            // command is not a valid target for this mode.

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
            AuditNestedSubmenu(application, after, windowsAfter, name, verbose);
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

    // Presses the menu item named by --submenu inside the popup that is already open, requires a
    // further popup window with an AXMenu of its own, audits it and closes it. The item is named
    // rather than detected: every AXMenuItem reports AXExpanded through AppKit's BOOL getter
    // fallback, so that attribute cannot tell a submenu parent from a command, and guessing
    // would press (run) a command.
    private static void AuditNestedSubmenu(nint application, nint windows, int windowCount, string parentName,
        bool verbose)
    {
        if (s_submenuLabel == null) return;
        nint nested = 0;
        for (int i = 0; i < windowCount && nested == 0; i++)
        {
            nint window = CFArrayGetValueAtIndex(windows, i);
            if (AttributeString(window, "AXSubrole") == "AXStandardWindow") continue;
            nested = FindMenuItemByLabel(window, s_submenuLabel, 0);
        }

        // Only the popup of the menu that holds the labelled item has it; other menus skip.
        if (nested == 0) return;
        try
        {
            string name = AttributeString(nested, "AXTitle") ?? AttributeString(nested, "AXDescription") ?? "?";
            int atPress = WindowCount(application);
            int menusBefore = CountMenuWindows(application);
            nint action = CreateCFString("AXPress");
            int error = AXUIElementPerformAction(nested, action);
            CFRelease(action);
            if (error != 0)
            {
                // The item was asked for by name, so failing to press it is a failure.
                Fail($"submenu '{parentName}' > '{name}' could not be pressed: {ErrorName(error)}");
                return;
            }

            s_submenuPressed = true;

            Thread.Sleep(1000);
            nint after = CopyAttribute(application, "AXWindows");
            int windowsAfter = after != 0 ? (int)CFArrayGetCount(after) : 0;
            if (windowsAfter <= atPress)
            {
                Fail($"submenu '{parentName}' > '{name}' did not open a popup window");
                if (after != 0) CFRelease(after);
                return;
            }

            Console.Error.WriteLine($"[audit] submenu '{parentName}' > '{name}' opened (windows {atPress} -> {windowsAfter})");
            s_ids.Clear();
            int menus = 0;
            for (int i = 0; i < windowsAfter; i++)
            {
                nint window = CFArrayGetValueAtIndex(after, i);
                if (ReleaseIfFound(FindFirstRole(window, "AXMenu", 0))) menus++;
                AuditElement(window, depth: 0, requireFrame: true, verbose);
            }

            // The parent popup's AXMenu was already there; the new popup needs one of its own.
            if (menus <= menusBefore)
                Fail($"submenu '{parentName}' > '{name}': nested popup has no AXMenu of its own " +
                     $"(menu windows {menusBefore} -> {menus})");
            CFRelease(after);
            nint toggle = CreateCFString("AXPress");
            _ = AXUIElementPerformAction(nested, toggle);
            CFRelease(toggle);
            Thread.Sleep(800);
        }
        finally
        {
            CFRelease(nested);
        }
    }

    private static nint FindMenuItemByLabel(nint element, string label, int depth)
    {
        if (element == 0 || depth > MaxDepth) return 0;
        if (AttributeString(element, "AXRole") == "AXMenuItem" &&
            (AttributeString(element, "AXDescription") ?? AttributeString(element, "AXTitle")) == label)
        {
            CFRetain(element);
            return element;
        }

        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return 0;
        nint found = 0;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count && found == 0; i++)
            found = FindMenuItemByLabel(CFArrayGetValueAtIndex(children, i), label, depth + 1);
        CFRelease(children);
        return found;
    }

    // Hovers the first button with the given label (switching tabs to find it if needed) with a
    // real pointer, requires a tooltip popup window, audits every window, then moves away and
    // warns if the tooltip stays.
    private static void AuditToolTip(nint application, string label, bool verbose)
    {
        nint button = FindButtonByLabel(application, label);
        if (button == 0)
        {
            Fail($"tooltip: no AXButton labelled '{label}' in the main window or any tab");
            return;
        }

        CGPoint position = default;
        CGSize size = default;
        bool framed = TryGetPosition(button, out position) && TryGetSize(button, out size);
        CFRelease(button);
        if (!framed)
        {
            Fail($"tooltip: '{label}' has no frame");
            return;
        }

        var center = new CGPoint(position.X + size.Width / 2, position.Y + size.Height / 2);
        var away = new CGPoint(position.X + size.Width / 2, position.Y - 40);
        int atHover = WindowCount(application);
        MouseEvent(5, away, 0);
        Thread.Sleep(300);
        MouseEvent(5, center, 0);
        Thread.Sleep(150);
        MouseEvent(5, new CGPoint(center.X + 1, center.Y + 1), 0);
        Thread.Sleep(2200);

        nint after = CopyAttribute(application, "AXWindows");
        int windowsAfter = after != 0 ? (int)CFArrayGetCount(after) : 0;
        if (windowsAfter <= atHover)
        {
            Fail($"tooltip: hovering '{label}' did not open a popup window");
            CaptureScreenshot("tooltip-missing");
            if (after != 0) CFRelease(after);
            return;
        }

        Console.Error.WriteLine($"[audit] tooltip for '{label}' opened (windows {atHover} -> {windowsAfter})");
        s_ids.Clear();
        bool sawText = false;
        for (int i = 0; i < windowsAfter; i++)
        {
            nint window = CFArrayGetValueAtIndex(after, i);
            if (AttributeString(window, "AXSubrole") != "AXStandardWindow")
                sawText |= ReleaseIfFound(FindFirstRole(window, "AXStaticText", 0));
            AuditElement(window, depth: 0, requireFrame: true, verbose);
        }

        if (!sawText) Fail($"tooltip for '{label}': popup exposes no AXStaticText");
        CFRelease(after);

        MouseEvent(5, away, 0);
        Thread.Sleep(1500);
        if (WindowCount(application) > atHover)
            Warn($"tooltip for '{label}': popup still present after the pointer left");
    }

    private static nint FindButtonByLabel(nint application, string label)
    {
        nint found = FindLabelledButtonInMainWindow(application, label);
        if (found != 0) return found;

        // Not on the current page: try each tab until the button shows up.
        nint tabGroup = FindInMainWindow(application, "AXTabGroup");
        if (tabGroup == 0) return 0;
        nint children = CopyAttribute(tabGroup, "AXChildren");
        if (children != 0)
        {
            long count = CFArrayGetCount(children);
            for (long i = 0; i < count && found == 0; i++)
            {
                nint tab = CFArrayGetValueAtIndex(children, i);
                if (AttributeString(tab, "AXRole") != "AXRadioButton") continue;
                nint action = CreateCFString("AXPress");
                _ = AXUIElementPerformAction(tab, action);
                CFRelease(action);
                Thread.Sleep(700);
                found = FindLabelledButtonInMainWindow(application, label);
            }

            CFRelease(children);
        }

        CFRelease(tabGroup);
        return found;
    }

    private static nint FindLabelledButtonInMainWindow(nint application, string label)
    {
        nint main = FindInMainWindow(application, "AXWindow");
        if (main == 0) return 0;
        nint found = FindButton(main, label, 0);
        CFRelease(main);
        return found;
    }

    private static nint FindButton(nint element, string label, int depth)
    {
        if (element == 0 || depth > MaxDepth) return 0;
        if (AttributeString(element, "AXRole") == "AXButton" &&
            (AttributeString(element, "AXDescription") ?? AttributeString(element, "AXTitle")) == label)
        {
            CFRetain(element);
            return element;
        }

        nint children = CopyAttribute(element, "AXChildren");
        if (children == 0) return 0;
        nint found = 0;
        long count = CFArrayGetCount(children);
        for (long i = 0; i < count && found == 0; i++)
            found = FindButton(CFArrayGetValueAtIndex(children, i), label, depth + 1);
        CFRelease(children);
        return found;
    }

    // Pointer and key events go to whatever is on screen, so an interactive mode first makes the
    // audited process frontmost; without it events hit another application's window.
    private static void BringToFront(int pid)
    {
        try
        {
            using var process = Process.Start("osascript",
                ["-e", $"tell application \"System Events\" to set frontmost of (first process whose unix id is {pid}) to true"]);
            if (process == null || !process.WaitForExit(5000) || process.ExitCode != 0)
            {
                // Typically System Events lacks the Accessibility permission; the events that
                // follow would hit whatever window is in front, so say so up front.
                Warn("could not bring the app to the front (osascript failed or timed out); " +
                     "later 'did not open a popup' failures may be caused by that");
                return;
            }

            Thread.Sleep(700);
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"[audit] could not bring the app to the front: {exception.Message}");
        }
    }

    // Optional diagnostic: when AUDIT_SHOT_DIR is set, a failed popup expectation saves the screen
    // so the cause (wrong tab, pointer position, nothing rendered) can be seen afterwards.
    private static void CaptureScreenshot(string name)
    {
        string? directory = Environment.GetEnvironmentVariable("AUDIT_SHOT_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        try
        {
            using var process = Process.Start("screencapture", ["-x", Path.Combine(directory, name + ".png")]);
            process?.WaitForExit(5000);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"[audit] screenshot failed: {exception.Message}");
        }
    }

    private static bool ReleaseIfFound(nint element)
    {
        if (element == 0) return false;
        CFRelease(element);
        return true;
    }

    private static int CountMenuWindows(nint application)
    {
        nint windows = CopyAttribute(application, "AXWindows");
        if (windows == 0) return 0;
        int menus = 0;
        long count = CFArrayGetCount(windows);
        for (long i = 0; i < count; i++)
        {
            if (ReleaseIfFound(FindFirstRole(CFArrayGetValueAtIndex(windows, i), "AXMenu", 0))) menus++;
        }

        CFRelease(windows);
        return menus;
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
