using System;
using System.Text;
using NWayland.Protocols.TextInputUnstableV3;
using NWayland.Protocols.Wayland;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>The input method of the session, such as IBus or Fcitx, as the compositor passes it on.</summary>
internal sealed class WaylandTextInput
{
    private readonly WaylandConnection _connection;
    private readonly ZwpTextInputV3 _input;
    private WaylandWindow? _window;
    private IPortableTextInputSource? _source;
    private PortableTextInput? _sent;
    private bool _isComposing;

    // What the input method says counts together, when it says done.
    private string _preedit = string.Empty;
    private int _preeditCaret = -1;
    private string _commit = string.Empty;

    internal WaylandTextInput(WaylandConnection connection, ZwpTextInputManagerV3 manager, WlSeat seat)
    {
        _connection = connection;
        _input = manager.GetTextInput(seat, new Listener(this));
    }

    /// <summary>Tells the input method what has the keyboard focus and where its caret is.</summary>
    internal void Update()
    {
        WaylandWindow? window = _window;
        while (window is { TextInputSource: null })
        {
            window = window.PopupParent;
        }

        if (window?.TextInputSource is not { } source)
        {
            return;
        }

        _source = source;
        if (!source.TryGetPortableTextInput(out PortableTextInput input))
        {
            if (_sent != null)
            {
                _sent = null;
                _input.Disable();
                _input.Commit();
                _connection.Flush();
                Compose(string.Empty, -1);
            }

            return;
        }

        var offset = window.Position - _window!.Position;
        input = input with
        {
            CaretX = Math.Floor(input.CaretX) + offset.X,
            CaretY = Math.Floor(input.CaretY) + offset.Y,
            CaretWidth = Math.Max(1, Math.Ceiling(input.CaretWidth)),
            CaretHeight = Math.Max(1, Math.Ceiling(input.CaretHeight)),
        };
        if (_sent == input)
        {
            return;
        }

        if (_sent is not { } sent || !ReferenceEquals(sent.Target, input.Target))
        {
            if (_sent != null)
            {
                Compose(string.Empty, -1);
            }

            _input.Enable();
        }

        _sent = input;
        _input.SetContentType(GetHint(input), GetPurpose(input.Purpose));
        _input.SetCursorRectangle(
            (int)input.CaretX, (int)input.CaretY, (int)input.CaretWidth, (int)input.CaretHeight);
        _input.Commit();
        _connection.Flush();
    }

    /// <summary>The number of UTF-16 units before a position in the UTF-8 form of the text; -1 for none.</summary>
    internal static int GetCaret(string text, int byteOffset)
    {
        if (byteOffset < 0)
        {
            return -1;
        }

        int bytes = 0;
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (bytes >= byteOffset)
            {
                break;
            }

            bytes += rune.Utf8SequenceLength;
            index += rune.Utf16SequenceLength;
        }

        return index;
    }

    private static ZwpTextInputV3.ContentHintEnum GetHint(PortableTextInput input) =>
        (input.IsMultiline ? ZwpTextInputV3.ContentHintEnum.Multiline : ZwpTextInputV3.ContentHintEnum.None) |
        (input.Purpose == PortableTextInputPurpose.Password
            ? ZwpTextInputV3.ContentHintEnum.HiddenText | ZwpTextInputV3.ContentHintEnum.SensitiveData
            : ZwpTextInputV3.ContentHintEnum.None);

    private static ZwpTextInputV3.ContentPurposeEnum GetPurpose(PortableTextInputPurpose purpose) => purpose switch
    {
        PortableTextInputPurpose.Password => ZwpTextInputV3.ContentPurposeEnum.Password,
        PortableTextInputPurpose.Digits => ZwpTextInputV3.ContentPurposeEnum.Digits,
        PortableTextInputPurpose.Number => ZwpTextInputV3.ContentPurposeEnum.Number,
        PortableTextInputPurpose.Phone => ZwpTextInputV3.ContentPurposeEnum.Phone,
        PortableTextInputPurpose.Email => ZwpTextInputV3.ContentPurposeEnum.Email,
        PortableTextInputPurpose.Url => ZwpTextInputV3.ContentPurposeEnum.Url,
        _ => ZwpTextInputV3.ContentPurposeEnum.Normal,
    };

    private void Compose(string text, int caret)
    {
        if (text.Length > 0 || _isComposing)
        {
            _isComposing = text.Length > 0;
            _source?.SetPortableComposition(text, caret);
        }
    }

    private void Done()
    {
        (string text, string preedit, int caret) = (_commit, _preedit, GetCaret(_preedit, _preeditCaret));
        _commit = _preedit = string.Empty;
        _preeditCaret = -1;
        // The final text replaces what was composed, so that goes first.
        bool continues = text.Length == 0;
        _connection.Post(() => Compose(continues ? preedit : string.Empty, caret));
        if (!continues)
        {
            _connection.Input.TypeText(text);
            if (preedit.Length > 0)
            {
                _connection.Post(() => Compose(preedit, caret));
            }
        }
    }

    private sealed class Listener(WaylandTextInput owner) : ZwpTextInputV3.Listener
    {
        protected override void Enter(ZwpTextInputV3 eventSender, WlSurface surface)
        {
            owner._window = owner._connection.FindWindow(surface);
            owner._sent = null;
        }

        protected override void Leave(ZwpTextInputV3 eventSender, WlSurface surface)
        {
            owner._window = null;
            owner._sent = null;
            owner._input.Disable();
            owner._input.Commit();
            owner._connection.Post(() => owner.Compose(string.Empty, -1));
        }

        protected override void PreeditString(ZwpTextInputV3 eventSender, string text, int cursorBegin, int cursorEnd)
        {
            owner._preedit = text ?? string.Empty;
            owner._preeditCaret = cursorBegin;
        }

        protected override void CommitString(ZwpTextInputV3 eventSender, string text) =>
            owner._commit = text ?? string.Empty;

        protected override void Done(ZwpTextInputV3 eventSender, uint serial) => owner.Done();
    }
}
