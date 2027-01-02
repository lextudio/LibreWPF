// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ProGPU.Wpf.Interop;

namespace System.Windows
{
    /// <summary>An element that shows text of another UI framework and has the keyboard focus for it.</summary>
    internal interface IPortableTextInputElement
    {
        /// <param name="input">The caret is relative to the element.</param>
        bool TryGetTextInput(out PortableTextInput input);

        /// <inheritdoc cref="PortableTextInputService.SetComposition"/>
        void SetComposition(string text, int caret);
    }

    /// <summary>What the Text Services Framework does on Windows, for a host with an input method of its own.</summary>
    internal static class PortableTextInputService
    {
        // The element that shows a composition itself, until it is told that this is over.
        [ThreadStatic]
        private static IPortableTextInputElement s_composingElement;

        [ThreadStatic]
        private static CompositionAdorner s_composition;

        internal static bool TryGetTextInput(Window window, out PortableTextInput input)
        {
            input = default;
            // The keyboard focus is one for the whole thread: another window's text is not this window's.
            return window.IsActive &&
                !(Keyboard.FocusedElement is DependencyObject element && Window.GetWindow(element) is { } owner && owner != window) &&
                TryGetTextInput((Visual)window, out input);
        }

        /// <summary>For the content below <paramref name="root"/>, which has the keyboard.</summary>
        internal static bool TryGetTextInput(Visual root, out PortableTextInput input)
        {
            input = default;
            if (Keyboard.FocusedElement is FrameworkElement { IsVisible: true, IsEnabled: true } host and IPortableTextInputElement foreign)
            {
                if (!foreign.TryGetTextInput(out PortableTextInput text))
                {
                    return false;
                }

                Rect bounds = new(text.CaretX, text.CaretY, text.CaretWidth, text.CaretHeight);
                if (!TryTransformToRoot(host, root, ref bounds))
                {
                    return false;
                }

                input = new PortableTextInput(
                    text.Target, bounds.X, bounds.Y, bounds.Width, bounds.Height, text.Purpose, text.IsMultiline);
                return true;
            }

            if (Keyboard.FocusedElement is not FrameworkElement { IsVisible: true, IsEnabled: true } element ||
                !InputMethod.GetIsInputMethodEnabled(element) ||
                !TryGetCaret(element, out Rect caret, out TextEditor editor) ||
                !TryTransformToRoot(element, root, ref caret))
            {
                return false;
            }

            input = new PortableTextInput(
                element, caret.X, caret.Y, caret.Width, caret.Height,
                element is PasswordBox ? PortableTextInputPurpose.Password : GetPurpose(element),
                editor == null || editor.AcceptsReturn);
            return true;
        }

        internal static void SetComposition(string text, int caret)
        {
            var element = Keyboard.FocusedElement as FrameworkElement;
            var foreign = element as IPortableTextInputElement;
            if (s_composingElement != null && (text.Length == 0 || s_composingElement != foreign))
            {
                s_composingElement.SetComposition(string.Empty, -1);
                s_composingElement = null;
            }

            if (foreign != null && text.Length != 0)
            {
                s_composingElement = foreign;
                foreign.SetComposition(text, caret);
            }

            if (s_composition != null && (text.Length == 0 || s_composition.AdornedElement != element))
            {
                (VisualTreeHelper.GetParent(s_composition) as AdornerLayer)?.Remove(s_composition);
                s_composition = null;
            }

            if (text.Length == 0 || element == null || !TryGetCaret(element, out _, out _))
            {
                return;
            }

            if (s_composition == null)
            {
                AdornerLayer layer = AdornerLayer.GetAdornerLayer(element);
                if (layer == null)
                {
                    return;
                }

                s_composition = new CompositionAdorner(element);
                layer.Add(s_composition);
            }

            s_composition.Show(element is PasswordBox password ? new string(password.PasswordChar, text.Length) : text, caret);
        }

        private static bool TryGetCaret(FrameworkElement element, out Rect caret, out TextEditor editor)
        {
            caret = default;
            editor = TextEditor._GetTextEditor(element);
            if (editor == null)
            {
                // An editor of its own making, such as AvalonEdit, suspends WPF's input method to talk to the system's.
                // On Windows it attaches to the handle of the window by itself.
                caret = new Rect(0, 0, 1, Math.Min(20, element.RenderSize.Height));
                return !OperatingSystem.IsWindows() && InputMethod.GetIsInputMethodSuspended(element);
            }

            ITextPointer moving = editor.Selection.MovingPosition;
            if (editor.IsReadOnly || editor.TextView is not { } view || !view.Validate(moving))
            {
                return false;
            }

            Rect position = GetCaretRectangle(view, moving);
            if (position.IsEmpty || !element.IsAncestorOf(view.RenderScope))
            {
                return false;
            }

            caret = view.RenderScope.TransformToAncestor(element).TransformBounds(position);
            return true;
        }

        // The host asks on every turn of its loop, and a view formats the caret's line to answer. The answer stays the same
        // until the text, the caret or the layout of the view changes, so it is kept until then.
        [ThreadStatic]
        private static WeakReference<ITextView> s_caretView;
        [ThreadStatic]
        private static bool s_caretRectangleKnown;
        [ThreadStatic]
        private static uint s_caretGeneration;
        [ThreadStatic]
        private static int s_caretOffset;
        [ThreadStatic]
        private static LogicalDirection s_caretDirection;
        [ThreadStatic]
        private static Rect s_caretRectangle;

