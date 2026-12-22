// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Media.ProGPU.Platform.Wayland;

/// <summary>
/// The refresh clock of one Wayland window. The compositor tells when it wants the window's next frame, once for each
/// frame it got. So a refresh without a frame is not reported, and is counted from the time that passed.
/// </summary>
internal sealed class WaylandFrameClock : DisplayFrameClock
{
    private long _presentedFor;

    /// <summary>The compositor has shown the last frame and wants the next one.</summary>
    internal void OnFrameWanted(long now, TimeSpan period)
    {
        // The compositor answers with some jitter, but its answer to a frame is never the refresh that the frame was for.
        long passed = Math.Max((long)Math.Round(GetPeriodsSinceRefresh(now)), _presentedFor - Count + 1);
        OnRefresh(now, period, Math.Max(1, passed));
    }

    // A frame that took longer than a refresh is for a later one than the last that was reported.
    internal override long GetRefresh(long now) => _presentedFor = Count + (long)GetPeriodsSinceRefresh(now);
}
