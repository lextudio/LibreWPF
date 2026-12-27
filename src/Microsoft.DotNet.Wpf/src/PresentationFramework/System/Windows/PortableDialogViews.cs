// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using ProGPU.Wpf.Interop;

namespace System.Windows
{
    /// <summary>
    /// The windows of the pages that a program shows with OpenAvalon.Dialogs: the same as those of message boxes, and on
    /// Windows as well, where <see cref="MessageBox"/> is the one of the system.
    /// </summary>
    internal sealed class PortableDialogViews : IPortableDialogViewFactory
    {
        internal static void RegisterPortableInteropService()
            => PortableWpfServiceRegistry.EnsureDialogViews(new PortableDialogViews());

        public bool IsOwner(object owner) => owner is Window;

        public bool HasActiveWindow
        {
            get
            {
                // The windows of the application belong to its thread.
                if (Application.Current is not { } application || !application.CheckAccess()) return false;
                foreach (Window window in application.Windows)
                {
                    if (window.IsActive && window.IsVisible) return true;
                }

                return false;
            }
        }

        public PortableDialogLook GetLook() => PortableMessageBoxDialog.GetLook();

        public IPortableDialogView Create(object? owner)
        {
            Window? window = owner is Window { IsVisible: true } explicitOwner ? explicitOwner
                : Application.Current?.CheckAccess() == true ? PortableMessageBoxDialog.ResolveOwner(null) : null;
            return new PortableMessageBoxDialog.View(window, canClose: true);
        }
    }
}
