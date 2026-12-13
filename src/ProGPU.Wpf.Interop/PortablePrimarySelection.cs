namespace ProGPU.Wpf.Interop;

/// <summary>
/// The primary selection of X11 and Wayland: selecting text offers it, and a middle click pastes it. The platform
/// layer registers it on Linux only; elsewhere (Windows, macOS, phones) nothing is registered and text editing
/// behaves as in WPF.
/// </summary>
/// <remarks>
/// Off by default, because WPF has no such behaviour and a stray middle click would paste text. An application turns
/// it on with the AppContext switch <see cref="EnableSwitchName"/>, for example in its project file:
/// <code>
/// &lt;ItemGroup&gt;
///   &lt;RuntimeHostConfigurationOption Include="LibreWPF.EnablePrimarySelection" Value="true" /&gt;
/// &lt;/ItemGroup&gt;
/// </code>
/// or with <c>AppContext.SetSwitch("LibreWPF.EnablePrimarySelection", true)</c> at startup.
/// </remarks>
public static class PortablePrimarySelection
{
    /// <summary>The AppContext switch that turns the primary selection on.</summary>
    public const string EnableSwitchName = "LibreWPF.EnablePrimarySelection";

    private static Func<string?>? s_getText;
    private static Action<string>? s_setText;

    /// <summary>True when a platform registered a primary selection and the application turned it on.</summary>
    public static bool IsAvailable =>
        s_getText != null && AppContext.TryGetSwitch(EnableSwitchName, out bool enabled) && enabled;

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
            return IsAvailable ? s_getText!.Invoke() : null;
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
            if (IsAvailable)
            {
                s_setText!.Invoke(text);
            }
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
