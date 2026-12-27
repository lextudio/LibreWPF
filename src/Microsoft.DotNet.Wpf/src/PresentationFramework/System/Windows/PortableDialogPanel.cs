// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ProGPU.Wpf.Interop;

namespace System.Windows
{
    /// <summary>
    /// Shows a dialog whose contents and behavior come from <see cref="IPortableDialogService"/>: draws it, and passes the
    /// keys and the pointer on. The buttons and texts are also invisible children, for keyboard focus and screen readers.
    /// </summary>
    internal sealed class PortableDialogPanel : Panel
    {
        private readonly PortableSize _maximumSize;
        private readonly PortableDialogFonts _fonts;
        private PortableSize _currentMaximum;
        private Size _size;

        internal PortableDialogPanel(IPortableDialogContent dialog, PortableDialogFonts fonts, PortableSize maximumSize)
        {
            Dialog = dialog;
            _fonts = fonts;
            _maximumSize = _currentMaximum = maximumSize;
            Focusable = true;
            FocusVisualStyle = null;
            // The dialog mirrors itself.
            FlowDirection = FlowDirection.LeftToRight;
            // Letters are access keys here.
            InputMethod.SetIsInputMethodEnabled(this, false);
        }

        internal IPortableDialogContent Dialog { get; }

        internal void SetSize(PortableSize size)
        {
            _size = new Size(size.Width, size.Height);
            InvalidateMeasure();
        }

        internal void SetNodes(IReadOnlyList<PortableDialogNode> nodes)
        {
            while (Children.Count > nodes.Count) Children.RemoveAt(Children.Count - 1);
            for (int i = 0; i < nodes.Count; i++)
            {
                if (i == Children.Count) Children.Add(new PortableDialogPart(this));
                ((PortableDialogPart)Children[i]).Update(nodes[i]);
            }

            InvalidateArrange();
            InvalidateVisual();
            if (IsKeyboardFocusWithin) FocusCurrentPart();
        }

        /// <summary>The keyboard goes to the part that has the focus in the dialog.</summary>
        internal void FocusCurrentPart()
        {
            UIElement target = this;
            foreach (PortableDialogPart part in Children)
            {
                if (part.Node.IsFocused) target = part;
            }

            if (target.IsKeyboardFocused) return;
            if (!target.Focus() && Window.GetWindow(this) is { } window) FocusManager.SetFocusedElement(window, target);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            // A phone or a page can have less room than the screen, and it changes with a keyboard or a rotation.
            var maximum = new PortableSize(
                Math.Min(_maximumSize.Width, availableSize.Width), Math.Min(_maximumSize.Height, availableSize.Height));
            if ((maximum.Width != _currentMaximum.Width || maximum.Height != _currentMaximum.Height)
                && maximum.Width > 0 && maximum.Height > 0)
            {
                _currentMaximum = maximum;
                Dialog.SetMaximumSize(maximum); // comes back to SetSize
            }

            foreach (UIElement child in Children) child.Measure(_size);
            return _size;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (PortableDialogPart part in Children)
            {
                PortableRect bounds = part.Node.Bounds;
                part.Arrange(new Rect(bounds.X, bounds.Y, Math.Max(0, bounds.Width), Math.Max(0, bounds.Height)));
            }

            return finalSize;
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            Dialog.Draw(new Canvas(drawingContext, _fonts, VisualTreeHelper.GetDpi(this).PixelsPerDip));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys modifiers = e.KeyboardDevice.Modifiers;
            // On macOS the Command key is the Windows key of WPF, unless the platform already reports it as Control.
            ModifierKeys command = OperatingSystem.IsMacOS() && modifiers == ModifierKeys.Windows
                ? ModifierKeys.Windows : ModifierKeys.Control;
            if (modifiers == command && key is Key.C or Key.Insert)
            {
                if (!e.IsRepeat) Dialog.Copy();
                e.Handled = true;
            }
            else if (ToDialogKey(key) is { } dialogKey)
            {
                e.Handled = Dialog.KeyDown(dialogKey, ToDialogModifiers(modifiers), e.IsRepeat);
            }
            else if (key is >= Key.A and <= Key.Z)
            {
                e.Handled = Dialog.CharacterDown((char)('A' + (key - Key.A)), ToDialogModifiers(modifiers), e.IsRepeat);
            }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Handled || e.Key != Key.Space) return;
            Dialog.KeyUp(PortableDialogKey.Space);
            e.Handled = true;
        }

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            // Letters outside the Latin alphabet have no key of their own.
            string text = string.IsNullOrEmpty(e.Text) ? e.SystemText : e.Text;
            if (!e.Handled && text is [> '\u007F' and var character])
            {
                e.Handled = Dialog.CharacterDown(character, ToDialogModifiers(Keyboard.Modifiers), isRepeat: false);
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            CaptureMouse();
            bool isTouch = e.StylusDevice != null
                || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser();
            Dialog.PointerDown(ToPoint(e), isTouch);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Dialog.PointerMove(ToPoint(e));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            Dialog.PointerUp(ToPoint(e));
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            Dialog.PointerLeave();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            e.Handled = Dialog.Wheel(-(double)e.Delta / Mouse.MouseWheelDeltaForOneLine);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            Dialog.CancelInput();
        }

        protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsKeyboardFocusWithinChanged(e);
            if (!(bool)e.NewValue) Dialog.CancelInput();
        }

        private PortablePoint ToPoint(MouseEventArgs e)
        {
            Point point = e.GetPosition(this);
            return new PortablePoint(point.X, point.Y);
        }

        private static PortableDialogKey? ToDialogKey(Key key) => key switch
        {
            Key.Enter => PortableDialogKey.Enter,
            Key.Space => PortableDialogKey.Space,
            Key.Escape => PortableDialogKey.Escape,
            Key.Tab => PortableDialogKey.Tab,
            Key.Left => PortableDialogKey.Left,
            Key.Right => PortableDialogKey.Right,
            Key.Up => PortableDialogKey.Up,
            Key.Down => PortableDialogKey.Down,
            Key.Home => PortableDialogKey.Home,
            Key.End => PortableDialogKey.End,
            Key.PageUp => PortableDialogKey.PageUp,
            Key.PageDown => PortableDialogKey.PageDown,
            Key.F1 => PortableDialogKey.F1,
            _ => null,
        };

        private static PortableDialogModifiers ToDialogModifiers(ModifierKeys modifiers)
            => ((modifiers & ModifierKeys.Shift) != 0 ? PortableDialogModifiers.Shift : 0)
                | ((modifiers & ModifierKeys.Control) != 0 ? PortableDialogModifiers.Control : 0)
                | ((modifiers & ModifierKeys.Alt) != 0 ? PortableDialogModifiers.Alt : 0)
                | ((modifiers & ModifierKeys.Windows) != 0 ? PortableDialogModifiers.Command : 0);

        private sealed class Canvas(DrawingContext target, PortableDialogFonts fonts, double pixelsPerDip) : IPortableDialogCanvas
        {
            public void DrawRectangle(Vector4? fill, PortableDialogPen? pen, PortableRect rect, double radius)
                => target.DrawRoundedRectangle(ToBrush(fill), ToPen(pen), ToRect(rect), radius, radius);

            public void DrawEllipse(Vector4? fill, PortableDialogPen? pen, PortablePoint center, double radiusX, double radiusY)
                => target.DrawEllipse(ToBrush(fill), ToPen(pen), ToPoint(center), radiusX, radiusY);

            public void DrawPath(Vector4? fill, PortableDialogPen? pen, PortableGeometryPath path)
            {
                var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (StreamGeometryContext context = geometry.Open())
                {
                    foreach (PortablePathFigure figure in path.Figures)
                    {
                        context.BeginFigure(ToPoint(figure.StartPoint), figure.IsFilled, figure.IsClosed);
                        foreach (PortablePathSegment segment in figure.Segments)
                        {
                            if (segment.Kind == PortablePathSegmentKind.Line)
                            {
                                context.LineTo(ToPoint(segment.Point1), segment.IsStroked, segment.IsSmoothJoin);
                            }
                            else if (segment.Kind == PortablePathSegmentKind.CubicBezier)
                            {
                                context.BezierTo(ToPoint(segment.Point1), ToPoint(segment.Point2), ToPoint(segment.Point3),
                                    segment.IsStroked, segment.IsSmoothJoin);
                            }
                            else
                            {
                                throw new NotSupportedException($"A dialog is not drawn with {segment.Kind}.");
                            }
                        }
                    }
                }

                geometry.Freeze();
                target.DrawGeometry(ToBrush(fill), ToPen(pen), geometry);
            }

            public void DrawGlyphs(PortableDialogGlyphs glyphs)
            {
                if (glyphs.Indices.Length == 0 || fonts.GetTypeface(glyphs) is not { } typeface) return;
                var offsets = new Point[glyphs.Indices.Length];
                for (int i = 0; i < offsets.Length; i++) offsets[i] = new Point(glyphs.Positions[i].X, -glyphs.Positions[i].Y);
                var run = new GlyphRun(typeface, 0, false, glyphs.FontSize, (float)pixelsPerDip, glyphs.Indices, ToPoint(glyphs.Origin),
                    new double[offsets.Length], offsets, null, null, null, null, null);
                run.InitializePortableGlyphPositions(glyphs.Positions, glyphs.NativeFont);
                target.DrawGlyphRun(ToBrush(glyphs.Color), run);
            }

            public void PushClip(PortableRect rect)
            {
                var clip = new RectangleGeometry(ToRect(rect));
                clip.Freeze();
                target.PushClip(clip);
            }

            public void PopClip() => target.Pop();

            private static Brush? ToBrush(Vector4? color)
            {
                if (color is not { } value) return null;
                var brush = new SolidColorBrush(Color.FromArgb(ToByte(value.W), ToByte(value.X), ToByte(value.Y), ToByte(value.Z)));
                brush.Freeze();
                return brush;

                static byte ToByte(float channel) => (byte)Math.Clamp(MathF.Round(channel * 255), 0, 255);
            }

            private static Pen? ToPen(PortableDialogPen? source)
            {
                if (source is not { } value) return null;
                PenLineCap cap = value.HasRoundCaps ? PenLineCap.Round : PenLineCap.Flat;
                var pen = new Pen(ToBrush(value.Color), value.Thickness)
                {
                    StartLineCap = cap,
                    EndLineCap = cap,
                    LineJoin = value.HasRoundJoins ? PenLineJoin.Round : PenLineJoin.Miter,
                };
                pen.Freeze();
                return pen;
            }

            private static Point ToPoint(PortablePoint point) => new(point.X, point.Y);

            private static Rect ToRect(PortableRect rect) => new(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height));
        }
    }

    /// <summary>A text or a button of a dialog. The panel has drawn it already.</summary>
    internal sealed class PortableDialogPart : FrameworkElement
    {
        private readonly PortableDialogPanel _panel;

        internal PortableDialogPart(PortableDialogPanel panel)
        {
            _panel = panel;
            IsHitTestVisible = false;
            FocusVisualStyle = null;
            InputMethod.SetIsInputMethodEnabled(this, false);
        }

        internal PortableDialogNode Node { get; private set; }

        internal void Update(PortableDialogNode node)
        {
            Node = node;
            Focusable = node.Kind == PortableDialogNodeKind.Button;
            IsEnabled = node.IsEnabled;
            AutomationProperties.SetName(this, node.Name);
            AutomationProperties.SetHeadingLevel(this,
                node.Kind == PortableDialogNodeKind.Heading ? AutomationHeadingLevel.Level1 : AutomationHeadingLevel.None);
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            // A screen reader moves the focus of WPF only.
            if (!Node.IsFocused) _panel.Dialog.SetFocus(Node.Id);
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(PortableDialogPart part) : FrameworkElementAutomationPeer(part), IInvokeProvider
        {
            private bool IsButton => part.Node.Kind == PortableDialogNodeKind.Button;

            protected override string GetClassNameCore() => IsButton ? nameof(Button) : nameof(TextBlock);

            protected override AutomationControlType GetAutomationControlTypeCore()
                => IsButton ? AutomationControlType.Button : AutomationControlType.Text;

            public override object? GetPattern(PatternInterface patternInterface)
                => patternInterface == PatternInterface.Invoke && IsButton ? this : base.GetPattern(patternInterface);

            void IInvokeProvider.Invoke()
            {
                if (!IsEnabled()) throw new ElementNotEnabledException();
                part.Dispatcher.BeginInvoke(() => part._panel.Dialog.Invoke(part.Node.Id));
            }
        }
    }

    /// <summary>The fonts in which WPF shows the texts of a dialog.</summary>
    internal sealed class PortableDialogFonts(Typeface typeface, double pixelsPerDip)
    {
        private readonly Dictionary<PortableTextFont, GlyphTypeface> _typefaces = new();
        private readonly Dictionary<(string Path, int FaceIndex), GlyphTypeface?> _files = new();

        internal IReadOnlyList<PortableTextFont> GetFonts(string text)
        {
            var formatted = new FormattedText(
                text, Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 12, Brushes.Black, pixelsPerDip);
            var drawing = new DrawingGroup();
            using (DrawingContext context = drawing.Open()) context.DrawText(formatted, default);
            var fonts = new List<PortableTextFont>();
            Collect(drawing, fonts);
            return fonts;
        }

        internal GlyphTypeface? GetTypeface(PortableDialogGlyphs glyphs)
        {
            if (glyphs.Font is { } font && _typefaces.TryGetValue(font, out GlyphTypeface? known)) return known;
            if (glyphs.FontPath is not { } path) return null;
            if (!_files.TryGetValue((path, glyphs.FaceIndex), out GlyphTypeface? face))
            {
                try
                {
                    var file = new UriBuilder(new Uri(path));
                    if (glyphs.FaceIndex > 0) file.Fragment = glyphs.FaceIndex.ToString(Globalization.CultureInfo.InvariantCulture);
                    face = new GlyphTypeface(file.Uri);
                }
                catch (Exception e) when (e is IOException or FormatException or NotSupportedException or UnauthorizedAccessException)
                {
                }

                _files.Add((path, glyphs.FaceIndex), face);
            }

            return face;
        }

        private void Collect(DrawingGroup group, List<PortableTextFont> fonts)
        {
            foreach (Media.Drawing drawing in group.Children)
            {
                if (drawing is DrawingGroup inner)
                {
                    Collect(inner, fonts);
                }
                else if (drawing is GlyphRunDrawing { GlyphRun.GlyphTypeface: { } face })
                {
                    PortableTextFont font = face.GetPortableTextFont();
                    _typefaces.TryAdd(font, face);
                    if (!fonts.Contains(font)) fonts.Add(font);
                }
            }
        }
    }
}
