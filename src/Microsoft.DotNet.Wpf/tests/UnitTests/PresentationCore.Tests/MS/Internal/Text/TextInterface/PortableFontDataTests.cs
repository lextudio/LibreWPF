// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using MS.Internal.FontCache;
using MS.Internal.Text.TextInterface;

namespace PresentationCore.Tests.MS.Internal.Text.TextInterface;

public class PortableFontDataTests
{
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
