// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MS.Win32;
using ProGPU.Scene;
using ProGPU.Wpf.Interop;

using SD = System.Drawing;
using SDI = System.Drawing.Imaging;
using SWF = System.Windows.Forms;
using SWT = System.Windows.Threading;
using SW = System.Windows;
using SWI = System.Windows.Input;
using SWM = System.Windows.Media;

namespace System.Windows.Forms.Integration
{
    /// <summary>
    /// How the hosted element is shown: it has a presentation source but no window of its own. The control paints it as part of
    /// the form and passes its input on.
    /// </summary>
    /// <remarks>
    /// Microsoft's ElementHost puts a child HWND into the HWND of the form. The controls of the portable Windows Forms, which
    /// this assembly uses on every system including Windows, have no HWND, and no other system has child windows of this kind.
    /// </remarks>
    public partial class ElementHost : ILibreContentControl
    {
        // The hosts of this thread that show something.
        [ThreadStatic]
        private static List<ElementHost> s_shownHosts;

        // The count of changes in the trees that the hosts of this thread have looked at.
        [ThreadStatic]
        private static long s_seenVersion;

        private static IDisposable s_renderRequests;

        private SW.PortablePresentationSource _source;
        private SD.Bitmap _paintedCopy;
        private bool _isPainting;
        private long _seenEpoch; // changes before it are painted or asked for

        /// <summary>Device pixels for each unit of WPF.</summary>
        private double DpiScale => Math.Max(1, DeviceDpi) / 96d;

        /// <summary>Whether the control has the keyboard.</summary>
        public override bool Focused => base.Focused;

        /// <internalonly>
        ///     Raises the HandleCreated event.
        /// </internalonly>
        protected override void OnHandleCreated(EventArgs e)
        {
            // WPF needs its synchronization context and its exception handlers, as for a call from its own loop.
            SWT.Dispatcher.CurrentDispatcher.Invoke(CreateSource);
            base.OnHandleCreated(e);
        }

        /// <internalonly/>
        protected override void OnHandleDestroyed(EventArgs e)
        {
            DisposeSource();
            base.OnHandleDestroyed(e);
        }

        private void CreateSource()
        {
            DisposeSource();
            ApplicationInterop.EnableWindowsFormsInterop();

            _source = new SW.PortablePresentationSource(DpiScale, DpiScale);
            _source.RenderRequested += OnRenderRequested;
            _source.CursorRequested += OnCursorRequested;
            _source.KeyboardFocusRequested = RequestKeyboard;
            ((SW.Interop.IKeyboardInputSink)_source.HwndSource).KeyboardInputSite = _hostContainerInternal;
            PlaceSource();
            _source.RootVisual = _decorator;

            s_shownHosts ??= new List<ElementHost>();
            if (s_shownHosts.Count == 0)
            {
                SWT.Dispatcher.CurrentDispatcher.Hooks.OperationCompleted += OnOperationCompleted;
            }

            s_shownHosts.Add(this);
            s_renderRequests ??= PortableMediaContextRenderService.Register(OnContentChanged);
        }

        private void DisposeSource()
        {
            if (_source is null)
            {
                return;
            }

            if (s_shownHosts is not null && s_shownHosts.Remove(this) && s_shownHosts.Count == 0)
            {
                SWT.Dispatcher.CurrentDispatcher.Hooks.OperationCompleted -= OnOperationCompleted;
            }

            SW.PortableWindowActivationService.SetKeyboardActive(_source, isActive: false);
            _source.KeyboardFocusRequested = null;
            ((SW.Interop.IKeyboardInputSink)_source.HwndSource).KeyboardInputSite = null;
            _source.Dispose();
            _source = null;
            _paintedCopy?.Dispose();
            _paintedCopy = null;
        }

        /// <summary>Gives the source the size, the scale and the place on the screen that the control has now.</summary>
        private void PlaceSource()
        {
            double scale = DpiScale;
            SD.Size size = ClientSize;
            _source.SetDeviceScale(scale, scale);
            _source.SetClientSize(size.Width / scale, size.Height / scale);
            if (IsHandleCreated)
            {
                SD.Point origin = PointToScreen(SD.Point.Empty);
                ((IPortableDesktopGeometryHost)_source).SetDesktopTransform(new PortableDesktopTransform(origin.X, origin.Y, scale, scale));
            }
        }

        /// <internalonly/>
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (_source is not null)
            {
                PlaceSource();
            }
        }

