// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Platform.MacOS;
using ProGPU.Wpf.Interop;

namespace System.Windows;

[Collection("Sequential")]
public class PortableMacWindowTests
{
    [Fact]
    public void DefaultsLeaveAnOrdinaryWindowUntouched()
    {
        RunInUiApartment(() =>
        {
            var window = new Window();

            Assert.False(MacWindow.GetExtendsContentIntoTitleBar(window));
            Assert.True(double.IsNaN(MacWindow.GetTitleBarHeight(window)));
            Assert.Equal(MacBackdrop.None, MacWindow.GetBackdrop(window));
            Assert.Equal(MacAppearance.System, MacWindow.GetAppearance(window));
            Assert.Equal(MacBackdrop.None, MacWindow.GetActualBackdrop(window));
            Assert.Equal(default, MacWindow.GetCaptionInsets(window));
        });
    }

    [Fact]
    public void StateCarriesTheRequestedBackdropForFramebufferCreation()
    {
        RunInUiApartment(() =>
        {
            var window = new Window();
            MacWindow.SetBackdrop(window, MacBackdrop.UnderWindowBackground);

            Assert.True(((IPortableWindowStateSource)window).TryGetPortableWindowState(out PortableWindowState state));
            Assert.True(state.HasMacWindow);
            Assert.Equal((int)MacBackdrop.UnderWindowBackground, state.MacBackdrop);
        });
    }

    [Theory]
    [InlineData(WindowBackdropType.MainWindow, MacBackdrop.Mica)]
    [InlineData(WindowBackdropType.Auto, MacBackdrop.Mica)]
    [InlineData(WindowBackdropType.TabbedWindow, MacBackdrop.MicaAlt)]
    [InlineData(WindowBackdropType.TransientWindow, MacBackdrop.Acrylic)]
    [InlineData(WindowBackdropType.None, MacBackdrop.None)]
    public void AWindowBackdropTypeTheAppSetAsksForTheNearestMaterial(WindowBackdropType backdropType, MacBackdrop expected)
    {
        RunInUiApartment(() =>
        {
            // MainWindow is also the default value, so setting it has to count as a request
            var window = new Window { WindowBackdropType = backdropType };

            Assert.True(((IPortableWindowStateSource)window).TryGetPortableWindowState(out PortableWindowState state));
            Assert.Equal((int)expected, state.MacBackdrop);
        });
    }

    [Fact]
    public void TheDefaultWindowBackdropTypeIsNotARequest()
    {
        RunInUiApartment(() =>
        {
            var window = new Window();

            Assert.Equal(WindowBackdropType.MainWindow, window.WindowBackdropType);
            Assert.True(((IPortableWindowStateSource)window).TryGetPortableWindowState(out PortableWindowState state));
            Assert.Equal((int)MacBackdrop.None, state.MacBackdrop);
        });
    }

    [Fact]
    public void AMacBackdropWinsOverTheWindowBackdropType()
    {
        RunInUiApartment(() =>
        {
            var window = new Window { WindowBackdropType = WindowBackdropType.TabbedWindow };
            MacWindow.SetBackdrop(window, MacBackdrop.HudWindow);

            Assert.True(((IPortableWindowStateSource)window).TryGetPortableWindowState(out PortableWindowState state));
            Assert.Equal((int)MacBackdrop.HudWindow, state.MacBackdrop);
        });
    }

