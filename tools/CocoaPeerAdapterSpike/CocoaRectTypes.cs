namespace ProGPU.Backend;

// Local copies of ProGPU.Backend's internal interop structs so the linked
// CocoaNativeAccessibility source compiles inside this package-mode spike app.
// Field layout must match NSRect (four doubles) / NSPoint (two doubles).
internal readonly record struct CocoaMenuRect(double X, double Y, double Width, double Height);

internal readonly record struct CocoaMenuPoint(double X, double Y);
