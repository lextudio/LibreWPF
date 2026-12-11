namespace ProGPU.Wpf.Interop;

public enum PortableTextInputPurpose
{
    Text,
    Password,
    Digits,
    Number,
    Phone,
    Email,
    Url
}

/// <summary>The element that text goes to, and where its caret is in the window's logical coordinates.</summary>
/// <param name="Target">Identifies the element; an input method starts afresh with another one.</param>
public readonly record struct PortableTextInput(
    object Target,
    double CaretX,
    double CaretY,
    double CaretWidth,
    double CaretHeight,
    PortableTextInputPurpose Purpose,
    bool IsMultiline);

/// <summary>A window that tells the host's input method about its text and shows what is being composed.</summary>
public interface IPortableTextInputSource
{
    /// <returns>False when nothing with keyboard focus takes text.</returns>
    bool TryGetPortableTextInput(out PortableTextInput input);

    /// <summary>
    /// Shows <paramref name="text"/> at the caret as text the input method is still composing; empty when it has
    /// finished. The final text arrives as ordinary text input.
    /// </summary>
    /// <param name="caret">Where the input method's own caret is in the text, or -1 to show none.</param>
    void SetPortableComposition(string text, int caret);
}
