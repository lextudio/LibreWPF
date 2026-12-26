using System;
using Silk.NET.GLFW;

namespace System.Windows.Media.ProGPU.Platform;

internal enum LinuxGlfwPlatformPreference
{
    Any,
    Wayland,
    X11
}

internal static class SilkNetGlfwPlatformSelector
{
    private const int GlfwPlatformHint = 0x00050003;
    private const int GlfwPlatformWayland = 0x00060003;
    private const int GlfwPlatformX11 = 0x00060004;
    internal const string LinuxWindowingEnvironmentVariable = "PROGPU_WPF_LINUX_WINDOWING";
    private static readonly object s_gate = new();
    private static bool s_configurationAttempted;

    /// <remarks>Also with LibreWPF's own Wayland windows: LibreWinForms' windows in the same process are GLFW's.</remarks>
    internal static bool ConfigureBeforeFirstGlfwUse()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        global::OpenAvalon.Desktop.DesktopTextInput.PrepareX11BeforeGlfw(
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            string.Equals(Environment.GetEnvironmentVariable(LinuxWindowingEnvironmentVariable), "x11",
                StringComparison.OrdinalIgnoreCase));

        // Before anything below can load GLFW: a RID-less build keeps it under runtimes/linux-<arch>/native,
        // which Silk.NET does not probe on Ubuntu.
        global::ProGPU.Backend.GlfwLibraryResolver.EnsureRegistered();

        LinuxGlfwPlatformPreference preference = ResolvePreference(
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("DISPLAY"),
            Environment.GetEnvironmentVariable(LinuxWindowingEnvironmentVariable));
        if (preference == LinuxGlfwPlatformPreference.Any)
        {
            return false;
        }

        lock (s_gate)
        {
            if (s_configurationAttempted || GlfwProvider.GLFW.IsValueCreated)
            {
                return false;
            }

            s_configurationAttempted = true;
            int platform = preference == LinuxGlfwPlatformPreference.X11
                ? GlfwPlatformX11
                : GlfwPlatformWayland;
            GlfwProvider.UninitializedGLFW.Value.InitHint(
                (InitHint)GlfwPlatformHint,
                platform);
            return true;
        }
    }

    /// <summary>
    /// Whether this process shows LibreWPF's own Wayland windows: in every Wayland session, unless the variable says
    /// otherwise or the compositor lacks something they need.
    /// </summary>
    internal static bool UsesOwnWaylandWindows() =>
        OperatingSystem.IsLinux() &&
        WantsOwnWaylandWindows(
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable(LinuxWindowingEnvironmentVariable)) &&
        Wayland.WaylandConnection.IsUsable;

    internal static bool WantsOwnWaylandWindows(
        string? sessionType,
        string? waylandDisplay,
        string? configuredPreference) =>
        string.Equals(configuredPreference, "wayland", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(configuredPreference, "wayland-glfw", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(configuredPreference, "x11", StringComparison.OrdinalIgnoreCase) &&
        IsWaylandSession(sessionType, waylandDisplay);

    private static bool IsWaylandSession(string? sessionType, string? waylandDisplay) =>
        string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrWhiteSpace(waylandDisplay);

    internal static bool RequiresClientApiForTransparentFramebuffer(
        bool transparentFramebuffer)
    {
        return !UsesOwnWaylandWindows() && RequiresClientApiForTransparentFramebuffer(
            OperatingSystem.IsLinux(),
            transparentFramebuffer,
            Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"),
            Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("DISPLAY"),
            Environment.GetEnvironmentVariable(LinuxWindowingEnvironmentVariable));
    }

    internal static bool RequiresClientApiForTransparentFramebuffer(
        bool isLinux,
        bool transparentFramebuffer,
        string? sessionType,
        string? waylandDisplay,
        string? x11Display,
        string? configuredPreference)
    {
        if (!isLinux || !transparentFramebuffer)
        {
            return false;
        }

        LinuxGlfwPlatformPreference preference = ResolvePreference(
            sessionType,
            waylandDisplay,
            x11Display,
            configuredPreference);
        if (preference != LinuxGlfwPlatformPreference.Any)
        {
            return preference == LinuxGlfwPlatformPreference.X11;
        }

        return string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrWhiteSpace(waylandDisplay)
                && !string.IsNullOrWhiteSpace(x11Display));
    }

    /// <summary>What GLFW uses where the own Wayland windows are not wanted or not possible.</summary>
    internal static LinuxGlfwPlatformPreference ResolvePreference(
        string? sessionType,
        string? waylandDisplay,
        string? x11Display,
        string? configuredPreference)
    {
        if (string.Equals(configuredPreference, "x11", StringComparison.OrdinalIgnoreCase))
        {
            return LinuxGlfwPlatformPreference.X11;
        }

        if (string.Equals(configuredPreference, "wayland", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(configuredPreference, "wayland-glfw", StringComparison.OrdinalIgnoreCase))
        {
            return LinuxGlfwPlatformPreference.Wayland;
        }

        if (IsWaylandSession(sessionType, waylandDisplay) && !string.IsNullOrWhiteSpace(x11Display))
        {
            // GLFW cannot position Wayland toplevels and does not expose the
            // xdg_toplevel + input serial needed by xdg_toplevel.move. Prefer
            // XWayland when it is available so WPF DragMove, floating docking
            // windows, native popup ownership, and screen coordinates retain
            // their desktop semantics.
            return LinuxGlfwPlatformPreference.X11;
        }

        return LinuxGlfwPlatformPreference.Any;
    }
}
