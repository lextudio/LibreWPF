// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;

namespace System.Windows;

/// <summary>A host that runs the queue before it draws gets its turn back also while the queue never gets empty.</summary>
public class PortableDispatcherFlushLimitTests
{
    [Theory]
    [InlineData(DispatcherPriority.Render)]
    [InlineData(DispatcherPriority.Normal)]
    [InlineData(DispatcherPriority.Send)]
    public void AFlushEndsAtItsLimitWhileWorkPostsItsSuccessor(DispatcherPriority priority) => Run(dispatcher =>
    {
        bool stop = false;
        long start = Stopwatch.GetTimestamp();
        void Again()
        {
            Thread.Sleep(1);
            if (!stop && Stopwatch.GetElapsedTime(start).TotalSeconds < 5) dispatcher.BeginInvoke(priority, new Action(Again));
        }

        dispatcher.BeginInvoke(priority, new Action(Again));
        bool reached = PortableWindowActivationService.FlushDispatcherOperationsWithFrame(
            dispatcher, DispatcherPriority.Input, TimeSpan.FromMilliseconds(50));
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        stop = true;

        Assert.False(reached);
        Assert.InRange(elapsed, 45, 2_000);
    });

    [Fact]
    public void AFlushThatReachesItsMarkerRunsWhatWasQueuedBefore() => Run(dispatcher =>
    {
        int ran = 0;
        for (int i = 0; i < 10; i++) dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => ran++));

        Assert.True(PortableWindowActivationService.FlushDispatcherOperationsWithFrame(
            dispatcher, DispatcherPriority.Input, TimeSpan.FromSeconds(10)));
        Assert.Equal(10, ran);
    });

    [Theory]
    [InlineData(DispatcherPriority.Normal)]
    [InlineData(DispatcherPriority.Send)]
    public void AFlushWithoutALimitEndsWhenLaterWorkAlwaysOvertakesIt(DispatcherPriority priority) => Run(dispatcher =>
    {
        bool stop = false;
        long start = Stopwatch.GetTimestamp();
        void Again()
        {
            Thread.Sleep(1);
            if (!stop && Stopwatch.GetElapsedTime(start).TotalSeconds < 10) dispatcher.BeginInvoke(priority, new Action(Again));
        }

        dispatcher.BeginInvoke(priority, new Action(Again));
        bool reached = PortableWindowActivationService.FlushDispatcherOperationsWithFrame(
            dispatcher, DispatcherPriority.Render, Timeout.InfiniteTimeSpan);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        stop = true;

        Assert.False(reached);
        Assert.InRange(elapsed, 900, 5_000);
    });

    [Fact]
    public void AFlushWithoutALimitWaitsForSlowWorkQueuedBeforeIt() => Run(dispatcher =>
    {
        int layouts = 0;
        int bindings = 0;
        for (int i = 0; i < 4; i++)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                Thread.Sleep(600);
                layouts++;
                dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => bindings++));
            }));
        }

        Assert.True(PortableWindowActivationService.FlushDispatcherOperationsWithFrame(
            dispatcher, DispatcherPriority.Render, Timeout.InfiniteTimeSpan));
        Assert.Equal(4, layouts);
        Assert.Equal(4, bindings);
    });

    private static void Run(Action<Dispatcher> test)
    {
        Exception failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try { test(dispatcher); }
            catch (Exception error) { failure = error; }
            finally { dispatcher.InvokeShutdown(); }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(30_000));
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }
}
