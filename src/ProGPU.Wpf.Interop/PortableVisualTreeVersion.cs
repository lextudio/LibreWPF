using System.Threading;

namespace ProGPU.Wpf.Interop;

/// <summary>
/// Says when a visual, or anything below it, may last have changed its own state, its children or its layout:
/// the portable counterpart of the dirty flags WPF propagates from a changed visual to the root. A stamp is the
/// epoch (<see cref="PortableVisualTreeVersion.Epoch"/>) at the time of the change.
/// </summary>
public interface IPortableVisualChangeStampSource
{
    /// <summary>The epoch of the last possible change of this visual itself.</summary>
    long PortableSelfChangeStamp { get; }

    /// <summary>The epoch of the last possible change of this visual or of a visual below it.</summary>
    long PortableSubtreeChangeStamp { get; }
}

/// <summary>
/// The clock for <see cref="IPortableVisualChangeStampSource"/>. WPF stamps a changed visual and its ancestors with
/// the current epoch; a renderer that reads the tree for changes advances the epoch when it starts reading and next
/// time visits only what carries a stamp from that epoch on. Stamps are never cleared, so any number of readers can
/// share a tree. <see cref="Current"/> counts every change, for a reader that only needs "has anything changed".
/// </summary>
public static class PortableVisualTreeVersion
{
    private static long s_version;
    private static long s_epoch = 1;

    public static long Current => Volatile.Read(ref s_version);

    public static long Epoch => Volatile.Read(ref s_epoch);

    /// <summary>Counts a change and returns the epoch to stamp it with.</summary>
    public static long NoteChange()
    {
        Interlocked.Increment(ref s_version);
        return Volatile.Read(ref s_epoch);
    }

    /// <summary>
    /// Starts a new epoch and returns it. A reader calls this before it reads the tree and keeps the result: a
    /// change made from now on carries a stamp of at least that value.
    /// </summary>
    public static long AdvanceEpoch() => Interlocked.Increment(ref s_epoch);
}
