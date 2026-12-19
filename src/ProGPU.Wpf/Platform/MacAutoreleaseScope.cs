// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// An Objective-C autorelease pool for a stretch of managed code on macOS; nothing elsewhere.
/// </summary>
/// <remarks>
/// AppKit hands many results back autoreleased: -[NSApplication windows], for one, is a new array that retains
/// every window of the application. An AppKit run loop drains a pool each turn, but this loop is managed, and an
/// object autoreleased with no pool in place is never released. The window host, the popup backend and the
/// platform services ask AppKit such questions many times a frame, so each window gained thousands of references
/// a second while a popup was open, and a closed popup panel could not be freed: it stayed in the window server
/// with its Metal layer, about 1.2 MB for every popup ever opened.
/// </remarks>
internal readonly ref partial struct MacAutoreleaseScope
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";

    private readonly nint _pool;

    public MacAutoreleaseScope()
    {
        _pool = OperatingSystem.IsMacOS() ? objc_autoreleasePoolPush() : 0;
    }

    public void Dispose()
    {
        if (_pool != 0)
        {
            objc_autoreleasePoolPop(_pool);
        }
    }

    [LibraryImport(ObjectiveCLibrary)]
    private static partial nint objc_autoreleasePoolPush();

    [LibraryImport(ObjectiveCLibrary)]
    private static partial void objc_autoreleasePoolPop(nint pool);
}
