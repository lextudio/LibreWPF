using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace System.Windows.Media.ProGPU;

/// <summary>
/// Gives each visual that draws something hit-testable a small integer the GPU scene can carry.
/// </summary>
/// <remarks>
/// Owners are held weakly. A retained frame does not clear the map, so with strong references every visual a window
/// ever drew stayed alive until the window closed: a closed document's whole editor, for one. An id whose owner is gone
/// resolves to nothing, which is what a hit on a visual that no longer exists must do.
/// </remarks>
public sealed class WpfGpuHitTestOwnerMap
{
    private const int MinimumSweepCount = 256;

    private readonly ConditionalWeakTable<object, object> _idsByOwner = new();
    private readonly Dictionary<int, WeakReference<object>> _ownersById = new();
    private int _nextId = 1;
    private int _sweepAt = MinimumSweepCount;

    /// <summary>The ids handed out and not yet swept; some of their owners may be gone already.</summary>
    public int Count => _ownersById.Count;

    public void Clear()
    {
        _idsByOwner.Clear();
        _ownersById.Clear();
        _nextId = 1;
        _sweepAt = MinimumSweepCount;
    }

    public int GetOrCreateId(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        if (_idsByOwner.TryGetValue(owner, out object? known))
        {
            return (int)known;
        }

        int id = _nextId++;
        _idsByOwner.Add(owner, id);
        _ownersById.Add(id, new WeakReference<object>(owner));
        if (_ownersById.Count >= _sweepAt)
        {
            RemoveCollectedOwners();
        }

        return id;
    }

    public bool TryGetOwner(int id, out object? owner)
    {
        if (_ownersById.TryGetValue(id, out WeakReference<object>? reference) && reference.TryGetTarget(out owner))
        {
            return true;
        }

        owner = null;
        return false;
    }

    /// <summary>Drops the ids whose owners were collected. Runs by itself as the map grows.</summary>
    public void RemoveCollectedOwners()
    {
        List<int>? dead = null;
        foreach (KeyValuePair<int, WeakReference<object>> entry in _ownersById)
        {
            if (!entry.Value.TryGetTarget(out _))
            {
                (dead ??= []).Add(entry.Key);
            }
        }

        if (dead != null)
        {
            foreach (int id in dead)
            {
                _ownersById.Remove(id);
            }
        }

        // Sweep again only after the live set has doubled, so the cost stays proportional to what is added.
        _sweepAt = Math.Max(MinimumSweepCount, _ownersById.Count * 2);
    }
}
