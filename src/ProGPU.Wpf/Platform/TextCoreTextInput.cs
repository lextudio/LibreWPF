using System;
using System.Collections.Generic;
using LeXtudio.UI.Text.Core;
using ProGPU.Wpf.Interop;
using Silk.NET.Windowing;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The input method of the desktop (macOS text input, IBus on X11, text-input-v3 on Wayland) for one native window,
/// through TextCore. The window's <see cref="IPortableTextInputSource"/> says where the caret is and shows what is
/// being composed; the final text arrives as ordinary text input.
/// </summary>
/// <remarks>
/// TextCore edits a document; here the document is only the text being composed, so it is empty between
/// compositions and the window's own text never has to be copied out.
/// </remarks>
internal sealed class TextCoreTextInput : IDisposable
{
    // The windows of one UI thread; TextCore raises its events on the thread that created the context.
    [ThreadStatic]
    private static List<TextCoreTextInput>? t_instances;

    private readonly IWindow _window;
    private readonly Action<string> _commit;
    private readonly Func<double> _scale;
    private readonly bool _forwardsKeys;
    private CoreTextEditContext? _context;
    private IPortableTextInputSource? _source;
    private PortableTextInput? _sent;
    private bool _attachFailed;

    // The composition, which is the whole of TextCore's document.
    private string _text = string.Empty;
    private int _caret;
    private bool _isComposing;
    // Where the caret was when the composition began: the input method puts its candidates there.
    private PortableTextInput? _compositionAnchor;

    private TextCoreTextInput(IWindow window, Action<string> commit, Func<double> scale, bool forwardsKeys)
    {
        _window = window;
        _commit = commit;
        _scale = scale;
        _forwardsKeys = forwardsKeys;
    }

    /// <summary>True on X11, where the host passes each key to the input method before it handles the key.</summary>
    internal bool ForwardsKeys => _forwardsKeys && _context != null;

    /// <summary>The input method for a window, or null where TextCore has none for this desktop.</summary>
    internal static TextCoreTextInput? TryCreate(IWindow window, Action<string> commit, Func<double> scale)
    {
        bool x11 = OperatingSystem.IsLinux() && window.Native?.Wayland is null && window.Native?.X11 is not null;
        if (!OperatingSystem.IsMacOS() && !(OperatingSystem.IsLinux() && (window.Native?.Wayland is not null || x11)))
        {
            return null;
        }

        var input = new TextCoreTextInput(window, commit, scale, x11);
        (t_instances ??= []).Add(input);
        return input;
    }

    /// <summary>
    /// On X11 GLFW passes keys to the input method over XIM, which shows no composition in the window and puts the
    /// candidates anywhere. Where TextCore can reach the input method over IBus instead (IBus itself, or Fcitx 5's
    /// IBus frontend), GLFW is told to open no XIM before it starts.
    /// </summary>
    internal static void PrepareX11BeforeGlfw(bool x11Session)
    {
        string? display = Environment.GetEnvironmentVariable("DISPLAY");
        if (!OperatingSystem.IsLinux() || !x11Session || string.IsNullOrEmpty(display) || !HasIBusAddress(display))
        {
            return;
        }

        // GLFW reads the variable from the C environment, which Environment.SetEnvironmentVariable does not change.
        setenv("XMODIFIERS", "@im=none", 1);
    }

