// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows.Platform.MacOS
{
    /// <summary>
    /// Which standard macOS menu a top-level menu item is. Without a role (None) only the English headers Edit, Window and
    /// Help are recognised, so a program whose menu is translated sets the role.
    /// </summary>
    public enum MacMenuRole
    {
        None = 0,

        /// <summary>The Edit menu: with no items of its own it gets Undo, Redo, Cut, Copy, Paste and Select All.</summary>
        Edit = 1,

        /// <summary>The Window menu: macOS adds Minimize, Zoom and the window list.</summary>
        Window = 2,

        /// <summary>The Help menu: macOS adds its search field.</summary>
        Help = 3,
    }

    /// <summary>
    /// Opt-in native macOS menu bar for an ordinary WPF <see cref="Menu"/> (see
    /// docs/macos-window-integration.md section 4.6). On macOS a menu with
    /// <see cref="UsesNativeMenuBarProperty"/> becomes the application menu bar and collapses in the
    /// window; on other platforms the property has no effect and the menu stays where it is.
    /// </summary>
    public static class MacMenu
    {
        private const int QuitId = -1;
        private const int AboutId = -2;

        /// <summary>Makes this menu the application menu bar on macOS.</summary>
        public static readonly DependencyProperty UsesNativeMenuBarProperty =
            DependencyProperty.RegisterAttached(
                "UsesNativeMenuBar",
                typeof(bool),
                typeof(MacMenu),
                new PropertyMetadata(false, OnUsesNativeMenuBarChanged));

        /// <summary>The standard menu role of a top-level menu item. Set it when the header is translated.</summary>
        public static readonly DependencyProperty RoleProperty =
            DependencyProperty.RegisterAttached(
                "Role",
                typeof(MacMenuRole),
                typeof(MacMenu),
                new PropertyMetadata(MacMenuRole.None, (d, e) => ScheduleApplicationRebuild()));

        private static readonly DependencyPropertyKey s_isNativeMenuBarActivePropertyKey =
            DependencyProperty.RegisterAttachedReadOnly(
                "IsNativeMenuBarActive",
                typeof(bool),
                typeof(MacMenu),
                new PropertyMetadata(false));

        /// <summary>Whether this menu is the one currently installed as the application menu bar.</summary>
        public static readonly DependencyProperty IsNativeMenuBarActiveProperty =
            s_isNativeMenuBarActivePropertyKey.DependencyProperty;

        private static readonly List<Menu> s_registered = new List<Menu>();
        private static readonly Dictionary<Menu, MenuWatch> s_watches = new Dictionary<Menu, MenuWatch>();
        private static readonly ObservableCollection<MenuItem> s_applicationMenuItems = new ObservableCollection<MenuItem>();
        private static MenuWatch s_applicationItemsWatch;
        private static MenuWatch s_dockWatch;
        private static ICommand s_aboutCommand;
        private static Menu s_dockMenu;
        private static Menu s_installed;
        private static bool s_nativeInstalled;
        private static DispatcherOperation s_pendingRebuild;

        static MacMenu()
        {
            s_applicationItemsWatch = new MenuWatch(s_applicationMenuItems, ScheduleApplicationRebuild);
            s_applicationItemsWatch.Attach();
        }

        /// <summary>The name used by the generated About, Hide and Quit items; defaults to the entry assembly name.</summary>
        public static string ApplicationName { get; set; }

        public static MacMenuRole GetRole(MenuItem item) => (MacMenuRole)ValidateItem(item).GetValue(RoleProperty);

        public static void SetRole(MenuItem item, MacMenuRole value) => ValidateItem(item).SetValue(RoleProperty, value);

        /// <summary>
        /// The command run by "About &lt;app&gt;". Without one the standard About panel is shown with the
        /// application name, version and copyright of the entry assembly.
        /// </summary>
        public static ICommand AboutCommand
        {
            get => s_aboutCommand;
            set
            {
                s_aboutCommand = value;
                ScheduleApplicationRebuild();
            }
        }

        /// <summary>Items added to the application menu after About (for example Preferences).</summary>
        public static ObservableCollection<MenuItem> ApplicationMenuItems => s_applicationMenuItems;

        /// <summary>The menu shown from the Dock icon.</summary>
        public static Menu DockMenu
        {
            get => s_dockMenu;
            set
            {
                s_dockWatch?.Detach();
                s_dockWatch = null;
                s_dockMenu = value;
                if (value != null)
                {
                    s_dockWatch = new MenuWatch(value.Items, ScheduleApplicationRebuild);
                    s_dockWatch.Attach();
                }

                ScheduleApplicationRebuild();
            }
        }

        public static bool GetUsesNativeMenuBar(Menu menu) => (bool)ValidateMenu(menu).GetValue(UsesNativeMenuBarProperty);

        public static void SetUsesNativeMenuBar(Menu menu, bool value) => ValidateMenu(menu).SetValue(UsesNativeMenuBarProperty, value);

        public static bool GetIsNativeMenuBarActive(Menu menu) => (bool)ValidateMenu(menu).GetValue(IsNativeMenuBarActiveProperty);

        /// <summary>Rebuilds the installed menu bar now (for example after a header or gesture changed).</summary>
        public static void Refresh()
        {
            s_pendingRebuild?.Abort();
            s_pendingRebuild = null;
            Rebuild();
        }

        private static MenuItem ValidateItem(MenuItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            return item;
        }

        private static Menu ValidateMenu(Menu menu)
        {
            ArgumentNullException.ThrowIfNull(menu);
            return menu;
        }

        private static void OnUsesNativeMenuBarChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Menu menu)
            {
                return;
            }

            if ((bool)e.NewValue)
            {
                menu.Loaded += OnMenuLoaded;
                menu.Unloaded += OnMenuUnloaded;
                if (menu.IsLoaded)
                {
                    Register(menu);
                }
            }
            else
            {
                menu.Loaded -= OnMenuLoaded;
                menu.Unloaded -= OnMenuUnloaded;
                Unregister(menu);
            }
        }

        private static void OnMenuLoaded(object sender, RoutedEventArgs e) => Register((Menu)sender);

        private static void OnMenuUnloaded(object sender, RoutedEventArgs e) => Unregister((Menu)sender);

        private static void Register(Menu menu)
        {
            if (!s_registered.Contains(menu))
            {
                s_registered.Add(menu);
                var watch = new MenuWatch(menu.Items, () => ScheduleRebuild(menu));
                s_watches[menu] = watch;
                watch.Attach();

                // Activation is also when the key window changes (the bar follows it) and when the
                // host finishes launching, which replaces any menu bar installed before that.
                Window window = Window.GetWindow(menu);
                if (window != null)
                {
                    window.Activated += OnWindowActivated;
                }
            }

            ScheduleRebuild(menu);
        }

        private static void Unregister(Menu menu)
        {
            if (s_registered.Remove(menu))
            {
                if (s_watches.Remove(menu, out MenuWatch watch))
                {
                    watch.Detach();
                }

                Window window = Window.GetWindow(menu);
                if (window != null)
                {
                    window.Activated -= OnWindowActivated;
                }

                ScheduleRebuild(menu);
            }
        }

        private static void OnWindowActivated(object sender, EventArgs e)
        {
            if (sender is Window window)
            {
                ScheduleRebuild(window);
            }
        }

        /// <summary>
        /// Coalesces rebuilds to one per dispatcher turn. Pending is the live operation, not a flag,
        /// so a dispatcher that shut down with a rebuild queued cannot block later ones.
        /// </summary>
        private static void ScheduleRebuild(DispatcherObject source) => ScheduleRebuild(source.Dispatcher);

        private static void ScheduleRebuild(Dispatcher dispatcher)
        {
            if (s_pendingRebuild != null &&
                s_pendingRebuild.Status == DispatcherOperationStatus.Pending &&
                ReferenceEquals(s_pendingRebuild.Dispatcher, dispatcher))
            {
                return;
            }

            s_pendingRebuild = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                s_pendingRebuild = null;
                Rebuild();
            }));
        }

        /// <summary>The active window's menu, else the main window's, else the most recently registered.</summary>
        private static Menu ChooseMenu()
        {
            foreach (Menu menu in s_registered)
            {
                Window window = Window.GetWindow(menu);
                if (window != null && window.IsActive)
                {
                    return menu;
                }
            }

            Window main = Application.Current?.MainWindow;
            if (main != null)
            {
                foreach (Menu menu in s_registered)
                {
                    if (ReferenceEquals(Window.GetWindow(menu), main))
                    {
                        return menu;
                    }
                }
            }

            return s_registered.Count > 0 ? s_registered[s_registered.Count - 1] : null;
        }

        private static void Rebuild()
        {
            Menu chosen = ChooseMenu();
            bool hasApplicationParts = s_applicationMenuItems.Count > 0 || s_aboutCommand != null || s_dockMenu != null;
            // With nothing left to show, an installed bar is replaced by the generated application menu
            // alone (and no Dock menu) rather than left live with its old items.
            if (chosen == null && !hasApplicationParts && !s_nativeInstalled)
            {
                SetInstalled(null);
                return;
            }

            var mapper = new MacMenuMapper();
            PortableMenuItem[] model = chosen != null ? mapper.Map(chosen) : mapper.Map(null);
            PortableMenuItem[] applicationItems = mapper.MapItems(s_applicationMenuItems);
            PortableMenuItem[] dockItems = s_dockMenu != null ? mapper.MapItems(s_dockMenu.Items) : Array.Empty<PortableMenuItem>();
            Dispatcher dispatcher = chosen != null ? chosen.Dispatcher : ApplicationDispatcher();
            var application = new PortableApplicationMenu(
                ResolveApplicationName(),
                ResolveApplicationVersion(),
                ResolveCopyright(),
                s_aboutCommand != null,
                applicationItems,
                dockItems);
            var callbacks = new PortableMenuCallbacks(
                id => dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => Activate(id, mapper))),
                id => dispatcher.CheckAccess() ? mapper.IsEnabledNow(id) : dispatcher.Invoke(() => mapper.IsEnabledNow(id)));

            bool installed = PortableWindowActivationService.TryInstallMenuBar(application, model, callbacks);
            if (installed)
            {
                // The last successful install: a refused one (for example off the main thread) leaves
                // the previous native bar in place and must not forget that it is there.
                s_nativeInstalled = chosen != null || hasApplicationParts;
            }

            SetInstalled(installed ? chosen : null);
        }

        private static Dispatcher ApplicationDispatcher() => Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        /// <summary>The application-level parts have no menu of their own to schedule from.</summary>
        private static void ScheduleApplicationRebuild()
        {
            ScheduleRebuild(s_registered.Count > 0 ? s_registered[0].Dispatcher : ApplicationDispatcher());
        }

        private static void SetInstalled(Menu menu)
        {
            if (ReferenceEquals(s_installed, menu))
            {
                return;
            }

            if (s_installed != null)
            {
                s_installed.SetValue(s_isNativeMenuBarActivePropertyKey, false);
                s_installed.InvalidateProperty(UIElement.VisibilityProperty);
            }

            s_installed = menu;
            if (menu != null)
            {
                menu.SetValue(s_isNativeMenuBarActivePropertyKey, true);
                menu.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            }
        }

        private static string ResolveApplicationVersion()
        {
            Assembly entry = Assembly.GetEntryAssembly();
            string informational = entry?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrEmpty(informational))
            {
                int plus = informational.IndexOf('+');
                return plus >= 0 ? informational.Substring(0, plus) : informational;
            }

            return entry?.GetName().Version?.ToString() ?? string.Empty;
        }

        private static string ResolveCopyright() =>
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;

        private static string ResolveApplicationName() =>
            !string.IsNullOrEmpty(ApplicationName) ? ApplicationName : Assembly.GetEntryAssembly()?.GetName().Name ?? "Application";

        /// <summary>
        /// Runs on the dispatcher: an activated native item, Quit or a custom About. The mapper is the
        /// one that built the installed bar, so a rebuild between the click and this hop cannot
        /// resolve the id to a different item.
        /// </summary>
        private static void Activate(int id, MacMenuMapper mapper)
        {
            if (id == QuitId)
            {
                Quit();
                return;
            }

            if (id == AboutId)
            {
                ICommand about = s_aboutCommand;
                if (about != null && about.CanExecute(null))
                {
                    about.Execute(null);
                }

                return;
            }

            // Routed commands run against the keyboard focus, so Copy reaches the focused text box.
            if (mapper.TryExecute(id))
            {
                return;
            }

            MenuItem item = mapper.GetItem(id);
            if (item != null && item.IsEnabled)
            {
                // The public peer is the supported way to click a MenuItem: it runs the command and
                // raises Click (asynchronously, as a mouse click does).
                (UIElementAutomationPeer.CreatePeerForElement(item)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider)?.Invoke();
            }
        }

        /// <summary>
        /// Closes the windows of <see cref="GetQuitOrder"/>, stopping at the first one that cancels, then
        /// shuts the application down, which closes the rest; independent of ShutdownMode.
        /// </summary>
        /// <returns>False when a window refused to close.</returns>
        internal static bool Quit()
        {
            Application app = Application.Current;
            if (app == null)
            {
                return false;
            }

            foreach (Window window in GetQuitOrder(app.Windows, app.MainWindow))
            {
                window.Close();
                if (IsOpen(app, window))
                {
                    return false;
                }
            }

            app.Shutdown();
            return true;
        }

        /// <summary>
        /// The windows to close one by one when the application quits, the main window last. Hidden windows and
        /// those that close with their owner are left out: closed on their own, they would be gone although
        /// the main window then refuses and the application goes on. An open dialog is still asked itself.
        /// </summary>
        internal static List<Window> GetQuitOrder(IEnumerable windows, Window main)
        {
            var order = new List<Window>();
            foreach (Window window in windows)
            {
                if (ReferenceEquals(window, main) || window.Visibility != Visibility.Visible)
                {
                    continue;
                }

                Window owner = window.Owner;
                bool closesWithOwner = owner != null && (ReferenceEquals(owner, main) || owner.Visibility == Visibility.Visible);
                if (!closesWithOwner || window.IsShowingAsDialog)
                {
                    order.Add(window);
                }
            }

            if (main != null)
            {
                order.Add(main);
            }

            return order;
        }

        /// <summary>
        /// The desktop asks the application to quit (the Dock's Quit, log out, shut down; SIGTERM on Linux).
        /// Runs inside native event dispatch or on another thread, so the windows close in a later dispatcher turn.
        /// </summary>
        internal static bool OnQuitRequested(Action<bool> complete)
        {
            Application app = Application.Current;
            if (app == null)
            {
                return false;
            }

            if (app.Dispatcher.HasShutdownStarted)
            {
                if (!OperatingSystem.IsLinux())
                {
                    return false;
                }

                // The end of a session comes as a message and as SIGTERM. The second must not cut the shutdown short.
                complete(true);
                return true;
            }

            app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                bool accepted = false;
                try
                {
                    accepted = (!OperatingSystem.IsLinux() || app.RaisePortableSessionEnding()) && Quit();
                }
                finally
                {
                    complete(accepted);
                }
            }));
            return true;
        }

        /// <summary>
        /// The desktop asks whether the session may end. The user can still call that off, so nothing closes yet:
        /// SessionEnding answers, or null when the application does not use it.
        /// </summary>
        internal static bool OnSessionEndQuery(Action<bool?> complete)
        {
            Application app = Application.Current;
            if (app == null || app.Dispatcher.HasShutdownStarted)
            {
                return false;
            }

            app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                bool? mayEnd = null;
                try
                {
                    if (app.HandlesSessionEnding)
                    {
                        mayEnd = app.RaisePortableSessionEnding();
                    }
                }
                finally
                {
                    complete(mayEnd);
                }
            }));
            return true;
        }

        private static bool IsOpen(Application app, Window window)
        {
            foreach (Window open in app.Windows)
            {
                if (ReferenceEquals(open, window))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Watches everything the mapped model reads: item collections at every level, and per item
        /// Header, Command, CommandParameter, InputGestureText, IsEnabled, IsChecked, IsCheckable and
        /// Visibility (separators included). A change to a collection re-walks the tree so new items
        /// are watched; any change asks for one coalesced rebuild. (Changes to the gestures inside a
        /// RoutedCommand are not observable and need MacMenu.Refresh.)
        /// </summary>
        private sealed class MenuWatch
        {
            private static readonly DependencyProperty[] s_itemProperties =
            {
                HeaderedItemsControl.HeaderProperty,
                MenuItem.CommandProperty,
                MenuItem.CommandParameterProperty,
                MenuItem.InputGestureTextProperty,
                UIElement.IsEnabledProperty,
                MenuItem.IsCheckedProperty,
                MenuItem.IsCheckableProperty,
                UIElement.VisibilityProperty,
            };

            private readonly IList _root;
            private readonly Action _changed;
            private readonly List<IList> _collections = new List<IList>();
            private readonly List<MenuItem> _items = new List<MenuItem>();
            private static readonly DependencyProperty[] s_imageProperties =
            {
                Image.SourceProperty, Image.StretchProperty, UIElement.VisibilityProperty,
                UIElement.OpacityProperty, UIElement.OpacityMaskProperty,
            };
            private readonly List<Image> _images = new List<Image>();
            private readonly List<Freezable> _imageSources = new List<Freezable>();
            private readonly List<UIElement> _separators = new List<UIElement>();
            private readonly EventHandler _onPropertyChanged;
            private readonly EventHandler _onImageSourceChanged;
            private readonly NotifyCollectionChangedEventHandler _onCollectionChanged;

            internal MenuWatch(IList root, Action changed)
            {
                _root = root;
                _changed = changed;
                _onPropertyChanged = (sender, e) => _changed();
                _onImageSourceChanged = (sender, e) =>
                {
                    Detach();
                    Attach();
                    _changed();
                };
                _onCollectionChanged = (sender, e) =>
                {
                    Detach();
                    Attach();
                    _changed();
                };
            }

            internal void Attach()
            {
                Walk(_root);
            }

            internal void Detach()
            {
                foreach (IList collection in _collections)
                {
                    ((INotifyCollectionChanged)collection).CollectionChanged -= _onCollectionChanged;
                }

                foreach (MenuItem item in _items)
                {
                    DependencyPropertyDescriptor.FromProperty(MenuItem.IconProperty, typeof(MenuItem))?.RemoveValueChanged(item, _onImageSourceChanged);
                    foreach (DependencyProperty property in s_itemProperties)
                    {
                        DependencyPropertyDescriptor.FromProperty(property, typeof(MenuItem))?.RemoveValueChanged(item, _onPropertyChanged);
                    }
                }

                foreach (Image image in _images)
                {
                    foreach (DependencyProperty property in s_imageProperties)
                        DependencyPropertyDescriptor.FromProperty(property, typeof(Image))?.RemoveValueChanged(image, _onImageSourceChanged);
                }
                foreach (Freezable source in _imageSources)
                {
                    source.Changed -= _onPropertyChanged;
                }
                _images.Clear();
                _imageSources.Clear();

                foreach (UIElement separator in _separators)
                {
                    DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(UIElement))?.RemoveValueChanged(separator, _onPropertyChanged);
                }

                _collections.Clear();
                _items.Clear();
                _separators.Clear();
            }

            private void Walk(IList items)
            {
                ((INotifyCollectionChanged)items).CollectionChanged += _onCollectionChanged;
                _collections.Add(items);
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] is MenuItem item)
                    {
                        foreach (DependencyProperty property in s_itemProperties)
                        {
                            DependencyPropertyDescriptor.FromProperty(property, typeof(MenuItem))?.AddValueChanged(item, _onPropertyChanged);
                        }

                        DependencyPropertyDescriptor.FromProperty(MenuItem.IconProperty, typeof(MenuItem))?.AddValueChanged(item, _onImageSourceChanged);
                        _items.Add(item);
                        if (item.Icon is Image image)
                        {
                            foreach (DependencyProperty property in s_imageProperties)
                                DependencyPropertyDescriptor.FromProperty(property, typeof(Image))?.AddValueChanged(image, _onImageSourceChanged);
                            _images.Add(image);
                            if (image.Source is Freezable source && !source.IsFrozen)
                            {
                                source.Changed += _onPropertyChanged;
                                _imageSources.Add(source);
                            }
                            if (image.OpacityMask is Freezable mask && !mask.IsFrozen)
                            {
                                mask.Changed += _onPropertyChanged;
                                _imageSources.Add(mask);
                            }
                        }
                        Walk(item.Items);
                    }
                    else if (items[i] is Separator separator)
                    {
                        DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(UIElement))?.AddValueChanged(separator, _onPropertyChanged);
                        _separators.Add(separator);
                    }
                }
            }
        }
    }
}
