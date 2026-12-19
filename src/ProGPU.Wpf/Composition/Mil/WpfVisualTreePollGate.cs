namespace System.Windows.Media.ProGPU.Composition.Mil;

internal enum WpfVisualTreePoll
{
    /// <summary>Nothing has changed since the last read.</summary>
    None,

    /// <summary>Read the visuals stamped as changed and the path to them.</summary>
    ChangedSubtrees,

    /// <summary>Read the whole tree.</summary>
    WholeTree
}

/// <summary>
/// Decides how much of the visual tree has to be read for changes that raise no event (a visual's offset, clip,
/// opacity, children, layout). The host asks on every render callback and hit test, and reading the whole tree
/// visits every visual and every resource below it. WPF counts and stamps those changes
/// (<see cref="global::ProGPU.Wpf.Interop.PortableVisualTreeVersion"/>), as its dirty flags do for the Windows
/// compositor. So the whole tree is read once, nothing while the count stands still and no tracker is dirty, and
/// only the stamped subtrees when it moved. As on Windows there is no periodic whole read behind this: a change
/// that is not stamped is not drawn until something else changes that visual, and is a defect in the code that
/// made it. PROGPU_WPF_VERIFY_CHANGE_STAMPS=1 names such a change.
/// </summary>
internal sealed class WpfVisualTreePollGate
{
    private long _version;
    private bool _hasRead;

    public WpfVisualTreePoll Next(bool dirty, long version)
    {
        if (!_hasRead)
        {
            _hasRead = true;
            _version = version;
            return WpfVisualTreePoll.WholeTree;
        }

        if (!dirty && version == _version)
        {
            return WpfVisualTreePoll.None;
        }

        _version = version;
        return WpfVisualTreePoll.ChangedSubtrees;
    }
}
