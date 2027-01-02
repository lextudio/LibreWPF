// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;

namespace System.Windows.Threading.Tests;

/// <summary>A poll that takes messages until none is left (glfwPollEvents) ends also while the dispatcher is busy.</summary>
public class DispatcherNativePollTests
{
    [Theory]
    [InlineData(DispatcherPriority.Background)]
    [InlineData(DispatcherPriority.Normal)]
    [InlineData(DispatcherPriority.Send)]
    public void APollEndsWhileWorkPostsItsSuccessor(DispatcherPriority priority) => Run(dispatcher =>
    {
        bool stop = false;
        int operations = 0;
        void Again()
        {
            operations++;
            Thread.Sleep(2);
            if (!stop) dispatcher.BeginInvoke(priority, new Action(Again));
        }

        dispatcher.BeginInvoke(priority, new Action(Again));
        int before = 0;
        for (int i = 0; i < 5; i++)
        {
            Assert.InRange(Poll(), 0, 1_000);
            // The work goes on with the next poll.
            Assert.True(operations > before);
            before = operations;
        }

        stop = true;
    });

    [Fact]
    public void AFrameInsideAPollHasNoLimit() => Run(dispatcher =>
    {
        int operations = 0;
        long elapsed = 0;
        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            Thread.Sleep(30);
            var frame = new DispatcherFrame();
            void Again()
            {
                if (++operations < 200) dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Again));
                else frame.Continue = false;
            }

            long start = Stopwatch.GetTimestamp();
            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(Again));
            Dispatcher.PushFrame(frame);
            elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }));
        Poll();
        Assert.Equal(200, operations);
        // By the timer each operation would take 10 ms or more.
        Assert.InRange(elapsed, 0, 1_000);
    });

    // Returns how long it took, or gives up after five seconds.
    private static long Poll()
    {
        long start = Stopwatch.GetTimestamp();
        Dispatcher.OnNativePoll(true);
        try
        {
            while (PeekMessageW(out MSG message, 0, 0, 0, 1) && Stopwatch.GetElapsedTime(start).TotalSeconds < 5)
                DispatchMessageW(ref message);
        }
        finally { Dispatcher.OnNativePoll(false); }
        return (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    private static void Run(Action<Dispatcher> test)
    {
        if (!OperatingSystem.IsWindows()) return; // Only there the dispatcher has messages.
        Exception failure = null;
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            try { test(dispatcher); }
            catch (Exception error) { failure = error; }
            finally { dispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(30_000));
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out MSG message, nint window, uint first, uint last, uint remove);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref MSG message);
}
