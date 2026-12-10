// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Automation.Peers;
using System.Windows.Input;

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

    private static Size Measure(UIElement element, Size available)
    {
        element.Measure(available);
        return element.DesiredSize;
    }
}
