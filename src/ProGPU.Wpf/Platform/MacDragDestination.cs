using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static System.Windows.Media.ProGPU.Platform.MacDragSource;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>What is dragged onto a window on macOS: files and text, with every step of the drag.</summary>
/// <remarks>
/// GLFW's content view registers for file URLs only and reports only the drop, so text never arrives and WPF learns of
/// a drag when it is already over. This takes over the view's NSDraggingDestination methods: it registers the view for
/// text as well and raises DragEnter, DragOver, DragLeave and Drop, and the effect WPF answers decides the operation
/// AppKit shows. Views of windows not attached here keep GLFW's own behaviour. When the view is not GLFW's, nothing is
/// taken over and the caller falls back to GLFW's file drop.
/// </remarks>
internal static unsafe partial class MacDragDestination
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";
    private const string AppKitLibrary = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const string GlfwViewClass = "GLFWContentView";
    private const ulong OperationNone = 0;
    private const ulong OperationCopy = 1;
    private const ulong OperationLink = 2;
    private const ulong OperationGeneric = 4;
    private const ulong OperationMove = 16;
    private static readonly string[] s_draggedTypes = ["public.file-url", "public.url", "public.utf8-plain-text"];

    private static readonly Dictionary<nint, Target> s_targets = new();
    private static nint s_class;
    private static nint s_originalEntered;
    private static nint s_originalUpdated;
    private static nint s_originalExited;
    private static nint s_originalPerform;
    private static nint s_originalPrepare;

    private sealed class Target(Action<WpfDragDropEventArgs> raise)
    {
        internal Action<WpfDragDropEventArgs> Raise => raise;
        internal WpfDragDropData? Data { get; set; }
    }

    /// <param name="window">The NSWindow whose content view takes drops.</param>
    /// <returns>Null when the view is not GLFW's; the caller then keeps GLFW's file drop.</returns>
    internal static IDisposable? TryAttach(nint window, Action<WpfDragDropEventArgs> raise)
    {
        nint view = Send(window, Sel("contentView"));
        if (view == 0 || !EnsureHooked(GetObjectClass(view)))
        {
            return null;
        }

        nint types = Send(Send(Class("NSMutableArray"), Sel("alloc")), Sel("init"));
        foreach (string type in s_draggedTypes)
        {
            Send(types, Sel("addObject:"), String(type));
        }

        Send(view, Sel("registerForDraggedTypes:"), types);
        Send(types, Sel("release"));
        s_targets[view] = new Target(raise);
        return new Subscription(view);
    }

    private static bool EnsureHooked(nint cls)
    {
        if (s_class != 0)
        {
            return s_class == cls;
        }

        if (cls == 0 || Marshal.PtrToStringUTF8(GetClassName(cls)) != GlfwViewClass)
        {
            return false;
        }

        s_originalEntered = Replace(cls, "draggingEntered:",
            (nint)(delegate* unmanaged<nint, nint, nint, ulong>)&Entered, "Q@:@");
        s_originalUpdated = Replace(cls, "draggingUpdated:",
            (nint)(delegate* unmanaged<nint, nint, nint, ulong>)&Updated, "Q@:@");
        s_originalExited = Replace(cls, "draggingExited:",
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&Exited, "v@:@");
        s_originalPrepare = Replace(cls, "prepareForDragOperation:",
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&Prepare, "B@:@");
        s_originalPerform = Replace(cls, "performDragOperation:",
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&Perform, "B@:@");
        s_class = cls;
        return true;
    }

    /// <returns>The implementation that was there, or 0 when the class had none of its own.</returns>
    private static nint Replace(nint cls, string selector, nint implementation, string types)
    {
        nint sel = Sel(selector);
        nint method = GetInstanceMethod(cls, sel);
        nint original = method != 0 ? GetImplementation(method) : 0;
        ReplaceMethod(cls, sel, implementation, types);
        return original;
    }

    [UnmanagedCallersOnly]
    private static ulong Entered(nint self, nint command, nint info)
    {
        if (!s_targets.TryGetValue(self, out Target? target))
        {
            return s_originalEntered != 0
                ? ((delegate* unmanaged<nint, nint, nint, ulong>)s_originalEntered)(self, command, info)
                : OperationNone;
        }

        try
        {
            target.Data = ReadData(Send(info, Sel("draggingPasteboard")));
            return target.Data == null ? OperationNone : Raise(self, target, info, WpfDragDropEventKind.DragEnter);
        }
        catch
        {
            // An exception must not unwind into AppKit.
            return OperationNone;
        }
    }

    [UnmanagedCallersOnly]
    private static ulong Updated(nint self, nint command, nint info)
    {
        if (!s_targets.TryGetValue(self, out Target? target))
        {
            // GLFW answers the entry only; AppKit keeps that answer for the moves.
            return s_originalUpdated != 0
                ? ((delegate* unmanaged<nint, nint, nint, ulong>)s_originalUpdated)(self, command, info)
                : OperationGeneric;
        }

        try
        {
            return target.Data == null ? OperationNone : Raise(self, target, info, WpfDragDropEventKind.DragOver);
        }
        catch
        {
            return OperationNone;
        }
    }

    [UnmanagedCallersOnly]
    private static void Exited(nint self, nint command, nint info)
    {
        if (!s_targets.TryGetValue(self, out Target? target))
        {
            if (s_originalExited != 0)
            {
                ((delegate* unmanaged<nint, nint, nint, void>)s_originalExited)(self, command, info);
            }

            return;
        }

        try
        {
            if (target.Data != null)
            {
                Raise(self, target, info, WpfDragDropEventKind.DragLeave);
            }
        }
        catch
        {
        }
        finally
        {
            target.Data = null;
        }
    }

    // AppKit asks before the drop whether it may go ahead; a view that has nothing to take says no.
    [UnmanagedCallersOnly]
    private static byte Prepare(nint self, nint command, nint info)
    {
        if (!s_targets.TryGetValue(self, out Target? target))
        {
            return s_originalPrepare != 0
                ? ((delegate* unmanaged<nint, nint, nint, byte>)s_originalPrepare)(self, command, info)
                : (byte)1;
        }

        return target.Data != null ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static byte Perform(nint self, nint command, nint info)
    {
        if (!s_targets.TryGetValue(self, out Target? target))
        {
            return s_originalPerform != 0
                ? ((delegate* unmanaged<nint, nint, nint, byte>)s_originalPerform)(self, command, info)
                : (byte)0;
        }

        try
        {
            return target.Data != null && Raise(self, target, info, WpfDragDropEventKind.Drop) != OperationNone
                ? (byte)1
                : (byte)0;
        }
        catch
        {
            return 0;
        }
        finally
        {
            target.Data = null;
        }
    }

    /// <returns>The operation for AppKit: the effect WPF accepted, as the source allows it.</returns>
    private static ulong Raise(nint view, Target target, nint info, WpfDragDropEventKind kind)
    {
        ulong mask = ((delegate* unmanaged<nint, nint, ulong>)s_send)(info, Sel("draggingSourceOperationMask"));
        NSPoint inWindow = ((delegate* unmanaged<nint, nint, NSPoint>)s_send)(info, Sel("draggingLocation"));
        NSPoint inView = ((delegate* unmanaged<nint, nint, NSPoint, nint, NSPoint>)s_send)(
            view, Sel("convertPoint:fromView:"), inWindow, 0);
        // GLFW's view is not flipped: WPF counts from the top.
        double y = ((delegate* unmanaged<nint, nint, byte>)s_send)(view, Sel("isFlipped")) != 0
            ? inView.Y
            : Height(view) - inView.Y;

        var args = new WpfDragDropEventArgs(kind, target.Data!, ToEffects(mask), WpfDragDropEffects.None, inView.X, y);
        target.Raise(args);
        return ToOperation(args.AcceptedEffect, mask);
    }

    internal static WpfDragDropEffects ToEffects(ulong mask)
    {
        var effects = WpfDragDropEffects.None;
        if ((mask & (OperationCopy | OperationGeneric)) != 0) effects |= WpfDragDropEffects.Copy;
        if ((mask & OperationMove) != 0) effects |= WpfDragDropEffects.Move;
        if ((mask & OperationLink) != 0) effects |= WpfDragDropEffects.Link;
        return effects;
    }

    /// <summary>One operation the source allows; copy comes first when WPF accepted several.</summary>
    internal static ulong ToOperation(WpfDragDropEffects accepted, ulong mask)
    {
        if ((accepted & WpfDragDropEffects.Copy) != 0)
        {
            if ((mask & OperationCopy) != 0) return OperationCopy;
            if ((mask & OperationGeneric) != 0) return OperationGeneric;
        }

        if ((accepted & WpfDragDropEffects.Move) != 0 && (mask & OperationMove) != 0) return OperationMove;
        if ((accepted & WpfDragDropEffects.Link) != 0 && (mask & OperationLink) != 0) return OperationLink;
        return OperationNone;
    }

    /// <returns>The files and the text on the pasteboard, or null when it holds neither.</returns>
    private static WpfDragDropData? ReadData(nint pasteboard)
    {
        var files = new List<string>();
        nint classes = Send(Class("NSArray"), Sel("arrayWithObject:"), Class("NSURL"));
        nint yes = ((delegate* unmanaged<nint, nint, byte, nint>)s_send)(Class("NSNumber"), Sel("numberWithBool:"), 1);
        nint options = ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_send)(
            Class("NSDictionary"), Sel("dictionaryWithObject:forKey:"), yes, FileUrlsOnlyKey());
        nint urls = ((delegate* unmanaged<nint, nint, nint, nint, nint>)s_send)(
            pasteboard, Sel("readObjectsForClasses:options:"), classes, options);
        long count = urls != 0 ? Count(urls) : 0;
        for (long i = 0; i < count; i++)
        {
            nint url = ((delegate* unmanaged<nint, nint, long, nint>)s_send)(urls, Sel("objectAtIndex:"), i);
            if (ToManaged(Send(url, Sel("path"))) is { Length: > 0 } path)
            {
                files.Add(path);
            }
        }

        string? text = ToManaged(Send(pasteboard, Sel("stringForType:"), String("public.utf8-plain-text")));
        if (files.Count == 0 && string.IsNullOrEmpty(text))
        {
            return null;
        }

        // A dragged file also comes as its URL in text form; the files say it already.
        return new WpfDragDropData(files, files.Count > 0 ? null : text);
    }

    private static string? ToManaged(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));

    private static nint s_fileUrlsOnlyKey;

    private static nint FileUrlsOnlyKey()
    {
        if (s_fileUrlsOnlyKey == 0)
        {
            nint symbol = NativeLibrary.GetExport(NativeLibrary.Load(AppKitLibrary), "NSPasteboardURLReadingFileURLsOnlyKey");
            s_fileUrlsOnlyKey = *(nint*)symbol;
        }

        return s_fileUrlsOnlyKey;
    }

    private static double Height(nint view)
    {
        NSRect bounds;
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            // On x86-64 a struct this large comes back through memory the caller passes.
            ((delegate* unmanaged<NSRect*, nint, nint, void>)s_sendStructReturn)(&bounds, view, Sel("bounds"));
        }
        else
        {
            bounds = ((delegate* unmanaged<nint, nint, NSRect>)s_send)(view, Sel("bounds"));
        }

        return bounds.Height;
    }

    private static readonly nint s_sendStructReturn =
        RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? NativeLibrary.GetExport(NativeLibrary.Load(ObjectiveCLibrary), "objc_msgSend_stret")
            : 0;

    private sealed class Subscription(nint view) : IDisposable
    {
        public void Dispose() => s_targets.Remove(view);
    }

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "object_getClass")]
    private static partial nint GetObjectClass(nint instance);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "class_getName")]
    private static partial nint GetClassName(nint cls);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "class_getInstanceMethod")]
    private static partial nint GetInstanceMethod(nint cls, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "method_getImplementation")]
    private static partial nint GetImplementation(nint method);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "class_replaceMethod", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint ReplaceMethod(nint cls, nint selector, nint implementation, string types);
}
