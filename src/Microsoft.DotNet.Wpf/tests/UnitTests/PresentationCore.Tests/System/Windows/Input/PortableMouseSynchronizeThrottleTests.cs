// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Input;

public class PortableMouseSynchronizeThrottleTests
{
    [Fact]
    public void RunsAtMostOncePerIntervalAndReportsTheRemainingDelay()
    {
        var throttle = new PortableMouseDevice.SynchronizeThrottle(100);

        throttle.ShouldRunNow(1_000, out int delay).Should().BeTrue();
        delay.Should().Be(0);

        throttle.ShouldRunNow(1_030, out delay).Should().BeFalse();
        delay.Should().Be(70);
        throttle.ShouldRunNow(1_099, out delay).Should().BeFalse();
        delay.Should().Be(1);

        throttle.ShouldRunNow(1_100, out delay).Should().BeTrue();
        delay.Should().Be(0);
        throttle.ShouldRunNow(1_150, out _).Should().BeFalse();
    }

    [Fact]
    public void ADeferredRunCountsAsTheLastRun()
    {
        var throttle = new PortableMouseDevice.SynchronizeThrottle(100);
        throttle.ShouldRunNow(0, out _).Should().BeTrue();
        throttle.ShouldRunNow(40, out _).Should().BeFalse();

        // The trailing synchronize ran at 140; the next request must wait from there.
        throttle.MarkRan(140, 0);
        throttle.ShouldRunNow(200, out int delay).Should().BeFalse();
        delay.Should().Be(40);
        throttle.ShouldRunNow(240, out _).Should().BeTrue();
    }

    [Fact]
    public void AnExpensiveRunLengthensTheIntervalSoTheDutyCycleStaysBounded()
    {
        var throttle = new PortableMouseDevice.SynchronizeThrottle(100);
        throttle.ShouldRunNow(0, out _).Should().BeTrue();

        // A 50 ms hit test waits four times its cost, at most a fifth of the time.
        throttle.MarkRan(50, 50);
        throttle.IntervalMilliseconds.Should().Be(200);
        throttle.ShouldRunNow(249, out int delay).Should().BeFalse();
        delay.Should().Be(1);
        throttle.ShouldRunNow(250, out _).Should().BeTrue();

        // A cheap run returns to the minimum, and the interval is capped.
        throttle.MarkRan(260, 1);
        throttle.IntervalMilliseconds.Should().Be(100);
        throttle.MarkRan(300, 100_000);
        throttle.IntervalMilliseconds.Should().Be(2000);
    }
}
