namespace ProGPU.Wpf.Interop;

/// <summary>
/// The primary selection of X11 and Wayland: selecting text offers it, and a middle click pastes it. The platform
/// layer registers it where the desktop has one; elsewhere (Windows, macOS, phones) nothing is registered and text
/// editing behaves as in WPF.
/// </summary>
public static class PortablePrimarySelection
{
    private static Func<string?>? s_getText;
    private static Action<string>? s_setText;

    /// <summary>True when a platform registered a primary selection.</summary>
    public static bool IsAvailable => s_getText != null;

    public static IDisposable Register(Func<string?> getText, Action<string> setText)
    {
        ArgumentNullException.ThrowIfNull(getText);
        ArgumentNullException.ThrowIfNull(setText);
        s_getText = getText;
        s_setText = setText;
        return new Registration(getText);
    }

    /// <summary>The text last selected in any application, or null.</summary>
    public static string? GetText()
    {
        try
        {
            return s_getText?.Invoke();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Offers <paramref name="text"/> as the primary selection; empty text is ignored.</summary>
    public static void SetText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            s_setText?.Invoke(text);
        }
        catch (Exception)
        {
        }
    }

    private sealed class Registration(Func<string?> getText) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(s_getText, getText))
            {
                s_getText = null;
                s_setText = null;
            }
        }
    }
}
