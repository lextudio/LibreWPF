using System.Numerics;
using System.Windows.Media.ProGPU.Platform;
using OpenAvalon.Desktop;
using Silk.NET.GLFW;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed unsafe class PointerLeaveTests
{
    [Fact]
    public void ALeaveIsToldOnceAfterTheEventsThatCameWithIt()
    {
        object window = new();
        int told = 0;
        PointerLeave.Inside(window);
        PointerLeave.Left(window, () => ++told);
        Assert.Equal(0, told);
        PointerLeave.Flush();
        PointerLeave.Flush();
        Assert.Equal(1, told);

        PointerLeave.Left(window, () => ++told);
        PointerLeave.Inside(window);
        PointerLeave.Flush();
        Assert.Equal(1, told);
        PointerLeave.Forget(window);
    }

    [Theory]
    [InlineData(true)] // Windows
    [InlineData(false)]
    public void AWindowUnderATooltipIsLeftOnlyWhenThePointerLeavesTheTooltip(bool isNewWindowToldFirst)
    {
        object window = new(), tooltip = new();
        int told = 0;
        PointerLeave.Inside(window);
        if (isNewWindowToldFirst) PointerLeave.Entered(tooltip, () => { });
        PointerLeave.Left(window, () => ++told);
        if (!isNewWindowToldFirst) PointerLeave.Entered(tooltip, () => { });
        PointerLeave.Flush();
        PointerLeave.Flush();
        Assert.Equal(0, told);

        PointerLeave.Left(tooltip, () => { });
        PointerLeave.Flush();
        Assert.Equal(1, told);
    }

    [Fact]
    public void ATooltipThatGoesUnderThePointerDoesNotCountAsALeave()
    {
        object window = new(), tooltip = new();
        int told = 0;
        PointerLeave.Inside(window);
        PointerLeave.Entered(tooltip, () => { });
        PointerLeave.Left(window, () => ++told);
        PointerLeave.Forget(tooltip);
        PointerLeave.Flush();
        Assert.Equal(0, told);
    }

    [Fact]
    public void AnEnterWithoutAMoveTellsThePlace()
    {
        object window = new();
        int moves = 0;
        PointerLeave.Entered(window, () => ++moves);
        PointerLeave.Flush();
        PointerLeave.Flush();
        Assert.Equal(1, moves);

        PointerLeave.Entered(window, () => ++moves);
        PointerLeave.Inside(window);
        PointerLeave.Flush();
        Assert.Equal(1, moves);

        PointerLeave.Entered(window, () => ++moves);
        PointerLeave.Left(window, () => { });
        PointerLeave.Flush();
        Assert.Equal(1, moves);
    }
    [Fact]
    public void TheCrossingOfAGlfwWindowIsPassedOnUntilItIsDisposed()
    {
        GlfwCallbacks.CursorEnterCallback? set = null;
        int earlier = 0;
        GlfwCallbacks.CursorEnterCallback first = (_, _) => ++earlier;
        set = first;
        var crossings = new List<bool>();
        var crossing = new GlfwPointerCrossing(callback => { var old = set; set = callback; return old; }, crossings.Add);

        set!(null, true);
        set(null, false);
        Assert.Equal([true, false], crossings);
        Assert.Equal(2, earlier);

        crossing.Dispose();
        Assert.Same(first, set);
    }

    [Fact]
    public void ALeaveCarriesTheLastPlace()
    {
        WpfInputEventArgs input = SilkNetWpfInputService.CreatePointerLeaveEvent(new Vector2(12, 34));
        Assert.Equal(WpfInputEventKind.MouseLeave, input.Kind);
        Assert.Equal((12d, 34d), (input.X, input.Y));
        Assert.True(WpfNativePointerInput.RequiresNativeDispatch(input));
    }
}