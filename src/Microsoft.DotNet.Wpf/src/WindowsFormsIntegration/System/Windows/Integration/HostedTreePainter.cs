// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

using SD = System.Drawing;

namespace System.Windows.Forms.Integration
{
    /// <summary>Paints a tree of Windows Forms controls into a WPF element, for WindowsFormsHost and the menus in it.</summary>
    internal sealed class HostedTreePainter
    {
        private readonly Control _root;

        internal HostedTreePainter(Control root)
        {
            _root = root;
        }

        private volatile bool _painting;

        /// <summary>
        ///     When to paint again after a change. A control may ask for it each time it paints; as WM_PAINT does, that
        ///     waits for the mouse and the keyboard, which would never get a turn otherwise.
        /// </summary>
        internal DispatcherPriority RepaintPriority => _painting ? DispatcherPriority.Background : DispatcherPriority.Normal;

        internal void Paint(DrawingContext drawingContext, Size renderSize, double pixelsPerUnitX, double pixelsPerUnitY)
        {
            _painting = true;
            try
            {
                PaintTree(drawingContext, renderSize, pixelsPerUnitX, pixelsPerUnitY);
            }
            finally
            {
                _painting = false;
            }
        }

        private void PaintTree(DrawingContext drawingContext, Size renderSize, double pixelsPerUnitX, double pixelsPerUnitY)
        {
            if (!TryGetNativeDrawingContext(drawingContext, out ProGPU.Scene.DrawingContext nativeContext, out Matrix4x4 outerTransform))
            {
                // The managed composition renderer has no live drawing context during layout: OnRender
                // records WPF render data and the ProGPU scene is built from it afterwards, so there is
                // nothing to paint into here.
                if (PortableWpfRuntime.GetMediaBackendAndFreeze() == PortableWpfMediaBackend.WindowsMil)
                {
                    PaintForWindows(drawingContext, renderSize, pixelsPerUnitX, pixelsPerUnitY);
                    return;
                }

                // Paint the tree into an offscreen ProGPU texture instead and
                // draw that texture as an image - the hosted controls keep painting with WinForms
                // Graphics, LibreWinForms records those calls as ProGPU commands, and the bitmap renders
                // them into its own GPU texture without CPU pixels.
                PaintAsImage(drawingContext, renderSize);
                return;
            }

            SD.Size size = _root.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            // Draw in WinForms pixels, scaled down into WPF units.
            Matrix4x4 transform = Matrix4x4.CreateScale((float)(1d / pixelsPerUnitX), (float)(1d / pixelsPerUnitY), 1f) * outerTransform;
            using SD.Graphics graphics = SD.Graphics.FromProGpuDrawingContext(nativeContext, transform);
            LibreControlHosting.Paint(_root, graphics, new SD.Rectangle(SD.Point.Empty, size));
        }

        // The surface the hosted tree is painted into when there is no native drawing context. It keeps
        // the last recorded painting and its GPU texture between frames; a new painting is recorded on each
        // render pass, because OnRender only runs when the element (or the tree) is invalidated.
        private SD.Bitmap _paintedSurface;
        private ImageSource _paintedImage;
        private ImageSourceProvider _paintedImageProvider;

        private void PaintAsImage(DrawingContext drawingContext, Size renderSize)
        {
            SD.Size size = _root.Size;
            if (size.Width <= 0 || size.Height <= 0)
            {
                return;
            }

            // The surface is one GPU texture, so its pixel size is fixed: a resize makes a new one.
            if (_paintedImage == null || _paintedSurface.Width != size.Width || _paintedSurface.Height != size.Height)
            {
                Release();
                _paintedSurface = new SD.Bitmap(size.Width, size.Height);
                _paintedImageProvider = new ImageSourceProvider(_paintedSurface);
                _paintedImage = PortableNativeImageSourceFactory.Create(_paintedImageProvider);
            }

            // Graphics over the surface's recording context: WinForms paints with ordinary Graphics calls,
            // LibreWinForms turns them into ProGPU scene commands, and the bitmap renders those into its
            // texture when the scene asks for the image below.
            using (SD.Graphics graphics = SD.Graphics.FromImage(_paintedSurface))
            {
                LibreControlHosting.Paint(_root, graphics, new SD.Rectangle(SD.Point.Empty, size));
            }

            // One texture pixel per surface pixel; the rect is the host's size in WPF units, so the layout
            // transform and the DPI scale are applied here, the same place the native path applies them.
            drawingContext.DrawImage(_paintedImage, new Rect(renderSize));
        }

        // The native Windows renderer knows nothing of ProGPU. What the controls paint is recorded and becomes WPF
        // drawing, so it stays sharp at any scale; only a painting that WPF drawing cannot express is painted by
        // ProGPU and copied into a bitmap.
        private WriteableBitmap _paintedCopy;

        private void PaintForWindows(DrawingContext drawingContext, Size renderSize, double pixelsPerUnitX, double pixelsPerUnitY)
        {
            SD.Size size = _root.Size;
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
                    LibreControlHosting.Paint(_root, graphics, new SD.Rectangle(SD.Point.Empty, size));
                }

                drawing = HostedDrawingConverter.TryConvert(painting);
            }
            finally
            {
                painting.Clear(); // it holds the textures of the pictures
            }

            if (drawing != null)
            {
                Release();
                drawingContext.PushTransform(new ScaleTransform(1d / pixelsPerUnitX, 1d / pixelsPerUnitY));
                drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, size.Width, size.Height)));
                drawingContext.DrawDrawing(drawing);
                drawingContext.Pop();
                drawingContext.Pop();
                return;
            }

            if (_paintedCopy == null || _paintedSurface.Width != size.Width || _paintedSurface.Height != size.Height)
            {
                Release();
                _paintedSurface = new SD.Bitmap(size.Width, size.Height);
                _paintedCopy = new WriteableBitmap(size.Width, size.Height, 96, 96, PixelFormats.Pbgra32, null);
            }

            using (SD.Graphics graphics = SD.Graphics.FromImage(_paintedSurface))
            {
                graphics.Clear(SD.Color.Transparent);
                LibreControlHosting.Paint(_root, graphics, new SD.Rectangle(SD.Point.Empty, size));
            }

            if (_paintedSurface.TryGetGpuTexture(out ProGPU.Backend.GpuTexture texture)
                && HostedDrawingConverter.ReadPixels(texture) is { } pixels)
            {
                _paintedCopy.WritePixels(new Int32Rect(0, 0, size.Width, size.Height), pixels, size.Width * 4, 0);
                drawingContext.DrawImage(_paintedCopy, new Rect(renderSize));
            }
        }

        /// <summary>Drops the texture; the next painting makes a new one.</summary>
        internal void Release()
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
    }
}
