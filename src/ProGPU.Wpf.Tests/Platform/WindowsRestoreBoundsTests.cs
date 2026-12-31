using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class WindowsRestoreBoundsTests
{
    [Fact]
    public void OnlyTheAskedPartChangesAndAPositionCountsFromTheWorkArea()
    {
        var normal = new WindowsRestoreBounds.Rect(92, 69, 708, 508);

        Assert.Equal(new(92, 69, 692, 469), WindowsRestoreBounds.Change(normal, null, (600, 400), (0, 40)));
        Assert.Equal(new(100, 60, 716, 499), WindowsRestoreBounds.Change(normal, (100, 100), null, (0, 40)));
    }
}