        private static Rect GetCaretRectangle(ITextView view, ITextPointer position)
        {
            ITextView last = null;
            s_caretView?.TryGetTarget(out last);
            uint generation = position.TextContainer.Generation;
            if (s_caretRectangleKnown && ReferenceEquals(last, view) && s_caretGeneration == generation &&
                s_caretOffset == position.Offset && s_caretDirection == position.LogicalDirection)
            {
                return s_caretRectangle;
            }

            if (!ReferenceEquals(last, view))
            {
                if (last != null)
                {
                    last.Updated -= OnCaretViewUpdated;
                }

                view.Updated += OnCaretViewUpdated;
                s_caretView = new WeakReference<ITextView>(view);
            }

            s_caretRectangle = view.GetRectangleFromTextPosition(position);
            s_caretGeneration = generation;
            s_caretOffset = position.Offset;
            s_caretDirection = position.LogicalDirection;
            s_caretRectangleKnown = true;
            return s_caretRectangle;
        }

        // A static method: the view does not keep anything alive through it.
        private static void OnCaretViewUpdated(object sender, EventArgs e) => s_caretRectangleKnown = false;

        private static bool TryTransformToRoot(FrameworkElement element, Visual root, ref Rect rect)
        {
            if (root.IsAncestorOf(element))
            {
                rect = element.TransformToAncestor(root).TransformBounds(rect);
                return true;
            }

            // In a popup, which is a window of its own.
            if (PresentationSource.FromVisual(element) == null || PresentationSource.FromVisual(root) == null)
            {
                return false;
            }

            rect = new Rect(
                root.PointFromScreen(element.PointToScreen(rect.TopLeft)),
                root.PointFromScreen(element.PointToScreen(rect.BottomRight)));
            return true;
        }

        private static PortableTextInputPurpose GetPurpose(DependencyObject element)
        {
            if (InputMethod.GetInputScope(element) is not { Names.Count: > 0 } scope ||
                scope.Names[0] is not InputScopeName name)
            {
                return PortableTextInputPurpose.Text;
            }

            return name.NameValue switch
            {
                InputScopeNameValue.Password => PortableTextInputPurpose.Password,
                InputScopeNameValue.Digits => PortableTextInputPurpose.Digits,
                InputScopeNameValue.Number or InputScopeNameValue.NumberFullWidth => PortableTextInputPurpose.Number,
                InputScopeNameValue.TelephoneNumber or InputScopeNameValue.TelephoneLocalNumber => PortableTextInputPurpose.Phone,
                InputScopeNameValue.EmailSmtpAddress or InputScopeNameValue.EmailUserName => PortableTextInputPurpose.Email,
                InputScopeNameValue.Url => PortableTextInputPurpose.Url,
                _ => PortableTextInputPurpose.Text,
            };
        }

        /// <summary>
        /// The text being composed, drawn over the editor at its caret. The document does not change before the input
        /// method has finished, so neither undo nor TextChanged sees the attempts.
        /// </summary>
        private sealed class CompositionAdorner : Adorner
        {
            private string _text = string.Empty;
            private int _caret;

            internal CompositionAdorner(FrameworkElement element)
                : base(element)
            {
                IsHitTestVisible = false;
                IsClipEnabled = true;
            }

            internal void Show(string text, int caret)
            {
                _text = text;
                _caret = Math.Min(caret, text.Length);
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                var element = (FrameworkElement)AdornedElement;
                if (!TryGetCaret(element, out Rect caret, out _))
                {
                    return;
                }

                Brush foreground = TextElement.GetForeground(element) ?? SystemColors.WindowTextBrush;
                FormattedText text = Format(_text);
                double width = Math.Max(text.WidthIncludingTrailingWhitespace, 1);
                double height = Math.Max(text.Height, caret.Height);
                // At the end of the line it moves back rather than out of the editor.
                double left = Math.Max(0, Math.Min(caret.X, element.RenderSize.Width - width));
                var area = new Rect(left, caret.Y, width, height);

                DrawBackground(drawingContext, element, area);
                drawingContext.DrawText(text, area.TopLeft);
                drawingContext.DrawRectangle(foreground, null, new Rect(left, area.Bottom - 1, width, 1));
                if (_caret >= 0)
                {
                    double offset = _caret == 0 ? 0 : Format(_text.Substring(0, _caret)).WidthIncludingTrailingWhitespace;
                    drawingContext.DrawRectangle(foreground, null, new Rect(left + offset, area.Top, 1, height));
                }

                FormattedText Format(string part) => new(
                    part, CultureInfo.CurrentCulture, element.FlowDirection,
                    new Typeface(TextElement.GetFontFamily(element), TextElement.GetFontStyle(element),
                        TextElement.GetFontWeight(element), TextElement.GetFontStretch(element)),
                    TextElement.GetFontSize(element), foreground, VisualTreeHelper.GetDpi(element).PixelsPerDip);
            }

            // What the editor stands on, from the nearest opaque ground upwards: its own may let others through.
            private static void DrawBackground(DrawingContext drawingContext, FrameworkElement element, Rect area)
            {
                var grounds = new Stack<Brush>();
                bool opaque = false;
                for (DependencyObject visual = element; visual != null && !opaque; visual = VisualTreeHelper.GetParent(visual))
                {
                    Brush ground = visual switch
                    {
                        Control control => control.Background,
                        Border border => border.Background,
                        Panel panel => panel.Background,
                        _ => null,
                    };
                    if (ground != null)
                    {
                        grounds.Push(ground);
                        opaque = ground is SolidColorBrush { Color.A: 255, Opacity: 1 };
                    }
                }

                if (!opaque)
                {
                    grounds.Push(SystemColors.WindowBrush);
                }

                foreach (Brush ground in grounds)
                {
                    drawingContext.DrawRectangle(ground, null, area);
                }
            }
        }
    }
}
