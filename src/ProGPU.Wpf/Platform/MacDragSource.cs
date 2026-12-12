using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>A WPF drag that left its window on macOS: an AppKit dragging session carries it on.</summary>
/// <remarks>
/// Files go as file URLs and text as a string, the forms Finder, editors and browsers take. AppKit keeps the mouse
/// button release that ends the session, so the caller tells WPF of it. The other windows of this application take
/// only files: GLFW registers its views for nothing else.
/// </remarks>
internal static unsafe partial class MacDragSource
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";
    private const ulong DragOperationCopy = 1;
    private const ulong DragOperationLink = 2;
    private const ulong DragOperationGeneric = 4;
    private const ulong DragOperationMove = 16;
    private const ulong EventTypeLeftMouseDown = 1;
    private const ulong EventTypeLeftMouseDragged = 6;

    private static readonly nint s_send = NativeLibrary.GetExport(NativeLibrary.Load(ObjectiveCLibrary), "objc_msgSend");
    private static readonly Dictionary<nint, Session> s_sessions = new();
    private static nint s_sourceClass;

    [StructLayout(LayoutKind.Sequential)]
    private struct NSPoint
    {
        public double X;
        public double Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NSRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    private sealed class Session(ulong mask, Action<int> completed)
    {
        internal ulong Mask => mask;
        internal Action<int> Completed => completed;
    }

    /// <param name="window">The NSWindow the drag started in.</param>
    /// <returns>False when AppKit has no mouse event to start a session from, or nothing can be offered.</returns>
    internal static bool TryStart(nint window, PortableDragPayload payload, int allowedEffects, Action<int> completed)
    {
        nint view = Send(window, Sel("contentView"));
        if (view == 0)
        {
            return false;
        }

        nint items = Send(Send(Class("NSMutableArray"), Sel("alloc")), Sel("init"));
        try
        {
            nint mouseEvent = CurrentMouseEvent(window);
            if (mouseEvent == 0)
            {
                return false;
            }

            NSPoint inWindow = ((delegate* unmanaged<nint, nint, NSPoint>)s_send)(mouseEvent, Sel("locationInWindow"));
            NSPoint inView = ((delegate* unmanaged<nint, nint, NSPoint, nint, NSPoint>)s_send)(
                view, Sel("convertPoint:fromView:"), inWindow, 0);
            var frame = new NSRect { X = inView.X - 16, Y = inView.Y - 16, Width = 32, Height = 32 };
            nint image = Send(Class("NSImage"), Sel("imageNamed:"), String(payload.Files.Count > 1 ? "NSMultipleDocuments" : "NSGenericDocument"));

            foreach (string file in payload.Files)
            {
                AddItem(items, Send(Class("NSURL"), Sel("fileURLWithPath:"), String(file)), frame, image);
            }

            if (!string.IsNullOrEmpty(payload.Text))
            {
                AddItem(items, String(payload.Text), frame, image);
            }

            if (Count(items) == 0)
            {
                return false;
            }

            nint source = Send(Send(EnsureSourceClass(), Sel("alloc")), Sel("init"));
            nint session = ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)s_send)(
                view, Sel("beginDraggingSessionWithItems:event:source:"), items, mouseEvent, source);
            if (session == 0)
            {
                Send(source, Sel("release"));
                return false;
            }

            s_sessions[source] = new Session(ToMask(allowedEffects), completed);
            return true;
        }
        finally
        {
            Send(items, Sel("release"));
        }
    }

    internal static ulong ToMask(int effects)
    {
        ulong mask = 0;
        // Many targets, GLFW's windows among them, ask for the generic operation, which is a copy.
        if ((effects & (int)WpfDragDropEffects.Copy) != 0) mask |= DragOperationCopy | DragOperationGeneric;
        if ((effects & (int)WpfDragDropEffects.Move) != 0) mask |= DragOperationMove;
        if ((effects & (int)WpfDragDropEffects.Link) != 0) mask |= DragOperationLink;
        return mask == 0 ? DragOperationCopy | DragOperationGeneric : mask;
    }

    /// <summary>The effect of the operation a target chose; AppKit reports none when the drop was refused.</summary>
    internal static int ToEffect(ulong operation) =>
        (operation & DragOperationMove) != 0 ? (int)WpfDragDropEffects.Move
        : (operation & (DragOperationCopy | DragOperationGeneric)) != 0 ? (int)WpfDragDropEffects.Copy
        : (operation & DragOperationLink) != 0 ? (int)WpfDragDropEffects.Link
        : (int)WpfDragDropEffects.None;

    // A session starts from the event that moved the pointer with the button down, as AppKit hands it to a view.
    // WPF may handle that move after AppKit has gone on to the next event; then one is made at the pointer.
    private static nint CurrentMouseEvent(nint window)
    {
        nint current = Send(Send(Class("NSApplication"), Sel("sharedApplication")), Sel("currentEvent"));
        if (current != 0)
        {
            ulong type = ((delegate* unmanaged<nint, nint, ulong>)s_send)(current, Sel("type"));
            if (type is EventTypeLeftMouseDown or EventTypeLeftMouseDragged &&
                Send(current, Sel("window")) == window)
            {
                return current;
            }
        }

        NSPoint onScreen = ((delegate* unmanaged<nint, nint, NSPoint>)s_send)(Class("NSEvent"), Sel("mouseLocation"));
        NSPoint inWindow = ((delegate* unmanaged<nint, nint, NSPoint, NSPoint>)s_send)(
            window, Sel("convertPointFromScreen:"), onScreen);
        long windowNumber = ((delegate* unmanaged<nint, nint, long>)s_send)(window, Sel("windowNumber"));
        double timestamp = ((delegate* unmanaged<nint, nint, double>)s_send)(
            Send(Class("NSProcessInfo"), Sel("processInfo")), Sel("systemUptime"));
        return ((delegate* unmanaged<nint, nint, ulong, NSPoint, ulong, double, long, nint, long, long, float, nint>)s_send)(
            Class("NSEvent"),
            Sel("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
            EventTypeLeftMouseDragged, inWindow, 0, timestamp, windowNumber, 0, 0, 1, 1f);
    }

    private static void AddItem(nint items, nint writer, NSRect frame, nint image)
    {
        if (writer == 0)
        {
            return;
        }

        nint item = ((delegate* unmanaged<nint, nint, nint, nint>)s_send)(
            Send(Class("NSDraggingItem"), Sel("alloc")), Sel("initWithPasteboardWriter:"), writer);
        ((delegate* unmanaged<nint, nint, NSRect, nint, void>)s_send)(item, Sel("setDraggingFrame:contents:"), frame, image);
        Send(items, Sel("addObject:"), item);
        Send(item, Sel("release"));
    }

    private static nint EnsureSourceClass()
    {
        if (s_sourceClass != 0)
        {
            return s_sourceClass;
        }

        nint cls = AllocateClassPair(Class("NSObject"), "LibreWpfDragSource", 0);
        if (cls == 0)
        {
            // Registered earlier in this process (another load of the assembly): reuse it.
            cls = Class("LibreWpfDragSource");
        }
        else
        {
            AddMethod(cls, Sel("draggingSession:sourceOperationMaskForDraggingContext:"),
                (nint)(delegate* unmanaged<nint, nint, nint, long, ulong>)&OperationMask, "Q@:@q");
            AddMethod(cls, Sel("draggingSession:endedAtPoint:operation:"),
                (nint)(delegate* unmanaged<nint, nint, nint, NSPoint, ulong, void>)&Ended, "v@:@{CGPoint=dd}Q");
            nint protocol = GetProtocol("NSDraggingSource");
            if (protocol != 0)
            {
                AddProtocol(cls, protocol);
            }

            RegisterClassPair(cls);
        }

        s_sourceClass = cls;
        return cls;
    }

    [UnmanagedCallersOnly]
    private static ulong OperationMask(nint self, nint command, nint session, long context) =>
        s_sessions.TryGetValue(self, out Session? state) ? state.Mask : DragOperationCopy;

    [UnmanagedCallersOnly]
    private static void Ended(nint self, nint command, nint session, NSPoint point, ulong operation)
    {
        if (!s_sessions.Remove(self, out Session? state))
        {
            return;
        }

        Send(self, Sel("autorelease"));
        try
        {
            state.Completed(ToEffect(operation));
        }
        catch
        {
            // An exception must not unwind into AppKit; DoDragDrop's caller has already been told the effect.
        }
    }

    private static long Count(nint array) => ((delegate* unmanaged<nint, nint, long>)s_send)(array, Sel("count"));

    private static nint String(string value)
    {
        nint utf8 = Marshal.StringToCoTaskMemUTF8(value);
        try
        {
            return Send(Class("NSString"), Sel("stringWithUTF8String:"), utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    private static nint Send(nint receiver, nint selector) =>
        ((delegate* unmanaged<nint, nint, nint>)s_send)(receiver, selector);

    private static nint Send(nint receiver, nint selector, nint argument) =>
        ((delegate* unmanaged<nint, nint, nint, nint>)s_send)(receiver, selector, argument);

    private static nint Sel(string name) => RegisterName(name);

    private static nint Class(string name) => GetClass(name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint RegisterName(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getProtocol", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProtocol(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_allocateClassPair", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint AllocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_registerClassPair")]
    private static partial void RegisterClassPair(nint cls);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "class_addMethod", StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool AddMethod(nint cls, nint selector, nint implementation, string types);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "class_addProtocol")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool AddProtocol(nint cls, nint protocol);
}
