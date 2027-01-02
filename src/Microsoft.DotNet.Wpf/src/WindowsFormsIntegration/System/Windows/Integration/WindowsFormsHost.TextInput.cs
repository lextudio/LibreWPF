// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using LibreWinForms.Platform;
using ProGPU.Wpf.Interop;

namespace System.Windows.Forms.Integration
{
    // The input method for text in the hosted controls, which have no window to give it. In a portable window WPF passes the
    // caret and the composition on. In a native one WPF's text services know only text of WPF, so this takes the messages of the
    // window while the host has the keyboard focus.
    public partial class WindowsFormsHost : IPortableTextInputElement
    {
        private ILibreTextInputEvents _textInput;
        private HwndSource _inputMethodSource;
        private IntPtr _inputMethodWindow;
        private IntPtr _inputContext;
        private IntPtr _previousInputContext;
        private bool _isComposing;

        private void InitializeTextInput()
        {
            _textInput = LibreControlHosting.CreateTextInput(_hostContainerInternal);
            if (OperatingSystem.IsWindows())
            {
                InputMethod.SetIsInputMethodSuspended(this, true);
            }
        }

        bool IPortableTextInputElement.TryGetTextInput(out PortableTextInput input)
        {
            if (_textInput is null || Child is null || !_textInput.TryGetTextInput(out LibreTextInput text))
            {
                input = default;
                return false;
            }

            input = new PortableTextInput(
                text.Target,
                text.CaretX / VisualPixelsPerUnitX, text.CaretY / VisualPixelsPerUnitY,
                text.CaretWidth / VisualPixelsPerUnitX, text.CaretHeight / VisualPixelsPerUnitY,
                text.IsPassword ? PortableTextInputPurpose.Password : PortableTextInputPurpose.Text,
                text.IsMultiline);
            return true;
        }

        void IPortableTextInputElement.SetComposition(string text, int caret) => _textInput?.SetComposition(text, caret);

        private void StartNativeTextInput()
        {
            if (!OperatingSystem.IsWindows() || _inputMethodSource is not null
                || PresentationSource.FromVisual(this) is not HwndSource { IsPortable: false } source)
            {
                return;
            }

            _inputMethodSource = source;
            _inputMethodWindow = ImmGetDefaultIMEWnd(IntPtr.Zero);
            _inputContext = ImmGetContext(_inputMethodWindow);
            source.AddHook(OnInputMethodMessage);
            _previousInputContext = ImmAssociateContext(source.Handle, _inputContext);
            TextServicesContext.DispatcherCurrent.ClearFocus();
        }

        private void EndNativeTextInput()
        {
            if (_inputMethodSource is not { } source)
            {
                return;
            }

            CancelNativeComposition();
            _inputMethodSource = null;
            source.RemoveHook(OnInputMethodMessage);
            if (!source.IsDisposed)
            {
                ImmAssociateContext(source.Handle, _previousInputContext);
            }

            ImmReleaseContext(_inputMethodWindow, _inputContext);
            _inputContext = _previousInputContext = _inputMethodWindow = IntPtr.Zero;
        }

        // The system goes on composing when only the focus inside the window moves, and would type into the next text.
        private void CancelNativeComposition()
        {
            if (_inputMethodSource is null || !_isComposing)
            {
                return;
            }

            _isComposing = false;
            _textInput.SetComposition(string.Empty, -1);
            ImmNotifyIME(_inputContext, NI_COMPOSITIONSTR, CPS_CANCEL, 0);
        }

        private IntPtr OnInputMethodMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (message)
            {
                case WM_INPUTLANGCHANGE:
                    EndNativeTextInput();
                    StartNativeTextInput();
                    break;

                case WM_IME_STARTCOMPOSITION:
                    // Without a caret to compose at, such as a password or a button, the system goes on by itself.
                    _isComposing = PlaceInputMethod();
                    handled = _isComposing;
                    break;

                case WM_IME_COMPOSITION when _isComposing:
                    handled = true;
                    OnComposition((int)lParam.ToInt64());
                    break;

                case WM_IME_ENDCOMPOSITION when _isComposing:
                    handled = true;
                    _isComposing = false;
                    _textInput.SetComposition(string.Empty, -1);
                    break;
            }

