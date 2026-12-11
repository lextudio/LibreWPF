namespace ProGPU.Wpf.Interop;

/// <summary>
/// Accessibility role of one published element. The macOS bridge maps these onto
/// the concrete <c>NSAccessibility</c> role strings; other hosts may map them to
/// their own platform roles.
/// </summary>
public enum PortableAccessibilityRole
{
    Group,
    Button,
    StaticText,
    TextField,
    CheckBox,
    RadioButton,
    ComboBox,
    List,
    ListItem,
    Slider,
    ScrollBar,
    MenuItem,
    Link,
    Image,
    ProgressBar,
    TabGroup,
    TabItem,
    Tree,
    TreeItem,
    Table,
    Cell,
    ScrollArea,
    DisclosureTriangle,
    Header,
    Popover,
    Handle,
    Incrementor,
    PopUpButton,
    Grid,
    Toolbar,
    StatusBar,
    TitleBar,
    MenuBar,
    Menu,
}

/// <summary>The directions in which an element can scroll its content further.</summary>
[Flags]
public enum PortableAccessibilityScroll
{
    None = 0,
    Up = 1,
    Down = 2,
    Left = 4,
    Right = 8,
}

/// <summary>
/// Logical frame in root-content points, with a top-left origin (the portable
/// renderer and WPF convention). The host converts it to native screen coordinates.
/// </summary>
public readonly record struct PortableAccessibilityFrame(
    double X, double Y, double Width, double Height);

/// <summary>
/// One accessibility element published by a portable root.
/// <see cref="Id"/> must stay stable while the source element exists: assistive
/// clients and the native tree retain element identity. <see cref="ParentId"/> is
/// null for a direct child of the root. <see cref="Minimum"/> and <see cref="Maximum"/> are
/// null unless the element has a range value (a slider, a progress bar).
/// </summary>
public readonly record struct PortableAccessibilityNode(
    string Id,
    string? ParentId,
    PortableAccessibilityRole Role,
    string? Label,
    string? Value,
    PortableAccessibilityFrame Frame,
    bool Enabled = true,
    bool IsSecure = false,
    int SelectionStart = -1,
    int SelectionLength = 0,
    bool IsFocused = false,
    bool IsSelected = false,
    string? HelpText = null,
    int HeadingLevel = 0,
    int LiveSetting = 0,
    bool IsFocusable = false,
    bool? IsExpanded = null,
    bool IsEditable = false,
    string? LabelledBy = null,
    double? Minimum = null,
    double? Maximum = null,
    PortableAccessibilityScroll Scroll = PortableAccessibilityScroll.None);

/// <summary>
/// Live change notifications a provider publishes for an already-published element.
/// </summary>
public enum PortableAccessibilityNotification
{
    ValueChanged,
    FocusedElementChanged,
    SelectedChildrenChanged,
    LayoutChanged,
    RowExpanded,
    RowCollapsed,
    LiveRegionChanged,
    TitleChanged,
}

/// <summary>
/// Managed provider of a portable root's accessibility tree. Implementations are
/// called while a native accessibility client queries the host; they must marshal
/// to their owning UI thread rather than assuming the caller's thread or blocking.
/// </summary>
public interface IPortableAccessibilitySource
{
    /// <summary>Returns the complete current element list (flat, parent-linked).</summary>
    IReadOnlyList<PortableAccessibilityNode> CreateNodes();

    /// <summary>Performs the primary press/invoke action for one element.</summary>
    bool PerformPress(string id);

    /// <summary>Writes a new value (text field content) for one element.</summary>
    bool TrySetValue(string id, string value) => false;

    /// <summary>Asks the source element to take keyboard focus.</summary>
    bool TryRequestFocus(string id) => false;

    /// <summary>Increments a range-value element by its small change.</summary>
    bool TryIncrement(string id) => false;

    /// <summary>Decrements a range-value element by its small change.</summary>
    bool TryDecrement(string id) => false;

    /// <summary>Sets the value of a range-value element, limited to its range.</summary>
    bool TrySetRangeValue(string id, double value) => false;

    /// <summary>Scrolls the element's content by about a page in one direction.</summary>
    bool TryScroll(string id, PortableAccessibilityScroll direction) => false;

    /// <summary>Scrolls the element into view.</summary>
    bool TryBringIntoView(string id) => false;

    /// <summary>Selects or deselects a selection-item element.</summary>
    bool TrySetSelected(string id, bool selected) => false;

    /// <summary>Expands or collapses an expandable element.</summary>
    bool TrySetExpanded(string id, bool expanded) => false;

    /// <summary>
    /// Monotonic change revision. The host caches the last snapshot while this value
    /// is unchanged; property reads rebuild at most once per 250 ms, while structural
    /// reads (children/hit test) only rebuild when this value advances.
    /// </summary>
    long Revision { get; }

    /// <summary>
    /// Registers the sink that receives live change notifications for published
    /// elements. Null removes it. Implementations without live notifications keep
    /// the default no-op.
    /// </summary>
    void SetNotificationSink(Action<string, PortableAccessibilityNotification>? sink) { }
}