        // The opacity, the transform, the place and the children of a visual change without a request to render: WPF stamps the
        // visuals instead. Nothing else happens while the count stands still.
        private static void OnOperationCompleted(object sender, SWT.DispatcherHookEventArgs e)
        {
            long version = PortableVisualTreeVersion.Current;
            if (version == s_seenVersion)
            {
                return;
            }

            s_seenVersion = version;
            foreach (ElementHost host in s_shownHosts)
            {
                if (((IPortableVisualChangeStampSource)host._decorator).PortableSubtreeChangeStamp >= host._seenEpoch)
                {
                    host._seenEpoch = PortableVisualTreeVersion.AdvanceEpoch();
                    host.OnRenderRequested(host, EventArgs.Empty);
                }
            }
        }

        // WPF's own requests: called for the content of any visual or a brush, on the thread of that tree.
        private static void OnContentChanged(object changed, TimeSpan delay)
        {
            if (changed is null || s_shownHosts is null)
            {
                return; // an animation only asks for its next step; what it changes is named afterwards
            }

            foreach (ElementHost host in s_shownHosts)
            {
                if (changed is not SWM.Visual visual || ReferenceEquals(SW.PresentationSource.CriticalFromVisual(visual), host._source))
                {
                    host.OnRenderRequested(host, EventArgs.Empty);
                }
            }
        }

        private void OnRenderRequested(object sender, EventArgs e)
        {
            // The layout that a painting starts with is in that painting.
            if (!_isPainting)
            {
                Invalidate();
            }
        }

        #region Painting

        private void PaintContent(SD.Graphics graphics)
        {
            if (_source is null || ClientSize.Width <= 0 || ClientSize.Height <= 0 || _isPainting)
            {
                return;
            }

            _isPainting = true;
            try
            {
                PlaceSource();
                _decorator.UpdateLayout();
                // What changes from here on is for the next painting.
                _seenEpoch = PortableVisualTreeVersion.AdvanceEpoch();

                float scale = (float)DpiScale;
                if (PortableWpfRuntime.GetMediaBackendAndFreeze() == PortableWpfMediaBackend.Portable
                    && PortableWpfServiceRegistry.TryGetVisualRecorder(out IPortableVisualRecorder recorder)
                    && graphics is IProGpuDrawingContextSource source
                    && source.TryGetProGpuDrawingContext(out ProGpuDrawingContextState state))
                {
                    // WPF cuts nothing off at the edge of its root; the window did.
                    SD.Region clip = graphics.Clip;
                    graphics.IntersectClip(ClientRectangle);
                    try
                    {
                        if (recorder.TryRecord(_decorator, state.DrawingContext, Matrix4x4.CreateScale(scale, scale, 1f) * state.OuterTransform))
                        {
                            return;
                        }
                    }
                    finally
                    {
                        graphics.Clip = clip;
                        clip.Dispose();
                    }
                }

                PaintCopy(graphics);
            }
            finally
            {
                _isPainting = false;
            }
        }

        // The native Windows renderer of WPF knows nothing of ProGPU, which draws the form: it goes through a bitmap.
        private void PaintCopy(SD.Graphics graphics)
        {
            int width = ClientSize.Width, height = ClientSize.Height;
            RenderTargetBitmap rendered = new(width, height, 96 * DpiScale, 96 * DpiScale, PixelFormats.Pbgra32);
            rendered.Render(_decorator);
            byte[] pixels = new byte[width * height * 4];
            rendered.CopyPixels(pixels, width * 4, 0);

            SD.Bitmap copy = new(width, height, SDI.PixelFormat.Format32bppPArgb);
            SDI.BitmapData data = copy.LockBits(new SD.Rectangle(0, 0, width, height), SDI.ImageLockMode.WriteOnly, SDI.PixelFormat.Format32bppPArgb);
            try
            {
                for (int row = 0; row < height; row++)
                {
                    Marshal.Copy(pixels, row * width * 4, data.Scan0 + row * data.Stride, width * 4);
                }
            }
            finally
            {
                copy.UnlockBits(data);
            }

            graphics.DrawImage(copy, new SD.Rectangle(0, 0, width, height));
            // The drawing of the form may still use the one before until it is replaced by this one.
            _paintedCopy?.Dispose();
            _paintedCopy = copy;
        }

