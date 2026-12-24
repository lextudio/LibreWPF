// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.ComponentModel;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Automation.ProGPU;

/// <summary>
/// Builds the portable accessibility snapshot from WPF's own
/// <see cref="AutomationPeer"/> tree. Walks the realised visual tree, takes each
/// element's peer when it publishes one, and stops at leaf controls so template
/// parts are not republished. Frames are content-relative DIPs; the host converts
/// them to native screen coordinates.
/// </summary>
public sealed class PortableAccessibilityPeerSource : IPortableAccessibilitySource, IDisposable
{

    private static readonly HashSet<AutomationControlType> s_leafTypes =
    [
        AutomationControlType.Button,
        AutomationControlType.CheckBox,
        AutomationControlType.RadioButton,
        AutomationControlType.Edit,
        AutomationControlType.Text,
        AutomationControlType.Image,
        AutomationControlType.Slider,
        AutomationControlType.ScrollBar,
        AutomationControlType.ProgressBar,
        AutomationControlType.Hyperlink,
    ];

    private readonly FrameworkElement _root;
    private readonly ConditionalWeakTable<FrameworkElement, IdHolder> _ids = new();
    private readonly Dictionary<string, FrameworkElement> _elements = new(StringComparer.Ordinal);
    private readonly Dictionary<FrameworkElement, string> _idsByElement = new();
    private readonly Dictionary<FrameworkElement, CollectionSubscription> _collectionSubscriptions = new();
    private readonly Dictionary<ComboBox, EventHandler> _dropDownSubscriptions = new();
    private readonly Dictionary<FrameworkElement, DependencyPropertyDescriptor> _nameDescriptors = new();
    private readonly Dictionary<FrameworkElement, EventHandler> _nameHandlers = new();
    private readonly Dictionary<FrameworkElement, (DependencyPropertyDescriptor Descriptor, EventHandler Handler)>
        _titleSourceSubscriptions = new();
    private readonly Dictionary<FrameworkElement, string?> _lastTitles = new();
    private readonly HashSet<FrameworkElement> _pendingLayoutNotifications = new();

    private readonly record struct CollectionSubscription(
        INotifyCollectionChanged Collection, NotifyCollectionChangedEventHandler Handler);
    private Action<string, PortableAccessibilityNotification>? _notificationSink;
    private long _revision;
    private long _lastLayoutRevision;
    private long _lastNotifyRefresh;
    // A client has read the tree. Until then no notification has a reader, so none is worth a walk; live regions are always announced.
    private volatile bool _nodesRead;
    private DispatcherTimer? _layoutTrailingTimer;
    private DispatcherTimer? _detachedElementsTimer;
    private bool _disposed;
    // Process-wide so ids stay unique across the main window and its popup roots.
    private static int s_nextId;

    public PortableAccessibilityPeerSource(FrameworkElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        _root.AddHandler(TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(OnTextChanged), handledEventsToo: true);
        _root.AddHandler(ToggleButton.CheckedEvent,
            new RoutedEventHandler(OnToggleChanged), handledEventsToo: true);
        _root.AddHandler(ToggleButton.UncheckedEvent,
            new RoutedEventHandler(OnToggleChanged), handledEventsToo: true);
        _root.AddHandler(Selector.SelectionChangedEvent,
            new SelectionChangedEventHandler(OnSelectionChanged), handledEventsToo: true);
        _root.AddHandler(RangeBase.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>(OnRangeValueChanged), handledEventsToo: true);
        _root.AddHandler(Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);
        _root.AddHandler(Expander.ExpandedEvent,
            new RoutedEventHandler(OnExpanded), handledEventsToo: true);
        _root.AddHandler(Expander.CollapsedEvent,
            new RoutedEventHandler(OnCollapsed), handledEventsToo: true);
        _root.LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>Element whose content coordinates the published frames use.</summary>
    public FrameworkElement Root => _root;

    public IReadOnlyList<PortableAccessibilityNode> CreateNodes()
    {
        if (_disposed) return [];
        _nodesRead = true;
        // A native host normally calls back on the app's main thread, but an
        // in-process client (or any other thread) can reach the provider
        // off-thread. Marshal rather than returning an empty tree.
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return [];
            try { return dispatcher.Invoke(CreateNodesCore); }
            catch (TaskCanceledException) { return []; }
            catch (InvalidOperationException) { return []; }
        }
        return CreateNodesCore();
    }

    private IReadOnlyList<PortableAccessibilityNode> CreateNodesCore()
    {
        var nodes = new List<PortableAccessibilityNode>();
        _elements.Clear();
        _visitedNodes = 0;
        FrameworkElement? focused = ResolveFocusedElement();
        Walk(_root, parentId: null, nodes, depth: 0, focused);
        PruneStaleElements();
        return nodes;
    }

