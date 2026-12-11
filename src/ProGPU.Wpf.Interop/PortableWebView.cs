namespace ProGPU.Wpf.Interop;

/// <summary>Shows web pages in a native view of the system, which lies above what the window draws.</summary>
public interface IPortableWebViewService
{
    /// <summary>Called on the thread of the element that shows the view. Null if a view cannot be created there.</summary>
    /// <param name="client">Hears about the pages.</param>
    /// <param name="documentScript">Runs in the main frame of each page before the scripts of the page.</param>
    IPortableWebView? Create(IPortableWebViewClient client, string documentScript);
}

/// <summary>Learns about the pages of the main frame, and answers the dialogs of their scripts. All calls come on the thread that created the view.</summary>
public interface IPortableWebViewClient
{
    /// <summary>False cancels the navigation.</summary>
    bool Navigating(string url);

    void Navigated(string url);

    /// <summary>Also raised, after <see cref="Navigated"/>, for an address that cannot be loaded.</summary>
    void LoadCompleted(string url);

    /// <summary>The script waits until this method returns, as for the two following ones.</summary>
    void Alert(string text);

    bool Confirm(string text);

    /// <summary>Null if the user has cancelled. Only the main frame of a page can ask.</summary>
    string? Prompt(string text, string? defaultText);
}

/// <summary>Navigation goes on in the background; the client hears about it.</summary>
public interface IPortableWebView : IDisposable
{
    /// <summary>The address that is shown or being loaded. Null before the first navigation.</summary>
    string? Url { get; }

    bool CanGoBack { get; }

    bool CanGoForward { get; }

    /// <param name="url">An absolute, escaped address.</param>
    /// <param name="postData">Sent with the POST method if it is not null.</param>
    /// <param name="headers">Lines of "name: value".</param>
    void Navigate(string url, byte[]? postData, string? headers);

    /// <summary>Shows a document, whose address is about:blank.</summary>
    void NavigateToHtml(ReadOnlySpan<byte> document);

    void Stop();

    void GoBack();

    void GoForward();

    void Refresh(bool noCache);

    /// <summary>Runs a script in the page and waits for its value, which has to be a string.</summary>
    /// <exception cref="InvalidOperationException">The script failed, or the page waits for an answer of the client.</exception>
    string? Evaluate(string script);

    /// <summary>Puts the view above a native view. The bounds lie in a client area of the given size, which fills that native view.</summary>
    void Show(nint parent, in PortableRect bounds, double clientWidth, double clientHeight);

    void Hide();
}

/// <summary>A presentation source that can tell which native view (NSView, UIView, the JNI reference of an Android View) it is drawn into.</summary>
public interface IPortableNativeViewHost
{
    /// <summary>Set by the window host. Returns 0 while there is no view.</summary>
    Func<nint>? NativeViewProvider { get; set; }

    /// <summary>The size of the client area in its own units. False before the window host has set it.</summary>
    bool TryGetClientSize(out double width, out double height);
}

public static partial class PortableWpfServiceRegistry
{
    private static readonly PortableDefaultServiceSlot<IPortableWebViewService> s_webView = new();

    public static bool TryGetWebView(out IPortableWebViewService service)
    {
        service = s_webView.Current!;
        return service != null;
    }

    /// <summary>Replaces the explicit override; disposal reveals the installed default, if any.</summary>
    public static IDisposable RegisterWebView(IPortableWebViewService service) => s_webView.Register(service);

    /// <summary>Installs a default without overriding an explicit provider; performs no native work.</summary>
    public static void EnsureWebView(IPortableWebViewService service) => s_webView.EnsureDefault(service);
}
