using System.Windows.Media.ProGPU.Composition.Mil;
using Xunit;

namespace ProGPU.Wpf.Tests.Composition.Mil;

public sealed class WpfVisualTreePollGateTests
{
    [Fact]
    public void TheFirstReadIsOfTheWholeTree()
    {
        var gate = new WpfVisualTreePollGate();

        Assert.Equal(WpfVisualTreePoll.WholeTree, gate.Next(dirty: false, version: 7));
    }

    [Fact]
    public void AnUnchangedTreeIsNeverReadAgain()
    {
        var gate = new WpfVisualTreePollGate();
        gate.Next(false, 7);

        for (var i = 0; i < 1000; i++)
        {
            Assert.Equal(WpfVisualTreePoll.None, gate.Next(false, 7));
        }
    }

    [Fact]
    public void AMovedVersionReadsTheChangedSubtreesOnce()
    {
        var gate = new WpfVisualTreePollGate();
        gate.Next(false, 7);

        Assert.Equal(WpfVisualTreePoll.ChangedSubtrees, gate.Next(false, 8));
        Assert.Equal(WpfVisualTreePoll.None, gate.Next(false, 8));
    }

    [Fact]
    public void ADirtyTrackerReadsTheChangedSubtreesWhateverTheVersion()
    {
        var gate = new WpfVisualTreePollGate();
        gate.Next(false, 7);

        Assert.Equal(WpfVisualTreePoll.ChangedSubtrees, gate.Next(dirty: true, 7));
    }

    [Fact]
    public void TheWholeTreeIsReadOnlyOnce()
    {
        var gate = new WpfVisualTreePollGate();
        gate.Next(false, 7);

        for (var version = 8; version < 1000; version++)
        {
            Assert.Equal(WpfVisualTreePoll.ChangedSubtrees, gate.Next(false, version));
        }
    }
}
