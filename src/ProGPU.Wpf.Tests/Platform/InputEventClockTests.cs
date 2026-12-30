using OpenAvalon.Desktop;
using ProGPU.Wayland;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class InputEventClockTests
{
    [Fact]
    public void KeepsTheTimeBetweenEventsHoweverLateTheyAreRead()
    {
        var clock = new InputEventClock();
        Assert.Equal(500_000, clock.ToTickCount(7_000, now: 500_000));
        Assert.Equal(500_100, clock.ToTickCount(7_100, now: 500_900));
    }

    [Fact]
    public void KeepsItWhenEitherClockRunsOver()
    {
        var clock = new InputEventClock();
        int first = clock.ToTickCount(uint.MaxValue - 49, now: int.MaxValue - 10);
        Assert.Equal(100, unchecked(clock.ToTickCount(50, now: int.MinValue + 200) - first));
    }

    [Fact]
    public void StartsAgainWhenTheClocksWentApart()
    {
        var clock = new InputEventClock();
        clock.ToTickCount(7_000, now: 500_000);
        Assert.Equal(4_000_000, clock.ToTickCount(8_000, now: 4_000_000));
    }

    [Fact]
    public void PressesAreTakenInOrderByWindowAndButton()
    {
        var presses = new ButtonPressTimes();
        presses.Add(window: 1, button: 1, time: 10);
        presses.Add(window: 2, button: 1, time: 20);
        presses.Add(window: 1, button: 1, time: 30);
        Assert.Equal(10, presses.Take(1, 1));
        Assert.Null(presses.Take(1, 3));
        Assert.Equal(30, presses.Take(1, 1));
        Assert.Equal(20, presses.Take(2, 1));
        Assert.Null(presses.Take(2, 1));
    }
}
