// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media;

// Outline geometry for fonts without a DirectWrite font (GlyphTypeface.ComputePortableGlyphOutline), the Windows MIL
// substitution of such glyph runs (RenderDataDrawingContext.TryDrawPortableGlyphRunAsGeometry) and the DirectWrite
// objects of system fonts (PortableDWriteFonts). The provider is a fixed rectangle, so the expected geometry is exact.
// The two MIL cases need the WindowsMil backend (LIBREWPF_TEST_MEDIA_BACKEND=WindowsMil, see PortableMediaTestStartup)
// and return early elsewhere.
// Sequential: the tests install a process-wide glyph-outline provider, which other text drawing tests would observe.
[Collection("Sequential")]
public sealed class PortableGlyphOutlineFallbackTests
{
    // Design units, y up: x 100..500, y 0..700.
    private sealed class RectangleProvider : IPortableGlyphOutlineProvider
    {
        public bool TryGetGlyphOutline(PortableTextFont font, ushort glyphIndex, List<PortableGlyphOutlineVerb> verbs, List<float> points)
        {
            verbs.AddRange(new[]
            {
                PortableGlyphOutlineVerb.MoveTo, PortableGlyphOutlineVerb.LineTo, PortableGlyphOutlineVerb.LineTo,
                PortableGlyphOutlineVerb.LineTo, PortableGlyphOutlineVerb.Close,
            });
            points.AddRange(new float[] { 100, 0, 500, 0, 500, 700, 100, 700 });
            return true;
        }
    }

