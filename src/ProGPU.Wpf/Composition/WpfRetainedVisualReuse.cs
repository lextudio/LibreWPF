using System.Collections.Generic;
using ProGpuVisual = global::ProGPU.Scene.Visual;

namespace System.Windows.Media.ProGPU.Composition;

/// <summary>
/// Keeps what did not change while a changed branch is recorded again. A scrolled list reports its panel and the rows that
/// moved; the content of those rows has the drawing it had before.
/// </summary>
/// <remarks>
/// A retained visual is kept under the condition that already lets everything outside the branch stay as it is: no changed
/// source is mapped to it or to anything below it. It may have moved, though, so what was fitted to its place on the screen
/// (<see cref="ProGpuRetainedDrawingVisual.HasPlacedLayer"/>) is recorded again.
/// </remarks>
internal sealed class WpfRetainedVisualReuse
{
    // To tell in a program whether a stale picture comes from here.
    private static readonly bool s_isDisabled =
        Environment.GetEnvironmentVariable("PROGPU_WPF_DISABLE_VISUAL_REUSE") is "1" or "true";

    private readonly WpfRetainedVisualBranchMap _map;
    private readonly HashSet<ProGpuVisual> _changed = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ProGpuVisual> _detached = new(ReferenceEqualityComparer.Instance);
    private bool _isActive;

    public WpfRetainedVisualReuse(WpfRetainedVisualBranchMap map)
    {
        _map = map;
    }

    /// <summary>The retained visuals taken over by the last replay, each with everything below it.</summary>
    public int ReusedCount { get; private set; }

    /// <summary>Notes what the changed sources reach. Call it before any branch is taken apart.</summary>
    /// <param name="changedSources">The sources that reported a change.</param>
    /// <param name="root">
    /// The root of the source tree. It is reported when nobody knows what changed, as by a native popup, whose presentation
    /// source asks for a frame without naming a visual. Then nothing is taken over, or the highlight of a menu item would not show.
    /// </param>
    public void Begin(HashSet<object> changedSources, object? root)
    {
        _changed.Clear();
        _detached.Clear();
        ReusedCount = 0;
        _isActive = !s_isDisabled && (root == null || !changedSources.Contains(root));
        if (!_isActive)
        {
            return;
        }

        foreach (object source in changedSources)
        {
            if (!_map.TryGetVisuals(source, out var visuals))
            {
                continue;
            }

            for (var i = 0; i < visuals.Count; i++)
            {
                for (ProGpuVisual? visual = visuals[i]; visual != null && _changed.Add(visual); visual = visual.Parent)
                {
                }
            }
        }
    }

    /// <summary>Takes the children off a branch that is recorded again. They stay registered until <see cref="End"/>.</summary>
    public void Detach(ProGpuRetainedDrawingVisual branch)
    {
        var children = branch.Children;
        for (var i = 0; i < children.Count; i++)
        {
            _detached.Add(children[i]);
        }

        branch.ClearChildren();
        _map.UnregisterVisual(branch);
    }

    /// <summary>The unchanged visual that a detached branch had for a source. The caller gives it its new parent.</summary>
    public bool TryTake(object source, out ProGpuRetainedDrawingVisual visual)
    {
        if (_isActive && _detached.Count != 0 && _map.TryGetVisuals(source, out var visuals))
        {
            for (var i = 0; i < visuals.Count; i++)
            {
                if (visuals[i] is ProGpuRetainedDrawingVisual candidate &&
                    ReferenceEquals(candidate.SourceOwner, source) &&
                    !_changed.Contains(candidate) &&
                    !candidate.HasPlacedLayer &&
                    IsDetached(candidate))
                {
                    visual = candidate;
                    ReusedCount++;
                    return true;
                }
            }
        }

        visual = null!;
        return false;
    }

    /// <summary>Forgets what the replay did not take.</summary>
    public void End()
    {
        foreach (ProGpuVisual visual in _detached)
        {
            if (visual.Parent == null)
            {
                _map.UnregisterVisualTree(visual);
            }
        }

        _changed.Clear();
        _detached.Clear();
    }

    private bool IsDetached(ProGpuVisual visual)
    {
        while (visual.Parent is { } parent)
        {
            visual = parent;
        }

        return _detached.Contains(visual);
    }
}
