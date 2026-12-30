// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Threading;
using global::ProGPU.Wayland;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Keeps one window in step with the display it is on: at most one frame for each refresh, and the next animation
/// step at the next refresh. Without a display clock it holds nothing back.
/// </summary>
internal sealed class WpfFramePacer : IDisposable
{
    // The window can move to another display at any time, and asking AppKit for the display is not free.
    private static readonly TimeSpan DisplayCheckInterval = TimeSpan.FromMilliseconds(250);

    // A timer counts whole milliseconds and may end a little early. That refresh still belongs to the coming frame.
    private static readonly TimeSpan EarlyTimer = TimeSpan.FromMilliseconds(1.5);

    private readonly Func<DisplayFrameClock?> _findClock;
    private readonly Action _beat;
    private readonly Func<long> _now;
    private DisplayFrameClock? _clock;
    private long _checkedAt;
    private long _presentedAt;
    private long _presentedCount;
    private long _presentedRefresh;
    private bool _hasChecked;

    /// <param name="findClock">The clock of the display that shows the window. Called on the window's thread.</param>
    /// <param name="beat">Called on each refresh while the window draws, from another thread.</param>
    internal WpfFramePacer(Func<DisplayFrameClock?> findClock, Action beat, Func<long>? now = null)
    {
        _findClock = findClock;
        _beat = beat;
        _now = now ?? Stopwatch.GetTimestamp;
    }

    /// <summary>Notes a presented frame. Call it on the window's thread.</summary>
    internal void OnPresented()
    {
        long now = _now();
        if (!_hasChecked || now - _checkedAt >= DisplayFrameClock.ToTicks(DisplayCheckInterval))
        {
            _hasChecked = true;
            _checkedAt = now;
            DisplayFrameClock? found = _findClock();
            if (!ReferenceEquals(found, _clock))
            {
                _clock?.Release(this);
                Volatile.Write(ref _clock, found);
            }
        }

        if (_clock is { } clock)
        {
            _presentedCount = clock.Count;
            _presentedRefresh = clock.GetRefresh(now);
            clock.Use(this, _beat, now);
        }

        Interlocked.Exchange(ref _presentedAt, now);
    }

    /// <summary>
    /// How long the next frame has to wait because the last one already uses the current refresh, or null when it can be
    /// drawn now. The first frame after a pause never waits. Call it on the window's thread.
    /// </summary>
    internal TimeSpan? GetHold() =>
        _clock is { } clock && clock.Count == _presentedCount ? clock.GetNextRefresh(_now())?.UntilNext : null;

    /// <summary>
    /// The display's clock, its refresh period in <see cref="Stopwatch"/> ticks and the refresh that the last frame used,
    /// or null while the display reports no refreshes. Call it on the window's thread.
    /// </summary>
    internal (DisplayFrameClock Clock, long Period, long Refresh)? GetPresentedRefresh() =>
        _clock is { } clock && clock.GetNextRefresh(_now()) is { } next
            ? (clock, DisplayFrameClock.ToTicks(next.Period), _presentedRefresh)
            : null;

    /// <summary>
    /// The refresh period and the delay until the next animation step, or null when this window does not draw or its
    /// display has no clock. Any thread may call it.
    /// </summary>
    internal (TimeSpan Period, TimeSpan Delay)? GetNextStep()
    {
        long now = _now();
        if (Volatile.Read(ref _clock) is not { } clock ||
            now - Interlocked.Read(ref _presentedAt) > DisplayFrameClock.ToTicks(DisplayFrameClock.IdleTime) ||
            clock.GetNextRefresh(now) is not { } next)
        {
            return null;
        }

        return (next.Period, next.UntilNext < EarlyTimer ? next.UntilNext + next.Period : next.UntilNext);
    }

    public void Dispose()
    {
        _clock?.Release(this);
        Volatile.Write(ref _clock, null);
    }
}