    [Fact]
    public void AReadOnlyResultIsPublishedAfterTheHostApplies()
    {
        RunInUiApartment(() =>
        {
            PortableMacWindowRequest? seen = null;
            PortableWindowActivationService.Register(
                activate: value => value,
                applyMacWindow: (activation, request) =>
                {
                    seen = request;
                    return new PortableMacWindowResult(request.Backdrop, 71d, 28d);
                });
            try
            {
                var window = new Window { Width = 200, Height = 100 };
                MacWindow.SetExtendsContentIntoTitleBar(window, true);
                MacWindow.SetBackdrop(window, MacBackdrop.ContentBackground);
                MacWindow.SetAppearance(window, MacAppearance.Dark);
                MacWindow.SetTitleBarHeight(window, 52d);
                window.Show();

                Assert.NotNull(seen);
                Assert.True(seen!.Value.ExtendsContentIntoTitleBar);
                Assert.Equal((int)MacBackdrop.ContentBackground, seen.Value.Backdrop);
                Assert.Equal((int)MacAppearance.Dark, seen.Value.Appearance);
                Assert.Equal(52d, seen.Value.TitleBarHeight);
                Assert.Equal(MacBackdrop.ContentBackground, MacWindow.GetActualBackdrop(window));
                Assert.Equal(new Thickness(71d, 28d, 0d, 0d), MacWindow.GetCaptionInsets(window));
            }
            finally
            {
                PortableWindowActivationService.Clear();
            }
        });
    }

    [Fact]
    public void AHostWithoutAMacWindowReportsNoBackdropAndZeroInsets()
    {
        RunInUiApartment(() =>
        {
            PortableWindowActivationService.Register(
                activate: value => value,
                applyMacWindow: (activation, request) => null);
            try
            {
                var window = new Window { Width = 200, Height = 100 };
                MacWindow.SetBackdrop(window, MacBackdrop.UnderWindowBackground);
                MacWindow.SetExtendsContentIntoTitleBar(window, true);
                window.Show();

                Assert.Equal(MacBackdrop.None, MacWindow.GetActualBackdrop(window));
                Assert.Equal(default, MacWindow.GetCaptionInsets(window));
            }
            finally
            {
                PortableWindowActivationService.Clear();
            }
        });
    }

    [PortableInputFact]
    public void CaptionInsetsFollowAFullScreenChangeOnTheNextArrange()
    {
        RunInUiApartment(() =>
        {
            using IPortablePresentationSourceHost host = PortablePresentationSourceHost.Create();
            bool fullScreen = false;
            PortableWindowActivationService.Register(
                activate: value => value,
                getHandle: value => host.Handle,
                applyMacWindow: (activation, request) => fullScreen
                    ? new PortableMacWindowResult(0, 0d, 0d)
                    : new PortableMacWindowResult(0, 71d, 52d));
            try
            {
                var window = new Window { Width = 400, Height = 300 };
                MacWindow.SetExtendsContentIntoTitleBar(window, true);
                window.Show();
                host.RootVisual = window;
                host.SetClientSize(400, 300);
                Assert.Equal(52d, MacWindow.GetCaptionInsets(window).Top);

                fullScreen = true;
                window.InvalidateArrange();
                window.UpdateLayout();
                Assert.Equal(0d, MacWindow.GetCaptionInsets(window).Top);

                fullScreen = false;
                window.InvalidateArrange();
                window.UpdateLayout();
                Assert.Equal(71d, MacWindow.GetCaptionInsets(window).Left);
            }
            finally
            {
                PortableWindowActivationService.Clear();
            }
        });
    }

    [Fact]
    public void ChromeHitTestVisibilityIsInheritedFromAncestorsAndSurvivesContentElements()
    {
        RunInUiApartment(() =>
        {
            var marked = new System.Windows.Controls.Border();
            var inner = new System.Windows.Controls.Border();
            marked.Child = inner;
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(marked, true);
            var unmarked = new System.Windows.Controls.Border { Child = new System.Windows.Controls.Border() };

            Assert.True(Window.IsInHitTestVisibleChrome(marked));
            Assert.True(Window.IsInHitTestVisibleChrome(inner));
            Assert.False(Window.IsInHitTestVisibleChrome(unmarked));
            Assert.False(Window.IsInHitTestVisibleChrome(unmarked.Child));
            Assert.False(Window.IsInHitTestVisibleChrome(null));

            // A Run is a ContentElement: it has no visual parent, so the walk must use the logical tree.
            var run = new System.Windows.Documents.Run("x");
            var block = new System.Windows.Controls.TextBlock();
            block.Inlines.Add(run);
            Assert.False(Window.IsInHitTestVisibleChrome(run));
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(block, true);
            Assert.True(Window.IsInHitTestVisibleChrome(run));
        });
    }

