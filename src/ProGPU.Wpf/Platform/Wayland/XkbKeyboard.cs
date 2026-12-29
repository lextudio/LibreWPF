using System;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Input;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The keyboard layout the compositor sent: which key and which text a key code stands for.</summary>
internal sealed unsafe class XkbKeyboard : IDisposable
{
    private const string Library = "libxkbcommon.so.0";
    private const int FormatTextV1 = 1;
    private const int ProtRead = 1;
    private const int MapPrivate = 2;
    private const int StateDepressed = 1;
    private const int StateLatched = 2;
    private const int ComposeComposing = 1;
    private const int ComposeComposed = 2;
    private const int ComposeCancelled = 3;

    private nint _context;
    private nint _keymap;
    private nint _state;
    private nint _composeTable;
    private nint _composeState;

    /// <summary>Reads the layout and closes the descriptor. Null when there is no usable one.</summary>
    internal static XkbKeyboard? TryCreate(int descriptor, uint size, bool isXkb)
    {
        void* text = isXkb ? mmap(null, size, ProtRead, MapPrivate, descriptor, 0) : (void*)-1;
        close(descriptor);
        if (text == (void*)-1)
        {
            return null;
        }

        var keyboard = new XkbKeyboard();
        try
        {
            // The text ends with a zero byte that counts in the size.
            return keyboard.Load((byte*)text, size == 0 ? 0 : size - 1) ? keyboard : null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        finally
        {
            munmap(text, size);
            if (keyboard._state == 0)
            {
                keyboard.Dispose();
            }
        }
    }

    private bool Load(byte* text, nuint length)
    {
        _context = xkb_context_new(0);
        if (_context == 0)
        {
            return false;
        }

        _keymap = xkb_keymap_new_from_buffer(_context, text, length, FormatTextV1, 0);
        if (_keymap == 0)
        {
            return false;
        }

        _state = xkb_state_new(_keymap);
        // Dead keys and the Compose key. Without a table for the locale they type nothing special.
        string locale = FirstNonEmpty("LC_ALL", "LC_CTYPE", "LANG") ?? "C";
        _composeTable = xkb_compose_table_new_from_locale(_context, locale, 0);
        if (_composeTable != 0)
        {
            _composeState = xkb_compose_state_new(_composeTable, 0);
        }

        return _state != 0;
    }

    private static string? FirstNonEmpty(params ReadOnlySpan<string> variables)
    {
        foreach (string variable in variables)
        {
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value)
            {
                return value;
            }
        }

        return null;
    }

    internal void SetModifiers(uint depressed, uint latched, uint locked, uint group) =>
        _ = xkb_state_update_mask(_state, depressed, latched, locked, 0, 0, group);

    /// <summary>The modifiers that count now, held or set by sticky keys. Locks do not count.</summary>
    internal WaylandModifiers ActiveModifiers =>
        (IsActive("Control") ? WaylandModifiers.Control : 0) | (IsActive("Shift") ? WaylandModifiers.Shift : 0) |
        (IsActive("Mod1") ? WaylandModifiers.Alt : 0) | (IsActive("Mod4") ? WaylandModifiers.Super : 0);

    private bool IsActive(string name) =>
        xkb_state_mod_name_is_active(_state, name, StateDepressed | StateLatched) == 1;

    internal bool Repeats(uint code) => xkb_keymap_key_repeats(_keymap, code + 8) != 0;

    /// <summary>The text a key press types with the modifiers of this moment; empty for a key without text.</summary>
    internal string GetText(uint code)
    {
        byte* buffer = stackalloc byte[64];
        int length;
        if (_composeState != 0)
        {
            xkb_compose_state_feed(_composeState, xkb_state_key_get_one_sym(_state, code + 8));
            switch (xkb_compose_state_get_status(_composeState))
            {
                case ComposeComposing:
                    return string.Empty;
                case ComposeCancelled:
                    xkb_compose_state_reset(_composeState);
                    return string.Empty;
                case ComposeComposed:
                    length = xkb_compose_state_get_utf8(_composeState, buffer, 64);
                    xkb_compose_state_reset(_composeState);
                    return Printable(buffer, length);
            }
        }

        length = xkb_state_key_get_utf8(_state, code + 8, buffer, 64);
        return Printable(buffer, length);
    }

    private static string Printable(byte* buffer, int length)
    {
        string text = Encoding.UTF8.GetString(buffer, Math.Clamp(length, 0, 63));
        // Enter, Tab, Backspace, Escape and Delete are keys, not text.
        return text.Length > 0 && !char.IsControl(text[0]) ? text : string.Empty;
    }

