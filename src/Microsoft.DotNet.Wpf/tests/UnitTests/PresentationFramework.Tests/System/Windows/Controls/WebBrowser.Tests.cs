// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Runtime.InteropServices;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using ProGPU.Wpf.Interop;

namespace System.Windows.Controls;

[Collection("Sequential")]
public sealed class WebBrowserTests
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    // Windows needs a real window and Internet Explorer for this.
    [Fact(Skip = "Windows has the control that shows web pages.", SkipWhen = nameof(IsWindows))]
    public void WithoutAnEngine_TheControlStaysEmptyAndUsable()
    {
        OwnDispatcherThread.Run(() =>
        {
            using IPortablePresentationSourceHost source = PortablePresentationSourceHost.Create();
            var browser = new WebBrowser();
            int events = 0;
            browser.Navigating += (_, _) => events++;
            browser.Navigated += (_, _) => events++;
            browser.LoadCompleted += (_, _) => events++;
            var text = new TextBox();
            source.RootVisual = new Grid { Children = { browser, text } };
            browser.Measure(new Size(80, 40));
            browser.Arrange(new Rect(0, 0, 80, 40));
            browser.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(new Size(80, 40), browser.RenderSize);
            Assert.Equal(new Size(150, 150), Measure(new WebBrowser(), new Size(double.PositiveInfinity, double.PositiveInfinity)));

            var address = new Uri("https://localhost/page");
            browser.Source = address;
            Assert.Equal(address, browser.Source);
            browser.Navigate("https://localhost/other");
            Assert.Equal("https://localhost/other", browser.Source.AbsoluteUri);
            browser.NavigateToString("<p>text</p>");
            Assert.Null(browser.Source);
            Assert.Throws<ArgumentException>(() => browser.Navigate(new Uri("page", UriKind.Relative)));
            Assert.Null(browser.Document);
            Assert.False(browser.CanGoBack);
            Assert.False(browser.CanGoForward);
            browser.GoBack();
            browser.GoForward();
            browser.Refresh();
            browser.Refresh(noCache: true);
            browser.ObjectForScripting = text;
            Assert.Throws<InvalidOperationException>(() => browser.InvokeScript("run"));
            Assert.Equal(0, events);

            // The focus handlers of the ActiveX host ended the process for a control that is not active.
            browser.Focus();
            text.Focus();
            browser.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            Keyboard.ClearFocus();
            Assert.NotNull(UIElementAutomationPeer.CreatePeerForElement(browser));

            browser.Dispose();
            Assert.Throws<ObjectDisposedException>(() => browser.Navigate(address));
        });
    }

    [Fact(Skip = "Windows has the control that shows web pages.", SkipWhen = nameof(IsWindows))]
    public void WithAWebView_PagesAreShownAndReported()
    {
        OwnDispatcherThread.Run(() =>
        {
            var service = new WebViewService();
            using IDisposable registration = PortableWpfServiceRegistry.RegisterWebView(service);
            using IPortablePresentationSourceHost source = PortablePresentationSourceHost.Create();
            ((IPortableNativeViewHost)source).NativeViewProvider = () => 7;
            var browser = new WebBrowser();
            var events = new List<string>();
            browser.Navigating += (_, e) => events.Add("navigating " + e.Uri);
            browser.Navigated += (_, e) => events.Add("navigated " + e.Uri);
            browser.LoadCompleted += (_, e) => events.Add("completed " + e.Uri);
            browser.Navigate("http://localhost/a%20b");
            WebView view = service.View;
            Assert.Equal(["stop", "navigate http://localhost/a%20b  "], view.Calls);
            view.Load("http://localhost/a%20b");
            Assert.Equal(["navigating http://localhost/a b", "navigated http://localhost/a b", "completed http://localhost/a b"], events);
            Assert.Equal("http://localhost/a%20b", browser.Source.AbsoluteUri);

            // Placed within the client area of the window, below the margin.
            Assert.Null(view.Bounds);
            source.SetClientSize(200, 100);
            source.RootVisual = new Border { Padding = new Thickness(10, 20, 30, 40), Child = browser };
            ((UIElement)source.RootVisual).UpdateLayout();
            Assert.Equal((7, new PortableRect(10, 20, 160, 40), 200, 100), view.Bounds);
            Assert.Equal(new PortableRect(10, 20, 160, 40), view.Visible);
            browser.Visibility = Visibility.Hidden;
            Assert.Null(view.Bounds);
            browser.Visibility = Visibility.Visible;
            Assert.NotNull(view.Bounds);
            ((Border)source.RootVisual).Child = null;
            Assert.Null(view.Bounds);

            // A document has no address.
            events.Clear();
            view.Calls.Clear();
            browser.NavigateToString("\u00fc");
            Assert.Equal(["stop", "html EFBBBFC3BC"], view.Calls);
            view.Load("http://localhost/late", navigating: false); // of a navigation that was stopped
            view.Load("about:blank");
            Assert.Equal(["navigating ", "navigated ", "completed "], events);
            Assert.Null(browser.Source);

            // The user leaves the document through a link.
            events.Clear();
            view.Load("http://localhost/b");
            Assert.Equal("navigating http://localhost/b", events[0]);
            Assert.Equal("http://localhost/b", browser.Source.AbsoluteUri);

            view.Calls.Clear();
            browser.GoBack();
            browser.GoForward();
            view.CanGoBack = view.CanGoForward = true;
            Assert.True(browser.CanGoBack);
            Assert.True(browser.CanGoForward);
            browser.GoBack();
            browser.GoForward();
            browser.Refresh();
            browser.Refresh(noCache: true);
            browser.Navigate(new Uri("http://localhost/post"), null, [1, 2], "A: b");
            Assert.Equal(["back", "forward", "refresh False", "refresh True", "stop", "navigate http://localhost/post 0102 A: b"], view.Calls);

            NavigatingCancelEventHandler cancel = (_, e) => e.Cancel = true;
            browser.Navigating += cancel;
            Assert.False(view.Client.Navigating("http://localhost/c"));
            browser.Navigating -= cancel;
            Assert.True(view.Client.Navigating("http://localhost/c"));
            NavigatingCancelEventHandler redirect = (_, _) => browser.Navigate("http://localhost/d");
            browser.Navigating += redirect;
            Assert.False(view.Client.Navigating("http://localhost/c")); // replaced by the one to d
            browser.Navigating -= redirect;

            browser.Dispose();
            Assert.True(view.IsDisposed);
            Assert.False(browser.CanGoBack);
            Assert.Throws<ObjectDisposedException>(() => browser.Navigate("http://localhost/"));
        });
    }

    // As the windows of its containers clip the window of the ActiveX control on Windows.
    [Fact(Skip = "Windows has the control that shows web pages.", SkipWhen = nameof(IsWindows))]
    public void WithAWebView_OnlyWhatTheContainersLeaveIsShown()
    {
        OwnDispatcherThread.Run(() =>
        {
            var service = new WebViewService();
            using IDisposable registration = PortableWpfServiceRegistry.RegisterWebView(service);
            using IPortablePresentationSourceHost source = PortablePresentationSourceHost.Create();
            ((IPortableNativeViewHost)source).NativeViewProvider = () => 7;
            source.SetClientSize(200, 100);
            var browser = new WebBrowser { Width = 80, Height = 40 };
            Canvas.SetLeft(browser, 10);
            Canvas.SetTop(browser, 30);
            var canvas = new Canvas { Width = 100, Height = 50, ClipToBounds = true, Children = { browser } };
            source.RootVisual = new Border { Padding = new Thickness(5), Child = canvas, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            browser.Navigate("http://localhost/");
            WebView view = service.View;
            ((UIElement)source.RootVisual).UpdateLayout();
            Assert.Equal((7, new PortableRect(15, 35, 80, 40), 200, 100), view.Bounds);
            Assert.Equal(new PortableRect(15, 35, 80, 20), view.Visible);

            // Scrolled out of the canvas.
            Canvas.SetTop(browser, 60);
            ((UIElement)source.RootVisual).UpdateLayout();
            Assert.Null(view.Bounds);

            Canvas.SetTop(browser, 0);
            ((UIElement)source.RootVisual).UpdateLayout();
            Assert.Equal(new PortableRect(15, 5, 80, 40), view.Visible);
            browser.Dispose();
        });
    }

    [Fact(Skip = "Windows places child windows itself.", SkipWhen = nameof(IsWindows))]
    public void NativeChildPlacement_FollowsTheClipsOfTheAncestors()
    {
        OwnDispatcherThread.Run(() =>
        {
            using IPortablePresentationSourceHost source = PortablePresentationSourceHost.Create();
            var host = (IPortableNativeViewHost)source;
            var target = new Border { Width = 50, Height = 40 };
            Assert.False(host.TryGetNativeChildPlacement(target, out _, out _, out _, out _)); // not in the source

            var panel = new StackPanel { Children = { new Border { Height = 30 }, target, new Border { Height = 100 } } };
            var viewer = new ScrollViewer
            {
                Width = 120, Height = 50, Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            var root = new Grid { Children = { viewer }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 20, 0, 0) };
            target.HorizontalAlignment = HorizontalAlignment.Left;
            source.RootVisual = root;
            root.UpdateLayout();
            Assert.False(host.TryGetNativeChildPlacement(target, out _, out _, out _, out _)); // no client size yet

            source.SetClientSize(200, 100);
            Assert.True(host.TryGetNativeChildPlacement(target, out PortableRect bounds, out PortableRect visible, out double width, out double height));
            Assert.Equal((200d, 100d), (width, height));
            Assert.Equal(new PortableRect(10, 50, 50, 40), bounds);
            Assert.Equal(new PortableRect(10, 50, 50, 20), visible); // below the viewport of the scroll viewer

            viewer.ScrollToVerticalOffset(20);
            root.UpdateLayout();
            Assert.True(host.TryGetNativeChildPlacement(target, out bounds, out visible, out _, out _));
            Assert.Equal(new PortableRect(10, 30, 50, 40), bounds);
            Assert.Equal(bounds, visible);

            viewer.ScrollToVerticalOffset(80);
            root.UpdateLayout();
            Assert.True(host.TryGetNativeChildPlacement(target, out bounds, out visible, out _, out _));
            Assert.Equal(new PortableRect(10, -30, 50, 40), bounds);
            Assert.True(visible.IsEmpty);
            Assert.Equal((10d, -30d, 0d, 0d), (visible.X, visible.Y, visible.Width, visible.Height));

            // The Clip of an ancestor, by its bounds, and the client area.
            viewer.ScrollToVerticalOffset(0);
            panel.Clip = new EllipseGeometry(new Rect(0, 35, 20, 100));
            root.UpdateLayout();
            Assert.True(host.TryGetNativeChildPlacement(target, out _, out visible, out _, out _));
            Assert.Equal(new PortableRect(10, 55, 20, 15), visible);
            panel.Clip = null;
            root.Margin = new Thickness(170, 20, 0, 0);
            root.UpdateLayout();
            Assert.True(host.TryGetNativeChildPlacement(target, out bounds, out visible, out _, out _));
            Assert.Equal(new PortableRect(170, 50, 50, 40), bounds);
            Assert.Equal(new PortableRect(170, 50, 30, 20), visible);

            target.Visibility = Visibility.Hidden;
            Assert.False(host.TryGetNativeChildPlacement(target, out _, out _, out _, out _));
        });
    }

    [Fact(Skip = "Windows has the control that shows web pages.", SkipWhen = nameof(IsWindows))]
    public void Scripts_AreCalledAndCallTheApplication()
    {
        OwnDispatcherThread.Run(() =>
        {
            var service = new WebViewService();
            using IDisposable registration = PortableWpfServiceRegistry.RegisterWebView(service);
            var browser = new WebBrowser();
            browser.NavigateToString("text");
            WebView view = service.View;
            Assert.Throws<InvalidOperationException>(() => browser.InvokeScript("run")); // no page yet
            view.Load("about:blank");

            view.Calls.Clear();
            Assert.Equal(3, Invoke("""["n","3"]""", "a</script>", 1.5, true, null!, DBNull.Value, long.MaxValue, double.NaN));
            Assert.Contains("""(["run",["s","a\u003C/script\u003E"],["n","1.5"],["b",true],["u"],["l"],["n","9223372036854775807"],["n","NaN"]])""", Assert.Single(view.Calls));
            Assert.Equal(3.5, Invoke("""["n","3.5"]"""));
            Assert.Equal(3e10, Invoke("""["n","30000000000"]"""));
            Assert.Equal("x", Invoke("""["s","x"]"""));
            Assert.Equal(false, Invoke("""["b",false]"""));
            Assert.Equal(DBNull.Value, Invoke("""["l"]"""));
            Assert.Null(Invoke("""["u"]"""));
            Assert.Null(Invoke("""["o"]"""));
            Assert.Equal(unchecked((int)0x80020006), Assert.Throws<COMException>(() => Invoke("""["m"]""")).HResult);
            Assert.Equal("text", Assert.Throws<COMException>(() => Invoke("""["e","text"]""")).Message);
            Assert.Throws<ArgumentException>(() => Invoke("""["u"]""", new object()));

            Assert.Equal("""["u"]""", Ask("""["get","Name"]""")); // nothing to call yet
            var target = new ScriptTarget();
            browser.ObjectForScripting = target;
            Assert.Equal("""["s","name"]""", Ask("""["get","name"]"""));
            Assert.Equal("""["u"]""", Ask("""["set","Name",["n","7"]]"""));
            Assert.Equal("7", target.Name);
            Assert.Equal("""["f"]""", Ask("""["get","Add"]"""));
            Assert.Equal("""["b",true]""", Ask("""["has","add"]"""));
            Assert.Equal("""["b",false]""", Ask("""["has","other"]"""));
            Assert.Equal("""["n","3.5"]""", Ask("""["call","Add",["n","1"],["n","2.5"]]"""));
            Assert.Equal("""["n","11"]""", Ask("""["call","Add",["s","1"]]"""));
            Assert.Equal("""["s","int 1"]""", Ask("""["call","Pick",["n","1"]]"""));
            Assert.Equal("""["s","string 1"]""", Ask("""["call","Pick",["s","1"]]"""));
            Assert.Equal("""["e","on purpose"]""", Ask("""["call","Fail"]"""));
            foreach (string request in new[]
            {
                """["call","Add"]""", """["call","Add",["s","x"]]""", """["call","other"]""", """["set","Add",["u"]]""", """["set","ReadOnly",["s","x"]]""",
                """["call","Hidden"]""", """["call","GetType"]""", "no JSON",
            })
            {
                Assert.StartsWith("""["e",""", Ask(request));
            }

            Assert.Equal("""["u"]""", Ask("""["get","Hidden"]"""));
            Assert.Equal("read", target.ReadOnly);
            Assert.Null(view.Client.Prompt("a question", "text")); // of the page
            browser.Dispose();

            object Invoke(string answer, params object[] arguments)
            {
                view.Answer = answer;
                return browser.InvokeScript("run", arguments);
            }

            string Ask(string request) => view.Client.Prompt("LibreWPF.window.external", request)!;
        });
    }

    [ComVisible(true)]
    public sealed class ScriptTarget
    {
        public string Name { get; set; } = "name";

        public string ReadOnly { get; private set; } = "read";

        public double Add(double a, double b = 10) => a + b;

        public string Pick(string value) => "string " + value;

        public string Pick(int value) => "int " + value;

        public void Fail() => throw new InvalidOperationException("on purpose");

        [ComVisible(false)]
        public void Hidden() => throw new InvalidOperationException();
    }

    private sealed class WebViewService : IPortableWebViewService
    {
        public WebView View { get; private set; } = null!;

        public IPortableWebView Create(IPortableWebViewClient client, string documentScript) => View = new WebView(client);
    }

    private sealed class WebView(IPortableWebViewClient client) : IPortableWebView
    {
        public IPortableWebViewClient Client => client;

        public List<string> Calls { get; } = [];

        public (nint, PortableRect, double, double)? Bounds { get; private set; }

        public bool IsDisposed { get; private set; }

        public string? Url { get; private set; }

        public bool CanGoBack { get; set; }

        public bool CanGoForward { get; set; }

        public void Load(string url, bool navigating = true)
        {
            if (navigating)
            {
                Assert.True(client.Navigating(url));
                Url = url;
            }

            client.Navigated(url);
            client.LoadCompleted(url);
        }

        public void Navigate(string url, byte[]? postData, string? headers) => Calls.Add($"navigate {url} {Convert.ToHexString(postData ?? [])} {headers}");

        public void NavigateToHtml(ReadOnlySpan<byte> document) => Calls.Add("html " + Convert.ToHexString(document));

        public void Stop() => Calls.Add("stop");

        public void GoBack() => Calls.Add("back");

        public void GoForward() => Calls.Add("forward");

        public void Refresh(bool noCache) => Calls.Add("refresh " + noCache);

        public string Answer { get; set; } = string.Empty;

        public string Evaluate(string script)
        {
            Calls.Add(script);
            return Answer;
        }

        public PortableRect? Visible { get; private set; }

        public void Show(nint parent, in PortableRect bounds, double clientWidth, double clientHeight) => Show(parent, bounds, bounds, clientWidth, clientHeight);

        public void Show(nint parent, in PortableRect bounds, in PortableRect visible, double clientWidth, double clientHeight)
        {
            Bounds = (parent, bounds, clientWidth, clientHeight);
            Visible = visible;
        }

        public void Hide() => (Bounds, Visible) = (null, null);

        public void Dispose() => IsDisposed = true;
    }

    private static Size Measure(UIElement element, Size available)
    {
        element.Measure(available);
        return element.DesiredSize;
    }
}