    [PortableInputFact]
    public void DoubleClickInTheCaptionOfAWindowChromeMaximizesAndRestores()
    {
        RunInUiApartment(() =>
        {
            using IPortablePresentationSourceHost host = PortablePresentationSourceHost.Create();
            int drags = 0;
            PortableWindowActivationService.Register(
                activate: value => value,
                getHandle: value => host.Handle,
                dragMove: activation => { drags++; return true; });
            try
            {
                var window = new Window { Width = 400, Height = 300 };
                System.Windows.Shell.WindowChrome.SetWindowChrome(
                    window, new System.Windows.Shell.WindowChrome { CaptionHeight = 32 });
                window.Show();
                host.RootVisual = window;
                host.SetClientSize(400, 300);

                Assert.True(window.TryBeginPortableChromeDrag(new Point(200, 20)));
                Assert.Equal(1, drags);
                Assert.True(window.TryBeginPortableChromeDrag(new Point(201, 20)));
                Assert.Equal(WindowState.Maximized, window.WindowState);
                // The window managers of Linux restore a maximized window by dragging it.
                bool dragsMaximized = OperatingSystem.IsLinux();
                Assert.Equal(dragsMaximized, window.TryBeginPortableChromeDrag(new Point(200, 20)));
                int before = dragsMaximized ? 2 : 1;
                Assert.Equal(before, drags);
                Assert.True(window.TryBeginPortableChromeDrag(new Point(200, 20)));
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal(before, drags);
                Assert.False(window.TryBeginPortableChromeDrag(new Point(200, 200), clickCount: 2));

                // Without a maximize box it only drags.
                window.ResizeMode = ResizeMode.CanMinimize;
                Assert.True(window.TryBeginPortableChromeDrag(new Point(200, 20), clickCount: 2));
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal(before + 1, drags);
            }
            finally
            {
                PortableWindowActivationService.Clear();
            }
        });
    }

    [PortableInputFact]
    public void QuitLeavesOwnedAndHiddenWindowsToTheMainWindow()
    {
        RunInUiApartment(() =>
        {
            using IPortablePresentationSourceHost host = PortablePresentationSourceHost.Create();
            PortableWindowActivationService.Register(activate: value => value, getHandle: value => host.Handle);
            try
            {
                var main = new Window();
                var other = new Window();
                var hidden = new Window();
                main.Show();
                other.Show();
                var owned = new Window { Owner = main };
                owned.Show();

                Assert.Equal(new[] { other, main }, MacMenu.GetQuitOrder(new[] { main, owned, hidden, other }, main));
            }
            finally
            {
                PortableWindowActivationService.Clear();
            }
        });
    }

