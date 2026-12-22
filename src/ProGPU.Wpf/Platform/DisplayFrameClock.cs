// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.Threading;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Counts the refreshes of one display while somebody draws on it. The platform reports each refresh; the times are
/// <see cref="Stopwatch"/> ticks, so tests can supply their own.
/// </summary>
internal class DisplayFrameClock
{
    /// <summary>How long the clock runs on after the last frame. A window at rest must not keep it going.</summary>
    internal static readonly TimeSpan IdleTime = TimeSpan.FromMilliseconds(500);

    private readonly object _gate = new();
    private readonly Dictionary<object, (long UsedAt, Action Beat)> _users = new();
    private long _count;
    private long _lastRefresh;
    private long _period;

    /// <summary>The number of refreshes so far. Two frames with the same number share one refresh.</summary>
    internal long Count => Interlocked.Read(ref _count);

    /// <summary>The number of the refresh that a frame presented at <paramref name="now"/> is for.</summary>
    internal virtual long GetRefresh(long now) => Count;

    /// <summary>Keeps the clock running, and calls <paramref name="beat"/> on each refresh from another thread.</summary>
    internal virtual void Use(object user, Action beat, long now)
    {
        lock (_gate)
        {
            _users[user] = (now, beat);
        }
    }

    internal void Release(object user)
    {
        lock (_gate)
        {
            _users.Remove(user);
        }
    }

    internal bool HasUsers
    {
        get
        {
            lock (_gate)
            {
                return _users.Count != 0;
            }
        }
    }

    /// <summary>Records a refresh. Returns false when nobody has drawn for a while and the clock can stop.</summary>
    /// <param name="refreshes">More than 1 when the platform did not report the ones before it.</param>
    internal bool OnRefresh(long now, TimeSpan period, long refreshes = 1)
    {
        List<Action>? beats = null;
        lock (_gate)
        {
            _lastRefresh = now;
            _period = ToTicks(period);
            Interlocked.Add(ref _count, refreshes);
            foreach ((object user, (long usedAt, Action beat)) in _users)
            {
                if (now - usedAt > ToTicks(IdleTime))
                {
                    _users.Remove(user);
                }
                else
                {
                    (beats ??= new()).Add(beat);
                }
            }
        }

        // Outside the lock: a beat wakes a window's loop, which may ask this clock for the time at once.
        beats?.ForEach(beat => beat());
        return beats != null;
    }

    /// <summary>
    /// The refresh period and the time to the next refresh, or null when the display does not report refreshes: it
    /// sleeps, it is gone, or the clock has only just started.
    /// </summary>
    internal (TimeSpan Period, TimeSpan UntilNext)? GetNextRefresh(long now)
    {
        lock (_gate)
        {
            // One late callback must not end the pacing, but a display that stops must not stop the window.
            if (_period <= 0 || now - _lastRefresh > _period * 4)
            {
                return null;
            }

            long elapsed = Math.Max(0, now - _lastRefresh) % _period;
            return (Stopwatch.GetElapsedTime(0, _period), Stopwatch.GetElapsedTime(0, _period - elapsed));
        }
    }

    /// <summary>The time since the last reported refresh in refresh periods, or 0 before the first one.</summary>
    private protected double GetPeriodsSinceRefresh(long now)
    {
        lock (_gate)
        {
            return _period <= 0 ? 0 : Math.Max(0, now - _lastRefresh) / (double)_period;
        }
    }

    internal static long ToTicks(TimeSpan time) => (long)(time.TotalSeconds * Stopwatch.Frequency);
}
