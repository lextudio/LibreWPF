// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;
using System.Windows.Media;
using MS.Internal.FontCache;
using MS.Internal.Text.TextInterface;

namespace PresentationCore.Tests.MS.Internal.Text.TextInterface;

public class PortableFontDataTests
{
    // Measured with Microsoft's WPF: 1/50 em more in Ideal text, but not for spaces; one pixel more in Display text, also for spaces.
    [Fact]
    public void GlyphsOfASimulatedBoldAreWider()
    {
        var uri = new Uri(Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf"));
        var regular = new System.Windows.Media.GlyphTypeface(uri);
        var bold = new System.Windows.Media.GlyphTypeface(uri, System.Windows.Media.StyleSimulations.BoldSimulation);
        ushort icon = regular.CharacterToGlyphMap[0xE70D];
        Assert.Equal(regular.AdvanceWidths[icon] + 0.02, bold.AdvanceWidths[icon], 3);
        Assert.Equal(regular.RightSideBearings[icon], bold.RightSideBearings[icon], 6);

        var source = new FontSource(uri);
        PortableFontData face = Assert.Single(PortableFontData.LoadFaces(uri, source));
        Assert.Equal((face.Metrics.DesignUnitsPerEm + 25) / 50, face.GetSimulatedBoldWidening(FontSimulations.Bold, icon, 1000));
        Assert.Equal(0, face.GetSimulatedBoldWidening(FontSimulations.Bold, icon, 0));
        Assert.Equal(0, face.GetSimulatedBoldWidening(FontSimulations.Oblique, icon, 1000));
        Assert.Equal(0, face.GetSimulatedBoldWidening(FontSimulations.Bold, face.GetGlyphIndex(' '), 1000));

        Assert.Equal(DisplayWidth(System.Windows.FontWeights.Normal) + 1, DisplayWidth(System.Windows.FontWeights.Bold), 6);

        double DisplayWidth(System.Windows.FontWeight weight)
        {
            var family = new System.Windows.Media.FontFamily(uri.AbsoluteUri + "#" + regular.FamilyNames.Values.First());
            var typeface = new System.Windows.Media.Typeface(family, System.Windows.FontStyles.Normal, weight, System.Windows.FontStretches.Normal);
            return new FormattedText("\uE70D", System.Globalization.CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight, typeface, 100, System.Windows.Media.Brushes.Black, null,
                System.Windows.Media.TextFormattingMode.Display, 1).Width;
        }
    }

    // A family with one regular face gives a simulated bold from weight 600 and a simulated oblique, as DirectWrite's families do.
    [Theory]
    [InlineData(500, false, StyleSimulations.None, 400)]
    [InlineData(600, false, StyleSimulations.BoldSimulation, 700)]
    [InlineData(700, true, StyleSimulations.BoldItalicSimulation, 700)]
    [InlineData(400, true, StyleSimulations.ItalicSimulation, 400)]
    public void AFamilyWithoutBoldOrItalicSimulatesThem(int weight, bool italic, StyleSimulations expected, int actualWeight)
    {
        var uri = new Uri(Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf"));
        var family = new System.Windows.Media.FontFamily(uri.AbsoluteUri + "#" + new GlyphTypeface(uri).FamilyNames.Values.First());
        var typeface = new Typeface(family, italic ? System.Windows.FontStyles.Italic : System.Windows.FontStyles.Normal,
            System.Windows.FontWeight.FromOpenTypeWeight(weight), System.Windows.FontStretches.Normal);

        Assert.True(typeface.TryGetGlyphTypeface(out GlyphTypeface face));
        Assert.Equal(expected, face.StyleSimulations);
        Assert.Equal(actualWeight, face.Weight.ToOpenTypeWeight());
    }

    [Fact]
    public void CatalogFacesReleaseFileBytesUntilGlyphDataIsUsed()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf");
        var uri = new Uri(path);
        var source = new FontSource(uri);

        IReadOnlyList<PortableFontData> faces = PortableFontData.LoadFaces(uri, source);

        PortableFontData face = Assert.Single(faces);
        Assert.False(face.IsFontDataResident);

        _ = face.GetGlyphIndex(0);

        Assert.True(face.IsFontDataResident);
    }

    [Fact]
    public void ExplicitFaceKeepsFileBytesForImmediateUse()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf");
        var uri = new Uri(path);
        var source = new FontSource(uri);

        PortableFontData face = PortableFontData.LoadFace(uri, source, faceIndex: 0);

        Assert.True(face.IsFontDataResident);
        _ = face.GetGlyphIndex(0);
    }

