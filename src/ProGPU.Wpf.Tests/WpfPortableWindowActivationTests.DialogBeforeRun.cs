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
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // hidden again before the dialog opens
    public void ADialogBeforeTheMainLoopBringsTheShownMainWindowFirst(bool shown)
    {
        var service = new TestWindowActivationServiceRegistrar { HandleMainWindowQuery = true, IsMainWindow = true };
        using var registration = PortableWpfServiceRegistry.RegisterWindowActivationService(service);
        var order = new List<string>();
        using var mainHost = CreateHostWithWindow("main", order);
        using var dialogHost = CreateHostWithWindow("dialog", order);
        Assert.True(WpfPortableWindowActivation.TryAttach(mainHost, new FakeWindow(), new FakePortablePresentationSource { Handle = 0x505711 }, out var main));
        using var mainLease = main;
        main!.Show();
        Assert.Empty(order);
        if (!shown)
        {
            main.Hide();
        }

        service.IsMainWindow = false;
        var dialog = new FakeWindow();
        using (PortableModalInputScope.Enter(dialog))
        {
            Assert.True(WpfPortableWindowActivation.TryAttach(dialogHost, dialog, new FakePortablePresentationSource { Handle = 0x505712 }, out var dialogActivation));
            using var dialogLease = dialogActivation;
            dialogActivation!.Show();
            Assert.Equal(shown ? ["main", "dialog"] : new[] { "dialog" }, order);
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

    public class ShownWindowProbe : DispatchProxy
    {
        internal Action? Shown;
        private bool _visible;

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
                default:
                    Type type = method.ReturnType;
                    return type != typeof(void) && type.IsValueType ? Activator.CreateInstance(type) : null;
            }
        }
    }
}
