using System;
using System.Collections.Generic;
using LeXtudio.UI.Text.Core;
using OpenAvalon.Desktop;
using ProGPU.Wpf.Interop;
using Silk.NET.Windowing;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Gives the input method of the desktop (<see cref="DesktopTextInput"/>, shared with Windows Forms) the
/// <see cref="IPortableTextInputSource"/> of a WPF window.
/// </summary>
internal sealed class TextCoreTextInput : IDesktopTextInputClient, IDisposable
{
    // The windows of one UI thread; TextCore raises its events on the thread that created the context.
    [ThreadStatic]
    private static List<TextCoreTextInput>? t_instances;

    private readonly Action<string> _commit;
    private readonly Func<double> _scale;
    private DesktopTextInput? _input;
    private IPortableTextInputSource? _source;

    private TextCoreTextInput(Action<string> commit, Func<double> scale)
    {
        _commit = commit;
        _scale = scale;
    }

    /// <summary>True on X11, where the host passes each key to the input method before it handles the key.</summary>
    internal bool ForwardsKeys => _input is { ForwardsKeys: true };

    /// <summary>The input method for a window, or null where TextCore has none for this desktop.</summary>
    internal static TextCoreTextInput? TryCreate(IWindow window, Action<string> commit, Func<double> scale)
    {
        var client = new TextCoreTextInput(commit, scale);
        client._input = DesktopTextInput.TryCreate(window, client);
        if (client._input == null)
        {
            return null;
        }

        (t_instances ??= []).Add(client);
        return client;
    }

    /// <summary>Tells every input method of the thread what has the keyboard focus and where its caret is.</summary>
    internal static void UpdateAll()
    {
        List<TextCoreTextInput>? instances = t_instances;
        for (int i = (instances?.Count ?? 0) - 1; i >= 0; i--)
        {
            instances![i]._input?.Update();
        }
    }

    internal void Update(IPortableTextInputSource? source) => _source = source;

    /// <summary>Connects to the input method now rather than when text first takes the keyboard focus.</summary>
    internal void Attach() => _input?.Attach();

    /// <inheritdoc cref="DesktopTextInput.Lend"/>
    internal CoreTextEditContext? Lend(object borrower, Action loanEnded) => _input?.Lend(borrower, loanEnded);

    /// <inheritdoc cref="DesktopTextInput.TakeBack"/>
    internal void TakeBack(object borrower) => _input?.TakeBack(borrower);

    /// <summary>
    /// Passes a key to the input method before the window handles it (X11 only).
    /// </summary>
    /// <returns>True when the input method took the key: the window must ignore it and the text it makes.</returns>
    internal bool ProcessKey(string? key, bool shift, bool control) =>
        _input is { } input && input.ProcessKey(GetVirtualKey(key), shift, control);

    double IDesktopTextInputClient.CaretScale => _scale();

    bool IDesktopTextInputClient.TryGetCaret(out DesktopTextCaret caret)
    {
        // A password is typed key by key, never composed.
        if (_source is not { } source || !source.TryGetPortableTextInput(out PortableTextInput input) ||
            input.Purpose == PortableTextInputPurpose.Password)
        {
            caret = default;
            return false;
        }

        caret = new DesktopTextCaret(input.Target, input.CaretX, input.CaretY, input.CaretWidth, input.CaretHeight,
            GetScope(input.Purpose));
        return true;
    }

    void IDesktopTextInputClient.SetComposition(string text, int caret) => _source?.SetPortableComposition(text, caret);

    void IDesktopTextInputClient.Commit(string text) => _commit(text);

    private static CoreTextInputScope GetScope(PortableTextInputPurpose purpose) => purpose switch
    {
        PortableTextInputPurpose.Digits => CoreTextInputScope.Digits,
        PortableTextInputPurpose.Number => CoreTextInputScope.Number,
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
        "OemSemicolon" => 186,
        "OemPlus" => 187,
        "OemComma" => 188,
        "OemMinus" => 189,
        "OemPeriod" => 190,
        "OemQuestion" => 191,
        "OemOpenBrackets" => 219,
        "OemPipe" => 220,
        "OemCloseBrackets" => 221,
        "OemQuotes" => 222,
        _ => null,
    };

    public void Dispose()
    {
        t_instances?.Remove(this);
        _source = null;
        _input?.Dispose();
        _input = null;
    }
}