            return IntPtr.Zero;
        }

        private void OnComposition(int changes)
        {
            if ((changes & GCS_RESULTSTR) != 0)
            {
                // The final text replaces what was composed, so that goes first.
                _textInput.SetComposition(string.Empty, -1);
                string text = GetCompositionString(GCS_RESULTSTR);
                if (text.Length != 0)
                {
                    LibreControlHosting.DispatchInput(
                        _hostContainerInternal,
                        new LibreInputEvent(LibreInputEventKind.TextInput, Environment.TickCount64, LibreInputModifiers.None, default, text, default, default, LibrePointerButton.None));
                }
            }

            if ((changes & GCS_COMPSTR) != 0 || changes == 0)
            {
                string text = changes == 0 ? string.Empty : GetCompositionString(GCS_COMPSTR);
                int caret = text.Length == 0 ? -1 : Math.Clamp(ImmGetCompositionStringW(_inputContext, GCS_CURSORPOS, null, 0) & 0xFFFF, 0, text.Length);
                _textInput.SetComposition(text, caret);
            }

            PlaceInputMethod();
        }

        private string GetCompositionString(int index)
        {
            int bytes = ImmGetCompositionStringW(_inputContext, index, null, 0);
            if (bytes <= 0)
            {
                return string.Empty;
            }

            char[] text = new char[bytes / sizeof(char)];
            bytes = ImmGetCompositionStringW(_inputContext, index, text, text.Length * sizeof(char));
            return bytes <= 0 ? string.Empty : new string(text, 0, Math.Min(bytes / sizeof(char), text.Length));
        }

        // Puts the candidates below the caret. Returns whether there is one.
        private bool PlaceInputMethod()
        {
            if (!((IPortableTextInputElement)this).TryGetTextInput(out PortableTextInput input)
                || input.Purpose == PortableTextInputPurpose.Password
                || _inputMethodSource is not { RootVisual: { } root, CompositionTarget: { } target }
                || !root.IsAncestorOf(this))
            {
                return false;
            }

            Point place = target.TransformToDevice.Transform(
                TransformToAncestor(root).Transform(new Point(input.CaretX, input.CaretY + input.CaretHeight)));
            POINT point = new() { X = (int)place.X, Y = (int)place.Y };
            // The candidates follow it. A place of their own would stay in the context, which an editor in the window shares.
            COMPOSITIONFORM composition = new() { Style = CFS_POINT | CFS_FORCE_POSITION, Point = point };
            ImmSetCompositionWindow(_inputContext, ref composition);
            return true;
        }

        private const int WM_INPUTLANGCHANGE = 0x0051;
        private const int WM_IME_STARTCOMPOSITION = 0x010D;
        private const int WM_IME_ENDCOMPOSITION = 0x010E;
        private const int WM_IME_COMPOSITION = 0x010F;
        private const int GCS_COMPSTR = 0x0008;
        private const int GCS_CURSORPOS = 0x0080;
        private const int GCS_RESULTSTR = 0x0800;
        private const int CFS_POINT = 0x0002;
        private const int CFS_FORCE_POSITION = 0x0020;
        private const int NI_COMPOSITIONSTR = 0x0015;
        private const int CPS_CANCEL = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COMPOSITIONFORM
        {
            public int Style;
            public POINT Point;
            public POINT AreaTopLeft;
            public POINT AreaBottomRight;
        }

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr window);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr window);

        [DllImport("imm32.dll")]
        private static extern int ImmReleaseContext(IntPtr window, IntPtr inputContext);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmAssociateContext(IntPtr window, IntPtr inputContext);

        [DllImport("imm32.dll")]
        private static extern int ImmNotifyIME(IntPtr inputContext, int action, int index, int value);

        [DllImport("imm32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int ImmGetCompositionStringW(IntPtr inputContext, int index, [Out] char[] text, int bytes);

        [DllImport("imm32.dll")]
        private static extern int ImmSetCompositionWindow(IntPtr inputContext, ref COMPOSITIONFORM form);
    }
}
