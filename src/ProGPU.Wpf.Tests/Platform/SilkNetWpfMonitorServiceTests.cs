using System.Windows.Media.ProGPU.Platform;
using ProGPU.Backend;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class SilkNetWpfMonitorServiceTests
{
    [Fact]
    public void GetMonitorsConfiguresPlatformBeforeQueryingSilk()
    {
        bool configured = false;
        var service = new SilkNetWpfMonitorService(
            () =>
            {
                Assert.True(configured);
                return Array.Empty<IMonitor>();
            },
            () =>
            {
                Assert.True(configured);
                return null;
            },
            getDpiScale: null,
            getWorkArea: null,
            configureBeforeMonitorQuery: () => configured = true);

        Assert.Empty(service.GetMonitors());
    }

    [Fact]
    public void GetMonitorsDoesNotAskSilkWhereThePlatformAnswersItself()
    {
        var native = new WpfMonitorInfo("native", 0, 0, 200, 160, 1, IsPrimary: true);
        var service = new SilkNetWpfMonitorService(
            () => throw new InvalidOperationException("Silk was asked."),
            () => throw new InvalidOperationException("Silk was asked."),
            null, null, () => throw new InvalidOperationException("GLFW was configured."), null, () => [native]);

        Assert.Equal(native, Assert.Single(service.GetMonitors()));
    }

    [Fact]
    public void NativeScreensKeepTheirPlaceWorkAreaAndScale()
    {
        var monitors = SilkNetWpfMonitorService.ToMonitorInfos([
            new(1, "Built-in", new(0, 0), new(1728, 1117), new(0, 33), new(1728, 1010), 2, true),
            new(3, null, new(-1112, -10), new(1112, 834), new(-1100, 5), new(1100, 800), 1, false),
        ]);

        Assert.Equal([
            new WpfMonitorInfo("Built-in", 0, 0, 1728, 1117, 2, true)
                { WorkAreaX = 0, WorkAreaY = 33, WorkAreaWidth = 1728, WorkAreaHeight = 1010, UsesLogicalCoordinates = true },
            new WpfMonitorInfo("Display 2", -1112, -10, 1112, 834, 1, false)
                { WorkAreaX = -1100, WorkAreaY = 5, WorkAreaWidth = 1100, WorkAreaHeight = 800, UsesLogicalCoordinates = true },
        ], monitors);
    }

    [Fact]
    public void TheDefaultServiceListsTheScreensOfMacOS()
    {
        if (!OperatingSystem.IsMacOS())
            return;
        bool found = NativeDesktopScreen.TryGetScreens(NativeWindowKind.Cocoa, out var screens);
        Assert.Equal(found ? SilkNetWpfMonitorService.ToMonitorInfos(screens) : [], new SilkNetWpfMonitorService().GetMonitors());
    }

    [Fact]
    public void GetMonitorsMapsSilkMonitorBounds()
    {
        var primary = new FakeMonitor(
            "Primary",
            0,
            new Rectangle<int>(10, 20, 1920, 1080),
            new VideoMode(new Vector2D<int>(1920, 1080), 60));
        var secondary = new FakeMonitor(
            "Secondary",
            1,
            new Rectangle<int>(1930, 20, 1280, 720),
            new VideoMode(new Vector2D<int>(1280, 720), 60));
        var service = new SilkNetWpfMonitorService(
            () => new IMonitor[] { primary, secondary },
            () => primary);

        var monitors = service.GetMonitors();

        Assert.Equal(2, monitors.Count);
        Assert.Equal(new WpfMonitorInfo("Primary", 10, 20, 1920, 1080, 1.0, true), monitors[0]);
        Assert.Equal(new WpfMonitorInfo("Secondary", 1930, 20, 1280, 720, 1.0, false), monitors[1]);
    }

    [Fact]
    public void GetMonitorsFallsBackToVideoModeResolutionWhenBoundsSizeIsUnavailable()
    {
        var monitor = new FakeMonitor(
            "Headless",
            0,
            new Rectangle<int>(0, 0, 0, 0),
            new VideoMode(new Vector2D<int>(1024, 768), 60));
        var service = new SilkNetWpfMonitorService(
            () => new IMonitor[] { monitor },
            () => monitor);

        var mapped = Assert.Single(service.GetMonitors());

        Assert.Equal(1024, mapped.Width);
        Assert.Equal(768, mapped.Height);
        Assert.True(mapped.IsPrimary);
    }

    [Fact]
    public void GetMonitorsDerivesDpiScaleFromVideoModeResolutionAndBounds()
    {
        var monitor = new FakeMonitor(
            "HiDpi",
            0,
            new Rectangle<int>(0, 0, 1920, 1080),
            new VideoMode(new Vector2D<int>(3840, 2160), 60));
        var service = new SilkNetWpfMonitorService(
            () => new IMonitor[] { monitor },
            () => monitor);

        var mapped = Assert.Single(service.GetMonitors());

        Assert.Equal(2.0, mapped.DpiScale);
    }

    [Fact]
    public void ToMonitorInfoUsesTypedDpiScaleProvider()
    {
        var monitor = new FakeMonitor(
            "Scaled",
            0,
            new Rectangle<int>(0, 0, 1920, 1080),
            new VideoMode(new Vector2D<int>(1920, 1080), 60));

        var mapped = SilkNetWpfMonitorService.ToMonitorInfo(monitor, monitor, _ => 1.75);

        Assert.Equal(1.75, mapped.DpiScale);
        Assert.False(mapped.UsesLogicalCoordinates);
    }

    [Fact]
    public void GetMonitorsUsesTypedDpiScaleProvider()
    {
        var monitor = new FakeMonitor(
            "Dpi",
            0,
            new Rectangle<int>(0, 0, 1920, 1080),
            new VideoMode(new Vector2D<int>(1920, 1080), 60));
        var service = new SilkNetWpfMonitorService(
            () => new IMonitor[] { monitor },
            () => monitor,
            _ => 1.75);

        var mapped = Assert.Single(service.GetMonitors());

        Assert.Equal(1.75, mapped.DpiScale);
    }

    [Fact]
    public void ToMonitorInfoFallsBackToResolutionRatioWhenReflectedScaleIsInvalid()
    {
        var monitor = new FakeMonitor(
            "InvalidScale",
            0,
            new Rectangle<int>(0, 0, 1920, 1080),
            new VideoMode(new Vector2D<int>(3840, 2160), 60));

        var mapped = SilkNetWpfMonitorService.ToMonitorInfo(monitor, monitor, _ => 0);

        Assert.Equal(2.0, mapped.DpiScale);
        Assert.True(mapped.UsesLogicalCoordinates);
    }

    [Fact]
    public void ToMonitorInfoUsesTypedWorkAreaProvider()
    {
        var monitor = new FakeMonitor(
            "WorkArea",
            0,
            new Rectangle<int>(0, 0, 3840, 2160),
            new VideoMode(new Vector2D<int>(3840, 2160), 60));

        var mapped = SilkNetWpfMonitorService.ToMonitorInfo(
            monitor,
            monitor,
            _ => 2.0,
            _ => new Rectangle<int>(0, 48, 3840, 2112));

        Assert.Equal(0, mapped.WorkAreaX);
        Assert.Equal(48, mapped.WorkAreaY);
        Assert.Equal(3840, mapped.WorkAreaWidth);
        Assert.Equal(2112, mapped.WorkAreaHeight);
        Assert.False(mapped.UsesLogicalCoordinates);
    }

    [Fact]
    public void Win32FullVideoModeDoesNotMisclassifyPhysicalWorkAreaAsLogical()
    {
        var monitor = new FakeMonitor(
            "Primary",
            0,
            new Rectangle<int>(0, 0, 3592, 1920),
            new VideoMode(new Vector2D<int>(3592, 2016), 60));
        var service = new SilkNetWpfMonitorService(
            () => new IMonitor[] { monitor },
            () => monitor,
            _ => 2.0,
            _ => monitor.Bounds,
            configureBeforeMonitorQuery: static () => { },
            getScreenBounds: _ => new Rectangle<int>(0, 0, 3592, 2016));

        WpfMonitorInfo mapped = Assert.Single(service.GetMonitors());

        Assert.Equal(3592, mapped.Width);
        Assert.Equal(2016, mapped.Height);
        Assert.Equal(1920, mapped.WorkAreaHeight);
        Assert.Equal(2.0, mapped.DpiScale);
        Assert.False(mapped.UsesLogicalCoordinates);
    }

    [Fact]
    public void Win32FullVideoModeRetainsFullOriginWhenWorkAreaStartsInsideIt()
    {
        var monitor = new FakeMonitor(
            "LeftTaskbar",
            0,
            new Rectangle<int>(48, 0, 1872, 1080),
            new VideoMode(new Vector2D<int>(1920, 1080), 60));

        WpfMonitorInfo mapped = SilkNetWpfMonitorService.ToMonitorInfo(
            monitor,
            monitor,
            _ => 1.0,
            _ => monitor.Bounds,
            _ => new Rectangle<int>(0, 0, 1920, 1080));

        Assert.Equal(0, mapped.X);
        Assert.Equal(1920, mapped.Width);
        Assert.Equal(48, mapped.WorkAreaX);
        Assert.Equal(1872, mapped.WorkAreaWidth);
        Assert.False(mapped.UsesLogicalCoordinates);
    }

    private sealed class FakeMonitor : IMonitor
    {
        public FakeMonitor(string name, int index, Rectangle<int> bounds, VideoMode videoMode)
        {
            Name = name;
            Index = index;
            Bounds = bounds;
            VideoMode = videoMode;
        }

        public string Name { get; }

        public int Index { get; }

        public Rectangle<int> Bounds { get; }

        public VideoMode VideoMode { get; }

        public float Gamma { get; set; } = 1.0f;

        public IEnumerable<VideoMode> GetAllVideoModes()
        {
            return new[] { VideoMode };
        }

        public IWindow CreateWindow(WindowOptions opts)
        {
            throw new NotSupportedException();
        }
    }
}