    /// <summary>
    /// The key of an evdev code. Letters, punctuation and the keys that type nothing follow the layout, as virtual
    /// keys do on Windows: Ctrl+A is the key that types "a", and Caps Lock can be Escape. Digits and the keypad go
    /// by their place on the keyboard, and so does a layout without Latin letters.
    /// </summary>
    internal static Key Translate(uint code, XkbKeyboard? keyboard)
    {
        uint symbol = 0;
        if (keyboard != null)
        {
            uint* symbols;
            uint layout = xkb_state_key_get_layout(keyboard._state, code + 8);
            if (xkb_keymap_key_get_syms_by_level(keyboard._keymap, code + 8, layout, 0, &symbols) == 1)
            {
                symbol = symbols[0];
            }
        }

        return Translate(code, symbol);
    }

    /// <summary>The key of an evdev code whose key has this keysym without modifiers; zero for none.</summary>
    internal static Key Translate(uint code, uint symbol)
    {
        Key place = code < s_keys.Length ? s_keys[code] : code switch
        {
            >= 183 and <= 194 => Key.F13 + (int)(code - 183),
            _ => Key.Unknown,
        };
        // Windows names the keys of the digit row after the digits, also where they type something else first.
        bool isDigit = place is >= Key.Number0 and <= Key.Number9;
        Key named = symbol switch
        {
            >= 'a' and <= 'z' => Key.A + (int)(symbol - 'a'),
            >= '0' and <= '9' => Key.Number0 + (int)(symbol - '0'),
            ',' when !isDigit => Key.Comma,
            '.' when !isDigit => Key.Period,
            '/' when !isDigit => Key.Slash,
            ';' when !isDigit => Key.Semicolon,
            '\'' when !isDigit => Key.Apostrophe,
            '[' when !isDigit => Key.LeftBracket,
            ']' when !isDigit => Key.RightBracket,
            '-' when !isDigit => Key.Minus,
            '=' when !isDigit => Key.Equal,
            '`' when !isDigit => Key.GraveAccent,
            '\\' when !isDigit && place != Key.World1 => Key.BackSlash,
            ' ' => Key.Space,
            // xkbcommon-keysyms.h
            0xff08 => Key.Backspace,
            0xff09 or 0xfe20 => Key.Tab,
            0xff0d => Key.Enter,
            0xff13 => Key.Pause,
            0xff14 => Key.ScrollLock,
            0xff1b => Key.Escape,
            0xff50 => Key.Home,
            0xff51 => Key.Left,
            0xff52 => Key.Up,
            0xff53 => Key.Right,
            0xff54 => Key.Down,
            0xff55 => Key.PageUp,
            0xff56 => Key.PageDown,
            0xff57 => Key.End,
            0xff61 => Key.PrintScreen,
            0xff63 => Key.Insert,
            0xff67 => Key.Menu,
            0xff7f => Key.NumLock,
            >= 0xffbe and <= 0xffd5 => Key.F1 + (int)(symbol - 0xffbe),
            0xffe1 => Key.ShiftLeft,
            0xffe2 => Key.ShiftRight,
            0xffe3 => Key.ControlLeft,
            0xffe4 => Key.ControlRight,
            0xffe5 => Key.CapsLock,
            0xffe9 or 0xffe7 => Key.AltLeft,
            0xffea or 0xffe8 => Key.AltRight,
            0xffeb => Key.SuperLeft,
            0xffec => Key.SuperRight,
            0xffff => Key.Delete,
            _ => Key.Unknown,
        };
        // AltGr only chooses the characters of other keys. Reported as Alt, it would open the menu and make shortcuts of them.
        if (symbol == 0xfe03)
        {
            return Key.Unknown;
        }

        if (named != Key.Unknown)
        {
            return named;
        }

        // On-screen keyboards make layouts of their own that put characters on any code. A key that types something
        // is never Escape or Enter.
        bool types = symbol is (>= 0x20 and < 0xfd00) or >= 0x1000000;
        return types && place is not ((>= Key.Space and <= Key.GraveAccent) or Key.World1) ? Key.Unknown : place;
    }

