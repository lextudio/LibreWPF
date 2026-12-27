// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Media;
using ProGPU.Wpf.Interop;

namespace System.Windows
{
    /// <summary>
    /// Shows message boxes for portable window hosts in a WPF window. Their contents and behavior
    /// come from <see cref="IPortableDialogService"/>, the same as in Windows Forms. Process-backed
    /// dialogs remain the fallback when no WPF application or portable host exists.
    /// </summary>
    internal static class PortableMessageBoxDialog
    {
        internal static bool TryShow(
            object owner,
            string messageBoxText,
            string caption,
            MessageBoxButton button,
            MessageBoxImage icon,
            MessageBoxResult defaultResult,
            MessageBoxOptions options,
            out MessageBoxResult result)
        {
            result = MessageBoxResult.None;
            Application application = Application.Current;

            if (!MessageBox.UsesPortableBackend(owner as Window) ||
                !PortableWindowActivationService.IsEnabled ||
                application == null ||
                !application.Dispatcher.CheckAccess() ||
                (options & (MessageBoxOptions.ServiceNotification | MessageBoxOptions.DefaultDesktopOnly)) != 0)
            {
                return false;
            }

            if (owner is Window explicitOwner && !explicitOwner.IsVisible)
            {
                // WPF rejects assigning an Owner that has not been shown. Keep the
                // registered process/service backend available for startup-time calls.
                return false;
            }

            IPortableDialogService service = PortableWpfServiceRegistry.DialogService;
            if (service == null)
            {
                return false;
            }

            MessageBoxResult[] buttonResults = GetButtonResults(button);
            var view = new View(ResolveOwner(owner), GetCloseResult(buttonResults) != MessageBoxResult.None);
            int answer = service.ShowMessageBox(
                new PortableMessageBoxPage(messageBoxText ?? string.Empty, caption ?? string.Empty)
                {
                    // Both have the numbers of Windows.
                    Buttons = (int)button,
                    Icon = (int)icon,
                    DefaultButton = Array.IndexOf(buttonResults, GetDefaultResult(buttonResults, defaultResult)),
                    RightToLeft = (options & MessageBoxOptions.RtlReading) != 0,
                    RightAlign = (options & MessageBoxOptions.RightAlign) != 0,
                    Look = GetLook()
                },
                view);
            result = (uint)answer < (uint)buttonResults.Length ? buttonResults[answer] : GetCloseResult(buttonResults);
            return true;
        }

        internal static PortableDialogLook GetLook() => new PortableDialogLook
        {
            FontSize = SystemFonts.MessageFontSize,
            IsDark = GetBrightness(GetColor(SystemColors.WindowBrushKey, SystemColors.WindowColor)) < 0.5,
            HighContrast = SystemParameters.HighContrast ? GetContrastColors() : null
        };

        // An application or a theme can replace the colors of the system.
        private static Color GetColor(ResourceKey key, Color systemColor)
            => Application.Current?.TryFindResource(key) is SolidColorBrush brush ? brush.Color : systemColor;

        private static double GetBrightness(Color color) => ((0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B)) / 255;

        private static PortableDialogContrastColors GetContrastColors()
        {
            return new PortableDialogContrastColors(
                ToVector(GetColor(SystemColors.WindowBrushKey, SystemColors.WindowColor)),
                ToVector(GetColor(SystemColors.WindowTextBrushKey, SystemColors.WindowTextColor)),
                ToVector(GetColor(SystemColors.HighlightBrushKey, SystemColors.HighlightColor)),
                ToVector(GetColor(SystemColors.HighlightTextBrushKey, SystemColors.HighlightTextColor)),
                ToVector(GetColor(SystemColors.GrayTextBrushKey, SystemColors.GrayTextColor)),
                ToVector(GetColor(SystemColors.HotTrackBrushKey, SystemColors.HotTrackColor)));

            static Vector4 ToVector(Color color) => new Vector4(color.R, color.G, color.B, color.A) / 255;
        }

