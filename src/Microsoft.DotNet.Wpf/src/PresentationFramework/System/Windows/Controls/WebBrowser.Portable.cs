// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using MS.Internal;
using MS.Internal.AppModel;
using ProGPU.Wpf.Interop;
using PackUriHelper = MS.Internal.IO.Packaging.PackUriHelper;

namespace System.Windows.Controls
{
    // The control outside Windows: pages are shown by a web view of the system, where there is one. As the window of the ActiveX control does on
    // Windows, the view lies above everything that WPF draws in the window.
    public sealed partial class WebBrowser
    {
        private IPortableWebView _webView;
        private bool _webViewRequested;
        private bool _hasDocument;
        private SourceChangedEventHandler _sourceChangedHandler;

        private bool TryGetWebView(out IPortableWebView webView)
        {
            if (!_webViewRequested)
            {
                _webViewRequested = true;
                _webView = PortableWpfServiceRegistry.TryGetWebView(out IPortableWebViewService service) ? service.Create(new WebViewClient(this), WebScript.DocumentScript) : null;
                if (_webView != null)
                {
                    LayoutUpdated += (_, _) => PlaceWebView();
                    IsVisibleChanged += (_, _) => PlaceWebView();
                    Loaded += (_, _) => PlaceWebView();
                    _sourceChangedHandler = (_, _) => PlaceWebView();
                    PresentationSource.AddSourceChangedHandler(this, _sourceChangedHandler);
                    PlaceWebView();
                }
            }

            webView = _webView;
            return webView != null;
        }

        private void PlaceWebView()
        {
            if (_webView == null)
            {
                return;
            }

            if (IsVisible &&
                RenderSize is { Width: > 0, Height: > 0 } &&
                PresentationSource.CriticalFromVisual(this) is { RootVisual: not null } source &&
                source is IPortableNativeViewHost { NativeViewProvider: { } provider } host &&
                host.TryGetClientSize(out double clientWidth, out double clientHeight) &&
                provider() is var parent && parent != 0)
            {
                Rect bounds = PointUtil.RootToClient(PointUtil.ElementToRoot(new Rect(RenderSize), this, source), source);
                _webView.Show(parent, new PortableRect(bounds.X, bounds.Y, bounds.Width, bounds.Height), clientWidth, clientHeight);
            }
            else
            {
                _webView.Hide();
            }
        }

        private void DoPortableNavigate(Uri source, byte[] postData, string headers)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            if (source != null && !source.IsAbsoluteUri)
            {
                throw new ArgumentException(SR.AbsoluteUriOnly, nameof(source));
            }

            if (!TryGetWebView(out IPortableWebView webView))
            {
                DoNotNavigate(source);
                return;
            }

            webView.Stop();
            LastNavigation = Guid.NewGuid();
            if (source != null)
            {
                CleanInternalState();
                if (PackUriHelper.IsPackUri(source))
                {
                    source = BaseUriHelper.ConvertPackUriToAbsoluteExternallyVisibleUri(source);
                }

                webView.Navigate(source.AbsoluteUri, postData, headers);
                return;
            }

            NavigatingToAboutBlank = true;
            if (DocumentStream is { } stream)
            {
                DocumentStream = null;
                using var document = new MemoryStream();
                stream.CopyTo(document);
                webView.NavigateToHtml(document.GetBuffer().AsSpan(0, (int)document.Length));
            }
            else
            {
                webView.Navigate(AboutBlankUriString, null, null);
            }
        }

        private object InvokePortableScript(string scriptName, object[] args)
        {
            if (_webView == null || !_hasDocument)
            {
                throw new InvalidOperationException(SR.CannotInvokeScript);
            }

            return WebScript.GetResult(_webView.Evaluate(WebScript.GetInvocation(scriptName, args)));
        }

        private Uri PortableSource
        {
            get
            {
                if (_webView == null)
                {
                    return _unshownSource;
                }

                string url = NavigatingToAboutBlank ? null : _webView.Url;
                return string.IsNullOrEmpty(url) ? null : new Uri(url);
            }
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing && _webView != null)
            {
                PresentationSource.RemoveSourceChangedHandler(this, _sourceChangedHandler);
                _webView.Dispose();
                _webView = null;
            }

            base.Dispose(disposing);
        }

        // Raises the events as WebBrowserEvent does for the ActiveX control. The system calls outside of any dispatcher operation, so the handlers
        // are given the dispatcher's synchronization context.
        private sealed class WebViewClient(WebBrowser browser) : IPortableWebViewClient
        {
            public bool Navigating(string url) => browser.Dispatcher.Invoke(() =>
            {
                if (browser.NavigatingToAboutBlank && !IsAboutBlank(url))
                {
                    browser.NavigatingToAboutBlank = false; // the user, or going back, leaves the document
                }

                var e = new NavigatingCancelEventArgs(GetSource(url), null, null, null, NavigationMode.New, null, null, true);
                Guid lastNavigation = browser.LastNavigation;
                bool cancel = true;
                try
                {
                    browser.OnNavigating(e);
                    cancel = e.Cancel;
                }
                finally
                {
                    // A handler may have started another navigation, which the state belongs to now.
                    bool isReplaced = browser.LastNavigation != lastNavigation;
                    if (cancel && !isReplaced)
                    {
                        browser.CleanInternalState();
                    }

                    cancel |= isReplaced;
                }

                return !cancel;
            }, Threading.DispatcherPriority.Send);

            public void Navigated(string url)
            {
                browser._hasDocument = true;
                Raise(url, browser.OnNavigated);
            }

            public void LoadCompleted(string url) => Raise(url, browser.OnLoadCompleted);

            public void Alert(string text) => ShowMessage(text, MessageBoxButton.OK);

            public bool Confirm(string text) => ShowMessage(text, MessageBoxButton.OKCancel) == MessageBoxResult.OK;

            // Internet Explorer has a dialog for prompt(), WPF has none: it is cancelled.
            public string Prompt(string text, string defaultText) => text == WebScript.CallMarker
                ? browser.Dispatcher.Invoke(() => WebScript.Call(browser._objectForScripting, defaultText), Threading.DispatcherPriority.Send)
                : null;

            private MessageBoxResult ShowMessage(string text, MessageBoxButton buttons) => browser.Dispatcher.Invoke(() =>
            {
                const string Title = "Message from webpage"; // as Internet Explorer names it
                return Window.GetWindow(browser) is { } owner ? MessageBox.Show(owner, text, Title, buttons) : MessageBox.Show(text, Title, buttons);
            }, Threading.DispatcherPriority.Send);

            private void Raise(string url, Action<NavigationEventArgs> raise)
            {
                if (!browser.NavigatingToAboutBlank || IsAboutBlank(url))
                {
                    browser.Dispatcher.Invoke(() => raise(new NavigationEventArgs(GetSource(url), null, null, null, null, true)), Threading.DispatcherPriority.Send);
                }
            }

            private Uri GetSource(string url) => browser.NavigatingToAboutBlank ? null : new Uri(url);

            private static bool IsAboutBlank(string url) => string.Equals(url, AboutBlankUriString, StringComparison.OrdinalIgnoreCase);
        }
    }
}
