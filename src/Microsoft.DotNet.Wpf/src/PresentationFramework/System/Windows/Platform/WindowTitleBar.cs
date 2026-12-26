// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Media;

namespace System.Windows.Platform
{
    /// <summary>
    /// The title bar of a window, where OpenAvalon or the desktop draws it. Everything can change while the window is open.
    /// </summary>
    /// <remarks>
    /// On Linux, a title bar that OpenAvalon draws itself (Wayland without decorations of the desktop, such as GNOME) uses the colors,
    /// also for its buttons and while the window is inactive. X11 has no colors for a title bar: the window manager is told whether it is a dark or a light
    /// one, and may follow. Title bars that a Wayland desktop draws (KDE), and those of Windows and macOS, do not change;
    /// macOS has <see cref="MacOS.MacWindow.AppearanceProperty"/>.
    /// </remarks>
    public static class WindowTitleBar
    {
        /// <summary>The color of the title bar; null, the default, is that of the system. It is opaque: the alpha does not count.</summary>
        public static readonly DependencyProperty BackgroundProperty =
            DependencyProperty.RegisterAttached(
                "Background",
                typeof(Color?),
                typeof(WindowTitleBar),
                new FrameworkPropertyMetadata(null, OnColorChanged));

        /// <summary>
        /// The color of the title and of the signs on the buttons; null, the default, is one that can be read on <see cref="BackgroundProperty"/>.
        /// </summary>
        public static readonly DependencyProperty ForegroundProperty =
            DependencyProperty.RegisterAttached(
                "Foreground",
                typeof(Color?),
                typeof(WindowTitleBar),
                new FrameworkPropertyMetadata(null, OnColorChanged));

        public static Color? GetBackground(Window window)
        {
            ArgumentNullException.ThrowIfNull(window);
            return (Color?)window.GetValue(BackgroundProperty);
        }

        public static void SetBackground(Window window, Color? value)
        {
            ArgumentNullException.ThrowIfNull(window);
            window.SetValue(BackgroundProperty, value);
        }

        public static Color? GetForeground(Window window)
        {
            ArgumentNullException.ThrowIfNull(window);
            return (Color?)window.GetValue(ForegroundProperty);
        }

        public static void SetForeground(Window window, Color? value)
        {
            ArgumentNullException.ThrowIfNull(window);
            window.SetValue(ForegroundProperty, value);
        }

        private static void OnColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Window window)
            {
                window.UpdatePortableTitleBarColors();
            }
        }
    }
}
