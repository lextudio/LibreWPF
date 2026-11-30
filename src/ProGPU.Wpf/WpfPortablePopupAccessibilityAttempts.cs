namespace System.Windows.Media.ProGPU;

internal static class WpfPortablePopupAccessibilityAttempts
{
    internal const int Maximum = 3;
    internal const long ThrottleMilliseconds = 250;

    internal static bool CanAttempt(int attempts, long lastAttempt, long now) =>
        attempts < Maximum && now - lastAttempt >= ThrottleMilliseconds;
}
