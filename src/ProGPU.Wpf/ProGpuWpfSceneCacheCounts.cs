// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using ProGPU.Scene;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Adds one presented frame's compositor metrics to the counts <see cref="ProGpuWpfDiagnostics.TryGetSceneCacheCounts"/>
/// returns. The compositor compiles every draw command of a window again whenever anything in it changed, unless
/// one of its two caches applies: the compiled scene (nothing changed) or an incremental scene page (this visual
/// did not change). These counts say how often each applied and what refused it.
/// </summary>
public static class ProGpuWpfSceneCacheCounts
{
    /// <summary>Presented frames counted.</summary>
    public const string Frames = "frames";

    /// <summary>Frames that reused the whole compiled scene.</summary>
    public const string SceneCacheHits = "scene cache hits";

    /// <summary>Prefix of the frames that compiled the scene, by the compositor's reason.</summary>
    public const string SceneCacheMissPrefix = "scene cache miss: ";

    /// <summary>Draw commands the compositor recorded, summed over the frames.</summary>
    public const string RecordedCommands = "recorded commands";

    /// <summary>Incremental scene pages replayed instead of compiled, summed over the frames.</summary>
    public const string PageHits = "page hits";

    /// <summary>Visuals that could have a page but had none that fits, summed over the frames.</summary>
    public const string PageMisses = "page misses";

    /// <summary>Pages compiled and stored, summed over the frames.</summary>
    public const string PageCompilations = "page compilations";

    /// <summary>Pages the compositor held after the last counted frame.</summary>
    public const string PagesHeld = "pages held";

    /// <summary>
    /// Prefix of the frames in which a visual was refused a page, by reason. The compositor keeps one reason a
    /// frame: usually that of the first visual refused, but "Composition state is volatile" and "Incremental page
    /// cache is saturated" replace an earlier one. A count therefore says in how many frames this reason was the
    /// one kept, not that no other occurred.
    /// </summary>
    public const string PageRejectPrefix = "page refused: ";

    /// <summary>Prefix of the frames with a page miss, by the reason of the first miss in the frame.</summary>
    public const string PageMissPrefix = "page miss: ";

    internal static void Add(Dictionary<string, long> counts, in CompositorMetrics metrics)
    {
        Increase(counts, Frames, 1);
        if (metrics.SceneCacheHit)
        {
            // Nothing was compiled, so the page numbers of this frame say nothing.
            Increase(counts, SceneCacheHits, 1);
            return;
        }

        Increase(counts, SceneCacheMissPrefix + (metrics.SceneCacheMissReason ?? "no reason given"), 1);
        Increase(counts, RecordedCommands, metrics.RecordedCommandCount);
        Increase(counts, PageHits, metrics.IncrementalScenePageHits);
        Increase(counts, PageMisses, metrics.IncrementalScenePageMisses);
        Increase(counts, PageCompilations, metrics.IncrementalScenePageCompilations);
        counts[PagesHeld] = metrics.IncrementalScenePageCount;
        if (metrics.IncrementalScenePageRejectReason is { } rejected)
        {
            Increase(counts, PageRejectPrefix + rejected, 1);
        }

        if (metrics.IncrementalScenePageMissReason is { } missed)
        {
            Increase(counts, PageMissPrefix + missed, 1);
        }
    }

    private static void Increase(Dictionary<string, long> counts, string key, long by)
    {
        counts.TryGetValue(key, out long count);
        counts[key] = count + by;
    }
}
