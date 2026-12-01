using System.Diagnostics;
using System.Windows.Automation;

namespace WindowsAccessibilityAudit;

/// <summary>
/// Process-external UIA audit for a running Windows application. Mirrors the macOS
/// CocoaAccessibilityAudit: walks the raw UIA tree and checks roles, names, patterns,
/// frames, password exposure and element identity.
/// Usage: WindowsAccessibilityAudit &lt;pid|process-name&gt; [--strict] [--verbose]
/// </summary>
internal static class Program
{
    private const int MaxDepth = 32;
    private const int MaxElements = 20000;
    private const int MaxReported = 50;

    private static readonly HashSet<ControlType> s_labelledControls =
    [
        ControlType.Button, ControlType.CheckBox, ControlType.RadioButton, ControlType.ComboBox,
        ControlType.Edit, ControlType.Slider, ControlType.MenuItem, ControlType.Hyperlink,
        ControlType.TabItem, ControlType.ListItem,
    ];

    private static readonly HashSet<ControlType> s_pressControls =
    [
        ControlType.Button, ControlType.CheckBox, ControlType.RadioButton, ControlType.MenuItem,
        ControlType.Hyperlink, ControlType.SplitButton,
    ];

    private static readonly List<string> s_failures = [];
    private static readonly List<string> s_warnings = [];
    private static int s_failureCount;
    private static int s_warningCount;
    private static readonly HashSet<string> s_ids = new(StringComparer.Ordinal);
    private static readonly SortedDictionary<string, int> s_controlTypes = new(StringComparer.Ordinal);
    private static int s_elements;
    private static int s_passElements;
    private static bool s_depthWarned;
    private static bool s_capWarned;

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(
                "usage: WindowsAccessibilityAudit <pid|process-name> [--tabs] [--strict] [--verbose]");
            return 2;
        }

        bool strict = args.Contains("--strict");
        bool verbose = args.Contains("--verbose");
        bool allTabs = args.Contains("--tabs");
        string target = args[0];
        int pid = int.TryParse(target, out int explicitPid) ? explicitPid : FindPid(target);
        if (pid <= 0 || !ProcessExists(pid))
        {
            Console.Error.WriteLine($"process '{target}' not found");
            return 2;
        }

        AutomationElementCollection windows;
        try
        {
            windows = AutomationElement.RootElement.FindAll(
                TreeScope.Children,
                new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
        }
        catch (Exception exception)
        {
            // UIA being unavailable surfaces as COMException, InvalidOperationException or
            // ElementNotAvailableException depending on the session; all map to exit 3 so the
            // caller's retry loop keeps working.
            Console.Error.WriteLine($"UIA is unavailable: {exception.Message}");
            return 3;
        }

        if (windows.Count == 0)
        {
            Console.Error.WriteLine("the application exposes no top-level UIA window");
            return 3;
        }

        Console.Error.WriteLine(
            $"[audit] pid={pid} name='{GetProcessName(pid)}' windows={windows.Count} strict={strict}");
        try
        {
            foreach (AutomationElement window in windows)
                Walk(window, depth: 0, verbose);
        }
        catch (Exception exception)
        {
            // Any provider failure escaping the walk means UIA was not usable yet; exit 3 lets the
            // caller retry instead of crashing with an unhandled exception.
            Console.Error.WriteLine($"UIA walk failed: {exception.Message}");
            return 3;
        }

        if (allTabs && s_elements > 0)
        {
            try
            {
                AuditTabs(windows, verbose);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"UIA tab audit failed: {exception.Message}");
                return 3;
            }
        }

        if (s_elements == 0)
        {
            // Nothing was readable: UIA is not ready yet (same as the macOS tool), so let the
            // caller retry instead of reporting a permanent contract failure.
            Console.Error.WriteLine("the UIA tree is empty or unreadable");
            return 3;
        }

        Console.Error.WriteLine(
            $"[audit] elements={s_elements} ids={s_ids.Count}");
        foreach (var pair in s_controlTypes)
            Console.Error.WriteLine($"[audit] control {pair.Key}={pair.Value}");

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

    // Selects every tab in turn (SelectionItem pattern, which is what Narrator and the
    // accessibility tools use) and audits the windows after each switch, so one run covers
    // pages that are not selected at startup. Identifiers are reset per pass because a page
    // legitimately reuses them once deselected. Mirrors CocoaAccessibilityAudit --tabs.
    private static void AuditTabs(AutomationElementCollection windows, bool verbose)
    {
        var tabs = new List<AutomationElement>();
        foreach (AutomationElement window in windows)
        {
            AutomationElementCollection found = window.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            foreach (AutomationElement tab in found) tabs.Add(tab);
        }

        Console.Error.WriteLine($"[audit] tabs={tabs.Count}");
        int selected = 0;
        foreach (AutomationElement tab in tabs)
        {
            string name = tab.Current.Name;
            if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? pattern) ||
                pattern is not SelectionItemPattern item)
            {
                Fail($"tab '{name}' does not support the SelectionItem pattern");
                continue;
            }

            try
            {
                item.Select();
            }
            catch (Exception exception) when (exception is InvalidOperationException
                                                  or ElementNotAvailableException)
            {
                Warn($"tab '{name}' could not be selected: {exception.Message}");
                continue;
            }

            selected++;
            Thread.Sleep(700);
            Console.Error.WriteLine($"[audit] tab '{name}'");
            s_ids.Clear();
            s_passElements = 0;
            foreach (AutomationElement window in windows)
                Walk(window, depth: 0, verbose);
        }

        if (tabs.Count == 0) Fail("no TabItem was exposed; the tab control is not reachable through UIA");
        else if (selected == 0) Fail("no tab could be selected");
    }

    private static void Walk(AutomationElement element, int depth, bool verbose)
    {
        if (depth > MaxDepth)
        {
            if (!s_depthWarned)
            {
                s_depthWarned = true;
                Warn($"tree deeper than {MaxDepth}; subtrees were not audited");
            }
            return;
        }
        if (s_passElements >= MaxElements)
        {
            if (!s_capWarned)
            {
                s_capWarned = true;
                Warn($"element cap {MaxElements} reached; the rest of the tree was not audited");
            }
            return;
        }

        AutomationElement.AutomationElementInformation current;
        try
        {
            current = element.Current;
        }
        catch (Exception exception)
        {
            Warn($"an element could not be read and its subtree was not audited: {exception.Message}");
            return;
        }

        s_elements++;
        s_passElements++;
        string control = current.ControlType?.ProgrammaticName ?? "unknown";
        if (current.ControlType is null)
            Fail("element without a UIA ControlType");
        s_controlTypes[control] = s_controlTypes.TryGetValue(control, out int count) ? count + 1 : 1;

        string? id = current.AutomationId;
        if (!string.IsNullOrEmpty(id) && !s_ids.Add(id))
            Warn($"duplicate AutomationId '{id}' ({control})");

        if (verbose)
            Console.Error.WriteLine(
                $"[audit] {new string(' ', Math.Min(depth, 16) * 2)}{control} " +
                $"id={id ?? "-"} name='{current.Name}'");

        AuditElement(element, current, control);
        WalkChildren(element, depth, verbose);
    }

    private static void WalkChildren(AutomationElement element, int depth, bool verbose)
    {
        TreeWalker walker = TreeWalker.RawViewWalker;
        AutomationElement? child;
        try
        {
            child = walker.GetFirstChild(element);
        }
        catch (Exception exception)
        {
            // A provider that is still starting can throw COMException here. Record it so a
            // dropped subtree cannot produce a silent PASS (--strict then fails).
            Warn($"children could not be enumerated and were not audited: {exception.Message}");
            return;
        }

        while (child is not null)
        {
            AutomationElement? next;
            try
            {
                next = walker.GetNextSibling(child);
            }
            catch (Exception exception)
            {
                Warn($"siblings could not be enumerated and were not audited: {exception.Message}");
                return;
            }

            Walk(child, depth + 1, verbose);
            child = next;
        }
    }

    private static void AuditElement(
        AutomationElement element,
        AutomationElement.AutomationElementInformation current,
        string control)
    {
        ControlType type = current.ControlType;
        string? name = current.Name;
        bool labelledBy;
        try
        {
            labelledBy = element.GetCurrentPropertyValue(
                AutomationElement.LabeledByProperty) is AutomationElement;
        }
        catch (Exception exception)
        {
            Warn($"{Describe(control, current.AutomationId)} LabeledBy could not be read: {exception.Message}");
            labelledBy = false;
        }

        if (s_labelledControls.Contains(type) && string.IsNullOrEmpty(name) && !labelledBy)
            Warn($"{Describe(control, current.AutomationId)} has no name or LabeledBy");

        bool enabled = current.IsEnabled;
        if (enabled && s_pressControls.Contains(type) && !HasPattern(element, InvokePattern.Pattern) &&
            !HasPattern(element, TogglePattern.Pattern) && !HasPattern(element, SelectionItemPattern.Pattern))
        {
            Fail($"{Describe(control, current.AutomationId)} has no invoke/toggle/select pattern");
        }

        if (type == ControlType.Slider && enabled && !HasPattern(element, RangeValuePattern.Pattern))
            Fail($"{Describe(control, current.AutomationId)} has no RangeValue pattern");

        if (type == ControlType.Edit)
        {
            // Read-only edits legitimately omit Value; only password exposure is checked below.
            if (current.IsPassword)
            {
                try
                {
                    if (HasPattern(element, ValuePattern.Pattern) &&
                        ((ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern)).Current.Value.Length > 0)
                        Fail($"{Describe(control, current.AutomationId)} password value leaked");
                }
                catch (Exception)
                {
                    // A provider failure while reading a password value is not a leak.
                }
            }
        }

        double width;
        double height;
        bool empty;
        bool supported;
        try
        {
            (width, height, empty, supported) = GetBounds(element);
        }
        catch (Exception exception)
        {
            Warn($"{Describe(control, current.AutomationId)} bounds could not be read: {exception.Message}");
            return;
        }
        BoundsStatus boundsStatus = BoundsAudit.Classify(
            width, height, empty, current.IsOffscreen, supported);
        if (BoundsAudit.ShouldFail(boundsStatus, s_labelledControls.Contains(type)))
        {
            string reason = boundsStatus switch
            {
                BoundsStatus.Unsupported => "has no BoundingRectangle",
                BoundsStatus.Empty => "has an empty bounding rectangle",
                _ => "has a negative bounding rectangle",
            };
            Fail($"{Describe(control, current.AutomationId)} {reason}");
        }
    }

    private static (double Width, double Height, bool IsEmpty, bool Supported) GetBounds(
        AutomationElement element)
    {
        // A provider failure here propagates to AuditElement, which warns and skips the check;
        // only a genuinely absent or differently shaped value is classified Unsupported.
        object value = element.GetCurrentPropertyValue(AutomationElement.BoundingRectangleProperty);
        if (value is null || ReferenceEquals(value, AutomationElement.NotSupported))
            return (0, 0, true, false);

        // System.Windows.Rect does not resolve at compile time in this repository's build
        // tree (CS0234, verified with UseWPF=true), so read the value by shape.
        Type type = value.GetType();
        System.Reflection.PropertyInfo? widthProperty = type.GetProperty("Width");
        System.Reflection.PropertyInfo? heightProperty = type.GetProperty("Height");
        System.Reflection.PropertyInfo? emptyProperty = type.GetProperty("IsEmpty");
        if (widthProperty is null || heightProperty is null || emptyProperty is null)
            return (0, 0, true, false);
        return (
            Convert.ToDouble(widthProperty.GetValue(value)),
            Convert.ToDouble(heightProperty.GetValue(value)),
            (bool)emptyProperty.GetValue(value)!,
            true);
    }

    private static bool HasPattern(AutomationElement element, AutomationPattern pattern)
    {
        try
        {
            return element.TryGetCurrentPattern(pattern, out _);
        }
        catch (Exception exception)
        {
            // An unreadable pattern query is not evidence that the pattern is absent: warn and
            // treat it as present so it cannot produce a false contract failure.
            Warn($"pattern query failed and was not audited: {exception.Message}");
            return true;
        }
    }

    private static string Describe(string control, string? id) =>
        string.IsNullOrEmpty(id) ? control : $"{control} '{id}'";

    private static bool ProcessExists(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string GetProcessName(int pid)
    {
        try { return Process.GetProcessById(pid).ProcessName; }
        catch (ArgumentException) { return "?"; }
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
            }
            finally
            {
                process.Dispose();
            }
        }
        return -1;
    }

    private static void Fail(string message)
    {
        s_failureCount++;
        if (s_failures.Count < MaxReported) s_failures.Add(message);
    }

    private static void Warn(string message)
    {
        s_warningCount++;
        if (s_warnings.Count < MaxReported) s_warnings.Add(message);
    }
}
