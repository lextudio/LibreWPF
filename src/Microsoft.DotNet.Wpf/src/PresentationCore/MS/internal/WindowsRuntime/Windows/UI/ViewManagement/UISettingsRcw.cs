// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace MS.Internal.WindowsRuntime
{
    namespace Windows.UI.ViewManagement
    {
        /// <summary>
        /// Contains internal RCWs for invoking the UISettings
        /// </summary>
        internal static partial class UISettingsRCW
        {

            public static object GetUISettingsInstance()
            {
                const string typeName = "Windows.UI.ViewManagement.UISettings";
                IntPtr hstring = IntPtr.Zero;
                int hr = NativeMethods.WindowsCreateString(typeName, typeName.Length, out hstring);
                Marshal.ThrowExceptionForHR(hr);
                try
                {
                    hr = NativeMethods.RoActivateInstance(hstring, out IntPtr unknown);
                    Marshal.ThrowExceptionForHR(hr);

                    // Source-generated COM (not [ComImport] / built-in marshalling), so it also works under NativeAOT. Wrap adopts the
                    // reference RoActivateInstance returned.
                    return MS.Internal.Interop.ComObjects.Wrap<object>(unknown);
                }
                finally
                {
                    hr = NativeMethods.WindowsDeleteString(hstring);
                    Marshal.ThrowExceptionForHR(hr);
                }
            }

            [GeneratedComInterface]
            [Guid("03021BE4-5254-4781-8194-5168F7D06D7B")]
            internal partial interface IUISettings3
            {
                void GetIids(out uint iidCount, out IntPtr iids);

                // An HSTRING; never called, declared only to keep the IInspectable vtable layout.
                void GetRuntimeClassName(out IntPtr className);

                void GetTrustLevel(out TrustLevel TrustLevel);

                UIColor GetColorValue(UIColorType desiredColor);
            }

            internal enum TrustLevel
            {
                BaseTrust,
                PartialTrust,
                FullTrust
            }

            public enum UIColorType
            {
                Background = 0,
                Foreground = 1,
                AccentDark3 = 2,
                AccentDark2 = 3,
                AccentDark1 = 4,
                Accent = 5,
                AccentLight1 = 6,
                AccentLight2 = 7,
                AccentLight3 = 8,
                Complement = 9
            }

            internal readonly record struct UIColor(byte A, byte R, byte G, byte B);
        }
    }
}