namespace ProGPU.Wpf.Interop;

/// <summary>
/// Source-owned, thread-bound input admission for nested portable dialogs.
/// Callers resolve a surface to its real owning window before checking it.
/// Registered surfaces can apply native input gates; the policy never mutates
/// application enabled intent. Platform completeness remains a host capability.
/// </summary>
public sealed partial class PortableModalInputScope : IDisposable
{
    [ThreadStatic] private static PortableModalInputScope? s_current;
    private readonly int _threadId = Environment.CurrentManagedThreadId;
    private PortableModalInputScope? _previous;
    private object? _window;
    // Set: these windows get no input, every other one keeps what it had. Null: only _window gets input.
    private HashSet<object>? _disabledWindows;
    private bool _disposed;
    private bool _nativeReleaseRequested;
    private bool _nativeReleaseCompleted;
    private IDisposable? _afterRelease;
    private System.Runtime.ExceptionServices.ExceptionDispatchInfo? _releaseFailure;
    private Action? _enableOtherWindows;

    /// <summary>
    /// Takes the input from the windows of another framework on the calling thread, and returns what gives it back or null.
    /// Called for each dialog that <see cref="Enter(object)"/> admits; the result is called when its scope ends.
    /// </summary>
    [field: ThreadStatic]
    public static Func<Action?>? OtherWindowsDisabler { get; set; }

    /// <summary>
    /// The native window of another toolkit that is active on this thread, for a dialog which is shown without an
    /// owner while no window of WPF is active. Read before the dialog takes the input.
    /// </summary>
    [field: ThreadStatic]
    public static Func<object?>? OtherActiveWindow { get; set; }

    private PortableModalInputScope(object? window, HashSet<object>? disabledWindows)
    {
        _window = window;
        _disabledWindows = disabledWindows;
        _previous = s_current;
        s_current = this;
    }

    public static bool IsActive => s_current != null;
    /// <summary>The only window that gets input now, or null without a modal scope or when the dialog belongs to another framework. The scope of a native dialog names an object that is no window.</summary>
    public static object? CurrentWindow => s_current?._window;
    public bool IsCurrent => !_disposed && ReferenceEquals(s_current, this);
    public bool IsReleased => _disposed;

    /// <summary>Unknown ownership is rejected while a modal scope is active.</summary>
    public static bool AllowsInput(object? owningWindow)
    {
        PortableModalInputScope? scope = s_current;
        while (scope?._disabledWindows is { } disabled)
        {
            if (owningWindow != null && disabled.Contains(owningWindow)) return false;
            scope = scope._previous;
        }
        return scope == null || ReferenceEquals(scope._window, owningWindow);
    }

    /// <summary>Enter before showing the dialog; dispose when its source ends modality.</summary>
    public static PortableModalInputScope Enter(object window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return Enter(window, null);
    }

    /// <summary>
    /// A dialog of another framework on this thread: as Win32 does for a modal loop, it takes the input from the
    /// windows that are open now. A window opened later, and content that belongs to no window, keep theirs.
    /// </summary>
    public static PortableModalInputScope Disable(IEnumerable<object> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        return Enter(null, new HashSet<object>(windows, ReferenceEqualityComparer.Instance));
    }

    private static PortableModalInputScope Enter(object? window, HashSet<object>? disabledWindows)
    {
        EnsureNotPublishing();
        s_current?._releaseFailure?.Throw();
        var scope = new PortableModalInputScope(window, disabledWindows);
        try
        {
            PublishInputPolicy();
            if (window != null) scope._enableOtherWindows = OtherWindowsDisabler?.Invoke();
            return scope;
        }
        catch (Exception failure)
        {
            s_current = scope._previous;
            scope._previous = null;
            scope._window = null;
            scope._disabledWindows = null;
            scope._disposed = true;
            try { PublishInputPolicy(); }
            catch (Exception rollback) { throw new AggregateException(failure, rollback); }
            throw;
        }
    }

    /// <summary>
    /// Transfers source cleanup to native completion. The request must invoke its
    /// completion on this thread only after native modality has ended, immediately
    /// when no native session exists. Completion may be deferred; source gates stay
    /// closed until this scope and its children are ready. Repeated requests do not
    /// transfer another cleanup. Cleanup runs once after gate publication, even if
    /// publication failed, and must consult IsNativeInputPolicySynchronized before
    /// restoring focus. A failed native request is explicit, never an early exit.
    /// </summary>
    public void ReleaseAfterNative(Action<Action> requestNativeRelease, IDisposable afterRelease)
    {
        ArgumentNullException.ThrowIfNull(requestNativeRelease);
        ArgumentNullException.ThrowIfNull(afterRelease);
        EnsureOwningThread();
        EnsureNotPublishing();
        _releaseFailure?.Throw();
        if (_disposed || _nativeReleaseRequested) return;
        _nativeReleaseRequested = true;
        _afterRelease = afterRelease;
        try { requestNativeRelease(CompleteNativeRelease); }
        catch (Exception failure)
        {
            if (!_disposed)
                _releaseFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure);
            throw;
        }
    }

    private void CompleteNativeRelease()
    {
        EnsureOwningThread();
        EnsureNotPublishing();
        _releaseFailure?.Throw();
        if (_nativeReleaseCompleted) return;
        _nativeReleaseCompleted = true;
        DrainReleasedScopes(null);
    }

    private void EnsureOwningThread()
    {
        if (_threadId != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("A modal input scope must be released on its owning thread.");
    }

    public void Dispose()
    {
        EnsureOwningThread();
        if (_disposed) return;
        EnsureNotPublishing();
        _releaseFailure?.Throw();
        if (_nativeReleaseRequested && !_nativeReleaseCompleted)
            throw new InvalidOperationException("Native modal completion must precede source input release.");
        if (!ReferenceEquals(s_current, this))
            throw new InvalidOperationException("Modal input scopes must be released in reverse entry order.");
        DrainReleasedScopes(this);
    }

    private static void DrainReleasedScopes(PortableModalInputScope? immediate)
    {
        List<Exception>? failures = null;
        while (s_current is { } current && (ReferenceEquals(current, immediate) ||
            (current._nativeReleaseCompleted && current._releaseFailure == null)))
        {
            immediate = null;
            s_current = current._previous;
            current._previous = null;
            current._window = null;
            current._disabledWindows = null;
            current._disposed = true;
            IDisposable? afterRelease = current._afterRelease;
            current._afterRelease = null;
            try { PublishInputPolicy(); }
            catch (Exception failure) { (failures ??= []).Add(failure); }
            Action? enableOtherWindows = current._enableOtherWindows;
            current._enableOtherWindows = null;
            try { enableOtherWindows?.Invoke(); }
            catch (Exception failure) { (failures ??= []).Add(failure); }
            try { afterRelease?.Dispose(); }
            catch (Exception failure) { (failures ??= []).Add(failure); }
        }
        if (failures is { Count: 1 })
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures != null) throw new AggregateException("Modal input release failed.", failures);
    }
}
