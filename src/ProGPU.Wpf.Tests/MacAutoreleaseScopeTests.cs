// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime.InteropServices;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed partial class MacAutoreleaseScopeTests
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";

    [Fact]
    public void AnObjectAutoreleasedInsideIsReleasedWhenTheScopeEnds()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        nint created = Send(Send(objc_getClass("NSObject"), sel_registerName("alloc")), sel_registerName("init"));
        try
        {
            using (new MacAutoreleaseScope())
            {
                // The reference an autoreleased result carries: one more than the caller owns.
                Send(Send(created, sel_registerName("retain")), sel_registerName("autorelease"));
                Assert.Equal(2, Send(created, sel_registerName("retainCount")));
            }

            Assert.Equal(1, Send(created, sel_registerName("retainCount")));
        }
        finally
        {
            Send(created, sel_registerName("release"));
        }
    }

    [Fact]
    public void ScopesNest()
    {
        using (new MacAutoreleaseScope())
        using (new MacAutoreleaseScope())
        {
        }
    }

    [LibraryImport(ObjectiveCLibrary, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjectiveCLibrary, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);
}
