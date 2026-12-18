using System;
using System.Runtime.CompilerServices;
using System.Windows.Media.ProGPU;
using Xunit;

namespace ProGPU.Wpf.Tests;

public sealed class WpfGpuHitTestOwnerMapTests
{
    [Fact]
    public void AnOwnerKeepsItsIdAndIsFoundByIt()
    {
        var map = new WpfGpuHitTestOwnerMap();
        object first = new();
        object second = new();

        int firstId = map.GetOrCreateId(first);
        int secondId = map.GetOrCreateId(second);

        Assert.NotEqual(firstId, secondId);
        Assert.Equal(firstId, map.GetOrCreateId(first));
        Assert.True(map.TryGetOwner(secondId, out object? owner));
        Assert.Same(second, owner);
        Assert.False(map.TryGetOwner(secondId + 1, out owner));
        Assert.Null(owner);

        map.Clear();
        Assert.Equal(0, map.Count);
        Assert.False(map.TryGetOwner(firstId, out _));
        GC.KeepAlive(first);
    }

    [Fact]
    public void TheMapDoesNotKeepAnOwnerAlive()
    {
        var map = new WpfGpuHitTestOwnerMap();
        object kept = new();
        int keptId = map.GetOrCreateId(kept);
        (int id, WeakReference reference) = AddTemporaryOwner(map);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // A retained frame never clears the map, so this is all that lets a removed visual go.
        Assert.False(reference.IsAlive);
        Assert.False(map.TryGetOwner(id, out object? owner));
        Assert.Null(owner);
        Assert.True(map.TryGetOwner(keptId, out owner));
        Assert.Same(kept, owner);

        map.RemoveCollectedOwners();
        Assert.Equal(1, map.Count);
        Assert.Equal(keptId, map.GetOrCreateId(kept));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Id, WeakReference Reference) AddTemporaryOwner(WpfGpuHitTestOwnerMap map)
    {
        object owner = new();
        return (map.GetOrCreateId(owner), new WeakReference(owner));
    }
}
