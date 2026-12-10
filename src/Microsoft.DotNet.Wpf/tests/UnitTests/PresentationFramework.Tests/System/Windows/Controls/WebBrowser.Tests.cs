// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Windows.Automation.Peers;
using System.Windows.Input;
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

    private sealed class WebViewService : IPortableWebViewService
    {
        public WebView View { get; private set; } = null!;

        public IPortableWebView Create(IPortableWebViewClient client) => View = new WebView(client);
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

        public void Show(nint parent, in PortableRect bounds, double clientWidth, double clientHeight) => Bounds = (parent, bounds, clientWidth, clientHeight);

        public void Hide() => Bounds = null;

        public void Dispose() => IsDisposed = true;
    }

    private static Size Measure(UIElement element, Size available)
    {
        element.Measure(available);
        return element.DesiredSize;
    }
}
