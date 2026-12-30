using System;
using global::ProGPU.Wayland;
using OpenAvalon.Desktop;

namespace System.Windows.Media.ProGPU.Platform;

internal static class SilkNetGlfwPlatformSelector
{
    internal const string LinuxWindowingEnvironmentVariable = DesktopGlfwPlatform.LinuxWindowingEnvironmentVariable;

    internal static bool ConfigureBeforeFirstGlfwUse() =>
        DesktopGlfwPlatform.ConfigureBeforeFirstGlfwUse(
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            string.Equals(Environment.GetEnvironmentVariable(LinuxWindowingEnvironmentVariable), "x11",
                StringComparison.OrdinalIgnoreCase));

    internal static bool RequiresClientApiForTransparentFramebuffer(
        bool transparentFramebuffer)
    {
        return !WaylandPlatform.IsUsed() && RequiresClientApiForTransparentFramebuffer(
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
        string? configuredPreference) =>
        DesktopGlfwPlatform.ResolvePreference(sessionType, waylandDisplay, x11Display, configuredPreference);
}