    private static string InterPath => Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "Inter-Medium.ttf");

    private static bool UsesWindowsMil =>
        OperatingSystem.IsWindows() && PortableWpfRuntime.GetMediaBackendAndFreeze() == PortableWpfMediaBackend.WindowsMil;

    private static ushort GlyphH(GlyphTypeface typeface) => typeface.CharacterToGlyphMap['H'];

    [Fact]
    public void OutlineIsScaledToEmSizeAndFlippedToYDown()
    {
        using IDisposable provider = PortableWpfServiceRegistry.RegisterGlyphOutlineProvider(new RectangleProvider());
        var typeface = new GlyphTypeface(new Uri(InterPath));
        Assert.False(typeface.HasDWriteFont);
        double scale = 100.0 / typeface.DesignEmHeight;

        Rect bounds = typeface.GetGlyphOutline(GlyphH(typeface), 100, 100).Bounds;

        AssertClose(100 * scale, bounds.Left);
        AssertClose(-700 * scale, bounds.Top);
        AssertClose(400 * scale, bounds.Width);
        AssertClose(700 * scale, bounds.Height);
    }

    [Fact]
    public void ItalicSimulationShearsAndBoldSimulationWidens()
    {
        using IDisposable provider = PortableWpfServiceRegistry.RegisterGlyphOutlineProvider(new RectangleProvider());
        var italic = new GlyphTypeface(new Uri(InterPath), StyleSimulations.ItalicSimulation);
        var bold = new GlyphTypeface(new Uri(InterPath), StyleSimulations.BoldSimulation);
        double scale = 100.0 / italic.DesignEmHeight;

        Rect italicBounds = italic.GetGlyphOutline(GlyphH(italic), 100, 100).Bounds;
        Rect boldBounds = bold.GetGlyphOutline(GlyphH(bold), 100, 100).Bounds;

        // The top edge (700 units above the baseline) moves right by 0.22 of its height.
        AssertClose(100 * scale, italicBounds.Left);
        AssertClose(400 * scale + 0.22 * 700 * scale, italicBounds.Width);
        // A second copy 0.035 em to the right.
        AssertClose(100 * scale, boldBounds.Left);
        AssertClose(400 * scale + 3.5, boldBounds.Width);
    }

    // ProGPU draws a run at these positions; they must be where BuildGeometry puts the glyphs, in both directions.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ProGpuGetsTheGlyphsAtThePlacesOfTheGeometry(int bidiLevel)
    {
        using IDisposable provider = PortableWpfServiceRegistry.RegisterGlyphOutlineProvider(new RectangleProvider());
        var typeface = new GlyphTypeface(new Uri(InterPath));
        ushort glyph = GlyphH(typeface);
        var run = new GlyphRun(typeface, bidiLevel, false, 100, 1.0f, new[] { glyph, glyph }, new Point(200, 300),
            new double[] { 60, 50 }, new[] { new Point(0, 0), new Point(7, 20) }, null, null, null, null, null);

        Assert.True(((IPortableNativeGlyphRunSource)run).TryGetPortableNativeGlyphRun(out PortableNativeGlyphRun native));
        Assert.True(((IPortableGlyphRunSource)run).TryGetPortableGlyphRun(out PortableGlyphRun plain));

        var geometry = (GeometryGroup)run.BuildGeometry();
        for (int i = 0; i < 2; i++)
        {
            var place = (TranslateTransform)geometry.Children[i].Transform;
            Assert.Equal(place.X, 200 + native.GlyphPositions[i].X, 0.01);
            Assert.Equal(place.Y, 300 + native.GlyphPositions[i].Y, 0.01);
            Assert.Equal(native.GlyphPositions[i].X, plain.GlyphPositions[i].X, 0.01);
            Assert.Equal(native.GlyphPositions[i].Y, plain.GlyphPositions[i].Y, 0.01);
        }

        Assert.Equal(bidiLevel == 0, native.GlyphPositions[1].X > native.GlyphPositions[0].X);
    }

    [Fact]
    public void SidewaysGlyphsHaveNoOutline()
    {
        using IDisposable provider = PortableWpfServiceRegistry.RegisterGlyphOutlineProvider(new RectangleProvider());
        var typeface = new GlyphTypeface(new Uri(InterPath));
        var run = new GlyphRun(typeface, 0, isSideways: true, 100, 1.0f, new[] { GlyphH(typeface) }, new Point(0, 100),
            new double[] { 60 }, null, null, null, null, null, null);

        Assert.True(run.BuildGeometry().IsEmpty());
    }

    [Fact]
    public void WindowsMilRecordsAPortableGlyphRunAsGeometry()
    {
        if (!UsesWindowsMil) return;
        using IDisposable provider = PortableWpfServiceRegistry.RegisterGlyphOutlineProvider(new RectangleProvider());
        var typeface = new GlyphTypeface(new Uri(InterPath));

        Drawing drawing = Record(new GlyphRun(typeface, 0, false, 100, 1.0f, new[] { GlyphH(typeface) }, new Point(0, 100),
            new double[] { 60 }, null, null, null, null, null, null));

        Assert.Empty(Flatten(drawing).OfType<GlyphRunDrawing>());
        GeometryDrawing geometry = Assert.Single(Flatten(drawing).OfType<GeometryDrawing>());
        Assert.False(geometry.Geometry.IsEmpty());
        Assert.Same(Brushes.Black, geometry.Brush);
    }

    [Fact]
    public void WindowsMilKeepsSystemFontGlyphRunsForDirectWrite()
    {
        if (!UsesWindowsMil) return;
        string segoe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        if (!File.Exists(segoe)) return;
        var system = new GlyphTypeface(new Uri(segoe));
        string copyPath = Path.Combine(Path.GetTempPath(), $"portable-dwrite-{Guid.NewGuid():N}.ttf");
        File.Copy(segoe, copyPath);
        try
        {
            var copy = new GlyphTypeface(new Uri(copyPath));

            // A system-collection font gets real DirectWrite objects (exercises the raw vtable slots); the same file
            // outside the system collection does not.
            Assert.True(system.HasDWriteFont);
            IntPtr font = system.GetDWriteFontAddRef;
            Assert.NotEqual(IntPtr.Zero, font);
            Assert.True(Marshal.Release(font) > 0, "The font cache keeps its own reference.");
            Assert.False(copy.HasDWriteFont);
            Assert.Equal(IntPtr.Zero, copy.GetDWriteFontAddRef);

            Drawing drawing = Record(new GlyphRun(system, 0, false, 100, 1.0f, new[] { GlyphH(system) }, new Point(0, 100),
                new double[] { 60 }, null, null, null, null, null, null));
            Assert.Single(Flatten(drawing).OfType<GlyphRunDrawing>());
            Assert.Empty(Flatten(drawing).OfType<GeometryDrawing>());
        }
        finally
        {
            try { File.Delete(copyPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Drawing Record(GlyphRun run)
    {
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawGlyphRun(Brushes.Black, run);
        }

        return VisualTreeHelper.GetDrawing(visual);
    }

    private static IEnumerable<Drawing> Flatten(Drawing? drawing)
    {
        if (drawing is DrawingGroup group)
        {
            foreach (Drawing child in group.Children)
            {
                foreach (Drawing nested in Flatten(child)) yield return nested;
            }
        }
        else if (drawing != null)
        {
            yield return drawing;
        }
    }

    private static void AssertClose(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) < 1e-3, $"Expected {expected}, got {actual}.");
}
