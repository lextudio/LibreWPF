// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Media;

[Collection("Sequential")]
public class PortableMediaContextRenderServiceTests
{
    [Fact]
    public void ExplicitRegistrationDeliversInvalidationAndDelayOnEveryPlatform()
    {
        PortableMediaContextRenderService.IsEnabled.Should().BeFalse();
        var source = new object();
        int calls = 0;
        object? reportedSource = null;
        TimeSpan reportedDelay = default;
        IDisposable registration = PortableMediaContextRenderService.Register((value, delay) =>
        {
            calls++;
            reportedSource = value;
            reportedDelay = delay;
        });
        try
        {
            PortableMediaContextRenderService.IsEnabled.Should().BeTrue();
            PortableMediaContextRenderService.RequestRender(source, TimeSpan.FromMilliseconds(16));
            calls.Should().Be(1);
            reportedSource.Should().BeSameAs(source);
            reportedDelay.Should().Be(TimeSpan.FromMilliseconds(16));
            PortableMediaContextRenderService.RequestRender(source, TimeSpan.FromMilliseconds(-1));
            calls.Should().Be(2);
            reportedDelay.Should().Be(TimeSpan.Zero);
        }
        finally
        {
            registration.Dispose();
        }

        registration.Dispose();
        PortableMediaContextRenderService.IsEnabled.Should().BeFalse();
        PortableMediaContextRenderService.RequestRender(source);
        calls.Should().Be(2);
    }

    [Fact]
    public void DisposingOneHostPreservesOtherHostWakeups()
    {
        int firstCalls = 0, secondCalls = 0;
        using IDisposable first = PortableMediaContextRenderService.Register(() => firstCalls++);
        using IDisposable second = PortableMediaContextRenderService.Register(() => secondCalls++);
        PortableMediaContextRenderService.RequestRender();
        first.Dispose();
        PortableMediaContextRenderService.IsEnabled.Should().BeTrue();
        PortableMediaContextRenderService.RequestRender();
        firstCalls.Should().Be(1);
        secondCalls.Should().Be(2);
    }

    [Fact]
    public void TheNextAnimationStepFollowsTheFastestDisplayThatIsDrawnOn()
    {
        static (TimeSpan, TimeSpan)? Step(double period, double delay) =>
            (TimeSpan.FromMilliseconds(period), TimeSpan.FromMilliseconds(delay));

        PortableMediaContextRenderService.GetNextStepDelay().Should().BeNull();
        using IDisposable resting = PortableMediaContextRenderService.RegisterStepSource(() => null);
        PortableMediaContextRenderService.GetNextStepDelay().Should().BeNull();
        using IDisposable slow = PortableMediaContextRenderService.RegisterStepSource(() => Step(33, 2));
        PortableMediaContextRenderService.GetNextStepDelay().Should().Be(TimeSpan.FromMilliseconds(2));
        using (PortableMediaContextRenderService.RegisterStepSource(() => Step(8, 5)))
        {
            PortableMediaContextRenderService.GetNextStepDelay().Should().Be(TimeSpan.FromMilliseconds(5));
        }

        PortableMediaContextRenderService.GetNextStepDelay().Should().Be(TimeSpan.FromMilliseconds(2));
    }

    [Fact]
    public void ChangingAVisualsContentReportsThatVisualToTheHost()
    {
        var reported = new List<object?>();
        using IDisposable registration = PortableMediaContextRenderService.Register((value, _) => reported.Add(value));
        var visual = new DrawingVisual();

        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 10, 10));
        }

        // The retained portable scene replays only visuals it is told changed: the changed visual
        // itself must be reported, not only the root that flag propagation reaches.
        reported.Should().Contain(visual);
    }

    /// <summary>
    /// A request for bounds clears the flags that end the walk to the root. The root was then reported as changed, and
    /// each blink of a caret drew the whole window again.
    /// </summary>
    [Fact]
    public void AChangeIsNotReportedForTheRoot()
    {
        var root = new ContainerVisual { IsRootElement = true };
        var visual = new DrawingVisual();
        root.Children.Add(visual);
        _ = root.DescendantBounds;
        var reported = new List<object?>();
        using IDisposable registration = PortableMediaContextRenderService.Register((value, _) => reported.Add(value));

        visual.Opacity = 0.5;
        _ = root.DescendantBounds;
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Red, null, new Rect(0, 0, 10, 10));
        }

        reported.Should().NotBeEmpty();
        reported.Should().OnlyContain(source => ReferenceEquals(source, visual));
    }

    [Fact]
    public void ANotificationMadeInsideTheRenderCallbackStillReachesTheHost()
    {
        var reported = new List<object?>();
        using IDisposable registration = PortableMediaContextRenderService.Register((value, _) => reported.Add(value));
        MediaContext context = MediaContext.From(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var isRendering = typeof(MediaContext).GetField(
            "_isRendering",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var visual = new DrawingVisual();
        bool original = (bool)isRendering.GetValue(context)!;
        try
        {
            // Layout and OnRender run inside the render callback, where _isRendering is set. The
            // retained portable scene only replays visuals it is told about, so a notification made
            // there must not be dropped (it used to be, which froze every timer-driven update).
            isRendering.SetValue(context, true);
            context.PostRender(visual);
        }
        finally
        {
            isRendering.SetValue(context, original);
        }

        reported.Should().Contain(visual);
    }
}
