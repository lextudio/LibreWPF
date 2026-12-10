using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Shows web pages with WKWebView of macOS and iOS.</summary>
internal sealed unsafe partial class AppleWebViewService : IPortableWebViewService
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";
    private const string WebKitLibrary = "/System/Library/Frameworks/WebKit.framework/WebKit";
    private const string DelegateClassName = "LibreWpfWebViewDelegate";

    private static readonly AppleWebViewService s_default = new();
    private static readonly ConcurrentDictionary<nint, WeakReference<WebView>> s_views = new(); // by their delegate object
    private static nint s_delegateClass;

    internal static void EnsureRegistered()
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
        {
            PortableWpfServiceRegistry.EnsureWebView(s_default);
        }
    }

    internal static nint GetContentView(nint window) => SendObject(window, GetSelector("contentView"));

    public IPortableWebView? Create(IPortableWebViewClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        // The system allows views only on the main thread.
        if (SendBool(GetClass("NSThread"), GetSelector("isMainThread")) == 0)
        {
            return null;
        }

        NativeLibrary.Load(WebKitLibrary); // the classes are found only after their framework is in the process
        using var pool = new Pool();
        return new WebView(client);
    }

    private sealed class WebView : IPortableWebView
    {
        private readonly IPortableWebViewClient _client;
        private readonly List<string> _replaced = []; // addresses whose navigation was replaced before the system asked about it
        private string? _requested; // the address of the latest navigation, until the system asks about it
        private string _current = "about:blank";
        private nint _view, _delegate, _parent;
        private Rect _frame;

        internal WebView(IPortableWebViewClient client)
        {
            _client = client;
            _view = SendObject(SendObject(GetClass("WKWebView"), GetSelector("alloc")), GetSelector("init"));
            _delegate = SendObject(SendObject(GetDelegateClass(), GetSelector("alloc")), GetSelector("init"));
            s_views[_delegate] = new WeakReference<WebView>(this);
            SendObject(_view, GetSelector("setNavigationDelegate:"), _delegate);
        }

        ~WebView()
        {
            // A view may be released on the main thread only.
            nint view = Detach();
            if (view != 0)
            {
                SendPerform(view, GetSelector("performSelectorOnMainThread:withObject:waitUntilDone:"), GetSelector("removeFromSuperview"), 0, 0);
                SendPerform(view, GetSelector("performSelectorOnMainThread:withObject:waitUntilDone:"), GetSelector("release"), 0, 0);
            }
        }

        internal IPortableWebViewClient Client => _client;

        /// <summary>The address of the latest navigation that the client has allowed.</summary>
        internal string Current => _current;

        internal bool Allow(string url)
        {
            if (url == _requested)
            {
                _requested = null;
                _replaced.Clear();
            }
            else if (_replaced.Remove(url))
            {
                return false; // the system asks also about a navigation that another one has replaced
            }

            if (!_client.Navigating(url))
            {
                return false;
            }

            _current = url;
            return true;
        }

        private void Request(string url)
        {
            if (_requested != null)
            {
                _replaced.Add(_requested);
            }

            _requested = url;
        }

        public string? Url
        {
            get
            {
                using var pool = new Pool();
                return GetUrl(SendObject(View, GetSelector("URL")));
            }
        }

        public bool CanGoBack => SendBool(View, GetSelector("canGoBack")) != 0;

        public bool CanGoForward => SendBool(View, GetSelector("canGoForward")) != 0;

        public void Navigate(string url, byte[]? postData, string? headers)
        {
            using var pool = new Pool();
            nint address = SendObject(GetClass("NSURL"), GetSelector("URLWithString:"), ToNSString(url));
            if (address == 0)
            {
                throw new UriFormatException("The system does not accept the address " + url);
            }

            Request(GetUrl(address)!);
            if (SendBool(address, GetSelector("isFileURL")) != 0)
            {
                // A page from a file may load what lies in its folder and below.
                nint folder = SendObject(address, GetSelector("URLByDeletingLastPathComponent"));
                SendObject(View, GetSelector("loadFileURL:allowingReadAccessToURL:"), address, folder);
                return;
            }

            nint request = SendObject(GetClass("NSMutableURLRequest"), GetSelector("requestWithURL:"), address);
            foreach (string line in (headers ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = line.IndexOf(':');
                if (colon > 0)
                {
                    SendObject(request, GetSelector("setValue:forHTTPHeaderField:"), ToNSString(line[(colon + 1)..].Trim()), ToNSString(line[..colon].Trim()));
                }
            }

            if (postData != null)
            {
                SendObject(request, GetSelector("setHTTPMethod:"), ToNSString("POST"));
                SendObject(request, GetSelector("setHTTPBody:"), ToNSData(postData));
            }

            SendObject(View, GetSelector("loadRequest:"), request);
        }

        public void NavigateToHtml(ReadOnlySpan<byte> document)
        {
            using var pool = new Pool();
            Request("about:blank");

            // With an empty encoding name the document says itself how it is encoded: by its byte order mark or its meta element.
            SendLoadData(View, GetSelector("loadData:MIMEType:characterEncodingName:baseURL:"), ToNSData(document), ToNSString("text/html"),
                ToNSString(string.Empty), SendObject(GetClass("NSURL"), GetSelector("URLWithString:"), ToNSString("about:blank")));
        }

        public void Stop() => SendVoid(View, GetSelector("stopLoading"));

        public void GoBack() => Send("goBack");

        public void GoForward() => Send("goForward");

        public void Refresh(bool noCache) => Send(noCache ? "reloadFromOrigin" : "reload");

        public void Show(nint parent, in PortableRect bounds, double clientWidth, double clientHeight)
        {
            nint view = View;
            Rect area = GetBounds(parent);
            double scaleX = area.Width / clientWidth, scaleY = area.Height / clientHeight;
            var frame = new Rect(area.X + bounds.X * scaleX, area.Y + bounds.Y * scaleY, bounds.Width * scaleX, bounds.Height * scaleY);
            if (OperatingSystem.IsMacOS() && SendBool(parent, GetSelector("isFlipped")) == 0)
            {
                frame = frame with { Y = area.Y + area.Height - bounds.Y * scaleY - frame.Height };
            }

            if (_frame != frame)
            {
                _frame = frame;
                SendVoidRect(view, GetSelector("setFrame:"), frame);
            }

            if (_parent != parent)
            {
                _parent = parent;
                SendObject(parent, GetSelector("addSubview:"), view);
            }
        }

        public void Hide()
        {
            if (_parent != 0)
            {
                _parent = 0;
                SendVoid(View, GetSelector("removeFromSuperview"));
            }
        }

        public void Dispose()
        {
            nint view = Detach();
            if (view != 0)
            {
                SendVoid(view, GetSelector("stopLoading"));
                SendVoid(view, GetSelector("removeFromSuperview"));
                SendVoid(view, GetSelector("release"));
            }

            GC.SuppressFinalize(this);
        }

        private nint View
        {
            get
            {
                ObjectDisposedException.ThrowIf(_view == 0, this);
                return _view;
            }
        }

        // The methods return a WKNavigation.
        private void Send(string method)
        {
            using var pool = new Pool();
            SendObject(View, GetSelector(method));
        }

        // The view has only a weak reference to its delegate, so the delegate can go first, on any thread.
        private nint Detach()
        {
            nint handler = Interlocked.Exchange(ref _delegate, 0);
            if (handler != 0)
            {
                s_views.TryRemove(handler, out _);
                SendVoid(handler, GetSelector("release"));
            }

            return Interlocked.Exchange(ref _view, 0);
        }
    }

    private static nint GetDelegateClass()
    {
        if (s_delegateClass == 0)
        {
            nint type = AllocateClassPair(GetClass("NSObject"), DelegateClassName, 0);
            if (type == 0)
            {
                // Registered by another load of this assembly.
                return s_delegateClass = GetClass(DelegateClassName);
            }

            AddMethod(type, GetSelector("webView:decidePolicyForNavigationAction:decisionHandler:"),
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DecidePolicy, "v@:@@@?");
            AddMethod(type, GetSelector("webView:didCommitNavigation:"), (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&OnCommitted, "v@:@@");
            AddMethod(type, GetSelector("webView:didFinishNavigation:"), (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&OnFinished, "v@:@@");
            AddMethod(type, GetSelector("webView:didFailNavigation:withError:"),
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&OnFailed, "v@:@@@");
            AddMethod(type, GetSelector("webView:didFailProvisionalNavigation:withError:"),
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&OnFailedToStart, "v@:@@@");
            RegisterClassPair(type);
            s_delegateClass = type;
        }

        return s_delegateClass;
    }

    [UnmanagedCallersOnly]
    private static void DecidePolicy(nint self, nint command, nint view, nint action, nint decision)
    {
        const nint LinkActivated = 0;
        bool allow = false;
        try
        {
            nint url = SendObject(SendObject(action, GetSelector("request")), GetSelector("URL"));
            nint frame = SendObject(action, GetSelector("targetFrame"));
            if (frame == 0)
            {
                // A new window. As on Windows, it is one of the system's web browser, here only for links that the user has chosen.
                if (SendNInt(action, GetSelector("navigationType")) == LinkActivated)
                {
                    OpenExternally(url);
                }
            }
            else
            {
                allow = SendBool(frame, GetSelector("isMainFrame")) == 0 || Find(self)?.Allow(GetUrl(url) ?? "about:blank") == true;
            }
        }
        catch (Exception e)
        {
            Report(e);
        }

        // A block holds its function after a pointer and two integers of 32 bits. It must be called exactly once.
        ((delegate* unmanaged<nint, nint, void>)(*(nint*)(decision + 16)))(decision, allow ? 1 : 0);
    }

    [UnmanagedCallersOnly]
    private static void OnCommitted(nint self, nint command, nint view, nint navigation)
    {
        try
        {
            Find(self)?.Client.Navigated(GetUrl(SendObject(view, GetSelector("URL"))) ?? "about:blank");
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFinished(nint self, nint command, nint view, nint navigation)
    {
        try
        {
            Find(self)?.Client.LoadCompleted(GetUrl(SendObject(view, GetSelector("URL"))) ?? "about:blank");
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFailed(nint self, nint command, nint view, nint navigation, nint error) => Fail(self, error, started: true);

    [UnmanagedCallersOnly]
    private static void OnFailedToStart(nint self, nint command, nint view, nint navigation, nint error) => Fail(self, error, started: false);

    private static void Fail(nint self, nint error, bool started)
    {
        const nint Cancelled = -999; // NSURLErrorCancelled: stopped, or replaced by another navigation
        const nint Interrupted = 102; // of WebKitErrorDomain: cancelled by the client, or a file that is no page
        try
        {
            nint code = SendNInt(error, GetSelector("code"));
            if (code is Cancelled or Interrupted || Find(self) is not { } view)
            {
                return;
            }

            string url = ToString(SendObject(SendObject(error, GetSelector("userInfo")), GetSelector("objectForKey:"), ToNSString("NSErrorFailingURLStringKey")))
                ?? view.Current;
            Trace.TraceWarning($"WebBrowser cannot load {url}: {ToString(SendObject(error, GetSelector("localizedDescription")))}");
            if (!started)
            {
                view.Client.Navigated(url);
            }

            view.Client.LoadCompleted(url);
        }
        catch (Exception e)
        {
            Report(e);
        }
    }

    // As on Windows, where the events come through COM, an exception of a handler does not reach the application.
    private static void Report(Exception e) => Trace.TraceError("WebBrowser: an event handler failed. " + e);

    private static WebView? Find(nint handler) =>
        s_views.TryGetValue(handler, out WeakReference<WebView>? reference) && reference.TryGetTarget(out WebView? view) ? view : null;

    private static void OpenExternally(nint url)
    {
        if (GetUrl(url) is not { } address || !(address.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ||
            address.StartsWith("http:", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            SendBool(SendObject(GetClass("NSWorkspace"), GetSelector("sharedWorkspace")), GetSelector("openURL:"), url);
        }
        else
        {
            SendOpen(SendObject(GetClass("UIApplication"), GetSelector("sharedApplication")), GetSelector("openURL:options:completionHandler:"), url,
                SendObject(GetClass("NSDictionary"), GetSelector("dictionary")), 0);
        }
    }

    private static string? GetUrl(nint url) => url == 0 ? null : ToString(SendObject(url, GetSelector("absoluteString")));

    private static string? ToString(nint text) => text == 0 ? null : Marshal.PtrToStringUTF8(SendObject(text, GetSelector("UTF8String")));

    private static nint ToNSString(string value)
    {
        fixed (char* characters = value)
        {
            return SendCharacters(GetClass("NSString"), GetSelector("stringWithCharacters:length:"), characters, (nuint)value.Length);
        }
    }

    private static nint ToNSData(ReadOnlySpan<byte> data)
    {
        fixed (byte* bytes = data)
        {
            return SendBytes(GetClass("NSData"), GetSelector("dataWithBytes:length:"), bytes, (nuint)data.Length);
        }
    }

    // Intel processors have an own entry point for results that do not fit into registers.
    private static Rect GetBounds(nint view) => RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? SendRectIntel(view, GetSelector("bounds"))
        : SendRect(view, GetSelector("bounds"));

    /// <summary>Releases the temporary objects of the system's methods.</summary>
    private readonly ref struct Pool
    {
        private readonly nint _pool = PushPool();

        public Pool()
        {
        }

        public void Dispose() => PopPool(_pool);
    }

    /// <summary>CGRect.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rect(double X, double Y, double Width, double Height);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_autoreleasePoolPush")]
    private static partial nint PushPool();

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_autoreleasePoolPop")]
    private static partial void PopPool(nint pool);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetSelector(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint AllocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_registerClassPair")]
    private static partial void RegisterClassPair(nint type);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
    private static partial byte AddMethod(nint type, nint selector, nint implementation, string types);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector, nint first, nint second);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendLoadData(nint receiver, nint selector, nint data, nint type, nint encoding, nint baseUrl);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendCharacters(nint receiver, nint selector, char* characters, nuint length);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendBytes(nint receiver, nint selector, byte* bytes, nuint length);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendNInt(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial byte SendBool(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial byte SendBool(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendVoid(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendVoidRect(nint receiver, nint selector, Rect value);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendOpen(nint receiver, nint selector, nint url, nint options, nint completed);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendPerform(nint receiver, nint selector, nint method, nint argument, byte wait);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial Rect SendRect(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend_stret")]
    private static partial Rect SendRectIntel(nint receiver, nint selector);
}