    private static bool HasIBusAddress(string display)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("IBUS_ADDRESS")))
        {
            return true;
        }

        try
        {
            string? config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(config))
            {
                config = IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            }

            string number = display[(display.IndexOf(':') + 1)..].Split('.')[0];
            string directory = IO.Path.Combine(config, "ibus", "bus");
            return IO.Directory.Exists(directory) && IO.Directory.GetFiles(directory, $"*-unix-{number}").Length > 0;
        }
        catch (Exception ex) when (ex is IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    [Runtime.InteropServices.DllImport("libc", EntryPoint = "setenv")]
    private static extern int setenv(string name, string value, int overwrite);

    /// <summary>Tells every input method of the thread what has the keyboard focus and where its caret is.</summary>
    internal static void UpdateAll()
    {
        List<TextCoreTextInput>? instances = t_instances;
        for (int i = (instances?.Count ?? 0) - 1; i >= 0; i--)
        {
            instances![i].Update();
        }
    }

    internal void Update(IPortableTextInputSource? source) => _source = source;

    /// <summary>Connects to the input method now rather than when text first takes the keyboard focus.</summary>
    internal void Attach() => EnsureContext();

    /// <summary>
    /// Passes a key to the input method before the window handles it (X11 only).
    /// </summary>
    /// <returns>True when the input method took the key: the window must ignore it and the text it makes.</returns>
    internal bool ProcessKey(string? key, bool shift, bool control)
    {
        if (!ForwardsKeys || _sent == null || GetVirtualKey(key) is not { } virtualKey)
        {
            return false;
        }

        return _context!.ProcessKeyEvent(virtualKey, shift, control);
    }

    private void Update()
    {
        // A password is typed key by key, never composed.
        if (_source is not { } source || !source.TryGetPortableTextInput(out PortableTextInput input) ||
            input.Purpose == PortableTextInputPurpose.Password)
        {
            if (_sent != null)
            {
                _sent = null;
                EndComposition(commit: false);
                _context?.NotifyFocusLeave();
            }

            return;
        }

        input = input with
        {
            CaretX = Math.Floor(input.CaretX),
            CaretY = Math.Floor(input.CaretY),
            CaretWidth = Math.Max(1, Math.Ceiling(input.CaretWidth)),
            CaretHeight = Math.Max(1, Math.Ceiling(input.CaretHeight)),
        };
        if (_sent == input || !EnsureContext())
        {
            return;
        }

        CoreTextEditContext context = _context!;
        bool newTarget = _sent is not { } sent || !ReferenceEquals(sent.Target, input.Target);
        if (newTarget && _sent != null)
        {
            EndComposition(commit: false);
            context.NotifyFocusLeave();
        }

        _sent = input;
        context.InputScope = GetScope(input.Purpose);
        if (newTarget)
        {
            // IBus forgets a caret it was told before the focus came.
            context.NotifySelectionChanged(new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = 0 });
            context.NotifyFocusEnter();
        }

        NotifyCaret();
    }

    private void NotifyCaret()
    {
        PortableTextInput? anchor = (_isComposing ? _compositionAnchor : null) ?? _sent;
        if (anchor is { } caret)
        {
            _context?.NotifyCaretRectChanged(caret.CaretX, caret.CaretY, caret.CaretWidth, caret.CaretHeight, _scale());
        }
    }

    private bool EnsureContext()
    {
        if (_context != null)
        {
            return true;
        }

        if (_attachFailed)
        {
            return false;
        }

        var context = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
        context.TextRequested += (_, e) => e.Request.Text = _text;
        context.SelectionRequested += (_, e) =>
        {
            e.Request.StartCaretPosition = _caret;
            e.Request.EndCaretPosition = _caret;
        };
        context.CompositionStarted += (_, _) =>
        {
            _isComposing = true;
            _compositionAnchor = _sent;
            NotifyCaret();
        };
        context.CompositionCompleted += (_, _) => EndComposition(commit: true);
        context.TextUpdating += (_, e) => OnTextUpdating(e);
        context.LayoutRequested += (_, e) => OnLayoutRequested(e);
        context.FocusRemoved += (_, _) => EndComposition(commit: false);

        Silk.NET.Core.Contexts.INativeWindow? native = _window.Native;
        bool attached = OperatingSystem.IsMacOS()
            ? native?.Cocoa is { } cocoa && cocoa != 0 && context.AttachToWindowHandle(cocoa)
            : native?.Wayland is { } wayland
                ? context.AttachToWaylandSurface(wayland.Display, wayland.Surface)
                : native?.X11 is { } x11 && context.AttachToWindowHandle((nint)x11.Window, x11.Display);
        if (!attached)
        {
            // Nothing to type into here (no input method, or none this desktop offers): keys go to the window as before.
            _attachFailed = true;
            context.Dispose();
            return false;
        }

        _context = context;
        return true;
    }

    private void OnTextUpdating(CoreTextTextUpdatingEventArgs e)
    {
        int start = Math.Clamp(e.Range.StartCaretPosition, 0, _text.Length);
        int end = Math.Clamp(e.Range.EndCaretPosition, start, _text.Length);
        _text = string.Concat(_text.AsSpan(0, start), e.NewText, _text.AsSpan(end));
        _caret = Math.Clamp(e.NewSelection.EndCaretPosition, 0, _text.Length);
        if (_isComposing)
        {
            _source?.SetPortableComposition(_text, _caret);
            return;
        }

        // Text without a composition, such as a key the input method lets through: it is final at once.
        string text = _text;
        ResetText();
        if (text.Length > 0)
        {
            _commit(text);
        }
    }

    // The bridge keeps only what is being composed. Once that is handed over, the input method must count from an
    // empty text again: an adapter left at the end of the old text would place the next composition past it.
    private void ResetText()
    {
        _text = string.Empty;
        _caret = 0;
        _context?.NotifySelectionChanged(new CoreTextRange { StartCaretPosition = 0, EndCaretPosition = 0 });
    }

    private void EndComposition(bool commit)
    {
        string text = _text;
        bool wasComposing = _isComposing;
        ResetText();
        _isComposing = false;
        _compositionAnchor = null;
        if (wasComposing)
        {
            // The final text replaces what was composed, so that goes first.
            _source?.SetPortableComposition(string.Empty, -1);
        }

        if (commit && text.Length > 0)
        {
            _commit(text);
        }
    }

    private void OnLayoutRequested(CoreTextLayoutRequestedEventArgs e)
    {
        // Screen coordinates of the caret where the composition began: the window knows no layout of the composed text.
        PortableTextInput? anchor = (_isComposing ? _compositionAnchor : null) ?? _sent;
        if (anchor is not { } caret)
        {
            return;
        }

        var bounds = e.Request.LayoutBounds;
        var origin = _window.Position;
        bounds.TextBounds = new CoreTextRect
        {
            X = origin.X + caret.CaretX, Y = origin.Y + caret.CaretY, Width = caret.CaretWidth, Height = caret.CaretHeight,
        };
    }

    private static CoreTextInputScope GetScope(PortableTextInputPurpose purpose) => purpose switch
    {
        PortableTextInputPurpose.Digits or PortableTextInputPurpose.Number => CoreTextInputScope.Number,
        PortableTextInputPurpose.Phone => CoreTextInputScope.TelephoneNumber,
        PortableTextInputPurpose.Email => CoreTextInputScope.EmailAddress,
        PortableTextInputPurpose.Url => CoreTextInputScope.Url,
        _ => CoreTextInputScope.Default,
    };

    /// <summary>The Windows virtual key of a WPF key name, which is what TextCore takes.</summary>
    internal static int? GetVirtualKey(string? key) => key switch
    {
        null => null,
        { Length: 1 } when key[0] is >= 'A' and <= 'Z' => key[0],
        { Length: 2 } when key[0] == 'D' && key[1] is >= '0' and <= '9' => key[1],
        "Back" => 0x08,
        "Tab" => 0x09,
        "Enter" or "Return" => 0x0D,
        "Escape" => 0x1B,
        "Space" => 0x20,
        "PageUp" => 0x21,
        "PageDown" => 0x22,
        "End" => 0x23,
        "Home" => 0x24,
        "Left" => 0x25,
        "Up" => 0x26,
        "Right" => 0x27,
        "Down" => 0x28,
        "Delete" => 0x2E,
        "Semicolon" => 186,
        "Equal" => 187,
        "Comma" => 188,
        "Minus" => 189,
        "Period" => 190,
        "Slash" => 191,
        "LeftBracket" => 219,
        "BackSlash" => 220,
        "RightBracket" => 221,
        "Apostrophe" => 222,
        _ => null,
    };

    public void Dispose()
    {
        t_instances?.Remove(this);
        _source = null;
        _sent = null;
        _context?.Dispose();
        _context = null;
    }
}
