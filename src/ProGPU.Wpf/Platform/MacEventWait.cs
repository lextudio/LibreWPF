// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Lets the managed window loop sleep until AppKit has an event for the application.</summary>
internal static unsafe partial class MacEventWait
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";

    private static readonly nint s_send = NativeLibrary.GetExport(NativeLibrary.Load(ObjectiveCLibrary), "objc_msgSend");
    private static readonly nint s_application = Send(GetClass("NSApplication"), "sharedApplication");
    private static readonly nint s_date = GetClass("NSDate");
    private static readonly nint s_dateFromNow = RegisterName("dateWithTimeIntervalSinceNow:");
    private static readonly nint s_nextEvent = RegisterName("nextEventMatchingMask:untilDate:inMode:dequeue:");

    private const uint Utf8Encoding = 0x08000100;

    // NSDefaultRunLoopMode, kept for the life of the process.
    private static readonly nint s_defaultMode = CreateString(0, "kCFRunLoopDefaultMode", Utf8Encoding);

    /// <summary>
    /// Waits until an event is in the application's queue or the time is over, and leaves the event there for the loop's
    /// next turn. An event that another thread posts (<c>IView.ContinueEvents</c>) ends the wait as well. The main run loop
    /// turns meanwhile. Main thread only.
    /// </summary>
    internal static bool Wait(TimeSpan timeout)
    {
        using var autoreleased = new MacAutoreleaseScope();
        nint until = ((delegate* unmanaged<nint, nint, double, nint>)s_send)(s_date, s_dateFromNow, timeout.TotalSeconds);
        return ((delegate* unmanaged<nint, nint, ulong, nint, nint, byte, nint>)s_send)(
            s_application, s_nextEvent, ulong.MaxValue, until, s_defaultMode, 0) != 0;
    }

    private static nint Send(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, nint>)s_send)(receiver, RegisterName(selector));

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint RegisterName(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", EntryPoint = "CFStringCreateWithCString",
        StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CreateString(nint allocator, string text, uint encoding);
}