    // linux/input-event-codes.h, from KEY_RESERVED (0) to KEY_COMPOSE (127).
    private static readonly Key[] s_keys =
    [
        Key.Unknown, Key.Escape, Key.Number1, Key.Number2, Key.Number3, Key.Number4, Key.Number5, Key.Number6,
        Key.Number7, Key.Number8, Key.Number9, Key.Number0, Key.Minus, Key.Equal, Key.Backspace, Key.Tab,
        Key.Q, Key.W, Key.E, Key.R, Key.T, Key.Y, Key.U, Key.I,
        Key.O, Key.P, Key.LeftBracket, Key.RightBracket, Key.Enter, Key.ControlLeft, Key.A, Key.S,
        Key.D, Key.F, Key.G, Key.H, Key.J, Key.K, Key.L, Key.Semicolon,
        Key.Apostrophe, Key.GraveAccent, Key.ShiftLeft, Key.BackSlash, Key.Z, Key.X, Key.C, Key.V,
        Key.B, Key.N, Key.M, Key.Comma, Key.Period, Key.Slash, Key.ShiftRight, Key.KeypadMultiply,
        Key.AltLeft, Key.Space, Key.CapsLock, Key.F1, Key.F2, Key.F3, Key.F4, Key.F5,
        Key.F6, Key.F7, Key.F8, Key.F9, Key.F10, Key.NumLock, Key.ScrollLock, Key.Keypad7,
        Key.Keypad8, Key.Keypad9, Key.KeypadSubtract, Key.Keypad4, Key.Keypad5, Key.Keypad6, Key.KeypadAdd, Key.Keypad1,
        Key.Keypad2, Key.Keypad3, Key.Keypad0, Key.KeypadDecimal, Key.Unknown, Key.Unknown, Key.World1, Key.F11,
        Key.F12, Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown,
        Key.KeypadEnter, Key.ControlRight, Key.KeypadDivide, Key.PrintScreen, Key.AltRight, Key.Unknown, Key.Home, Key.Up,
        Key.PageUp, Key.Left, Key.Right, Key.End, Key.Down, Key.PageDown, Key.Insert, Key.Delete,
        Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.KeypadEqual, Key.Unknown, Key.Pause,
        Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.Unknown, Key.SuperLeft, Key.SuperRight, Key.Menu,
    ];

    public void Dispose()
    {
        if (_composeState != 0) xkb_compose_state_unref(_composeState);
        if (_composeTable != 0) xkb_compose_table_unref(_composeTable);
        if (_state != 0) xkb_state_unref(_state);
        if (_keymap != 0) xkb_keymap_unref(_keymap);
        if (_context != 0) xkb_context_unref(_context);
        _composeState = _composeTable = _state = _keymap = _context = 0;
    }

    [DllImport("libc")] private static extern void* mmap(void* address, nuint length, int protection, int flags, int fd, nint offset);
    [DllImport("libc")] private static extern int munmap(void* address, nuint length);
    [DllImport("libc")] private static extern int close(int fd);
    [DllImport(Library)] private static extern nint xkb_context_new(int flags);
    [DllImport(Library)] private static extern void xkb_context_unref(nint context);
    [DllImport(Library)] private static extern nint xkb_keymap_new_from_buffer(nint context, byte* buffer, nuint length, int format, int flags);
    [DllImport(Library)] private static extern void xkb_keymap_unref(nint keymap);
    [DllImport(Library)] private static extern int xkb_keymap_key_repeats(nint keymap, uint key);
    [DllImport(Library)] private static extern int xkb_keymap_key_get_syms_by_level(nint keymap, uint key, uint layout, uint level, uint** symbols);
    [DllImport(Library)] private static extern nint xkb_state_new(nint keymap);
    [DllImport(Library)] private static extern void xkb_state_unref(nint state);
    [DllImport(Library)] private static extern uint xkb_state_key_get_layout(nint state, uint key);
    [DllImport(Library)] private static extern uint xkb_state_key_get_one_sym(nint state, uint key);
    [DllImport(Library)] private static extern int xkb_state_key_get_utf8(nint state, uint key, byte* buffer, nuint size);
    [DllImport(Library)] private static extern uint xkb_state_update_mask(nint state, uint depressed, uint latched, uint locked, uint depressedLayout, uint latchedLayout, uint lockedLayout);
    [DllImport(Library)] private static extern int xkb_state_mod_name_is_active(nint state, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type);
    [DllImport(Library)] private static extern nint xkb_compose_table_new_from_locale(nint context, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale, int flags);
    [DllImport(Library)] private static extern void xkb_compose_table_unref(nint table);
    [DllImport(Library)] private static extern nint xkb_compose_state_new(nint table, int flags);
    [DllImport(Library)] private static extern void xkb_compose_state_unref(nint state);
    [DllImport(Library)] private static extern int xkb_compose_state_feed(nint state, uint symbol);
    [DllImport(Library)] private static extern int xkb_compose_state_get_status(nint state);
    [DllImport(Library)] private static extern int xkb_compose_state_get_utf8(nint state, byte* buffer, nuint size);
    [DllImport(Library)] private static extern void xkb_compose_state_reset(nint state);
}