    public bool PerformPress(string id)
    {
        if (_disposed) return false;
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            try { return dispatcher.Invoke(() => PerformPressCore(id)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return PerformPressCore(id);
    }

    public void SetNotificationSink(Action<string, PortableAccessibilityNotification>? sink)
    {
        if (_disposed) return;
        _notificationSink = sink;
    }

    public long Revision => Interlocked.Read(ref _revision);

    private void BumpRevision() => Interlocked.Increment(ref _revision);

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        // Layout fires on every pass; at most one revision bump per 250 ms keeps
        // the native snapshot's structural refresh bound without per-frame rebuilds.
        // A trailing timer guarantees the final pass of a burst still bumps.
        long now = Environment.TickCount64;
        if (now - _lastLayoutRevision < 250)
        {
            ScheduleLayoutTrailingBump();
            return;
        }

        _lastLayoutRevision = now;
        BumpRevision();
        ScheduleForgetDetachedElements();
    }

    // The source keeps every published element, with a name subscription that a static map of the property
    // descriptor holds, until the next CreateNodes. Nobody asks for nodes while no assistive client is attached,
    // so a closed document or dialog page stayed in memory with all it references (in OpenDevelop a closed 10 MB
    // editor document). Elements that have left the root's tree are therefore forgotten soon after a layout pass,
    // at most once a second.
    private void ScheduleForgetDetachedElements()
    {
        if (_detachedElementsTimer != null || _idsByElement.Count == 0) return;
        _detachedElementsTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, _root.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _detachedElementsTimer.Tick += OnDetachedElementsTick;
        _detachedElementsTimer.Start();
    }

    private void OnDetachedElementsTick(object? sender, EventArgs e)
    {
        StopDetachedElementsTimer();
        ForgetDetachedElements();
    }

    private void StopDetachedElementsTimer()
    {
        if (_detachedElementsTimer == null) return;
        _detachedElementsTimer.Stop();
        _detachedElementsTimer.Tick -= OnDetachedElementsTick;
        _detachedElementsTimer = null;
    }

    /// <summary>How many elements the source keeps a reference to, for tests.</summary>
    internal int TrackedElementCount => _idsByElement.Count;

    /// <summary>
    /// Drops the published elements that no longer belong to the root, with their subscriptions. An element that comes
    /// back is published and subscribed again by the next <see cref="CreateNodes"/>.
    /// </summary>
    internal void ForgetDetachedElements()
    {
        if (_disposed) return;
        List<FrameworkElement>? detached = null;
        foreach (var entry in _idsByElement)
        {
            FrameworkElement element = entry.Key;
            if (!BelongsToRoot(element))
                (detached ??= []).Add(element);
        }
        if (detached == null) return;
        foreach (FrameworkElement element in detached)
        {
            if (_idsByElement.TryGetValue(element, out string? id) &&
                _elements.TryGetValue(id, out FrameworkElement? published) && ReferenceEquals(published, element))
                _elements.Remove(id);
            _pendingLayoutNotifications.Remove(element);
            Forget(element);
        }
    }

    /// <summary>
    /// Whether the element still hangs below the root. The content of a popup (an open drop-down, whose items are
    /// published under their ComboBox) is in a visual tree of its own, so where the visual parent ends the logical one
    /// is followed: the content of a Popup has the Popup as its logical parent whether it is open or not.
    /// </summary>
    internal bool BelongsToRoot(DependencyObject element)
    {
        for (DependencyObject? current = element; current != null;)
        {
            if (ReferenceEquals(current, _root)) return true;
            DependencyObject? logicalParent = LogicalTreeHelper.GetParent(current);
            if (logicalParent is Popup)
            {
                current = logicalParent;
                continue;
            }
            DependencyObject? visualParent = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : null;
            current = visualParent ?? logicalParent;
        }
        return false;
    }

    private void ScheduleLayoutTrailingBump()
    {
        if (_layoutTrailingTimer != null) return;
        _layoutTrailingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _layoutTrailingTimer.Tick += OnLayoutTrailingTick;
        _layoutTrailingTimer.Start();
    }

    private void OnLayoutTrailingTick(object? sender, EventArgs e)
    {
        if (_layoutTrailingTimer != null)
        {
            _layoutTrailingTimer.Stop();
            _layoutTrailingTimer.Tick -= OnLayoutTrailingTick;
            _layoutTrailingTimer = null;
        }

        _lastLayoutRevision = Environment.TickCount64;
        BumpRevision();
        ScheduleForgetDetachedElements();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notificationSink = null;
        _root.RemoveHandler(TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(OnTextChanged));
        _root.RemoveHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnToggleChanged));
        _root.RemoveHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnToggleChanged));
        _root.RemoveHandler(Selector.SelectionChangedEvent,
            new SelectionChangedEventHandler(OnSelectionChanged));
        _root.RemoveHandler(RangeBase.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>(OnRangeValueChanged));
        _root.RemoveHandler(Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus));
        _root.RemoveHandler(Expander.ExpandedEvent, new RoutedEventHandler(OnExpanded));
        _root.RemoveHandler(Expander.CollapsedEvent, new RoutedEventHandler(OnCollapsed));
        _root.LayoutUpdated -= OnLayoutUpdated;
        _pendingLayoutNotifications.Clear();
        if (_layoutTrailingTimer != null)
        {
            _layoutTrailingTimer.Stop();
            _layoutTrailingTimer.Tick -= OnLayoutTrailingTick;
            _layoutTrailingTimer = null;
        }
        StopDetachedElementsTimer();
        foreach (var entry in _collectionSubscriptions.Values)
        {
            entry.Collection.CollectionChanged -= entry.Handler;
        }
        _collectionSubscriptions.Clear();
        foreach (var entry in _dropDownSubscriptions)
        {
            entry.Key.DropDownOpened -= entry.Value;
            entry.Key.DropDownClosed -= entry.Value;
        }
        _dropDownSubscriptions.Clear();
        foreach (var entry in _nameDescriptors)
        {
            if (_nameHandlers.TryGetValue(entry.Key, out var nameHandler))
                entry.Value.RemoveValueChanged(entry.Key, nameHandler);
        }
        _nameDescriptors.Clear();
        _nameHandlers.Clear();
        foreach (var entry in _titleSourceSubscriptions)
        {
            entry.Value.Descriptor.RemoveValueChanged(entry.Key, entry.Value.Handler);
        }
        _titleSourceSubscriptions.Clear();
        _lastTitles.Clear();
        _elements.Clear();
        _idsByElement.Clear();
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        BumpRevision();
        NotifyFromSource(e.OriginalSource, PortableAccessibilityNotification.ValueChanged);
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        BumpRevision();
        NotifyFromSource(e.OriginalSource, PortableAccessibilityNotification.ValueChanged);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        BumpRevision();
        NotifyFromSource(e.OriginalSource, PortableAccessibilityNotification.SelectedChildrenChanged);
    }

    private void OnRangeValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        BumpRevision();
        NotifyFromSource(e.OriginalSource, PortableAccessibilityNotification.ValueChanged);
    }

    private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        BumpRevision();
        NotifyElement(e.NewFocus as DependencyObject, PortableAccessibilityNotification.FocusedElementChanged);
    }

    // AppKit drops AXRowExpanded/Collapsed for non-row roles, so the disclosure
    // state change is published as a value change (the reference implementation
    // posts both); AXExpanded carries the new state.
    private void OnExpanded(object sender, RoutedEventArgs e)
    {
        BumpRevision();
        NotifyFromSource(e.OriginalSource, PortableAccessibilityNotification.ValueChanged);
    }

    private void OnCollapsed(object sender, RoutedEventArgs e)
    {
        BumpRevision();
        NotifyFromSource(e.OriginalSource, PortableAccessibilityNotification.ValueChanged);
    }

    private void NotifyFromSource(object? source, PortableAccessibilityNotification notification) =>
        NotifyElement(source as DependencyObject, notification);

    private void NotifyElement(DependencyObject? element, PortableAccessibilityNotification notification)
    {
        Action<string, PortableAccessibilityNotification>? sink = _notificationSink;
        if (sink == null || _disposed) return;
        bool refreshed = false;
        while (element != null)
        {
            if (element is FrameworkElement frameworkElement)
            {
                if (!_idsByElement.TryGetValue(frameworkElement, out string? id))
                {
                    // A newly realised element may not be in the last snapshot yet;
                    // force one walk so its focus/value event is not dropped. Only
                    // publishable elements can appear, and the forced walk is
                    // throttled so repeated events from hidden/template elements
                    // cannot thrash the tree.
                    if (!refreshed &&
                        (_nodesRead || AutomationProperties.GetLiveSetting(frameworkElement) != AutomationLiveSetting.Off) &&
                        IsPublishable(frameworkElement) &&
                        Environment.TickCount64 - _lastNotifyRefresh >= 250)
                    {
                        refreshed = true;
                        CreateNodesCore();
                        // From the end: a walk that takes longer than the limit would otherwise run again for every event.
                        _lastNotifyRefresh = Environment.TickCount64;
                        _idsByElement.TryGetValue(frameworkElement, out id);
                    }
                }

                if (!string.IsNullOrEmpty(id))
                {
                    sink(id, notification);
                    if (notification == PortableAccessibilityNotification.ValueChanged &&
                        AutomationProperties.GetLiveSetting(frameworkElement) != AutomationLiveSetting.Off)
                    {
                        sink(id, PortableAccessibilityNotification.LiveRegionChanged);
                    }
                    return;
                }
            }
            element = element is Visual or Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
    }

    public bool TrySetValue(string id, string value)
    {
        if (_disposed) return false;
        if (!_root.Dispatcher.CheckAccess())
        {
            if (_root.Dispatcher.HasShutdownStarted || _root.Dispatcher.HasShutdownFinished) return false;
            try { return _root.Dispatcher.Invoke(() => TrySetValueCore(id, value)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return TrySetValueCore(id, value);
    }

    private bool TrySetValueCore(string id, string value)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        switch (element)
        {
            case TextBox textBox:
                textBox.Text = value;
                BumpRevision();
                return true;
            case PasswordBox passwordBox:
                passwordBox.Password = value;
                BumpRevision();
                return true;
            default:
                return false;
        }
    }

    public bool TryBringIntoView(string id)
    {
        if (_disposed) return false;
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            try { return dispatcher.Invoke(() => TryBringIntoViewCore(id)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return TryBringIntoViewCore(id);
    }

    private bool TryBringIntoViewCore(string id)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        element.BringIntoView();
        BumpRevision();
        return true;
    }

    public bool TryIncrement(string id) => !_disposed && ApplyRangeChange(id, +1);

    public bool TryDecrement(string id) => !_disposed && ApplyRangeChange(id, -1);

    private bool ApplyRangeChange(string id, int direction)
    {
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            try { return dispatcher.Invoke(() => ApplyRangeChangeCore(id, direction)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return ApplyRangeChangeCore(id, direction);
    }

    private bool ApplyRangeChangeCore(string id, int direction)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer?.GetPattern(PatternInterface.RangeValue) is not IRangeValueProvider range || range.IsReadOnly)
            return false;
        double value = range.Value + direction * range.SmallChange;
        value = Math.Clamp(value, range.Minimum, range.Maximum);
        range.SetValue(value);
        BumpRevision();
        return true;
    }

    public bool TrySetRangeValue(string id, double value) => Invoke(() =>
    {
        if (double.IsNaN(value) || !_elements.TryGetValue(id, out var element)) return false;
        if (UIElementAutomationPeer.CreatePeerForElement(element)?.GetPattern(PatternInterface.RangeValue)
            is not IRangeValueProvider range || range.IsReadOnly || !element.IsEnabled)
            return false;
        range.SetValue(Math.Clamp(value, range.Minimum, range.Maximum));
        BumpRevision();
        return true;
    });

    public bool TryScroll(string id, PortableAccessibilityScroll direction) => Invoke(() =>
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer?.GetPattern(PatternInterface.Scroll) is not IScrollProvider scroll ||
            (ReadScroll(peer) & direction) == 0)
            return false;
        (ScrollAmount horizontal, ScrollAmount vertical) = direction switch
        {
            PortableAccessibilityScroll.Up => (ScrollAmount.NoAmount, ScrollAmount.LargeDecrement),
            PortableAccessibilityScroll.Down => (ScrollAmount.NoAmount, ScrollAmount.LargeIncrement),
            PortableAccessibilityScroll.Left => (ScrollAmount.LargeDecrement, ScrollAmount.NoAmount),
            PortableAccessibilityScroll.Right => (ScrollAmount.LargeIncrement, ScrollAmount.NoAmount),
            _ => (ScrollAmount.NoAmount, ScrollAmount.NoAmount),
        };
        scroll.Scroll(horizontal, vertical);
        BumpRevision();
        return true;
    });

    // Runs an action of a client on the root's thread.
    private bool Invoke(Func<bool> action)
    {
        if (_disposed) return false;
        Dispatcher dispatcher = _root.Dispatcher;
        if (dispatcher.CheckAccess()) return action();
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
        try { return dispatcher.Invoke(action); }
        catch (TaskCanceledException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static PortableAccessibilityScroll ReadScroll(AutomationPeer peer)
    {
        if (peer.GetPattern(PatternInterface.Scroll) is not IScrollProvider scroll)
            return PortableAccessibilityScroll.None;
        var directions = PortableAccessibilityScroll.None;
        if (scroll.VerticallyScrollable)
        {
            if (scroll.VerticalScrollPercent > 0) directions |= PortableAccessibilityScroll.Up;
            if (scroll.VerticalScrollPercent < 100) directions |= PortableAccessibilityScroll.Down;
        }
        if (scroll.HorizontallyScrollable)
        {
            if (scroll.HorizontalScrollPercent > 0) directions |= PortableAccessibilityScroll.Left;
            if (scroll.HorizontalScrollPercent < 100) directions |= PortableAccessibilityScroll.Right;
        }
        return directions;
    }

    public bool TryRequestFocus(string id)
    {
        if (_disposed) return false;
        if (!_root.Dispatcher.CheckAccess())
        {
            if (_root.Dispatcher.HasShutdownStarted || _root.Dispatcher.HasShutdownFinished) return false;
            try { return _root.Dispatcher.Invoke(() => TryRequestFocusCore(id)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return TryRequestFocusCore(id);
    }

    private bool TryRequestFocusCore(string id)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        return element.Focus() || element.IsKeyboardFocused;
    }

    private bool PerformPressCore(string id)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        if (element is TabItem tabItem)
        {
            tabItem.IsSelected = true;
            return tabItem.IsSelected;
        }
        // The peer of an item's container has no patterns; those belong to the item's own peer.
        if (element is ListBoxItem listItem && ItemsControl.ItemsControlFromItemContainer(listItem) is Selector selector)
            return PressListItem(listItem, selector);
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer == null) return false;
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
        {
            invoke.Invoke();
            return true;
        }
        if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
        {
            toggle.Toggle();
            return true;
        }
        if (peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider item)
        {
            item.Select();
            return true;
        }
        if (peer.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
        {
            bool expanding = expand.ExpandCollapseState != ExpandCollapseState.Expanded;
            if (expanding) expand.Expand();
            else expand.Collapse();
            // An unloaded ComboBox cannot open; report failure instead of a false success.
            return element is not ComboBox comboBox || comboBox.IsDropDownOpen == expanding;
        }
        return false;
    }

    // As a click on the item does.
    private bool PressListItem(ListBoxItem item, Selector selector)
    {
        if (!item.IsEnabled) return false;
        switch (selector)
        {
            case ComboBox comboBox when item is ComboBoxItem comboBoxItem:
                comboBox.NotifyComboBoxItemMouseUp(comboBoxItem);
                break;
            case ListBox { SelectionMode: SelectionMode.Multiple }:
                item.IsSelected = !item.IsSelected;
                break;
            case ListBox { SelectionMode: SelectionMode.Extended } listBox:
                listBox.SelectionChange.SelectJustThisItem(listBox.ItemInfoFromContainer(item), assumeInItemsCollection: true);
                break;
            default:
                item.IsSelected = true;
                break;
        }
        BumpRevision();
        return true;
    }

    /// <summary>Test seam: number of layout notifications queued for the next flush.</summary>
    internal int PendingLayoutNotificationCount => _pendingLayoutNotifications.Count;

    private void QueueLayoutNotification(FrameworkElement element)
    {
        if (_disposed) return;
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            // A foreign-thread collection must not mutate the pending set that the
            // dispatcher flush enumerates; marshal first.
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            try { dispatcher.BeginInvoke(DispatcherPriority.Normal, () => QueueLayoutNotification(element)); }
            catch (InvalidOperationException) { }
            return;
        }

        // Structural readers see the change immediately (the headless contract
        // asserts this), while the notification below waits for layout.
        BumpRevision();
        // Containers are realised during layout. Notifying immediately would
        // publish the pre-layout tree and no later notification would follow,
        // so coalesce to one post-layout notification per changed element.
        if (!_pendingLayoutNotifications.Add(element)) return;
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Loaded, FlushLayoutNotifications);
        }
        catch (InvalidOperationException)
        {
            _pendingLayoutNotifications.Remove(element);
        }
    }

    private void FlushLayoutNotifications()
    {
        if (_disposed || _pendingLayoutNotifications.Count == 0) return;
        FrameworkElement[] pending = [.. _pendingLayoutNotifications];
        _pendingLayoutNotifications.Clear();
        // The revision becomes visible only once the containers exist, so a host
        // caching by revision cannot serve the pre-layout tree for this notification.
        BumpRevision();
        foreach (FrameworkElement element in pending)
        {
            try
            {
                NotifyElement(element, PortableAccessibilityNotification.LayoutChanged);
            }
            catch (Exception exception)
            {
                // One failed sink must not drop the remaining elements' notifications.
                System.Diagnostics.Trace.TraceError(
                    "Portable accessibility layout notification failed: " + exception);
            }
        }
    }

    private void SubscribeTitleSource(FrameworkElement element)
    {
        if (_titleSourceSubscriptions.ContainsKey(element)) return;
        DependencyProperty? property = element switch
        {
            TextBlock => TextBlock.TextProperty,
            ContentControl => ContentControl.ContentProperty,
            _ => null,
        };
        if (property == null) return;

        var descriptor = DependencyPropertyDescriptor.FromProperty(property, element.GetType());
        if (descriptor == null) return;
        EventHandler handler = (_, _) => NotifyContentTitleChanged(element);
        descriptor.AddValueChanged(element, handler);
        _titleSourceSubscriptions[element] = (descriptor, handler);
    }

    private void NotifyNameChanged(FrameworkElement element)
    {
        if (_disposed) return;
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer != null) _lastTitles[element] = PeerName(peer, element);
        BumpRevision();
        NotifyPublishedElement(element, PortableAccessibilityNotification.TitleChanged);
    }

    private void NotifyContentTitleChanged(FrameworkElement element)
    {
        if (_disposed) return;
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer == null) return;
        string? title = PeerName(peer, element);
        if (_lastTitles.TryGetValue(element, out string? previous) && previous == title) return;
        _lastTitles[element] = title;
        BumpRevision();
        NotifyPublishedElement(element, PortableAccessibilityNotification.TitleChanged);
    }

    private void NotifyPublishedElement(
        FrameworkElement element, PortableAccessibilityNotification notification)
    {
        Action<string, PortableAccessibilityNotification>? sink = _notificationSink;
        if (sink == null || _disposed) return;
        if (!_idsByElement.TryGetValue(element, out string? id)) return;
        sink(id, notification);
        // The usual live region is a text that changes. The LiveRegionChanged event that an application raises for it reaches
        // UI Automation clients only.
        if (notification == PortableAccessibilityNotification.TitleChanged &&
            AutomationProperties.GetLiveSetting(element) != AutomationLiveSetting.Off)
            sink(id, PortableAccessibilityNotification.LiveRegionChanged);
    }

    private void SubscribeNameChange(FrameworkElement element)
    {
        if (_nameHandlers.ContainsKey(element)) return;
        var descriptor = DependencyPropertyDescriptor.FromProperty(
            AutomationProperties.NameProperty, element.GetType());
        if (descriptor == null) return;
        EventHandler handler = (_, _) => NotifyNameChanged(element);
        descriptor.AddValueChanged(element, handler);
        _nameDescriptors[element] = descriptor;
        _nameHandlers[element] = handler;
    }

    private void SubscribeDropDown(FrameworkElement element)
    {
        if (element is not ComboBox comboBox || _dropDownSubscriptions.ContainsKey(comboBox)) return;
        EventHandler handler = (_, _) =>
        {
            // Containers are realised during the next layout pass; the immediate
            // notification would publish an empty popup and never fire again.
            QueueLayoutNotification(comboBox);
        };
        comboBox.DropDownOpened += handler;
        comboBox.DropDownClosed += handler;
        _dropDownSubscriptions[comboBox] = handler;
    }

    private void PruneStaleElements()
    {
        var live = new HashSet<FrameworkElement>(_elements.Values);
        List<FrameworkElement>? stale = null;
        foreach (var entry in _idsByElement)
        {
            if (!live.Contains(entry.Key)) (stale ??= []).Add(entry.Key);
        }
        if (stale == null) return;
        foreach (var element in stale)
            Forget(element);
    }

    private void Forget(FrameworkElement element)
    {
        _idsByElement.Remove(element);
        if (_collectionSubscriptions.Remove(element, out var subscription))
        {
            subscription.Collection.CollectionChanged -= subscription.Handler;
        }
        if (element is ComboBox comboBox &&
            _dropDownSubscriptions.Remove(comboBox, out EventHandler? dropDownHandler))
        {
            comboBox.DropDownOpened -= dropDownHandler;
            comboBox.DropDownClosed -= dropDownHandler;
        }
        if (_nameDescriptors.Remove(element, out var nameDescriptor))
        {
            if (_nameHandlers.Remove(element, out var nameHandler))
                nameDescriptor.RemoveValueChanged(element, nameHandler);
        }
        if (_titleSourceSubscriptions.Remove(element, out var titleSource))
        {
            titleSource.Descriptor.RemoveValueChanged(element, titleSource.Handler);
        }
        _lastTitles.Remove(element);
    }

    private static bool IsPublishable(FrameworkElement element) =>
        element.Visibility == Visibility.Visible &&
        element.RenderSize.Width > 0 && element.RenderSize.Height > 0 &&
        UIElementAutomationPeer.CreatePeerForElement(element) is not null;

    private FrameworkElement? ResolveFocusedElement()
    {
        if (FocusManager.GetFocusedElement(_root) is not DependencyObject focused) return null;
        for (DependencyObject? current = focused; current != null;
             current = current is Visual or Visual3D
                 ? VisualTreeHelper.GetParent(current)
                 : LogicalTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement element &&
                UIElementAutomationPeer.CreatePeerForElement(element) is not null)
                return element;
        }
        return null;
    }

    private void Walk(UIElement element, string? parentId, List<PortableAccessibilityNode> nodes,
        int depth, FrameworkElement? focusedElement)
    {
        if (depth > 64 || nodes.Count >= MaxNodes || ++_visitedNodes > MaxVisitedNodes) return;
        if (element is not FrameworkElement frameworkElement)
        {
            WalkChildren(element, parentId, nodes, depth + 1, focusedElement);
            return;
        }
        // Control chrome (template parts) is not a source element, but content
        // generated by a DataTemplate has TemplatedParent == ContentPresenter and
        // must be published: its buttons/text are real accessibility children.
        if (frameworkElement.TemplatedParent is { } templatedParent &&
            templatedParent is not ContentPresenter)
        {
            WalkChildren(element, parentId, nodes, depth + 1, focusedElement);
            return;
        }
        if (frameworkElement.Visibility != Visibility.Visible) return;
        if (frameworkElement.RenderSize.Width <= 0 || frameworkElement.RenderSize.Height <= 0) return;
        if (!TryGetFrame(frameworkElement, out PortableAccessibilityFrame frame))
        {
            WalkChildren(element, parentId, nodes, depth + 1, focusedElement);
            return;
        }

        if (IsDecorativePart(frameworkElement))
        {
            WalkChildren(element, parentId, nodes, depth + 1, focusedElement);
            return;
        }

        string? nodeId = null;
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(frameworkElement);
        if (peer != null)
        {
            nodeId = GetId(frameworkElement);
            _elements[nodeId] = frameworkElement;
            _idsByElement[frameworkElement] = nodeId;
            SubscribeCollection(frameworkElement);
            SubscribeDropDown(frameworkElement);
            SubscribeNameChange(frameworkElement);
            SubscribeTitleSource(frameworkElement);
            _lastTitles[frameworkElement] = PeerName(peer, frameworkElement);
            var range = peer.GetPattern(PatternInterface.RangeValue) as IRangeValueProvider;
            nodes.Add(new PortableAccessibilityNode(
                nodeId,
                parentId,
                MapRole(peer, frameworkElement),
                PeerName(peer, frameworkElement),
                ReadValue(peer),
                frame,
                peer.IsEnabled(),
                frameworkElement is PasswordBox,
                ReadSelectionStart(frameworkElement),
                ReadSelectionLength(frameworkElement),
                frameworkElement.IsKeyboardFocused || ReferenceEquals(focusedElement, frameworkElement),
                IsSelectedElement(frameworkElement) || IsSelectedPeer(peer),
                HelpTextOrNull(frameworkElement),
                (int)peer.GetHeadingLevel(),
                (int)AutomationProperties.GetLiveSetting(frameworkElement),
                frameworkElement.Focusable,
                ReadExpanded(frameworkElement),
                IsEditable: frameworkElement is ComboBox { IsEditable: true },
                LabelledBy: AutomationProperties.GetLabeledBy(frameworkElement) is FrameworkElement label &&
                            IsPublishable(label)
                    ? GetId(label)
                    : null,
                Minimum: range?.Minimum,
                Maximum: range?.Maximum,
                Scroll: ReadScroll(peer)));
            if (s_leafTypes.Contains(peer.GetAutomationControlType())) return;
        }

        // An open ComboBox popup lives in a separate presentation source; publish its
        // items under the combo so VoiceOver can reach the options it just opened.
        if (frameworkElement is ComboBox { IsDropDownOpen: true } comboBox &&
            comboBox.Template?.FindName("PART_Popup", comboBox) is Popup { Child: UIElement popupChild })
        {
            Walk(popupChild, nodeId, nodes, depth + 1, focusedElement);
        }

        WalkChildren(element, nodeId ?? parentId, nodes, depth + 1, focusedElement);
    }

    // Template parts that render as empty buttons (calendar cells awaiting content, the
    // DataGrid filler/row header) carry no meaning; publishing them yields unnamed buttons.
    private static bool IsDecorativePart(FrameworkElement element) => element switch
    {
        DataGridColumnHeader { Name: "PART_FillerColumnHeader" } => true,
        DataGridRowHeader { Content: null } => true,
        GridViewColumnHeader { Role: GridViewColumnHeaderRole.Padding } => true,
        CalendarButton { Content: null or "" } => true,
        CalendarDayButton { Content: null or "" } => true,
        _ => false,
    };

    private void WalkChildren(UIElement element, string? parentId,
        List<PortableAccessibilityNode> nodes, int depth, FrameworkElement? focusedElement)
    {
        int count = VisualTreeHelper.GetChildrenCount(element);
        // The header row of a GridView keeps its headers in reverse visual order; read them
        // left to right like they appear.
        if (element is GridViewHeaderRowPresenter && count > 1)
        {
            var ordered = new List<(double X, UIElement Child)>(count);
            for (int i = 0; i < count; i++)
            {
                if (VisualTreeHelper.GetChild(element, i) is not UIElement child) continue;
                double x = double.MaxValue;
                try { x = child.TranslatePoint(new Point(0, 0), element).X; }
                catch (InvalidOperationException) { }
                ordered.Add((x, child));
            }
            ordered.Sort(static (l, r) => l.X.CompareTo(r.X));
            foreach (var (_, child) in ordered)
                Walk(child, parentId, nodes, depth, focusedElement);
            return;
        }

        // Panel visual children are ordered by ZIndex (a selected tab moves last); assistive
        // clients read in logical order, so walk the panel's own child order instead.
        if (element is Panel panel && panel.Children.Count == count)
        {
            UIElementCollection logical = panel.Children;
            for (int i = 0; i < logical.Count; i++)
            {
                if (logical[i] is { } child)
                    Walk(child, parentId, nodes, depth, focusedElement);
            }
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(element, i) is UIElement child)
                Walk(child, parentId, nodes, depth, focusedElement);
        }
    }

    private bool TryGetFrame(FrameworkElement element, out PortableAccessibilityFrame frame)
    {
        try
        {
            GeneralTransform transform = element.TransformToAncestor(_root);
            Rect bounds = transform.TransformBounds(new Rect(element.RenderSize));
            frame = new PortableAccessibilityFrame(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            return true;
        }
        catch (InvalidOperationException)
        {
            // A popup is in another presentation source and cannot transform to the root
            // directly; translate through screen coordinates instead.
            if (PresentationSource.FromVisual(element) is { } source)
            {
                try
                {
                    PresentationSource? rootSource = PresentationSource.FromVisual(_root);
                    double rootScaleX = Math.Max(
                        rootSource?.CompositionTarget?.TransformToDevice.M11 ?? 1.0, 1e-6);
                    double rootScaleY = Math.Max(
                        rootSource?.CompositionTarget?.TransformToDevice.M22 ?? 1.0, 1e-6);
                    double elementScaleX = Math.Max(
                        source.CompositionTarget?.TransformToDevice.M11 ?? 1.0, 1e-6);
                    double elementScaleY = Math.Max(
                        source.CompositionTarget?.TransformToDevice.M22 ?? 1.0, 1e-6);
                    // The size on the screen, since the popup's content may be scaled (the phone
                    // hosts carry the device scale as a transform).
                    Point origin = element.PointToScreen(new Point(0, 0));
                    Point corner = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
                    frame = FrameFromScreen(
                        origin,
                        _root.PointToScreen(new Point(0, 0)),
                        new Size(Math.Abs(corner.X - origin.X) / elementScaleX,
                            Math.Abs(corner.Y - origin.Y) / elementScaleY),
                        elementScaleX,
                        elementScaleY,
                        rootScaleX,
                        rootScaleY);
                    return true;
                }
                catch (InvalidOperationException)
                {
                }
            }
            frame = default;
            return false;
        }
    }

    /// <summary>
    /// Converts a popup element's device-pixel origin to root DIPs. Both origins are device
    /// pixels, so the difference is scaled once by the root's device transform.
    /// </summary>
    internal static PortableAccessibilityFrame FrameFromScreen(
        Point elementOrigin, Point rootOrigin, Size size,
        double elementScaleX, double elementScaleY, double rootScaleX, double rootScaleY) =>
        new((elementOrigin.X - rootOrigin.X) / rootScaleX,
            (elementOrigin.Y - rootOrigin.Y) / rootScaleY,
            size.Width * elementScaleX / rootScaleX,
            size.Height * elementScaleY / rootScaleY);

    internal static PortableAccessibilityRole MapRoleForTest(
        AutomationPeer peer, FrameworkElement element) => MapRole(peer, element);

    private string GetId(FrameworkElement element) =>
        _ids.GetValue(element, _ => new IdHolder($"ax{Interlocked.Increment(ref s_nextId)}")).Id;

    private static PortableAccessibilityRole MapRole(AutomationPeer peer, FrameworkElement element)
    {
        // ComboBox items and context menus are popup menus to assistive clients.
        if (element is ComboBoxItem) return PortableAccessibilityRole.MenuItem;
        if (element is ContextMenu) return PortableAccessibilityRole.Menu;
        // A MenuItem's submenu is hosted by its popup's root, which is not a ContextMenu.
        if (element is { Parent: Popup { TemplatedParent: MenuItem } }) return PortableAccessibilityRole.Menu;
        // The wrapper peer reports Custom; a tab header is a selectable tab to clients.
        if (element is TabItem) return PortableAccessibilityRole.TabItem;

        if (peer.GetHeadingLevel() != AutomationHeadingLevel.None)
            return PortableAccessibilityRole.Header;
        return MapRole(peer.GetAutomationControlType(), element);
    }

    private static string? HelpTextOrNull(FrameworkElement element)
    {
        string help = AutomationProperties.GetHelpText(element);
        return string.IsNullOrWhiteSpace(help) ? null : help;
    }

    private static PortableAccessibilityRole MapRole(AutomationControlType type, FrameworkElement element) =>
        type switch
        {
            AutomationControlType.Button => PortableAccessibilityRole.Button,
            AutomationControlType.Text => PortableAccessibilityRole.StaticText,
            AutomationControlType.Edit => PortableAccessibilityRole.TextField,
            AutomationControlType.CheckBox => PortableAccessibilityRole.CheckBox,
            AutomationControlType.RadioButton => PortableAccessibilityRole.RadioButton,
            AutomationControlType.ComboBox => PortableAccessibilityRole.ComboBox,
            AutomationControlType.List => PortableAccessibilityRole.List,
            AutomationControlType.ListItem => PortableAccessibilityRole.ListItem,
            AutomationControlType.DataItem => PortableAccessibilityRole.Cell,
            AutomationControlType.Slider => PortableAccessibilityRole.Slider,
            AutomationControlType.ScrollBar => PortableAccessibilityRole.ScrollBar,
            AutomationControlType.MenuItem => PortableAccessibilityRole.MenuItem,
            AutomationControlType.Menu => PortableAccessibilityRole.MenuBar,
            AutomationControlType.MenuBar => PortableAccessibilityRole.MenuBar,
            AutomationControlType.Hyperlink => PortableAccessibilityRole.Link,
            AutomationControlType.Image => PortableAccessibilityRole.Image,
            AutomationControlType.ProgressBar => PortableAccessibilityRole.ProgressBar,
            AutomationControlType.Spinner => PortableAccessibilityRole.Incrementor,
            AutomationControlType.Tab => PortableAccessibilityRole.TabGroup,
            AutomationControlType.TabItem => PortableAccessibilityRole.TabItem,
            AutomationControlType.Tree => PortableAccessibilityRole.Tree,
            AutomationControlType.TreeItem => PortableAccessibilityRole.TreeItem,
            AutomationControlType.DataGrid => PortableAccessibilityRole.Table,
            AutomationControlType.Table => PortableAccessibilityRole.Table,
            AutomationControlType.Document => PortableAccessibilityRole.StaticText,
            AutomationControlType.SplitButton => PortableAccessibilityRole.PopUpButton,
            AutomationControlType.ToolBar => PortableAccessibilityRole.Toolbar,
            AutomationControlType.ToolTip => PortableAccessibilityRole.Popover,
            AutomationControlType.Thumb => PortableAccessibilityRole.Handle,
            AutomationControlType.Header => PortableAccessibilityRole.Header,
            AutomationControlType.HeaderItem => PortableAccessibilityRole.Button,
            AutomationControlType.Calendar => PortableAccessibilityRole.Grid,
            AutomationControlType.StatusBar => PortableAccessibilityRole.StatusBar,
            AutomationControlType.TitleBar => PortableAccessibilityRole.TitleBar,
            AutomationControlType.Pane => PortableAccessibilityRole.Group,
            _ when element is Expander => PortableAccessibilityRole.DisclosureTriangle,
            _ => element is TextBlock ? PortableAccessibilityRole.StaticText : PortableAccessibilityRole.Group,
        };

    private void SubscribeCollection(FrameworkElement element)
    {
        if (_disposed || element is not ItemsControl { Items: INotifyCollectionChanged collection })
            return;
        if (_collectionSubscriptions.TryGetValue(element, out var previous))
        {
            if (ReferenceEquals(previous.Collection, collection)) return;
            previous.Collection.CollectionChanged -= previous.Handler;
        }

        NotifyCollectionChangedEventHandler handler = (_, _) => QueueLayoutNotification(element);
        collection.CollectionChanged += handler;
        _collectionSubscriptions[element] = new CollectionSubscription(collection, handler);
    }

    private static bool? ReadExpanded(FrameworkElement element) => element switch
    {
        Expander expander => expander.IsExpanded,
        TreeViewItem treeItem => treeItem.IsExpanded,
        ComboBox comboBox => comboBox.IsDropDownOpen,
        _ => null,
    };

    public bool TrySetExpanded(string id, bool expanded)
    {
        if (_disposed) return false;
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            try { return dispatcher.Invoke(() => TrySetExpandedCore(id, expanded)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return TrySetExpandedCore(id, expanded);
    }

    private bool TrySetExpandedCore(string id, bool expanded)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        switch (element)
        {
            case Expander expander:
                expander.IsExpanded = expanded;
                BumpRevision();
                return true;
            case TreeViewItem treeItem:
                treeItem.IsExpanded = expanded;
                BumpRevision();
                return true;
        }
        // ComboBox also lands here: Expand() opens the drop-down, whose DropDownOpened handler
        // bumps the revision and notifies, so no separate ComboBox branch is needed.
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer?.GetPattern(PatternInterface.ExpandCollapse) is not IExpandCollapseProvider provider) return false;
        if (expanded) provider.Expand();
        else provider.Collapse();
        if (element is ComboBox comboBox)
        {
            // A loaded combo opens synchronously and its DropDown event bumps the revision.
            // An unloaded one cannot open, so report failure rather than claiming success.
            return comboBox.IsDropDownOpen == expanded;
        }
        BumpRevision();
        return true;
    }

    private static bool IsSelectedPeer(AutomationPeer peer) =>
        peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider item && item.IsSelected;

    private static bool IsSelectedElement(FrameworkElement element) => element switch
    {
        ListBoxItem listBoxItem => listBoxItem.IsSelected,
        TreeViewItem treeViewItem => treeViewItem.IsSelected,
        DataGridCell dataGridCell => dataGridCell.IsSelected,
        TabItem tabItem => tabItem.IsSelected,
        _ => false,
    };

    public bool TrySetSelected(string id, bool selected)
    {
        if (_disposed) return false;
        Dispatcher dispatcher = _root.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            try { return dispatcher.Invoke(() => TrySetSelectedCore(id, selected)); }
            catch (TaskCanceledException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        return TrySetSelectedCore(id, selected);
    }

    private bool TrySetSelectedCore(string id, bool selected)
    {
        if (!_elements.TryGetValue(id, out var element)) return false;
        switch (element)
        {
            case ListBoxItem listBoxItem:
                listBoxItem.IsSelected = selected;
                BumpRevision();
                return true;
            case TreeViewItem treeViewItem:
                treeViewItem.IsSelected = selected;
                BumpRevision();
                return true;
            case DataGridCell dataGridCell:
                dataGridCell.IsSelected = selected;
                BumpRevision();
                return true;
            case TabItem tabItem:
                // A tab group always keeps one tab selected; deselecting is not a request
                // an assistive client can make.
                if (!selected) return false;
                tabItem.IsSelected = true;
                BumpRevision();
                return tabItem.IsSelected;
        }
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
        if (peer?.GetPattern(PatternInterface.SelectionItem) is not ISelectionItemProvider item) return false;
        if (selected) item.Select();
        else item.RemoveFromSelection();
        BumpRevision();
        return true;
    }

    private static int ReadSelectionStart(FrameworkElement element) =>
        element is TextBox textBox ? textBox.SelectionStart : -1;

    private static int ReadSelectionLength(FrameworkElement element) =>
        element is TextBox textBox ? textBox.SelectionLength : 0;

    private static string? NameOrNull(string name) =>
        string.IsNullOrWhiteSpace(name) ? null : name;

    private static string? PeerName(AutomationPeer peer, FrameworkElement element)
    {
        string? name = NameOrNull(IsAccessTextContent(element) ? StripAccessKey(peer.GetName()) : peer.GetName());
        // An item without a name of its own is called by its ToString, which is the name of its class
        // unless overridden: no name then, so that a client reads the item's text instead.
        if (name != null && element.DataContext is { } item && name == item.GetType().ToString()) name = null;
        // A button whose content is not just text (an icon and a word) has no name, and its content is not published.
        return name ?? (element is ButtonBase ? ContentText(element) : null);
    }

    private static string? ContentText(FrameworkElement element)
    {
        var texts = new List<string>();
        Collect(element, 0);
        return texts.Count == 0 ? null : string.Join(", ", texts);

        void Collect(DependencyObject parent, int depth)
        {
            if (depth > 16) return;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is UIElement { Visibility: not Visibility.Visible }) continue;
                // The glyphs of an icon font are no text.
                if (child is TextBlock { Text: { } text } && !string.IsNullOrWhiteSpace(text) &&
                    !text.AsSpan().ContainsAnyInRange('\uE000', '\uF8FF'))
                    texts.Add(text.Trim());
                else
                    Collect(child, depth + 1);
            }
        }
    }

    private static bool IsAccessTextContent(FrameworkElement element) =>
        element is AccessText ||
        (element is TextBlock && VisualTreeHelper.GetParent(element) is AccessText);

    /// <summary>
    /// Removes the access-key marker the way AccessText renders it: a single underscore
    /// marks the next character and disappears, a doubled underscore is a literal one.
    /// </summary>
    internal static string StripAccessKey(string text)
    {
        if (text.IndexOf('_') < 0) return text;
        var builder = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '_') { builder.Append(text[i]); continue; }
            if (i + 1 < text.Length && text[i + 1] == '_') { builder.Append('_'); i++; }
        }
        return builder.ToString();
    }

    private static string? ReadValue(AutomationPeer peer)
    {
        if (peer.GetPattern(PatternInterface.Value) is IValueProvider value) return value.Value;
        if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
            return toggle.ToggleState == ToggleState.On ? "on" : "off";
        if (peer.GetPattern(PatternInterface.RangeValue) is IRangeValueProvider range)
            return range.Value.ToString(CultureInfo.InvariantCulture);
        return null;
    }

    private const int MaxNodes = 2000;
    private const int MaxVisitedNodes = 20000;
    private int _visitedNodes;

    private sealed class IdHolder(string id)
    {
        internal string Id { get; } = id;
    }
}
