// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ProGPU.Wpf.Interop;

namespace System.Windows;

[Collection("Sequential")]
public class PortableMessageBoxModalTests
{
    private const string ChildMarker = "LIBREWPF_MESSAGEBOX_MODAL_CHILD";
    private const string CompletionMarker = "Public MessageBox modal contracts passed: explicit/inferred/resolved owner and short/scrollable long content.";

    [PortableMessageBoxFact]
    public void PublicMessageBoxBlocksItsOwnerUntilTheActualDialogCloses()
    {
        // Application can be created only once per process, including after Shutdown.
        // Keep its lifetime out of the shared unit-test process without replacing
        // MessageBox.Show, PortableMessageBoxDialog, Window.ShowDialog or their state.
        if (Environment.GetEnvironmentVariable(ChildMarker) != "1")
        {
            RunIsolated();
            return;
        }

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunApplication(); }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "The actual MessageBox source dialog did not return.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        Console.WriteLine(CompletionMarker);
    }

    private static void RunIsolated()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The test host path is unavailable.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(PortableMessageBoxModalTests).Assembly.Location);
        start.ArgumentList.Add("--filter-class");
        start.ArgumentList.Add(typeof(PortableMessageBoxModalTests).FullName!);
        start.ArgumentList.Add("--minimum-expected-tests");
        start.ArgumentList.Add("1");
        start.ArgumentList.Add("--timeout");
        start.ArgumentList.Add("30s");
        start.ArgumentList.Add("--no-progress");
        start.ArgumentList.Add("--exit-on-process-exit");
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        start.ArgumentList.Add("--fail-skips");
        start.ArgumentList.Add("on");
        start.Environment[ChildMarker] = "1";
        start.Environment["LIBREWPF_TEST_MEDIA_BACKEND"] = "Portable";
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the isolated MessageBox test.");
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        try
        {
            Assert.True(child.WaitForExit(40_000), "The isolated MessageBox test exceeded 40 seconds.");
            string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            Assert.True(child.ExitCode == 0, output);
            Assert.Contains(CompletionMarker, output);
            Console.WriteLine(output);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit();
            }
        }
    }

    private static void RunApplication()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var owner = new Window
        {
            Title = "MessageBox source owner", Width = 800, Height = 500,
            Left = 100, Top = 80, Background = Brushes.White, AllowDrop = true,
            Content = new Border { Background = Brushes.White }
        };
        application.MainWindow = owner;
        var sources = new Dictionary<Window, IPortablePresentationSourceHost>();
        int ownerActivationRequests = 0, ownerMouseReports = 0, ownerDrops = 0;
        var dialogs = new TestDialogs();
        int dialogRuns = 0, dialogCloses = 0, dialogDisposals = 0;
        string expectedMessage = string.Empty;
        (bool CanClose, string? Response)? closeContract = null;
        bool ownerInputAllowed = true;
        bool observingOwnerInput = false;
        // Observe the real source ingress, not renderer-owned hit selection. This
        // source fixture has no GPU scene or native client window to select a hit.
        PreProcessInputEventHandler observeOwnerInput = (_, _) =>
        {
            if (observingOwnerInput) ownerMouseReports++;
        };
        void DeliverOwnerInput(PortableInputEventArgs input)
        {
            observingOwnerInput = true;
            try { PortableWindowActivationService.ProcessInput((PresentationSource)sources[owner], input); }
            finally { observingOwnerInput = false; }
        }
        InputManager.Current.PreProcessInput += observeOwnerInput;
        owner.Drop += (_, e) => { ownerDrops++; e.Effects = DragDropEffects.Copy; e.Handled = true; };
        using var ownerAdmission = PortableModalInputScope.RegisterWindow(owner, allowed => ownerInputAllowed = allowed);
        PortableWindowActivationService.Register(
            activate: value =>
            {
                Window window = Assert.IsType<Window>(value);
                sources.Add(window, PortablePresentationSourceHost.Create());
                return window;
            },
            getHandle: value => sources[(Window)value].Handle,
            show: value => sources[(Window)value].RootVisual = (Window)value,
            requestActivation: value =>
            {
                if (ReferenceEquals(value, owner)) ownerActivationRequests++;
                return true;
            },
            close: value => { if (!ReferenceEquals(value, owner)) dialogCloses++; },
            dispose: value =>
            {
                Window window = (Window)value;
                sources[window].RootVisual = null;
                sources[window].Dispose();
                sources.Remove(window);
                if (!ReferenceEquals(window, owner)) dialogDisposals++;
            },
            run: _ => throw new InvalidOperationException("MessageBox must not enter the application host loop."),
            releaseDialog: (_, completed) => completed(),
            requiresSourceFixedCaption: _ => true,
            runDialog: (value, shouldContinue) =>
            {
                Window dialog = Assert.IsType<Window>(value);
                Assert.NotSame(owner, dialog);
                dialogRuns++;
                var frame = new DispatcherFrame();
                Exception? callbackFailure = null;
                dialog.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
                {
                    try
                    {
                        Assert.True(shouldContinue());
                        Assert.True(dialog.IsVisible);
                        Assert.Same(owner, dialog.Owner);
                        Assert.Contains(dialog, application.Windows.Cast<Window>());
                        Assert.True(ComponentDispatcher.IsThreadModal);
                        Assert.True(PortableModalInputScope.IsActive);
                        Assert.True(PortableWindowActivationService.IsModalInputAllowed(dialog));
                        Assert.False(PortableWindowActivationService.IsModalInputAllowed(owner));
                        Assert.False(ownerInputAllowed);
                        Assert.True(owner.IsEnabled); // Modality must not overwrite application intent.
                        Assert.Equal(ResizeMode.NoResize, dialog.ResizeMode);
                        Assert.False(dialog.ShowInTaskbar);
                        // In the middle of the owner: 300x150 and the caption of 32.
                        Assert.Equal((350d, 239d), (dialog.Left, dialog.Top));

                        int activations = ownerActivationRequests, mouseReports = ownerMouseReports, drops = ownerDrops;
                        Assert.False(PortableWindowActivationService.TryActivateInputOwner((PresentationSource)sources[owner]));
                        Assert.Equal(activations, ownerActivationRequests);
                        var blocked = new PortableInputEventArgs(PortableInputEventKind.MouseDown,
                            x: 100, y: 100, button: PortableMouseButton.Left);
                        DeliverOwnerInput(blocked);
                        Assert.True(blocked.Handled);
                        Assert.Equal(mouseReports, ownerMouseReports);
                        Assert.Equal(0, DeliverDrop(owner));
                        Assert.Equal(drops, ownerDrops);

                        if (closeContract is { } contract)
                        {
                            var caption = Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(dialog))
                                .Select(i => VisualTreeHelper.GetChild(dialog, i))
                                .OfType<PortableFixedWindowCaption>().Single();
                            Button captionClose = Assert.Single(caption.Children.OfType<Button>());
                            Assert.Equal(contract.CanClose, captionClose.IsEnabled);
                            dialog.Close();
                            if (contract.CanClose)
                            {
                                Assert.True(dialog.IsDisposed);
                            }
                            else
                            {
                                Assert.False(dialog.IsDisposed);
                                Assert.True(shouldContinue());
                                Assert.False(ownerInputAllowed);
                                SystemCommands.CloseWindow(dialog);
                                Assert.False(dialog.IsDisposed);
                                Press(dialog, contract.Response!);
                                Assert.True(dialog.IsDisposed);
                            }
                            Assert.False(shouldContinue());
                            return;
                        }

                        // The panel shows the parts of the dialog service, in the size that they need.
                        PortableDialogPanel panel = Assert.IsType<PortableDialogPanel>(dialog.Content);
                        Assert.Equal(SizeToContent.WidthAndHeight, dialog.SizeToContent);
                        panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.Equal(new Size(300, 150), panel.DesiredSize);
                        PortableDialogPart[] parts = panel.Children.Cast<PortableDialogPart>().ToArray();
                        Assert.Equal([expectedMessage, "Yes", "No", "Cancel"], parts.Select(part => part.Node.Name));
                        Assert.Same(parts[2], FocusManager.GetFocusedElement(dialog)); // the default button
                        panel.Arrange(new Rect(panel.DesiredSize));
                        Assert.Equal(new Size(80, 30), parts[2].RenderSize);

                        // A screen reader reads the text and the buttons, and presses them.
                        AutomationPeer text = UIElementAutomationPeer.CreatePeerForElement(parts[0]);
                        Assert.Equal(AutomationControlType.Text, text.GetAutomationControlType());
                        Assert.Equal(expectedMessage, text.GetName());
                        Assert.Null(text.GetPattern(PatternInterface.Invoke));
                        Assert.Equal(AutomationControlType.Button,
                            UIElementAutomationPeer.CreatePeerForElement(parts[2]).GetAutomationControlType());

                        // Less room than the screen, as for the card on a phone.
                        panel.Measure(new Size(200, 100));
                        Assert.Equal(new Size(200, 100), panel.DesiredSize);
                        Press(dialog, "No");
                        Assert.False(shouldContinue());
                        Assert.True(dialog.IsDisposed);
                    }
                    catch (Exception exception) { callbackFailure = exception; }
                    finally
                    {
                        if (!dialog.IsDisposed) dialogs.Answer(0);
                        if (!dialog.IsDisposed) dialog.Close();
                        frame.Continue = false;
                    }
                }));
                Dispatcher.PushFrame(frame);
                if (callbackFailure is not null) ExceptionDispatchInfo.Capture(callbackFailure).Throw();
                Assert.False(shouldContinue());
            });
        using IDisposable registration = PortableWpfServiceRegistry.RegisterDialogService(dialogs);
        try
        {
            owner.Show();
            sources[owner].SetClientSize(800, 500);
            // As on a Retina screen: two pixels in a point, and the desktop is measured in points.
            sources[owner].SetClientOrigin(100, 80);
            sources[owner].SetDeviceScale(2, 2);
            PortableWindowActivationService.SetActivationState(owner, true);
            Assert.True(MessageBox.UsesPortableBackend(owner));
            Assert.True(MessageBox.UsesPortableBackend());
            IntPtr sourceHandle = new WindowInteropHelper(owner).Handle;
            Assert.NotEqual(IntPtr.Zero, sourceHandle);
            Assert.Equal(sources[owner].Handle, sourceHandle);

            int overrides = 0;
            using (PortableMessageBoxService.Register((Func<object, object>)(value =>
            {
                var request = Assert.IsType<PortableMessageBoxRequest>(value);
                Assert.Same(owner, request.Owner);
                Assert.False(PortableModalInputScope.IsActive);
                overrides++;
                return MessageBoxResult.Yes;
            })))
            {
                // Registration and typed owner identity must work on portable
                // Windows too; no native dialog may precede the explicit override.
                Assert.Equal(MessageBoxResult.Yes, MessageBox.Show(owner, "Override", "Override", MessageBoxButton.YesNo));
                Assert.Equal(MessageBoxResult.Yes, MessageBox.ShowCore(sourceHandle,
                    "Override", "Override", MessageBoxButton.YesNo, MessageBoxImage.None, MessageBoxResult.None, 0));
                Assert.Equal(2, overrides);
                Assert.Equal(0, dialogRuns);

                Assert.Throws<System.ComponentModel.InvalidEnumArgumentException>(() => MessageBox.ShowCore(
                    new IntPtr(1234), "Invalid", "Invalid", (MessageBoxButton)999,
                    MessageBoxImage.None, MessageBoxResult.None, 0));
                Assert.Throws<ArgumentException>(() => MessageBox.ShowCore(sourceHandle,
                    "Invalid", "Invalid", MessageBoxButton.OK, MessageBoxImage.None,
                    MessageBoxResult.None, MessageBoxOptions.ServiceNotification));
                Assert.Throws<PlatformNotSupportedException>(() => MessageBox.ShowCore(new IntPtr(1234),
                    "Foreign", "Foreign", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, 0));
                using var detached = PortablePresentationSourceHost.Create();
                Assert.Throws<PlatformNotSupportedException>(() => MessageBox.ShowCore(detached.Handle,
                    "Detached", "Detached", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None, 0));
                Assert.Equal(2, overrides);
                Assert.Equal(0, dialogRuns);
                Assert.False(PortableModalInputScope.IsActive);
            }

            int fallbacks = 0;
            using var hiddenOwner = new HiddenWindowOwner();
            using var fallback = PortableMessageBoxService.Register((PortableMessageBoxRequest request) =>
            {
                Assert.Same(hiddenOwner.Window, request.Owner);
                Assert.False(hiddenOwner.Window.IsVisible);
                Assert.Null(hiddenOwner.Window.PortableWindowActivation);
                fallbacks++;
                return MessageBoxResult.Cancel;
            });
            Assert.Equal(MessageBoxResult.Cancel, MessageBox.Show(hiddenOwner.Window,
                "Startup", "Startup", MessageBoxButton.OKCancel));
            Assert.Equal(1, fallbacks);
            Assert.Equal(0, dialogRuns);

            foreach (string messageText in new[]
            {
                "Actual source message",
                string.Join("\n", Enumerable.Range(1, 80).Select(index => $"Message line {index}: retained source content."))
            })
            foreach (int ownerKind in new[] { 0, 1, 2 })
            {
                expectedMessage = messageText;
                MessageBoxResult result = ownerKind switch
                {
                    0 => MessageBox.Show(owner, messageText, "Modal source dialog", MessageBoxButton.YesNoCancel,
                        MessageBoxImage.None, MessageBoxResult.No),
                    1 => MessageBox.Show(messageText, "Modal source dialog", MessageBoxButton.YesNoCancel,
                        MessageBoxImage.None, MessageBoxResult.No),
                    _ => MessageBox.ShowCore(sourceHandle, messageText, "Modal source dialog", MessageBoxButton.YesNoCancel,
                        MessageBoxImage.None, MessageBoxResult.No, 0)
                };
                Assert.Equal(MessageBoxResult.No, result);
                Assert.False(ComponentDispatcher.IsThreadModal);
                Assert.False(PortableModalInputScope.IsActive);
                Assert.True(PortableWindowActivationService.IsModalInputAllowed(owner));
                Assert.True(ownerInputAllowed);
                Assert.True(owner.IsEnabled);
                Assert.True(owner.IsVisible);
                Assert.Empty(owner.OwnedWindows.Cast<Window>());
                int activations = ownerActivationRequests;
                Assert.True(PortableWindowActivationService.TryActivateInputOwner((PresentationSource)sources[owner]));
                Assert.Equal(activations + 1, ownerActivationRequests);
                int mouseReports = ownerMouseReports, drops = ownerDrops;
                DeliverOwnerInput(new PortableInputEventArgs(PortableInputEventKind.MouseDown,
                    x: 100, y: 100, button: PortableMouseButton.Left));
                Assert.True(ownerMouseReports > mouseReports, "Admitted owner input must reach InputManager preprocessing.");
                DeliverOwnerInput(new PortableInputEventArgs(PortableInputEventKind.MouseUp,
                    x: 100, y: 100, button: PortableMouseButton.Left));
                Assert.Equal((int)DragDropEffects.Copy, DeliverDrop(owner));
                Assert.Equal(drops + 1, ownerDrops);
            }
            Assert.Equal(6, dialogRuns);
            Assert.Equal(6, dialogCloses);
            Assert.Equal(6, dialogDisposals);
            Assert.Equal(1, fallbacks); // A live source dialog takes priority over fallback.

            foreach (var scenario in new[]
            {
                (MessageBoxButton.OK, true, (string?)null, MessageBoxResult.OK),
                (MessageBoxButton.OKCancel, true, (string?)null, MessageBoxResult.Cancel),
                (MessageBoxButton.YesNo, false, "No", MessageBoxResult.No),
                (MessageBoxButton.YesNoCancel, true, (string?)null, MessageBoxResult.Cancel),
                (MessageBoxButton.AbortRetryIgnore, false, "Ignore", MessageBoxResult.Ignore),
                (MessageBoxButton.RetryCancel, true, (string?)null, MessageBoxResult.Cancel),
                (MessageBoxButton.CancelTryContinue, true, (string?)null, MessageBoxResult.Cancel)
            })
            {
                closeContract = (scenario.Item2, scenario.Item3);
                Assert.Equal(scenario.Item4, MessageBox.Show(owner, "Close contract", "Close contract", scenario.Item1));
                Assert.True(ownerInputAllowed);
                Assert.False(ComponentDispatcher.IsThreadModal);
                Assert.False(PortableModalInputScope.IsActive);
                Assert.Empty(owner.OwnedWindows.Cast<Window>());
            }
            Assert.Equal(13, dialogRuns);
            Assert.Equal(13, dialogCloses);
            Assert.Equal(13, dialogDisposals);
        }
        finally
        {
            InputManager.Current.PreProcessInput -= observeOwnerInput;
            foreach (Window window in application.Windows.Cast<Window>().ToArray())
                if (!window.IsDisposed) window.Close();
            foreach (IPortablePresentationSourceHost source in sources.Values) source.Dispose();
            PortableWindowActivationService.Clear();
            application.Shutdown();
        }
    }

    private static void Press(Window dialog, string button)
    {
        PortableDialogPart part = ((PortableDialogPanel)dialog.Content).Children.Cast<PortableDialogPart>()
            .Single(part => part.Node.Name == button);
        var peer = UIElementAutomationPeer.CreatePeerForElement(part);
        Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
        // UI Automation presses a button after the call has returned.
        dialog.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    /// <summary>A dialog service without a renderer: the parts of a message box and its answers.</summary>
    private sealed class TestDialogs : IPortableDialogService, IPortableDialogContent
    {
        private static readonly string[][] s_buttons =
        [
            ["OK"], ["OK", "Cancel"], ["Abort", "Retry", "Ignore"], ["Yes", "No", "Cancel"], ["Yes", "No"],
            ["Retry", "Cancel"], ["Cancel", "Try Again", "Continue"]
        ];

        private IPortableDialogView _view = null!;
        private PortableSize _size;
        private int _answer;
        private int _close;

        public int ShowMessageBox(PortableMessageBoxPage page, IPortableDialogView view)
        {
            string[] buttons = s_buttons[page.Buttons];
            _view = view;
            _answer = -1;
            _close = buttons.Length == 1 ? 0 : Array.IndexOf(buttons, "Cancel");
            _size = new PortableSize(300, 150);
            Assert.True(view.MaximumSize.Width > 0 && view.MaximumSize.Height > 0);
            view.Attach(this);
            view.Update(page.Caption, _size, _close >= 0);
            view.Invalidate([
                new PortableDialogNode(-1, PortableDialogNodeKind.Text, page.Text, new PortableRect(10, 10, 280, 80), true, false),
                .. buttons.Select((name, index) => new PortableDialogNode(index, PortableDialogNodeKind.Button, name,
                    new PortableRect(10 + index * 90, 110, 80, 30), true, index == page.DefaultButton))
            ]);
            view.RunModal();
            view.Close();
            return _answer;
        }

        internal void Answer(int button)
        {
            _answer = button;
            _view.Close();
        }

        public bool Invoke(int nodeId)
        {
            Answer(nodeId);
            return true;
        }

        public bool Closing()
        {
            if (_answer < 0 && _close >= 0) _answer = _close;
            return _answer >= 0;
        }

        public void SetMaximumSize(PortableSize size)
        {
            _size = new PortableSize(Math.Min(_size.Width, size.Width), Math.Min(_size.Height, size.Height));
            _view.Update("Smaller", _size, _close >= 0);
        }

        public void Draw(IPortableDialogCanvas canvas) => canvas.DrawRectangle(Vector4.One, null, new PortableRect(0, 0, 300, 150), 0);
        public bool KeyDown(PortableDialogKey key, PortableDialogModifiers modifiers, bool isRepeat) => false;
        public void KeyUp(PortableDialogKey key) { }
        public bool CharacterDown(char character, PortableDialogModifiers modifiers, bool isRepeat) => false;
        public void PointerDown(PortablePoint point, bool isTouch) { }
        public void PointerMove(PortablePoint point) { }
        public void PointerUp(PortablePoint point) { }
        public void PointerLeave() { }
        public bool Wheel(double steps) => false;
        public void CancelInput() { }
        public void Copy() { }
        public void Closed() { }
        public bool SetFocus(int nodeId) => true;
    }

    private static int DeliverDrop(Window window) => PortableWindowActivationService.ProcessDragDropEvent(
        window, 0, new DraggedText("source drag text"), 100, 100, 1, 1);

    private sealed class DraggedText(string text) : IPortableClipboardData
    {
        public IReadOnlyList<string> Formats => ["UnicodeText"];

        public object? GetData(string format) => format == "UnicodeText" ? text : null;
    }

    private sealed class HiddenWindowOwner : IDisposable
    {
        internal Window Window { get; } = new Window();
        public void Dispose() { if (!Window.IsDisposed) Window.Close(); }
    }

    private sealed class PortableMessageBoxFactAttribute : FactAttribute
    {
        public PortableMessageBoxFactAttribute([CallerFilePath] string? path = null, [CallerLineNumber] int line = 0) : base(path, line)
        {
            if (PortableWpfRuntime.ConfiguredMediaBackend != PortableWpfMediaBackend.Portable)
                Skip = "Select LIBREWPF_TEST_MEDIA_BACKEND=Portable for the portable source contract.";
        }
    }
}
