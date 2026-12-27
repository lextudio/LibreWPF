// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Numerics;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibreWinForms.Platform;
using ProGPU.Wpf.Interop;

using SD = System.Drawing;
using SWF = System.Windows.Forms;

namespace System.Windows.Forms.Integration
{
    // The canonical WinForms of this fork (LibreWinForms) gives every control other than a Form a
    // logical handle: there is no child HWND to parent, on any OS. The host therefore draws the control
    // tree into its own DrawingContext and forwards pointer input to it, instead of building a window.
    public partial class WindowsFormsHost
    {
        private bool _visualHostInitialized;

        /// <summary>
        ///     The hosted control has no window of its own (LibreWinForms), so the host owns its visual
        ///     content under a native HwndSource as well as under a portable one.
        /// </summary>
        protected override bool UsesPortableVisualHosting => true;

        private void EnsureVisualHost()
        {
            if (_visualHostInitialized)
            {
                return;
            }

            _visualHostInitialized = true;
            _hostContainerInternal.CreateControl();
            LibreControlHosting.SetInvalidated(_hostContainerInternal, OnHostedTreeInvalidated);
            // The painted surface is one GPU texture and is recreated on the next render, so an unloaded
            // host does not keep it alive (the pane can be closed and reopened).
            Unloaded += (_, _) => ReleasePaintedSurface();
            Loaded += ApplyAllProperties;
            _propertyMap.ApplyAll();
        }

        private int _repaintPending;

