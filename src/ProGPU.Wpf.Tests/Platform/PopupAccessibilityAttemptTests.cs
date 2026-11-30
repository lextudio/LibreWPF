using System.Windows.Media.ProGPU;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

public sealed class PopupAccessibilityAttemptTests
{
    [Fact]
    public void AttemptBudgetStopsAfterMaximum()
    {
        Assert.True(WpfPortablePopupAccessibilityAttempts.CanAttempt(0, 0, 500));
        Assert.True(WpfPortablePopupAccessibilityAttempts.CanAttempt(2, 0, 500));
        Assert.False(WpfPortablePopupAccessibilityAttempts.CanAttempt(3, 0, 500));
    }

    [Fact]
    public void AttemptsAreThrottledAndRetryAfterTheWindow()
    {
        Assert.False(WpfPortablePopupAccessibilityAttempts.CanAttempt(1, 1000, 1100));
        Assert.True(WpfPortablePopupAccessibilityAttempts.CanAttempt(1, 1000, 1250));
    }
}
