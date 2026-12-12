using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Media.ProGPU.Platform.Wayland;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Registers the primary selection on Linux: Wayland's zwp_primary_selection_v1 for windows on a Wayland
/// connection, and X11's PRIMARY through xclip or xsel (as the X11 clipboard does) for the rest.
/// </summary>
internal static class LinuxPrimarySelection
{
    private static readonly TimeSpan s_readPatience = TimeSpan.FromSeconds(2);
    private static bool s_registered;

    internal static void EnsureRegistered()
    {
        if (s_registered || !OperatingSystem.IsLinux())
        {
            return;
        }

        s_registered = true;
        PortablePrimarySelection.Register(GetText, SetText);
    }

    private static string? GetText()
    {
        if (WaylandConnection.Current is { } wayland)
        {
            return wayland.PrimarySelection?.TryGetText(out string? text) == true ? text : null;
        }

        return RunX11("xclip", "-selection primary -out", null) ?? RunX11("xsel", "--primary --output", null);
    }

    private static void SetText(string text)
    {
        if (WaylandConnection.Current is { } wayland)
        {
            wayland.PrimarySelection?.TrySetText(text);
            return;
        }

        // xclip stays behind to serve the selection until another application takes it.
        Task.Run(() =>
        {
            if (RunX11("xclip", "-selection primary", text) == null)
            {
                RunX11("xsel", "--primary --input", text);
            }
        });
    }

    /// <returns>The tool's output (empty after a successful write), or null when it is missing or failed.</returns>
    private static string? RunX11(string tool, string arguments, string? input)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            return null;
        }

        try
        {
            var startInfo = new ProcessStartInfo(tool, arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = input != null,
                RedirectStandardOutput = input == null,
                RedirectStandardError = true,
            };
            using var process = Process.Start(startInfo);
            if (process == null)
            {
                return null;
            }

            if (input != null)
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
                process.WaitForExit(s_readPatience);
                return process.HasExited && process.ExitCode == 0 ? string.Empty : null;
            }

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(s_readPatience))
            {
                process.Kill();
                return null;
            }

            return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
