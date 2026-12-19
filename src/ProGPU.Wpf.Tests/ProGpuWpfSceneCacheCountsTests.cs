// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Windows.Media.ProGPU;
using ProGPU.Scene;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class ProGpuWpfSceneCacheCountsTests
{
    [Fact]
    public void AFrameThatReusedTheSceneCountsOnlyAsAHit()
    {
        var counts = new Dictionary<string, long>();

        ProGpuWpfSceneCacheCounts.Add(counts, new CompositorMetrics
        {
            SceneCacheHit = true,
            // Left over from the frame before: nothing was compiled in this one.
            IncrementalScenePageHits = 7,
            IncrementalScenePageRejectReason = "GPU hit testing active",
        });

        Assert.Equal(1, counts[ProGpuWpfSceneCacheCounts.Frames]);
        Assert.Equal(1, counts[ProGpuWpfSceneCacheCounts.SceneCacheHits]);
        Assert.Equal(2, counts.Count);
    }

    [Fact]
    public void CompiledFramesAreCountedByReasonAndTheirPagesSummed()
    {
        var counts = new Dictionary<string, long>();
        var refused = new CompositorMetrics
        {
            SceneCacheMissReason = "Visual tree changed",
            RecordedCommandCount = 100,
            IncrementalScenePageRejectReason = "GPU hit testing active",
        };
        var replayed = new CompositorMetrics
        {
            SceneCacheMissReason = "Visual tree changed",
            RecordedCommandCount = 40,
            IncrementalScenePageCount = 12,
            IncrementalScenePageHits = 9,
            IncrementalScenePageMisses = 2,
            IncrementalScenePageCompilations = 1,
            IncrementalScenePageMissReason = "Content changed",
        };

        ProGpuWpfSceneCacheCounts.Add(counts, refused);
        ProGpuWpfSceneCacheCounts.Add(counts, refused);
        ProGpuWpfSceneCacheCounts.Add(counts, replayed);

        Assert.Equal(3, counts[ProGpuWpfSceneCacheCounts.Frames]);
        Assert.False(counts.ContainsKey(ProGpuWpfSceneCacheCounts.SceneCacheHits));
        Assert.Equal(3, counts[ProGpuWpfSceneCacheCounts.SceneCacheMissPrefix + "Visual tree changed"]);
        Assert.Equal(240, counts[ProGpuWpfSceneCacheCounts.RecordedCommands]);
        Assert.Equal(2, counts[ProGpuWpfSceneCacheCounts.PageRejectPrefix + "GPU hit testing active"]);
        Assert.Equal(1, counts[ProGpuWpfSceneCacheCounts.PageMissPrefix + "Content changed"]);
        Assert.Equal(9, counts[ProGpuWpfSceneCacheCounts.PageHits]);
        Assert.Equal(2, counts[ProGpuWpfSceneCacheCounts.PageMisses]);
        Assert.Equal(1, counts[ProGpuWpfSceneCacheCounts.PageCompilations]);
        Assert.Equal(12, counts[ProGpuWpfSceneCacheCounts.PagesHeld]);
    }

    [Fact]
    public void ACompiledFrameWithoutAReasonIsStillCounted()
    {
        var counts = new Dictionary<string, long>();

        ProGpuWpfSceneCacheCounts.Add(counts, default);

        Assert.Equal(1, counts[ProGpuWpfSceneCacheCounts.SceneCacheMissPrefix + "no reason given"]);
    }
}
