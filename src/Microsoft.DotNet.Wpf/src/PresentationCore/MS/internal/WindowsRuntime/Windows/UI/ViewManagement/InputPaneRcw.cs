// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

//
//

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace MS.Internal.WindowsRuntime
{
    namespace Windows.UI.ViewManagement
    {
        /// <summary>
        /// Contains internal RCWs for invoking the InputPane (tiptsf touch keyboard)
        /// </summary>
        internal static partial class InputPaneRcw
        {
            private static readonly Guid IID_IActivationFactory = Guid.Parse("00000035-0000-0000-C000-000000000046");

            public static object GetInputPaneActivationFactory()
            {
                const string typeName = "Windows.UI.ViewManagement.InputPane";
                IntPtr hstring = IntPtr.Zero;
                Marshal.ThrowExceptionForHR(NativeMethods.WindowsCreateString(typeName, typeName.Length, out hstring));
                try
                {
                    Guid iid = IID_IActivationFactory;
                    Marshal.ThrowExceptionForHR(NativeMethods.RoGetActivationFactory(hstring, ref iid, out IntPtr factory));

                    // Source-generated COM (not [ComImport] / built-in marshalling), so it also works under NativeAOT.
                    // The wrapper adopts the reference; the factory can then be cast to the generated interfaces below.
                    return MS.Internal.Interop.ComObjects.Wrap<object>(factory);
                }
                finally
                {
                    Marshal.ThrowExceptionForHR(NativeMethods.WindowsDeleteString(hstring));
                }
            }

            internal enum TrustLevel
            {
                BaseTrust,
                PartialTrust,
                FullTrust
            }

            [GeneratedComInterface]
            [Guid("75CF2C57-9195-4931-8332-F0B409E916AF")]
            internal partial interface IInputPaneInterop
            {
                void GetIids(out uint iidCount, out IntPtr iids);

                // An HSTRING; never called, declared only to keep the IInspectable vtable layout.
                void GetRuntimeClassName(out IntPtr className);

                void GetTrustLevel(out TrustLevel TrustLevel);

                IInputPane2 GetForWindow(IntPtr appWindow, ref Guid riid);
            }

            [GeneratedComInterface]
            [Guid("8A6B3F26-7090-4793-944C-C3F2CDE26276")]
            internal partial interface IInputPane2
            {
                void GetIids(out uint iidCount, out IntPtr iids);

                // An HSTRING; never called, declared only to keep the IInspectable vtable layout.
                void GetRuntimeClassName(out IntPtr className);

                void GetTrustLevel(out TrustLevel TrustLevel);

                // WinRT boolean is one byte
                [return: MarshalAs(UnmanagedType.U1)]
                bool TryShow();

                [return: MarshalAs(UnmanagedType.U1)]
                bool TryHide();
            }
        }
    }
}
