// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace System.Windows.Forms.Integration
{
    public partial class WindowsFormsHost
    {
        /// <summary>
        /// Closes the menus at a press on a title bar or border, on Windows. WPF does not see such a press, and the window
        /// that has it is active already, so that nothing else tells of it before the window is moved.
        /// </summary>
        private sealed class TitleBarClicks : IDisposable
        {
            private const int WH_MOUSE = 7;
            private const int WM_NCLBUTTONDOWN = 0x00A1;
            private const int WM_NCRBUTTONDOWN = 0x00A4;
            private const int WM_NCMBUTTONDOWN = 0x00A7;

            private readonly WindowsFormsHost _host;
            private readonly HookProcedure _procedure; // keeps the delegate alive while Windows calls it
            private IntPtr _hook;

            internal TitleBarClicks(WindowsFormsHost host)
            {
                _host = host;
                _procedure = OnMouse;
                _hook = SetWindowsHookExW(WH_MOUSE, _procedure, IntPtr.Zero, GetCurrentThreadId());
            }

            public void Dispose()
            {
                if (_hook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                }
            }

            private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
            {
                // The rest of the chain first: closing the menus takes this hook away.
                IntPtr result = CallNextHookEx(IntPtr.Zero, code, message, data);
                if (code == 0 && (int)message is WM_NCLBUTTONDOWN or WM_NCRBUTTONDOWN or WM_NCMBUTTONDOWN)
                {
                    try
                    {
                        LibreControlHosting.CloseMenus(_host._hostContainerInternal);
                    }
                    catch (Exception exception)
                    {
                        // From a handler of the program. It must not pass through Windows.
                        ExceptionDispatchInfo failure = ExceptionDispatchInfo.Capture(exception);
                        _host.Dispatcher.BeginInvoke(new Action(failure.Throw));
                    }
                }

                return result;
            }

            private delegate IntPtr HookProcedure(int code, IntPtr message, IntPtr data);

            [DllImport("user32.dll", ExactSpelling = true)]
            private static extern IntPtr SetWindowsHookExW(int kind, HookProcedure procedure, IntPtr module, uint thread);

            [DllImport("user32.dll", ExactSpelling = true)]
            private static extern int UnhookWindowsHookEx(IntPtr hook);

            [DllImport("user32.dll", ExactSpelling = true)]
            private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

            [DllImport("kernel32.dll", ExactSpelling = true)]
            private static extern uint GetCurrentThreadId();
        }
    }
}