        /// <summary>The window: its owner, modality and place, and on a phone or a page the card, are those of any WPF dialog.</summary>
        internal sealed class View : IPortableDialogView
        {
            private const double CaptionHeight = 32;
            private const double ScreenMargin = 40;
            private readonly Window _owner;
            private readonly Window _window;
            private readonly PortableDialogFonts _fonts;
            private IPortableDialogContent _dialog;
            private PortableDialogPanel _panel;
            private Size _size;
            private bool _closing;
            private bool _closed;

            internal View(Window owner, bool canClose)
            {
                _owner = owner;
                _window = new Window
                {
                    ResizeMode = ResizeMode.NoResize,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Owner = owner
                };
                _window.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
                _window.IsPortableCaptionCloseEnabled = canClose;
                _fonts = new PortableDialogFonts(
                    new Typeface(SystemFonts.MessageFontFamily, SystemFonts.MessageFontStyle, SystemFonts.MessageFontWeight, FontStretches.Normal),
                    VisualTreeHelper.GetDpi(_window).PixelsPerDip);
            }

            public PortableSize MaximumSize
            {
                get
                {
                    Rect workArea = SystemParameters.WorkArea;
                    return new PortableSize(
                        Math.Max(1, workArea.Width - ScreenMargin), Math.Max(1, workArea.Height - ScreenMargin - CaptionHeight));
                }
            }

            public IReadOnlyList<PortableTextFont> GetFonts(string text) => _fonts.GetFonts(text);

            public void Attach(IPortableDialogContent content)
            {
                _dialog = content;
                _panel = new PortableDialogPanel(content, _fonts, MaximumSize);
                _window.Content = _panel;
                _window.Closing += (_, args) =>
                {
                    // A close request must never become the default affirmative
                    // response. Yes/No and Abort/Retry/Ignore require a real choice.
                    _closing = true;
                    try
                    {
                        args.Cancel = !_dialog.Closing();
                    }
                    finally
                    {
                        _closing = false;
                    }
                };
                _window.Closed += (_, _) =>
                {
                    _closed = true;
                    _dialog.Closed();
                };
                _window.Activated += (_, _) => _panel.FocusCurrentPart();
                _window.Loaded += (_, _) =>
                {
                    _panel.FocusCurrentPart();
                    if (!SharesOneSurface) MoveToOwner();
                };
                _window.SourceInitialized += (_, _) => UseDialogFrame();
            }

            // One surface shows all windows there, and its host takes a window with a position for one the
            // application places itself. A message box is a dialog: a card over the dimmed page.
            private static bool SharesOneSurface
                => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser();

            // A window of Windows itself, which shows no message boxes here but the pages of OpenAvalon.Dialogs.
            private void UseDialogFrame()
            {
                if (!OperatingSystem.IsWindows() || _window.PortableWindowActivation != null) return;
                IntPtr handle = _window.Handle;
                if (handle == IntPtr.Zero) return;
                _window.SetImmersiveDarkMode(GetLook().IsDark);
                // The icon of the program is not for a dialog. WTA_NONCLIENT; WTNCA_NODRAWICON | WTNCA_NOSYSMENU.
                var noIcon = new ThemeAttributeOptions { Flags = 0x6, Mask = 0x6 };
                _ = SetWindowThemeAttribute(handle, 1, in noIcon, (uint)Marshal.SizeOf<ThemeAttributeOptions>());
            }

            private struct ThemeAttributeOptions
            {
                public uint Flags;
                public uint Mask;
            }

            [DllImport("uxtheme.dll")]
            private static extern int SetWindowThemeAttribute(IntPtr window, int attribute, in ThemeAttributeOptions options, uint size);