        // One change invalidates many controls, also from a worker thread; they are painted together, once.
        private void OnHostedTreeInvalidated()
        {
            if (System.Threading.Interlocked.Exchange(ref _repaintPending, 1) == 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    System.Threading.Volatile.Write(ref _repaintPending, 0);
                    InvalidateVisual();
                }));
            }
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            EnsureVisualHost();
        }

        // WinForms pixels per WPF device-independent unit, the factor Convert applies to layout sizes.
        private double VisualPixelsPerUnitX => Math.Max(_currentScale.X, 1e-6) * GetDpi().DpiScaleX;

        private double VisualPixelsPerUnitY => Math.Max(_currentScale.Y, 1e-6) * GetDpi().DpiScaleY;

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            if (Child == null)
            {
                return;
            }

            // Everything up to the native paint below is about being a usable element, not about pixels,
            // so it must not depend on the drawing context being a native one: the managed composition
            // path hands OnRender a plain VisualDrawingContext, and returning there left the container
            // unsized and the element without a hit region. A host that has a real child window (the HWND
            // path) is left alone: that window owns its size and its input.
            if (Handle == IntPtr.Zero)
            {
                // Nothing sizes the container in this path: ArrangeOverride gives the hosted control its
                // pixel size and the container stays 0x0, which paints nothing and gives the WinForms hit
                // test no bounds. The container follows the hosted control, which sits at its origin.
                SD.Size childSize = Child.Size;
                if (childSize.Width > 0 && childSize.Height > 0)
                {
                    if (_hostContainerInternal.Size != childSize)
                    {
                        _hostContainerInternal.Size = childSize;
                    }

                    // WPF records no drawing for content painted through the native context, so the input
                    // hit test finds nothing at the element: an HwndHost normally gets its input from the
                    // child HWND, and this host has none. A transparent rectangle gives it the hit region
                    // its content occupies, which routes mouse events to OnMouseDown below.
                    drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
                }
            }

            if (!TryGetNativeDrawingContext(drawingContext, out ProGPU.Scene.DrawingContext nativeContext, out Matrix4x4 outerTransform))
            {
                // The managed composition renderer has no live drawing context during layout: OnRender
                // records WPF render data and the ProGPU scene is built from it afterwards, so there is
                // nothing to paint into here.
                if (PortableWpfRuntime.GetMediaBackendAndFreeze() == PortableWpfMediaBackend.WindowsMil)
                {
                    PaintHostedTreeForWindows(drawingContext);
                    return;
                }

                // Paint the tree into an offscreen ProGPU texture instead and
                // draw that texture as an image - the hosted controls keep painting with WinForms
                // Graphics, LibreWinForms records those calls as ProGPU commands, and the bitmap renders
                // them into its own GPU texture without CPU pixels.
                PaintHostedTreeAsImage(drawingContext);
                return;
            }

            SD.Size size = _hostContainerInternal.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            // Draw in WinForms pixels, scaled down into WPF units.
            Matrix4x4 transform = Matrix4x4.CreateScale((float)(1d / VisualPixelsPerUnitX), (float)(1d / VisualPixelsPerUnitY), 1f) * outerTransform;
            using SD.Graphics graphics = SD.Graphics.FromProGpuDrawingContext(nativeContext, transform);
            LibreControlHosting.Paint(_hostContainerInternal, graphics, new SD.Rectangle(SD.Point.Empty, size));
        }

        // The surface the hosted tree is painted into when there is no native drawing context. It keeps
        // the last recorded painting and its GPU texture between frames; a new painting is recorded on each
        // render pass, because OnRender only runs when the element (or the tree) is invalidated.
        private SD.Bitmap _paintedSurface;
        private ImageSource _paintedImage;
        private ImageSourceProvider _paintedImageProvider;

        private void PaintHostedTreeAsImage(DrawingContext drawingContext)
        {
            SD.Size size = _hostContainerInternal.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            // The surface is one GPU texture, so its pixel size is fixed: a resize makes a new one.
            if (_paintedImage == null || _paintedSurface.Width != size.Width || _paintedSurface.Height != size.Height)
            {
                ReleasePaintedSurface();
                _paintedSurface = new SD.Bitmap(size.Width, size.Height);
                _paintedImageProvider = new ImageSourceProvider(_paintedSurface);
                _paintedImage = PortableNativeImageSourceFactory.Create(_paintedImageProvider);
            }

            // Graphics over the surface's recording context: WinForms paints with ordinary Graphics calls,
            // LibreWinForms turns them into ProGPU scene commands, and the bitmap renders those into its
            // texture when the scene asks for the image below.
            using (SD.Graphics graphics = SD.Graphics.FromImage(_paintedSurface))
            {
                LibreControlHosting.Paint(_hostContainerInternal, graphics, new SD.Rectangle(SD.Point.Empty, size));
            }

            // One texture pixel per surface pixel; the rect is the host's size in WPF units, so the layout
            // transform and the DPI scale are applied here, the same place the native path applies them.
            drawingContext.DrawImage(_paintedImage, new Rect(RenderSize));
        }

        // The native Windows renderer knows nothing of ProGPU. What the controls paint is recorded and becomes WPF
        // drawing, so it stays sharp at any scale; only a painting that WPF drawing cannot express is painted by
        // ProGPU and copied into a bitmap.
        private WriteableBitmap _paintedCopy;

        private void PaintHostedTreeForWindows(DrawingContext drawingContext)
        {
            SD.Size size = _hostContainerInternal.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            var painting = new ProGPU.Scene.DrawingContext();
            DrawingGroup drawing;
            try
            {
                using (SD.Graphics graphics = SD.Graphics.FromProGpuDrawingContext(painting, new SD.RectangleF(SD.PointF.Empty, size)))
                {
                    LibreControlHosting.Paint(_hostContainerInternal, graphics, new SD.Rectangle(SD.Point.Empty, size));
                }

                drawing = HostedDrawingConverter.TryConvert(painting);
            }
            finally
            {
                painting.Clear(); // it holds the textures of the pictures
            }

            if (drawing != null)
            {
                ReleasePaintedSurface();
                drawingContext.PushTransform(new ScaleTransform(1d / VisualPixelsPerUnitX, 1d / VisualPixelsPerUnitY));
                drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, size.Width, size.Height)));
                drawingContext.DrawDrawing(drawing);
                drawingContext.Pop();
                drawingContext.Pop();
                return;
            }

            if (_paintedCopy == null || _paintedSurface.Width != size.Width || _paintedSurface.Height != size.Height)
            {
                ReleasePaintedSurface();
                _paintedSurface = new SD.Bitmap(size.Width, size.Height);
                _paintedCopy = new WriteableBitmap(size.Width, size.Height, 96, 96, PixelFormats.Pbgra32, null);
            }

            using (SD.Graphics graphics = SD.Graphics.FromImage(_paintedSurface))
            {
                graphics.Clear(SD.Color.Transparent);
                LibreControlHosting.Paint(_hostContainerInternal, graphics, new SD.Rectangle(SD.Point.Empty, size));
            }

            if (_paintedSurface.TryGetGpuTexture(out ProGPU.Backend.GpuTexture texture)
                && HostedDrawingConverter.ReadPixels(texture) is { } pixels)
            {
                _paintedCopy.WritePixels(new Int32Rect(0, 0, size.Width, size.Height), pixels, size.Width * 4, 0);
                drawingContext.DrawImage(_paintedCopy, new Rect(RenderSize));
            }
        }

        private void ReleasePaintedSurface()
        {
            _paintedCopy = null;
            _paintedImage = null;
            _paintedImageProvider = null;
            _paintedSurface?.Dispose();
            _paintedSurface = null;
        }

        /// <summary>
        ///     Hands the painted surface to the presentation layer as a backend-owned image: the bitmap is a
        ///     texture-lease source, so the image is drawn from that texture and never from CPU pixels.
        /// </summary>
        private sealed class ImageSourceProvider : IPortableNativeImageSource
        {
            private readonly SD.Bitmap _surface;

            internal ImageSourceProvider(SD.Bitmap surface)
            {
                _surface = surface;
            }

            public int PixelWidth => _surface.Width;

            public int PixelHeight => _surface.Height;

            public bool TryGetPortableNativeImage(out object nativeImage)
            {
                nativeImage = _surface;
                return true;
            }
        }

        private static bool TryGetNativeDrawingContext(
            DrawingContext drawingContext,
            out ProGPU.Scene.DrawingContext nativeContext,
            out Matrix4x4 outerTransform)
        {
            nativeContext = null;
            outerTransform = Matrix4x4.Identity;
            if (drawingContext is IPortableNativeDrawingContextStateSource stateSource
                && stateSource.TryGetPortableNativeDrawingContextState(out var portableState)
                && ProGPU.Scene.ProGpuDrawingContextState.TryCreate(
                    portableState.NativeDrawingContext,
                    portableState.Transform,
                    out ProGPU.Scene.ProGpuDrawingContextState state))
            {
                nativeContext = state.DrawingContext;
                outerTransform = state.OuterTransform;
                return true;
            }

            if (drawingContext is IPortableNativeDrawingContextSource source
                && source.TryGetPortableNativeDrawingContext(out object resolved)
                && resolved is ProGPU.Scene.DrawingContext context)
            {
                nativeContext = context;
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Alt+letter: let the hosted controls claim the mnemonic (a label's or button's underlined key).
        /// </summary>
        protected override bool OnMnemonicCore(ref System.Windows.Interop.MSG msg, ModifierKeys modifiers)
        {
            if (Child == null)
            {
                return false;
            }

            char charCode = (char)(msg.wParam.ToInt64() & 0xFFFF);
            return charCode != '\0' && _hostContainerInternal.TryProcessMnemonic(charCode);
        }

        private LibrePoint ToWinFormsPoint(System.Windows.Input.MouseEventArgs e)
        {
            Point position = e.GetPosition(this);
            return new LibrePoint(
                Convert.ToBoundedInt(position.X * VisualPixelsPerUnitX),
                Convert.ToBoundedInt(position.Y * VisualPixelsPerUnitY));
        }

        private static LibrePointerButton ToLibreButton(MouseButton button) => button switch
        {
            MouseButton.Left => LibrePointerButton.Primary,
            MouseButton.Right => LibrePointerButton.Secondary,
            MouseButton.Middle => LibrePointerButton.Middle,
            MouseButton.XButton1 => LibrePointerButton.XButton1,
            MouseButton.XButton2 => LibrePointerButton.XButton2,
            _ => LibrePointerButton.None,
        };

        private static LibreInputModifiers CurrentModifiers()
        {
            ModifierKeys keys = Keyboard.Modifiers;
            LibreInputModifiers modifiers = LibreInputModifiers.None;
            if ((keys & ModifierKeys.Shift) != 0) modifiers |= LibreInputModifiers.Shift;
            if ((keys & ModifierKeys.Control) != 0) modifiers |= LibreInputModifiers.Control;
            if ((keys & ModifierKeys.Alt) != 0) modifiers |= LibreInputModifiers.Alt;
            if ((keys & ModifierKeys.Windows) != 0) modifiers |= LibreInputModifiers.Meta;
            return modifiers;
        }

        private void ForwardPointer(LibreInputEventKind kind, System.Windows.Input.MouseEventArgs e, LibrePointerButton button)
        {
            if (Child == null)
            {
                return;
            }

            LibreControlHosting.DispatchInput(
                _hostContainerInternal,
                new LibreInputEvent(kind, Environment.TickCount64, CurrentModifiers(), default, null, ToWinFormsPoint(e), default, button));
        }

        private static LibreKey ToLibreKey(Key key)
        {
            switch (key)
            {
                case Key.Return: return LibreKey.Enter;
                case Key.Back: return LibreKey.Backspace;
                case Key.Prior: return LibreKey.PageUp;
                case Key.Next: return LibreKey.PageDown;
                case Key.Oem1: return LibreKey.Semicolon;
                case Key.OemPlus: return LibreKey.Equal;
                case Key.OemComma: return LibreKey.Comma;
                case Key.OemMinus: return LibreKey.Minus;
                case Key.OemPeriod: return LibreKey.Period;
                case Key.Oem2: return LibreKey.Slash;
                case Key.Oem3: return LibreKey.GraveAccent;
                case Key.Oem4: return LibreKey.LeftBracket;
                case Key.Oem5: return LibreKey.Backslash;
                case Key.Oem6: return LibreKey.RightBracket;
                case Key.Oem7: return LibreKey.Apostrophe;
                case Key.Decimal: return LibreKey.NumPadDecimal;
                case Key.Divide: return LibreKey.NumPadDivide;
                case Key.Multiply: return LibreKey.NumPadMultiply;
                case Key.Subtract: return LibreKey.NumPadSubtract;
                case Key.Add: return LibreKey.NumPadAdd;
            }

            // Letters, digits (D0-D9), arrows, F-keys, NumPad0-9, Space, Tab, Escape, Home, End, Insert,
            // Delete and the modifiers share their names with LibreKey.
            return Enum.TryParse(key.ToString(), out LibreKey libreKey) ? libreKey : LibreKey.Unknown;
        }

        // Whether a hosted control used the key. The others go on to the WPF window and its shortcuts.
        private bool ForwardKey(LibreInputEventKind kind, System.Windows.Input.KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            return LibreControlHosting.DispatchInput(
                _hostContainerInternal,
                new LibreInputEvent(kind, Environment.TickCount64, CurrentModifiers(), ToLibreKey(key), null, default, default, LibrePointerButton.None));
        }

        // Tab moves between the hosted controls while there is a next tab stop in that direction. At either
        // end the key is left unhandled so WPF takes focus out of the host (the WinForms adapter never wraps).
        private bool IsTabKey(System.Windows.Input.KeyEventArgs e) =>
            e.Key == Key.Tab && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.None;

        private bool TryTabWithinChild()
        {
            bool forward = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.None;

            // The adapter's ActiveControl is the hosted root, not the control that has focus: every
            // container on the way down tracks its own active control, so the chain ends at the control
            // and at the container that owns it.
            Control current = _hostContainerInternal.ActiveControl;
            Control container = _hostContainerInternal;
            for (int depth = 0; depth < 64 && current is ContainerControl nested; depth++)
            {
                Control active = nested.ActiveControl;
                if (active is null || ReferenceEquals(active, nested))
                {
                    break;
                }

                container = nested;
                current = active;
            }

            // Tab moves inside the container that owns the focused control first. When that container has
            // no tab stop left in this direction, the container itself is the position to continue from in
            // its own parent - that is how a stop after a nested container is reached. The adapter does not
            // wrap, so the end of the tree is reported unhandled and WPF moves focus out of the host.
            while (true)
            {
                if (container.SelectNextControl(current, forward, true, false, false))
                {
                    return true;
                }

                if (ReferenceEquals(container, _hostContainerInternal))
                {
                    return false;
                }

                current = container;
                container = container.Parent as ContainerControl ?? _hostContainerInternal;
            }
        }

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Child == null)
            {
                return;
            }

            if (IsTabKey(e))
            {
                e.Handled = TryTabWithinChild();
                return;
            }

            e.Handled = ForwardKey(LibreInputEventKind.KeyDown, e);
        }

        protected override void OnKeyUp(System.Windows.Input.KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (Child == null || IsTabKey(e))
            {
                return;
            }

            e.Handled = ForwardKey(LibreInputEventKind.KeyUp, e);
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            if (Child == null || string.IsNullOrEmpty(e.Text))
            {
                return;
            }

            LibreControlHosting.DispatchInput(
                _hostContainerInternal,
                new LibreInputEvent(LibreInputEventKind.TextInput, Environment.TickCount64, CurrentModifiers(), default, e.Text, default, default, LibrePointerButton.None));
            e.Handled = true;
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            LibreControlHosting.DispatchInput(
                _hostContainerInternal,
                new LibreInputEvent(LibreInputEventKind.FocusGained, Environment.TickCount64, LibreInputModifiers.None, default, null, default, default, LibrePointerButton.None));
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            LibreControlHosting.DispatchInput(
                _hostContainerInternal,
                new LibreInputEvent(LibreInputEventKind.FocusLost, Environment.TickCount64, LibreInputModifiers.None, default, null, default, default, LibrePointerButton.None));
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            ForwardPointer(LibreInputEventKind.PointerDown, e, ToLibreButton(e.ChangedButton));
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            ForwardPointer(LibreInputEventKind.PointerUp, e, ToLibreButton(e.ChangedButton));
        }

        protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseMove(e);
            ForwardPointer(LibreInputEventKind.PointerMove, e, LibrePointerButton.None);
        }

        protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            ForwardPointer(LibreInputEventKind.PointerLeave, e, LibrePointerButton.None);
        }
    }
}
