// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

// ReSharper disable once CheckNamespace
namespace System.Windows;

/// <summary>
/// The system backdrop a <see cref="Window"/> prefers. On Windows it is applied with the Fluent theme. On macOS
/// a value the app sets is shown with the nearest macOS material; see
/// <see cref="System.Windows.Platform.MacOS.MacBackdrop"/>.
/// </summary>
public enum WindowBackdropType
{
    /// <summary>The system chooses: Mica.</summary>
    Auto,

    /// <summary>No backdrop.</summary>
    None,

    /// <summary>Mica, for a main window.</summary>
    MainWindow,

    /// <summary>Acrylic, for a transient window such as a flyout.</summary>
    TransientWindow,

    /// <summary>Mica Alt, for a window with a tab strip.</summary>
    TabbedWindow
}
