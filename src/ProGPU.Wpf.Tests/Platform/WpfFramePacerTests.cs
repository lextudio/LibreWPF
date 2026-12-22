using System.Diagnostics;
using System.Windows.Media.ProGPU.Platform;
using System.Windows.Media.ProGPU.Platform.Wayland;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public class WpfFramePacerTests
{
    private static readonly TimeSpan Period120 = TimeSpan.FromSeconds(1d / 120);
    private static readonly TimeSpan Period30 = TimeSpan.FromSeconds(1d / 30);
    private long _now = Stopwatch.Frequency;

    private void Advance(double milliseconds) => _now += Ticks(milliseconds);

    private static long Ticks(double milliseconds) => DisplayFrameClock.ToTicks(TimeSpan.FromMilliseconds(milliseconds));

    private WpfFramePacer CreatePacer(Func<DisplayFrameClock?> findClock, Action? beat = null) =>
        new(findClock, beat ?? (() => { }), () => _now);

    [Fact]
    public void ASecondFrameWaitsForTheNextRefresh()
    {
        var clock = new DisplayFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        pacer.OnPresented();
        Assert.True(clock.OnRefresh(_now, Period120));
        Assert.Null(pacer.GetHold());

        pacer.OnPresented();
        Advance(3);
        Assert.InRange(pacer.GetHold()!.Value.TotalMilliseconds, 5.2, 5.4);

        Advance(5.4);
        clock.OnRefresh(_now, Period120);
        Assert.Null(pacer.GetHold());
    }

    [Fact]
    public void TheNextAnimationStepIsAtTheNextRefresh()
    {
        var clock = new DisplayFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        Assert.Null(pacer.GetNextStep());
        pacer.OnPresented();
        clock.OnRefresh(_now, Period120);

        Advance(2);
        (TimeSpan period, TimeSpan delay) = pacer.GetNextStep()!.Value;
        Assert.Equal(Period120.TotalMilliseconds, period.TotalMilliseconds, 2);
        Assert.InRange(delay.TotalMilliseconds, 6.2, 6.4);

        // A timer that ended just before the refresh belongs to it, so the next step is one refresh later.
        Advance(5.5);
        Assert.InRange(pacer.GetNextStep()!.Value.Delay.TotalMilliseconds, 9.1, 9.3);
    }

    [Fact]
    public void APresentedFrameKnowsItsRefreshWhileTheDisplayReportsThem()
    {
        var clock = new DisplayFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        Assert.Null(pacer.GetPresentedRefresh());
        clock.OnRefresh(_now, Period120);
        clock.OnRefresh(_now, Period120);
        pacer.OnPresented();
        Assert.Equal((clock, DisplayFrameClock.ToTicks(Period120), 2L), pacer.GetPresentedRefresh());

        clock.OnRefresh(_now, Period120);
        Assert.Equal(2, pacer.GetPresentedRefresh()!.Value.Refresh);
        Advance(100);
        Assert.Null(pacer.GetPresentedRefresh());
    }

    [Fact]
    public void AWindowAtRestStopsTheClockAndItsNextFrameDoesNotWait()
    {
        int beats = 0;
        var clock = new DisplayFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock, () => beats++);
        pacer.OnPresented();
        Assert.True(clock.OnRefresh(_now, Period120));
        Assert.Equal(1, beats);
        pacer.OnPresented();

        Advance(DisplayFrameClock.IdleTime.TotalMilliseconds + 1);
        Assert.False(clock.OnRefresh(_now, Period120));
        Assert.False(clock.HasUsers);
        Assert.Equal(1, beats);
        Assert.Null(pacer.GetNextStep());

        // The clock has stopped, so no refresh would ever end a wait.
        Advance(1000);
        Assert.Null(pacer.GetHold());
    }

    [Fact]
    public void ADisplayThatGoesSilentHoldsNothingBack()
    {
        var clock = new DisplayFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        clock.OnRefresh(_now, Period120);
        pacer.OnPresented();
        Assert.NotNull(pacer.GetHold());

        Advance(Period120.TotalMilliseconds * 4 + 1);
        Assert.Null(pacer.GetHold());
        Assert.Null(pacer.GetNextStep());
    }

    [Fact]
    public void AWindowFollowsItsDisplayWhenItMoves()
    {
        var fast = new DisplayFrameClock();
        var slow = new DisplayFrameClock();
        DisplayFrameClock current = fast;
        using WpfFramePacer pacer = CreatePacer(() => current);
        pacer.OnPresented();
        Assert.True(fast.HasUsers);

        current = slow;
        Advance(300);
        pacer.OnPresented();
        Assert.False(fast.HasUsers);
        Assert.True(slow.HasUsers);
        slow.OnRefresh(_now, Period30);
        Assert.Equal(Period30.TotalMilliseconds, pacer.GetNextStep()!.Value.Period.TotalMilliseconds, 2);
    }

    [Fact]
    public void ANewDisplayModeChangesThePeriodAtItsNextRefresh()
    {
        var clock = new DisplayFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        pacer.OnPresented();
        clock.OnRefresh(_now, Period120);
        clock.OnRefresh(_now, Period30);
        Assert.Equal(Period30.TotalMilliseconds, pacer.GetNextStep()!.Value.Period.TotalMilliseconds, 2);
    }

    [Fact]
    public void AWaylandWindowDrawsOnceForEachFrameTheCompositorWants()
    {
        var clock = new WaylandFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        pacer.OnPresented();
        Assert.Null(pacer.GetHold());
        clock.OnFrameWanted(_now, Period120);

        pacer.OnPresented();
        Assert.NotNull(pacer.GetHold());
        Advance(Period120.TotalMilliseconds);
        clock.OnFrameWanted(_now, Period120);
        Assert.Null(pacer.GetHold());
    }

    [Fact]
    public void ALateWaylandFrameIsForALaterRefresh()
    {
        var clock = new WaylandFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        clock.OnFrameWanted(_now, Period120);
        pacer.OnPresented();
        long first = pacer.GetPresentedRefresh()!.Value.Refresh;

        // The compositor reports nothing while it waits for the window, so the refreshes come from the time.
        Advance(Period120.TotalMilliseconds);
        clock.OnFrameWanted(_now, Period120);
        Advance(Period120.TotalMilliseconds * 2.2);
        pacer.OnPresented();
        Assert.Equal(first + 3, pacer.GetPresentedRefresh()!.Value.Refresh);
        Advance(Period120.TotalMilliseconds * 0.8);
        clock.OnFrameWanted(_now, Period120);
        pacer.OnPresented();
        Assert.Equal(first + 4, pacer.GetPresentedRefresh()!.Value.Refresh);
    }

    [Fact]
    public void TwoWaylandFramesNeverShareARefresh()
    {
        var clock = new WaylandFrameClock();
        using WpfFramePacer pacer = CreatePacer(() => clock);
        clock.OnFrameWanted(_now, Period120);
        Advance(Period120.TotalMilliseconds * 1.2);
        pacer.OnPresented();
        long late = pacer.GetPresentedRefresh()!.Value.Refresh;

        // An early answer: 1.4 periods after the last one round to 1, the refresh that the late frame was for.
        Advance(Period120.TotalMilliseconds * 0.2);
        clock.OnFrameWanted(_now, Period120);
        pacer.OnPresented();
        Assert.Equal(late + 1, pacer.GetPresentedRefresh()!.Value.Refresh);
    }

    [Fact]
    public void AWindowWithoutADisplayClockIsNotPaced()
    {
        using WpfFramePacer pacer = CreatePacer(() => null);
        pacer.OnPresented();
        Assert.Null(pacer.GetHold());
        Assert.Null(pacer.GetNextStep());
    }

    [Fact]
    public void DisposingReleasesTheClock()
    {
        var clock = new DisplayFrameClock();
        WpfFramePacer pacer = CreatePacer(() => clock);
        pacer.OnPresented();
        pacer.Dispose();
        Assert.False(clock.HasUsers);
    }
}