        private void PaintParentBehind(PaintEventArgs e)
        {
            SD.Drawing2D.GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.TranslateTransform(-Left, -Top);
                using PaintEventArgs behind = new(e.Graphics, new SD.Rectangle(e.ClipRectangle.X + Left, e.ClipRectangle.Y + Top, e.ClipRectangle.Width, e.ClipRectangle.Height));
                InvokePaintBackground(Parent, behind);
                InvokePaint(Parent, behind);
            }
            finally
            {
                e.Graphics.Restore(state);
            }
        }

        #endregion Painting

        #region Mouse

        /// <internalonly/>
        protected override void OnMouseMove(MouseEventArgs e)
        {
            SendMouse(SW.PortableInputEventKind.MouseMove, e);
            base.OnMouseMove(e);
        }

        /// <internalonly/>
        protected override void OnMouseDown(MouseEventArgs e)
        {
            SendMouse(SW.PortableInputEventKind.MouseDown, e);
            base.OnMouseDown(e);
        }

        /// <internalonly/>
        protected override void OnMouseUp(MouseEventArgs e)
        {
            SendMouse(SW.PortableInputEventKind.MouseUp, e);
            base.OnMouseUp(e);
        }

        /// <internalonly/>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // What WPF does not use scrolls the form.
            if (SendMouse(SW.PortableInputEventKind.MouseWheel, e) && e is HandledMouseEventArgs handled)
            {
                handled.Handled = true;
            }

            base.OnMouseWheel(e);
        }

        /// <internalonly/>
        protected override void OnMouseLeave(EventArgs e)
        {
            if (_source is not null)
            {
                PortablePointerInput leave = new(PortablePointerEventKind.Leave, -1, -1, Environment.TickCount64 / 1000d, -1, 0, PortablePointerModifiers.None);
                SW.PortableWindowActivationService.TryProcessNativePointerInput(_source, leave, SW.PortableInputModifiers.None, out _);
            }

            base.OnMouseLeave(e);
        }

        private bool SendMouse(SW.PortableInputEventKind kind, MouseEventArgs e)
        {
            if (_source is null)
            {
                return false;
            }

            PlaceSource();
            SW.PortableMouseButton button = e.Button switch
            {
                MouseButtons.Left => SW.PortableMouseButton.Left,
                MouseButtons.Right => SW.PortableMouseButton.Right,
                MouseButtons.Middle => SW.PortableMouseButton.Middle,
                MouseButtons.XButton1 => SW.PortableMouseButton.XButton1,
                MouseButtons.XButton2 => SW.PortableMouseButton.XButton2,
                _ => SW.PortableMouseButton.None,
            };
            SW.PortableInputEventArgs input = new(kind, x: e.X / DpiScale, y: e.Y / DpiScale,
                deltaY: e.Delta / (double)SWI.Mouse.MouseWheelDeltaForOneLine, button: button, modifiers: CurrentModifiers);
            bool isSendingMouse = _isSendingMouse;
            _isSendingMouse = true;
            try
            {
                return Send(input);
            }
            finally
            {
                _isSendingMouse = isSendingMouse;
            }
        }

        private static SW.PortableInputModifiers CurrentModifiers
        {
            get
            {
                Keys keys = ModifierKeys;
                return ((keys & Keys.Shift) != 0 ? SW.PortableInputModifiers.Shift : 0)
                    | ((keys & Keys.Control) != 0 ? SW.PortableInputModifiers.Control : 0)
                    | ((keys & Keys.Alt) != 0 ? SW.PortableInputModifiers.Alt : 0);
            }
        }

        // Of the element under the pointer. The Cursor property stays what the program has set.
        private SWF.Cursor _contentCursor;

        SWF.Cursor ILibreContentControl.ContentCursor => _contentCursor;

        private void OnCursorRequested(object sender, EventArgs e)
        {
            _contentCursor = Convert.ToSystemWindowsFormsCursor(_source.RequestedCursor);
            LibreControlHosting.RefreshCursor(this);
        }

        #endregion Mouse

        #region Keyboard

        private bool _isSendingMouse;
        private bool _isRequestingKeyboard;
        private bool _isKeySent;

        // An element of the content gets the keyboard focus, by a click or by its Focus method.
        private bool RequestKeyboard()
        {
            if (Focused)
            {
                return true;
            }

            _isRequestingKeyboard = true;
            try
            {
                // Some systems tell of the press that activates a window before they tell that it is active.
                return Focus() || _isSendingMouse;
            }
            finally
            {
                _isRequestingKeyboard = false;
            }
        }

        private void TakeKeyboard()
        {
            if (_source is null)
            {
                return;
            }

            SW.PortableWindowActivationService.SetKeyboardActive(_source, isActive: true);
            if (!_isRequestingKeyboard && !_decorator.IsKeyboardFocusWithin)
            {
                // The form was active before and is so again.
                SWI.FocusManager.GetFocusedElement(_decorator)?.Focus();
            }
        }

        /// <internalonly/>
        protected override void OnLostFocus(EventArgs e)
        {
            if (_source is not null)
            {
                SW.PortableWindowActivationService.SetKeyboardActive(_source, isActive: false);
            }

            base.OnLostFocus(e);
        }

        /// <summary>
        ///     Ensures that the hosted element gets a key before the form uses it for a menu, the default button or the focus.
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Tab out of the content is left to the form.
            bool isTab = (keyData & Keys.KeyCode) == Keys.Tab;
            _hostContainerInternal?.ProcessingTabKeyFromElementHost = isTab;
            bool handled;
            try
            {
                _isKeySent = true;
                handled = SendKey(SW.PortableInputEventKind.KeyDown, keyData);
            }
            finally
            {
                // The key can have closed the form.
                _hostContainerInternal?.ProcessingTabKeyFromElementHost = false;
            }

            return handled || base.ProcessCmdKey(ref msg, keyData);
        }

        /// <internalonly>
        ///     The keys and the text that the form has not used. On Windows the window of the content gets them, so the control
        ///     has no events for them.
        /// </internalonly>
        protected override bool ProcessKeyMessage(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeMethods.WM_KEYDOWN:
                case NativeMethods.WM_SYSKEYDOWN:
                    // A handler of PreviewKeyDown can keep a key from ProcessCmdKey.
                    bool isSent = _isKeySent;
                    _isKeySent = false;
                    return !isSent && SendKey(SW.PortableInputEventKind.KeyDown, (Keys)(int)m.WParam);
                case NativeMethods.WM_KEYUP:
                case NativeMethods.WM_SYSKEYUP:
                    return SendKey(SW.PortableInputEventKind.KeyUp, (Keys)(int)m.WParam);
                case NativeMethods.WM_CHAR:
                    // Alt is part of some characters, such as those of AltGr. Only a system character is a shortcut.
                    return SendCharacter((char)m.WParam, CurrentModifiers & ~SW.PortableInputModifiers.Alt);
                case NativeMethods.WM_SYSCHAR:
                    return SendCharacter((char)m.WParam, CurrentModifiers | SW.PortableInputModifiers.Alt);
                default:
                    return base.ProcessKeyMessage(ref m);
            }
        }

        private bool SendKey(SW.PortableInputEventKind kind, Keys key) =>
            Send(new SW.PortableInputEventArgs(kind, key: SWI.KeyInterop.KeyFromVirtualKey((int)(key & Keys.KeyCode)).ToString(), modifiers: CurrentModifiers));

        private bool SendCharacter(char character, SW.PortableInputModifiers modifiers) =>
            Send(new SW.PortableInputEventArgs(SW.PortableInputEventKind.TextInput, character: character, modifiers: modifiers));

        private bool Send(SW.PortableInputEventArgs input)
        {
            if (_source is null)
            {
                return false;
            }

            SW.PortableWindowActivationService.ProcessInput(_source, input);
            return input.Handled;
        }

        bool ILibreContentControl.TryGetTextInput(out object target, out SD.RectangleF caret, out bool isPassword, out bool isMultiline)
        {
            if (_source is null || !Focused || !SW.PortableTextInputService.TryGetTextInput(_decorator, out PortableTextInput input))
            {
                target = null;
                caret = default;
                isPassword = isMultiline = false;
                return false;
            }

            float scale = (float)DpiScale;
            target = input.Target;
            caret = new SD.RectangleF((float)input.CaretX * scale, (float)input.CaretY * scale, (float)input.CaretWidth * scale, (float)input.CaretHeight * scale);
            isPassword = input.Purpose == PortableTextInputPurpose.Password;
            isMultiline = input.IsMultiline;
            return true;
        }

        void ILibreContentControl.SetComposition(string text, int caret) => SW.PortableTextInputService.SetComposition(text, caret);

        #endregion Keyboard
    }
}
