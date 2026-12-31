using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using Silk.NET.Windowing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed partial class WpfPortableWindowActivationTests
{
    [Fact]
    public void TheMainWindowComesOnTheScreenInShowBeforeTheMainLoop()
    {
        var service = new TestWindowActivationServiceRegistrar { HandleMainWindowQuery = true, IsMainWindow = true };
        using var registration = PortableWpfServiceRegistry.RegisterWindowActivationService(service);
        var order = new List<string>();
        using var mainHost = CreateHostWithWindow("main", order);
        using var dialogHost = CreateHostWithWindow("dialog", order);
        Assert.True(WpfPortableWindowActivation.TryAttach(mainHost, new FakeWindow(), new FakePortablePresentationSource { Handle = 0x505711 }, out var main));
        using var mainLease = main;

        service.FlushedPriorities.Clear();
        main!.Show();

        Assert.Equal(["main"], order);
        // Work that waits in the dispatcher's queue is not run by Show.
        Assert.DoesNotContain("Loaded", service.FlushedPriorities);

        service.IsMainWindow = false;
        var dialog = new FakeWindow();
        using (PortableModalInputScope.Enter(dialog))
        {
            Assert.True(WpfPortableWindowActivation.TryAttach(dialogHost, dialog, new FakePortablePresentationSource { Handle = 0x505712 }, out var dialogActivation));
            using var dialogLease = dialogActivation;
            dialogActivation!.Show();
            Assert.Equal(["main", "dialog"], order);
        }
    }

    private static ProGpuWpfWindowHost CreateHostWithWindow(string name, List<string> order)
    {
        var host = new ProGpuWpfWindowHost { WpfRenderScheduler = new TestRenderScheduler() };
        var window = DispatchProxy.Create<IWindow, ShownWindowProbe>();
        ((ShownWindowProbe)(object)window).Shown = () => order.Add(name);
        Set("_window", window);
        Set("_nativeWindowThreadId", Environment.CurrentManagedThreadId);
        return host;

        void Set(string field, object value) =>
            typeof(ProGpuWpfWindowHost).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(host, value);
    }

    [Fact]
    public void AMoveThatWasNotReportedReachesTheOriginOfTheSource()
    {
        using var host = CreateHostWithWindow("main", []);
        var source = new FakePortablePresentationSource { Handle = 0x505713 };
        Assert.True(WpfPortableWindowActivation.TryAttach(host, new FakeWindow(), source, out var activation));
        using var lease = activation;
        host.SetPosition(0, 0);
        host.SilkWindow!.Position = new Silk.NET.Maths.Vector2D<int>(0, 60);
        Assert.Equal((0, 0), (source.ClientOriginX, source.ClientOriginY));

        host.RefreshClientOrigin();

        Assert.Equal((0, 60), (source.ClientOriginX, source.ClientOriginY));
    }

    [Theory]
    [InlineData(NativeWindowKind.X11, ProGpuWpfWindowState.Maximized, true, true)]
    [InlineData(NativeWindowKind.X11, ProGpuWpfWindowState.Maximized, false, false)]
    [InlineData(NativeWindowKind.X11, ProGpuWpfWindowState.Normal, true, false)]
    [InlineData(NativeWindowKind.Wayland, ProGpuWpfWindowState.Maximized, true, false)]
    [InlineData(NativeWindowKind.Win32, ProGpuWpfWindowState.Maximized, true, false)]
    public void OnlyAShownMaximizedX11WindowIsNotMoved(NativeWindowKind kind, ProGpuWpfWindowState state, bool isShown, bool ignores)
        => Assert.Equal(ignores, ProGpuWpfWindowHost.IgnoresPosition(kind, state, isShown));

    public class ShownWindowProbe : DispatchProxy
    {
        internal Action? Shown;
        private bool _visible;
        private object? _position;

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            switch (method!.Name)
            {
                case "get_IsInitialized": return true;
                case "get_IsVisible": return _visible;
                case "set_IsVisible":
                    bool visible = (bool)arguments![0]!;
                    if (visible && !_visible) Shown?.Invoke();
                    _visible = visible;
                    return null;
                case "get_Position" when _position != null: return _position;
                case "set_Position": _position = arguments![0]; return null;
                default:
                    Type type = method.ReturnType;
                    return type != typeof(void) && type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }
    }
}