            public void Update(string caption, PortableSize size, bool canClose)
            {
                _window.Title = caption;
                _window.IsPortableCaptionCloseEnabled = canClose;
                _size = new Size(size.Width, size.Height);
                _panel.SetSize(size);
            }

            public void Invalidate(IReadOnlyList<PortableDialogNode> nodes) => _panel.SetNodes(nodes);

            public void RunModal()
            {
                if (SharesOneSurface)
                {
                    _window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                else if (!MessageBox.UsesPortableBackend(_owner))
                {
                    _window.WindowStartupLocation = _owner != null
                        ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
                }
                else
                {
                    Point position = GetDialogPosition(_owner, _window, _size.Width, _size.Height + CaptionHeight);
                    _window.Left = position.X;
                    _window.Top = position.Y;
                }

                // The window gives the keyboard to this part when it becomes active.
                _panel.FocusCurrentPart();
                _window.ShowDialog();
            }

            // Some portable window managers apply their own initial placement while
            // creating the native surface. Reapply owner centering once that surface
            // exists so the explicit WPF position wins on X11 and Wayland alike.
            private void MoveToOwner()
            {
                if (_window.PortableWindowActivation == null) return;
                Point position = GetDialogPosition(_owner, _window, _window.ActualWidth, _window.ActualHeight);
                PortableWindowActivationService.SetPosition(_window.PortableWindowActivation, position.X, position.Y);
            }

            public void Close()
            {
                // The answer can come from the close request itself; the window then goes on closing.
                if (!_closing && !_closed) _window.Close();
            }

            public bool SetClipboardText(string text)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch (Exception failure) when (failure is ExternalException or InvalidOperationException or PlatformNotSupportedException)
                {
                    // Another program can hold the clipboard; that is no reason to end the message box.
                    return false;
                }
            }
        }

        internal static MessageBoxResult[] GetButtonResults(MessageBoxButton button)
        {
            switch (button)
            {
                case MessageBoxButton.OK:
                    return new[] { MessageBoxResult.OK };
                case MessageBoxButton.OKCancel:
                    return new[] { MessageBoxResult.OK, MessageBoxResult.Cancel };
                case MessageBoxButton.AbortRetryIgnore:
                    return new[] { MessageBoxResult.Abort, MessageBoxResult.Retry, MessageBoxResult.Ignore };
                case MessageBoxButton.YesNoCancel:
                    return new[] { MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel };
                case MessageBoxButton.YesNo:
                    return new[] { MessageBoxResult.Yes, MessageBoxResult.No };
                case MessageBoxButton.RetryCancel:
                    return new[] { MessageBoxResult.Retry, MessageBoxResult.Cancel };
                case MessageBoxButton.CancelTryContinue:
                    return new[] { MessageBoxResult.Cancel, MessageBoxResult.TryAgain, MessageBoxResult.Continue };
                default:
                    return new[] { MessageBoxResult.OK };
            }
        }

        internal static MessageBoxResult GetDefaultResult(
            MessageBoxResult[] buttonResults,
            MessageBoxResult requestedDefault)
        {
            if (requestedDefault != MessageBoxResult.None)
            {
                for (int i = 0; i < buttonResults.Length; i++)
                {
                    if (buttonResults[i] == requestedDefault)
                    {
                        return requestedDefault;
                    }
                }
            }

            return buttonResults[0];
        }

        internal static Point GetCenteredPosition(
            double ownerLeft,
            double ownerTop,
            double ownerWidth,
            double ownerHeight,
            double dialogWidth,
            double dialogHeight)
        {
            return new Point(
                ownerLeft + Math.Max(0, (ownerWidth - dialogWidth) / 2),
                ownerTop + Math.Max(0, (ownerHeight - dialogHeight) / 2));
        }