    [Fact]
    public void FacesOfOneFileShareItsBytes()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf");
        string copy = Path.Combine(Path.GetTempPath(), $"librewpf-font-{Guid.NewGuid():N}.ttf");
        File.Copy(path, copy);
        try
        {
            var uri = new Uri(copy);
            PortableFontData first = PortableFontData.LoadFace(uri, new FontSource(uri), faceIndex: 0);
            PortableFontData catalog = Assert.Single(PortableFontData.LoadFaces(uri, new FontSource(uri)));

            Assert.True(first.GetFontData().Equals(catalog.GetFontData()));
            Assert.Equal(File.ReadAllBytes(path), first.GetFontData().ToArray());

            // A changed file is read again.
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(1));
            PortableFontData changed = PortableFontData.LoadFace(uri, new FontSource(uri), faceIndex: 0);
            Assert.False(first.GetFontData().Equals(changed.GetFontData()));
            GC.KeepAlive(first);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Fact]
    public void StreamedCatalogMetadataMatchesExplicitFaceMetadata()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf");
        var uri = new Uri(path);
        var source = new FontSource(uri);

        PortableFontData catalogFace = Assert.Single(PortableFontData.LoadFaces(uri, source));
        PortableFontData explicitFace = PortableFontData.LoadFace(uri, source, faceIndex: 0);

        Assert.Equal(explicitFace.FamilyName, catalogFace.FamilyName);
        Assert.Equal(explicitFace.FaceName, catalogFace.FaceName);
        Assert.Equal(explicitFace.FullName, catalogFace.FullName);
        Assert.Equal(explicitFace.Metrics.DesignUnitsPerEm, catalogFace.Metrics.DesignUnitsPerEm);
        Assert.Equal(explicitFace.Metrics.Ascent, catalogFace.Metrics.Ascent);
        Assert.Equal(explicitFace.Metrics.Descent, catalogFace.Metrics.Descent);
        Assert.Equal(explicitFace.Metrics.LineGap, catalogFace.Metrics.LineGap);
        Assert.Equal(explicitFace.Weight, catalogFace.Weight);
        Assert.Equal(explicitFace.Stretch, catalogFace.Stretch);
        Assert.Equal(explicitFace.Style, catalogFace.Style);
        Assert.Equal(explicitFace.FaceType, catalogFace.FaceType);
        Assert.Equal(explicitFace.GlyphCount, catalogFace.GlyphCount);
        Assert.Equal(explicitFace.IsSymbolFont, catalogFace.IsSymbolFont);
        Assert.Equal(explicitFace.Version, catalogFace.Version);
    }

    [Fact]
    public void CatalogFaceReadsTheNamesThatItDoesNotKeep()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf");
        var uri = new Uri(path);
        var source = new FontSource(uri);

        PortableFontData catalogFace = Assert.Single(PortableFontData.LoadFaces(uri, source));
        PortableFontData explicitFace = PortableFontData.LoadFace(uri, source, faceIndex: 0);

        foreach (InformationalStringID id in Enum.GetValues<InformationalStringID>())
        {
            bool expected = explicitFace.TryGetInformationalStrings(id, out LocalizedStrings expectedStrings);
            Assert.Equal(expected, catalogFace.TryGetInformationalStrings(id, out LocalizedStrings strings));
            Assert.Equal(expectedStrings, strings);
        }

        Assert.True(catalogFace.TryGetInformationalStrings(InformationalStringID.VersionStrings, out _));
    }
}
