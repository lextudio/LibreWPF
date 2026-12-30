// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using global::ProGPU.Wayland;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The refresh clock of one macOS display, from Core Video's display link. It runs only while a window draws. Every
/// refresh carries the display's current period, so a new display mode needs no extra handling.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacDisplayLink : DisplayFrameClock
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";
    private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

    // A display that sleeps or was unplugged stops its link for good, so a silent link is replaced.
    private static readonly long s_silentTicks = Stopwatch.Frequency;
    private static readonly Dictionary<uint, MacDisplayLink> s_links = new();
    private static readonly nint s_screen = sel_registerName("screen");
    private static readonly nint s_deviceDescription = sel_registerName("deviceDescription");
    private static readonly nint s_objectForKey = sel_registerName("objectForKey:");
    private static readonly nint s_unsignedIntValue = sel_registerName("unsignedIntValue");
    private static readonly nint s_screenNumber = CreateString("NSScreenNumber");

    private readonly uint _display;
    // Starting and stopping wait for a callback that is running, so callbacks never take this lock.
    private readonly object _linkGate = new();
    private readonly nint _self;
    private nint _link;
    private bool _isRunning;
    private long _startedAt;
    private long _heardAt;

    private MacDisplayLink(uint display)
    {
        _display = display;
        // The links live as long as the process: a computer has few displays.
        _self = GCHandle.ToIntPtr(GCHandle.Alloc(this));
    }

    /// <summary>The clock of the display that shows most of an NSWindow, or null when no display shows it.</summary>
    internal static MacDisplayLink? ForWindow(nint window)
    {
        using var autoreleased = new MacAutoreleaseScope();
        nint screen = window == 0 ? 0 : Send(window, s_screen);
        nint number = screen == 0 ? 0 : Send(Send(screen, s_deviceDescription), s_objectForKey, s_screenNumber);
        if (number == 0)
        {
            return null;
        }

        uint display = SendUInt32(number, s_unsignedIntValue);
        lock (s_links)
        {
            if (!s_links.TryGetValue(display, out MacDisplayLink? link))
            {
                s_links.Add(display, link = new MacDisplayLink(display));
            }

            return link;
        }
    }

    internal override void Use(object user, Action beat, long now)
    {
        base.Use(user, beat, now);
        if (Volatile.Read(ref _isRunning) && now - Math.Max(_startedAt, Interlocked.Read(ref _heardAt)) < s_silentTicks)
        {
            return;
        }

        lock (_linkGate)
        {
            if (now - _startedAt < s_silentTicks && _startedAt != 0 && !_isRunning && _link == 0)
            {
                return; // The display had no link a moment ago. Do not ask again for every frame.
            }

            if (_isRunning)
            {
                CVDisplayLinkStop(_link);
                CVDisplayLinkRelease(_link);
                _link = 0;
            }

            _startedAt = now;
            if (_link == 0 && (CVDisplayLinkCreateWithCGDisplay(_display, out _link) != 0 ||
                CVDisplayLinkSetOutputCallback(_link, &OnOutput, _self) != 0))
            {
                if (_link != 0)
                {
                    CVDisplayLinkRelease(_link);
                    _link = 0;
                }
            }

            Volatile.Write(ref _isRunning, _link != 0 && CVDisplayLinkStart(_link) == 0);
        }
    }

    [UnmanagedCallersOnly]
    private static int OnOutput(nint link, CVTimeStamp* now, CVTimeStamp* output, ulong flagsIn, ulong* flagsOut, nint context)
    {
        try
        {
            var self = (MacDisplayLink)GCHandle.FromIntPtr(context).Target!;
            long time = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref self._heardAt, time);
            if (output->VideoTimeScale > 0 && output->VideoRefreshPeriod > 0 &&
                !self.OnRefresh(time, TimeSpan.FromSeconds((double)output->VideoRefreshPeriod / output->VideoTimeScale)))
            {
                // A link cannot stop itself from its own callback.
                ThreadPool.UnsafeQueueUserWorkItem(static idle => idle.StopIfIdle(), self, preferLocal: false);
            }
        }
        catch (Exception error)
        {
            // An exception must not leave through Core Video's thread, which would end the process.
            Debug.WriteLine(error);
        }

        return 0;
    }

    private void StopIfIdle()
    {
        lock (_linkGate)
        {
            if (_isRunning && !HasUsers)
            {
                CVDisplayLinkStop(_link);
                Volatile.Write(ref _isRunning, false);
            }
        }
    }

    private static nint CreateString(string text) =>
        SendText(Send(objc_getClass("NSString"), sel_registerName("alloc")), sel_registerName("initWithUTF8String:"), text);

    [StructLayout(LayoutKind.Sequential)]
    private struct CVTimeStamp
    {
        public uint Version;
        public int VideoTimeScale;
        public long VideoTime;
        public ulong HostTime;
        public double RateScalar;
        public long VideoRefreshPeriod;
        // The SMPTE time, flags and reserved field that follow are not read.
    }

    [LibraryImport(CoreVideo)]
    private static partial int CVDisplayLinkCreateWithCGDisplay(uint display, out nint link);

    [LibraryImport(CoreVideo)]
    private static partial int CVDisplayLinkSetOutputCallback(nint link,
        delegate* unmanaged<nint, CVTimeStamp*, CVTimeStamp*, ulong, ulong*, nint, int> callback, nint context);

    [LibraryImport(CoreVideo)]
    private static partial int CVDisplayLinkStart(nint link);

    [LibraryImport(CoreVideo)]
    private static partial int CVDisplayLinkStop(nint link);

    [LibraryImport(CoreVideo)]
    private static partial void CVDisplayLinkRelease(nint link);

    [LibraryImport(ObjectiveCLibrary, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjectiveCLibrary, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial uint SendUInt32(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SendText(nint receiver, nint selector, string argument);
}
