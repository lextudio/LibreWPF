// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Windows.Interop;
using LibreWinForms.Platform;
using MS.Win32;
using ProGPU.Wpf.Interop;

using SW = System.Windows;
using SWF = System.Windows.Forms;

namespace System.Windows.Forms.Integration
{
    /// <summary>
    /// Takes the input from WPF's windows while a modal form or dialog of the portable Windows Forms is open, and names the one
    /// that owns it. Takes it from the forms while a dialog of WPF is open.
    /// </summary>
    /// <remarks>
    /// Microsoft's Windows Forms disables every window of the thread that is visible and enabled (EnumThreadWindows). The
    /// portable one knows its own forms only. WPF's windows are found here, in the same way: those that are open when the
    /// dialog starts; a window that the dialog opens later stays usable.
    /// </remarks>
    internal static class PortableFormsModality
    {
        private const uint GaRoot = 2;

        [ThreadStatic]
        private static Action s_leave;

        /// <summary>Starts for the calling thread, whose Windows Forms has to be registered.</summary>
        internal static void Follow()
        {
            LibreHostWindows.SetActiveWindowSource(GetActiveWindow);
            // The other way round: each dialog of a portable WPF window takes the input from the forms. Windows does it for
            // native ones, as all of them are windows of this thread.
            PortableModalInputScope.OtherWindowsDisabler = LibreHostWindows.DisableForms;
            PortableModalInputScope.OtherActiveWindow = GetActiveForm;
            SWF.Application.EnterThreadModal += (_, _) =>
                // Not the media backend: on Windows it stays WindowsMil also with the windows of a portable host.
                s_leave = SW.PortableWindowActivationService.IsEnabled ? DisablePortableWindows()
                    : OperatingSystem.IsWindows() ? DisableNativeWindows() : null;
            SWF.Application.LeaveThreadModal += (_, _) =>
            {
                Action leave = s_leave;
                s_leave = null;
                leave?.Invoke();
            };
        }

        /// <summary>The native window of the active form, which owns a dialog of WPF shown without an owner.</summary>
        private static object GetActiveForm()
        {
            SWF.Form form = SWF.Form.ActiveForm;
            return form is { IsHandleCreated: true }
                && LibrePlatform.Current.Windows is ILibreNativeWindowSource source
                && source.TryGetNativeWindow(new LibreHandle(form.Handle, LibreHandleKind.Window), out object window)
                    ? window : null;
        }

        /// <summary>The window that owns a dialog which is shown without an owner.</summary>
        private static LibreHandle GetActiveWindow()
        {
            SW.Window active = null;
            foreach (SW.PresentationSource source in SW.PresentationSource.CurrentSources)
            {
                if (source.CheckAccess() && !source.IsDisposed && source.RootVisual is SW.Window { IsVisible: true } window
                    && (window.IsActive || (active is null && window == SW.Application.Current?.MainWindow)))
                {
                    active = window;
                    if (window.IsActive)
                    {
                        break;
                    }
                }
            }

            return active is null ? default : new LibreHandle(new WindowInteropHelper(active).Handle, LibreHandleKind.Window);
        }

        private static Action DisablePortableWindows()
        {
            List<object> windows = new();
            foreach (SW.PresentationSource source in SW.PresentationSource.CurrentSources)
            {
                if (source.CheckAccess() && !source.IsDisposed && source.RootVisual is SW.Window { IsVisible: true } window)
                {
                    windows.Add(window);
                }
            }

            IDisposable restore = SW.PortableWindowActivationService.CaptureModalInputRestoreState();
            PortableModalInputScope scope = PortableModalInputScope.Disable(windows);
            SW.PortableWindowActivationService.PrepareForModalInput();

            // A WPF dialog opened right after the form can still be open here: then the release waits for its end.
            return () => scope.ReleaseAfterNative(static completed => completed(), restore);
        }

        private static Action DisableNativeWindows()
        {
            IntPtr active = UnsafeNativeMethods.GetActiveWindow();
            bool restoresActive = false;
            List<HwndSource> disabled = new();
            foreach (SW.PresentationSource source in SW.PresentationSource.CurrentSources)
            {
                if (source is HwndSource { IsDisposed: false } hwndSource && hwndSource.CheckAccess()
                    && hwndSource.Handle is var handle && handle != IntPtr.Zero
                    && UnsafeNativeMethods.GetAncestor(handle, GaRoot) == handle
                    && UnsafeNativeMethods.IsWindowVisible(handle) && UnsafeNativeMethods.IsWindowEnabled(handle))
                {
                    disabled.Add(hwndSource);
                    restoresActive |= handle == active;
                }
            }

            foreach (HwndSource source in disabled)
            {
                UnsafeNativeMethods.EnableWindow(source.Handle, false);
            }

            return () =>
            {
                foreach (HwndSource source in disabled)
                {
                    if (!source.IsDisposed)
                    {
                        UnsafeNativeMethods.EnableWindow(source.Handle, true);
                    }
                }

                if (restoresActive)
                {
                    UnsafeNativeMethods.SetActiveWindow(active);
                }
            };
        }
    }
}
