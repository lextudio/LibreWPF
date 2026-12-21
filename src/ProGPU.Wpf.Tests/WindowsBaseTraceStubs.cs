// What the linked WindowsBase trace sources take from the rest of WindowsBase.
global using Debug = System.Diagnostics.Debug;

namespace MS.Internal.WindowsBase
{
    internal static class SR
    {
        internal const string InvalidEvent = "Invalid trace event.";
    }
}

namespace MS.Internal
{
    internal static class CriticalExceptions
    {
        internal static bool IsCriticalException(Exception ex) => ex is OutOfMemoryException;
    }
}
