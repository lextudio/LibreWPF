using System;
using System.Threading;
using System.Threading.Tasks;
using ProGPU.Wpf.Interop;
using Tmds.DBus.Protocol;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Whether the user of a Linux desktop prefers dark programs, from the Settings portal
/// (<c>org.freedesktop.appearance</c>, <c>color-scheme</c>), which GNOME, KDE and others answer.
/// </summary>
/// <remarks>The session bus is asked only when a program first wants to know, such as one with ThemeMode.System.</remarks>
internal sealed class LinuxSystemTheme : IPortableSystemThemeSource
{
    private const string Destination = "org.freedesktop.portal.Desktop";
    private const string DesktopPath = "/org/freedesktop/portal/desktop";
    private const string SettingsInterface = "org.freedesktop.portal.Settings";
    private const string AppearanceNamespace = "org.freedesktop.appearance";
    private const string ColorSchemeKey = "color-scheme";

    // The portal may have to be started first. A later answer comes as a change.
    private static readonly TimeSpan s_firstAnswerLimit = TimeSpan.FromMilliseconds(500);

    private readonly Lock _gate = new();
    private Task? _start;
    private SynchronizationContext? _context;
    private PortableSystemTheme _theme;
    private bool _isFirstCallOver;

    public PortableWpfServiceKey ServiceKey => PortableWpfServiceKey.PresentationFramework;

    public event EventHandler? SystemThemeChanged;

    /// <summary>Registers the source, unless the program's head has one of its own.</summary>
    internal static void EnsureRegistered()
    {
        if (OperatingSystem.IsLinux() &&
            !PortableWpfServiceRegistry.TryGetSystemThemeSource(PortableWpfServiceKey.PresentationFramework, out _))
        {
            PortableWpfServiceRegistry.RegisterSystemThemeSource(new LinuxSystemTheme());
        }
    }

    public bool TryGetSystemTheme(out PortableSystemTheme theme)
    {
        Task? first = null;
        lock (_gate)
        {
            _context ??= SynchronizationContext.Current;
            _start ??= Task.Run(StartAsync);
            if (!_isFirstCallOver)
            {
                first = _start;
            }
        }

        if (first is not null)
        {
            Task.WaitAny([first], s_firstAnswerLimit);
        }

        lock (_gate)
        {
            _isFirstCallOver = true;
            theme = _theme;
        }

        return theme != PortableSystemTheme.Unknown;
    }

    /// <summary>0 is no preference, 1 dark, 2 light; the portal wants other values taken for 0.</summary>
    internal static PortableSystemTheme GetTheme(uint colorScheme) =>
        colorScheme == 1 ? PortableSystemTheme.Dark : PortableSystemTheme.Light;

    private async Task StartAsync()
    {
        try
        {
            if (DBusAddress.Session is not { } address)
            {
                return;
            }

            // It lives as long as the program: the source stays registered.
            DBusConnection connection = new(address);
            await connection.ConnectAsync().ConfigureAwait(false);
            await connection.WatchSignalAsync<uint?>(
                Destination, DesktopPath, SettingsInterface, "SettingChanged",
                static (message, _) =>
                {
                    Reader reader = message.GetBodyReader();
                    return reader.ReadString() == AppearanceNamespace && reader.ReadString() == ColorSchemeKey
                        ? GetNumber(reader.ReadVariantValue())
                        : null;
                },
                notification =>
                {
                    if (notification.HasValue)
                    {
                        Set(notification.Value);
                    }
                },
                ObserverFlags.None, false, null).ConfigureAwait(false);
            Set(await connection.CallMethodAsync(
                CreateRead(connection), static (message, _) => GetNumber(message.GetBodyReader().ReadVariantValue()), null)
                .ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is DBusConnectFailedException or DBusConnectionException
            or DBusErrorReplyException or InvalidOperationException)
        {
            // No session bus, no portal or no such setting: the theme stays unknown, and WPF is light.
        }
    }

    // "Read" is in every version of the portal; "ReadOne" came with the second.
    private static MessageBuffer CreateRead(DBusConnection connection)
    {
        using MessageWriter writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Destination, DesktopPath, SettingsInterface, "Read", "ss");
        writer.WriteString(AppearanceNamespace);
        writer.WriteString(ColorSchemeKey);
        return writer.CreateMessage();
    }

    // "Read" puts the value into a variant of its own.
    private static uint? GetNumber(VariantValue value)
    {
        while (value.Type == VariantValueType.Variant)
        {
            value = value.GetVariantValue();
        }

        return value.Type == VariantValueType.UInt32 ? value.GetUInt32() : null;
    }

    private void Set(uint? colorScheme)
    {
        if (colorScheme is not { } number)
        {
            return;
        }

        SynchronizationContext? context;
        lock (_gate)
        {
            PortableSystemTheme theme = GetTheme(number);
            if (theme == _theme)
            {
                return;
            }

            _theme = theme;
            if (!_isFirstCallOver)
            {
                return; // The first caller is still waiting for it.
            }

            context = _context;
        }

        if (context is not null)
        {
            context.Post(_ => SystemThemeChanged?.Invoke(this, EventArgs.Empty), null);
        }
        else
        {
            SystemThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