    [PortableInputFact]
    public void PressInTheFusedBarStartsAWindowDragOnlyInsideTheBar()
    {
        RunInUiApartment(() =>
        {
            using IPortablePresentationSourceHost host = PortablePresentationSourceHost.Create();
            int drags = 0;
            int nativeClickCount = 0;
            PortableWindowActivationService.Register(
                activate: value => value,
                getHandle: value => host.Handle,
                dragMove: activation => { drags++; return true; },
                getPointerClickCount: activation => nativeClickCount,
                applyMacWindow: (activation, request) => new PortableMacWindowResult(0, 71d, 52d));
            try
            {
                var window = new Window { Width = 400, Height = 300 };
                MacWindow.SetExtendsContentIntoTitleBar(window, true);
                window.Show();
                host.RootVisual = window;
                host.SetClientSize(400, 300);

                Assert.Equal(52d, MacWindow.GetCaptionInsets(window).Top);
                Assert.True(window.TryBeginPortableChromeDrag(new Point(300, 10)));
                Assert.Equal(1, drags);
                Assert.False(window.TryBeginPortableChromeDrag(new Point(300, 80)));
                Assert.False(window.TryBeginPortableChromeDrag(new Point(-1, 10)));
                Assert.False(window.TryBeginPortableChromeDrag(new Point(401, 10)));
                Assert.Equal(1, drags);

                // A double click zooms and back instead of dragging, and only inside the bar.
                Assert.True(window.TryBeginPortableChromeDrag(new Point(300, 10), clickCount: 2));
                Assert.Equal(WindowState.Maximized, window.WindowState);
                Assert.False(window.TryBeginPortableChromeDrag(new Point(300, 10)));
                Assert.True(window.TryBeginPortableChromeDrag(new Point(300, 10), clickCount: 2));
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.False(window.TryBeginPortableChromeDrag(new Point(300, 80), clickCount: 2));
                Assert.Equal(1, drags);

                // Without a host click count, two quick presses at the same spot are a double click.
                Assert.True(window.TryBeginPortableChromeDrag(new Point(200, 10)));
                Assert.Equal(2, drags);
                Assert.True(window.TryBeginPortableChromeDrag(new Point(201, 11)));
                Assert.Equal(WindowState.Maximized, window.WindowState);
                Assert.Equal(2, drags);
                Assert.True(window.TryBeginPortableChromeDrag(new Point(201, 11), clickCount: 2));
                Assert.Equal(WindowState.Normal, window.WindowState);
                // A press far from the previous one is a new drag, not a double click.
                Assert.True(window.TryBeginPortableChromeDrag(new Point(100, 10)));
                Assert.True(window.TryBeginPortableChromeDrag(new Point(300, 10)));
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal(4, drags);

                // A host click count of 3 is not a second zoom toggle.
                Assert.True(window.TryBeginPortableChromeDrag(new Point(300, 10), clickCount: 3));
                Assert.Equal(WindowState.Normal, window.WindowState);

                // With a native click count the host is authoritative, whatever the timing: a quick
                // second press that the window system counts as a new click (after a drag) only drags.
                nativeClickCount = 1;
                int before = drags;
                Assert.True(window.TryBeginPortableChromeDrag(new Point(150, 10)));
                Assert.True(window.TryBeginPortableChromeDrag(new Point(150, 10)));
                Assert.Equal(WindowState.Normal, window.WindowState);
                Assert.Equal(before + 2, drags);
                nativeClickCount = 2;
                Assert.True(window.TryBeginPortableChromeDrag(new Point(150, 10)));
                Assert.Equal(WindowState.Maximized, window.WindowState);
                nativeClickCount = 3;
                Assert.False(window.TryBeginPortableChromeDrag(new Point(150, 10)));
                Assert.Equal(WindowState.Maximized, window.WindowState);
                nativeClickCount = 2;
                Assert.True(window.TryBeginPortableChromeDrag(new Point(150, 10)));
                Assert.Equal(WindowState.Normal, window.WindowState);
                nativeClickCount = 0;

                MacWindow.SetExtendsContentIntoTitleBar(window, false);
                Assert.False(window.TryBeginPortableChromeDrag(new Point(300, 10)));
                Assert.False(window.TryBeginPortableChromeDrag(new Point(300, 10), clickCount: 2));
                Assert.Equal(7, drags);
            }
            finally
            {
                PortableWindowActivationService.Clear();
            }
        });
    }

    private sealed class PortableInputFactAttribute : FactAttribute
    {
        public PortableInputFactAttribute([CallerFilePath] string? path = null, [CallerLineNumber] int line = 0) : base(path, line)
        {
            if (PortableWpfRuntime.ConfiguredMediaBackend != PortableWpfMediaBackend.Portable)
                Skip = "Requires portable media selected before input-manager construction, including on Windows.";
        }
    }

    private static void RunInUiApartment(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception caught)
            {
                exception = caught;
            }
        })
        {
            IsBackground = true
        };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("Portable macOS window test did not complete within 30 seconds.");
        }

        if (exception != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }
}
