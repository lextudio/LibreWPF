using ProGPU.Wpf.Interop;
using System;
using System.Collections.Generic;
using System.Windows.Media.ProGPU;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed partial class WpfPortableWindowActivationTests
{
    [Theory]
    [InlineData("dialog", true)]
    [InlineData("hidden dialog", false)]
    [InlineData("native dialog", false)] // its scope names no window of this library
    [InlineData("none", false)]
    public void ADialogTakesTheActivationBackFromAWindowItBlocks(string scope, bool returned)
    {
        var service = new TestWindowActivationServiceRegistrar();
        using var registration = PortableWpfServiceRegistry.RegisterWindowActivationService(service);
        using var ownerHost = CreateHostWithWindow("owner", []);
        using var dialogHost = CreateHostWithWindow("dialog", []);
        var decorations = new RecordingDecorations();
        ownerHost.PlatformServices = new MonitorOverridePlatformServices(ownerHost.PlatformServices, ownerHost.PlatformServices.Monitors, decorations);
        dialogHost.PlatformServices = new MonitorOverridePlatformServices(dialogHost.PlatformServices, dialogHost.PlatformServices.Monitors, decorations);
        FakeWindow owner = new(), dialog = new();
        Assert.True(WpfPortableWindowActivation.TryAttach(ownerHost, owner, new FakePortablePresentationSource { Handle = 0x505721 }, out var ownerLease));
        Assert.True(WpfPortableWindowActivation.TryAttach(dialogHost, dialog, new FakePortablePresentationSource { Handle = 0x505722 }, out var dialogLease));
        using var first = ownerLease;
        using var second = dialogLease;

        using (scope == "none" ? null : PortableModalInputScope.Enter(scope == "native dialog" ? new object() : dialog))
        {
            if (scope != "native dialog")
            {
                RaiseHostWindowEvent(dialogHost, WpfWindowEventKind.Activated);
                RaiseHostWindowEvent(dialogHost, WpfWindowEventKind.Deactivated);
                if (scope == "hidden dialog") dialogHost.Hide();
            }

            int states = service.SetActivationStateCount;
            decorations.Activated.Clear();
            RaiseHostWindowEvent(ownerHost, WpfWindowEventKind.Activated);

            // Only the window managers of Linux activate a window that is blocked.
            Assert.Equal(returned && OperatingSystem.IsLinux() ? [dialogHost.SilkWindow!] : Array.Empty<object>(), decorations.Activated);
            Assert.Equal(scope == "none" ? states + 1 : states, service.SetActivationStateCount);
        }
    }

    private sealed class RecordingDecorations : IWpfWindowDecorationService
    {
        internal List<object> Activated { get; } = [];

        public bool TryBeginDragMove(object window) => false;

        public bool TryActivate(object window)
        {
            Activated.Add(window);
            return false;
        }
    }
}
