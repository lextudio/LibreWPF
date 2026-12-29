// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;

namespace MS.Internal.Text.TextInterface.Tests;

public sealed class PortableFontCollectionTests
{
    [Fact]
    public void ArialAliasResolvesPortableSansFamilyWhenArialIsMissing()
    {
        LocalizedStrings names = new()
        {
            [CultureInfo.GetCultureInfo("en-US")] = "DejaVu Sans"
        };
        FontFamily portableSans = new("DejaVu Sans", names, Array.Empty<Font>());
        FontCollection collection = new(new[] { portableSans });

        Assert.True(collection.FindFamilyName("Arial", out uint index));
        Assert.Same(portableSans, collection[index]);
    }

    [Fact]
    public void ArialAliasPrefersActualArialWhenInstalled()
    {
        FontFamily arial = CreateFamily("Arial");
        FontFamily portableSans = CreateFamily("DejaVu Sans");
        FontCollection collection = new(new[] { arial, portableSans });

        Assert.True(collection.FindFamilyName("Arial", out uint index));
        Assert.Same(arial, collection[index]);
    }

    [Fact]
    public void ComicSansAliasResolvesPortableScriptFamilyWhenComicSansIsMissing()
    {
        FontFamily portableScript = CreateFamily("Z003");
        FontFamily portableSans = CreateFamily("DejaVu Sans");
        FontCollection collection = new(new[] { portableSans, portableScript });

        Assert.True(collection.FindFamilyName("Comic Sans MS", out uint index));
        Assert.Same(portableScript, collection[index]);
    }

    [Fact]
    public void AnInstalledFamilyIsFoundWithoutTheStandInsOfItsName()
    {
        FontFamily arial = CreateFamily("Arial");
        FontCollection collection = new(new[] { arial });

        Assert.True(FontCollection.HasStandIn("Segoe UI Semibold"));
        Assert.Null(collection.FindInstalledFamily("Segoe UI Semibold"));
        Assert.Same(arial, collection.FindInstalledFamily("arial"));
    }

    // The numbers of consola.ttf: DirectWrite, and with it WPF, takes the Windows values, not those of the hhea table.
    [Theory]
    [InlineData(3, 0x0040, 1884, 514, 0)]
    [InlineData(4, 0x00C0, 1521, 527, 350)]
    [InlineData(3, 0x00C0, 1521, 527, 350)]
    public void LineMetricsComeFromTheOs2TableAsInDirectWrite(int version, int selection, int ascent, int descent, int lineGap)
    {
        byte[] os2 = new byte[78];
        void Write(int offset, int value) => System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(offset), unchecked((ushort)value));
        Write(0, version);
        Write(62, selection);
        Write(68, 1521);
        Write(70, -527);
        Write(72, 350);
        Write(74, 1884);
        Write(76, 514);
        FontMetrics metrics = new() { DesignUnitsPerEm = 2048, Ascent = 1521, Descent = 527, LineGap = 350 };

        metrics.UseDirectWriteLineMetrics(os2);

        Assert.Equal((ascent, descent, lineGap), (metrics.Ascent, metrics.Descent, (int)metrics.LineGap));
    }

    // A browser has only the fonts the application registered: text whose family is missing must not end up in
    // the symbol font, which has no letters.
    [Fact]
    public void ArialDoesNotResolveToTheSymbolFont()
    {
        FontFamily symbols = CreateFamily("LibreWPF Fluent Symbols");
        FontFamily registered = CreateFamily("Inter");
        FontCollection collection = new(new[] { symbols, registered });

        Assert.False(collection.FindFamilyName("Arial", out _));
        Assert.Same(registered, collection.LastResortFamily);
    }

    [Fact]
    public void LastResortIsTheSymbolFontOnlyWhenNothingElseIsThere()
    {
        FontFamily symbols = CreateFamily("LibreWPF Fluent Symbols");
        FontCollection collection = new(new[] { symbols });

        Assert.Same(symbols, collection.LastResortFamily);
    }

    private static FontFamily CreateFamily(string name)
    {
        LocalizedStrings names = new()
        {
            [CultureInfo.GetCultureInfo("en-US")] = name
        };
        return new FontFamily(name, names, Array.Empty<Font>());
    }
}