        internal static Window ResolveOwner(object owner)
        {
            if (owner is Window explicitOwner)
            {
                return explicitOwner;
            }

            Application application = Application.Current;
            if (application == null)
            {
                return null;
            }

            foreach (Window candidate in application.Windows)
            {
                if (candidate.IsVisible && candidate.IsActive)
                {
                    return candidate;
                }
            }

            if (application.MainWindow != null && application.MainWindow.IsVisible)
            {
                return application.MainWindow;
            }

            foreach (Window candidate in application.Windows)
            {
                if (candidate.IsVisible)
                {
                    return candidate;
                }
            }

            return null;
        }

        // A position is in the units of the desktop: pixels on Windows and X11, points on macOS. The DPI of a
        // window does not tell which; the transform of its presentation source does.
        private static Point GetDialogPosition(Window owner, Window dialog, double width, double height)
        {
            (double scaleX, double scaleY) = PresentationSource.FromVisual(owner ?? dialog) is IPortableDesktopGeometryHost
            {
                DesktopTransform: { IsValid: true } desktop
            }
                ? (desktop.ScaleX, desktop.ScaleY) : (1, 1);
            if (owner != null)
            {
                Point origin = GetOwnerScreenOrigin(owner);
                if (IsFinite(origin.X) && IsFinite(origin.Y))
                {
                    double ownerWidth = GetOwnerDimension(owner, useWidth: true, width) * scaleX;
                    double ownerHeight = GetOwnerDimension(owner, useWidth: false, height) * scaleY;
                    return GetCenteredPosition(
                        origin.X,
                        origin.Y,
                        ownerWidth,
                        ownerHeight,
                        width * scaleX,
                        height * scaleY);
                }
            }

            Rect workArea = SystemParameters.WorkArea;
            return GetCenteredPosition(
                workArea.Left * scaleX,
                workArea.Top * scaleY,
                workArea.Width * scaleX,
                workArea.Height * scaleY,
                width * scaleX,
                height * scaleY);
        }

        private static Point GetOwnerScreenOrigin(Window owner)
        {
            if (owner == null)
            {
                return new Point(double.NaN, double.NaN);
            }

            try
            {
                Point origin = owner.PointToScreen(new Point());
                if (IsFinite(origin.X) && IsFinite(origin.Y))
                {
                    return origin;
                }
            }
            catch (InvalidOperationException)
            {
                // Fall back to explicitly requested coordinates below.
            }

            if (IsFinite(owner.Left) && IsFinite(owner.Top))
            {
                return new Point(owner.Left, owner.Top);
            }

            return new Point(double.NaN, double.NaN);
        }

        private static MessageBoxResult GetCloseResult(MessageBoxResult[] buttonResults)
        {
            for (int i = 0; i < buttonResults.Length; i++)
            {
                if (buttonResults[i] == MessageBoxResult.Cancel)
                {
                    return MessageBoxResult.Cancel;
                }
            }

            return buttonResults.Length == 1 && buttonResults[0] == MessageBoxResult.OK
                ? MessageBoxResult.OK : MessageBoxResult.None;
        }

        private static double GetOwnerDimension(Window owner, bool useWidth, double fallback)
        {
            double actual = useWidth ? owner.ActualWidth : owner.ActualHeight;
            if (IsFinite(actual) && actual > 0)
            {
                return actual;
            }

            double rendered = useWidth ? owner.RenderSize.Width : owner.RenderSize.Height;
            if (IsFinite(rendered) && rendered > 0)
            {
                return rendered;
            }

            if (owner.Content is FrameworkElement content)
            {
                double contentActual = useWidth ? content.ActualWidth : content.ActualHeight;
                if (IsFinite(contentActual) && contentActual > 0)
                {
                    return contentActual;
                }

                double contentRendered = useWidth ? content.RenderSize.Width : content.RenderSize.Height;
                if (IsFinite(contentRendered) && contentRendered > 0)
                {
                    return contentRendered;
                }
            }

            double requested = useWidth ? owner.Width : owner.Height;
            if (IsFinite(requested) && requested > 0)
            {
                return requested;
            }

            return fallback;
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
