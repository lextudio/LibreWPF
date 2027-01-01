// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Globalization;
using System.Linq;
using MS.Internal.Text.TextInterface;

namespace System.Windows.Media;

/// <summary>
/// Covers the portable text backend's script itemization and its ProGPU OpenType shaping path.
/// </summary>
[Collection("Sequential")]
public unsafe class PortableOpenTypeShapingTests
{
    private static GlyphTypeface Load(string file) =>
        new(new Uri(Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", file)));

    private static IList<(string Script, int Length)> Itemize(string text)
    {
        fixed (char* p = text)
        {
            return TextAnalyzer.Itemize(
                    p, (uint)text.Length, CultureInfo.InvariantCulture, null, false,
                    CultureInfo.InvariantCulture, false, 0, null, null, null, null, null)
                .Select(span => (((ItemProps)span.element).Script.ToString(), span.length))
                .ToList();
        }
    }

    [Fact]
    public void ItemizeSplitsAtScriptChangesAndKeepsCommonCharactersWithTheirNeighbours()
    {
        // Leading space joins the first real script; the space, digits and the combining acute
        // follow the script before them (UAX #24).
        IList<(string Script, int Length)> runs = Itemize(" abc שלום 123 é");

        Assert.Equal(
            new[] { ("latn", 5), ("hebr", 9), ("latn", 2) },
            runs.ToArray());
    }

    [Fact]
    public void ItemizeLeavesCommonOnlyTextWithoutAScript()
    {
        IList<(string Script, int Length)> runs = Itemize(" 12, 34 ");
        Assert.Single(runs);
        Assert.Equal("DFLT", runs[0].Script);
        Assert.Equal(8, runs[0].Length);
    }

    [Fact]
    public void CombiningMarkSharesAClusterWithItsBaseCharacter()
    {
        GlyphTypeface face = Load("Inter-Medium.ttf");
        const string text = "aéb";
        ushort[] clusterMap;
        ushort[] glyphs;
        int[] advances;
        GlyphOffset[] offsets;
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, face.FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                null, null, 16, 1, 1f, TextFormattingMode.Ideal, new ItemProps(CultureInfo.InvariantCulture),
                out clusterMap, out glyphs, out advances, out offsets);
        }

        Assert.Equal(text.Length, clusterMap.Length);
        Assert.Equal(clusterMap[1], clusterMap[2]);       // e + U+0301 form one cluster
        Assert.NotEqual(clusterMap[0], clusterMap[1]);
        Assert.NotEqual(clusterMap[2], clusterMap[3]);
        Assert.Equal(glyphs.Length, advances.Length);
        Assert.All(advances.Take(1), a => Assert.True(a > 0));
    }

    [Fact]
    public void ArabicRunUsesContextualFormsInTheOrderOfTheText()
    {
        GlyphTypeface face = Load("trado.ttf");
        const string text = "ببب"; // three BEH: initial, medial, final forms
        ushort[] clusterMap;
        ushort[] glyphs;
        int[] advances;
        GlyphOffset[] offsets;
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag("arab"), false);
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, face.FontDWrite, 0, false, true, CultureInfo.InvariantCulture,
                null, null, 16, 1, 1f, TextFormattingMode.Ideal, props,
                out clusterMap, out glyphs, out advances, out offsets);
        }

        ushort isolated = face.CharacterToGlyphMap[0x0628];
        Assert.Equal(3, glyphs.Length);
        // Joining forms replace the nominal (isolated) glyph on at least the initial/medial letters.
        Assert.Contains(glyphs, g => g != isolated);
        // As DirectWrite: the first character has the first glyph, also from right to left.
        Assert.Equal(new ushort[] { 0, 1, 2 }, clusterMap);
    }

    // The native Line Services end the program when the cluster map of a right-to-left run falls
    // (https://github.com/lextudio/OpenDevelop/issues/82).
    [Theory]
    [InlineData("\u0645\u062D", "arab")]                         // the text of the issue
    [InlineData("\u0644\u0627 \u0645\u062D\u0645\u062F", "arab")]   // a ligature and a space
    [InlineData("\u0645\u0651\u064E\u062D\u0650", "arab")]           // two marks on one letter
    [InlineData("\u05E9\u05C1\u05BC\u05B8\u05DC", "hebr")]           // three marks, a font without Hebrew
    public void TheClusterMapOfARightToLeftRunNeverFalls(string text, string script)
    {
        GlyphTypeface face = Load("trado.ttf");
        ushort[] clusterMap;
        ushort[] glyphs;
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag(script), false);
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, face.FontDWrite, 0, false, true, CultureInfo.InvariantCulture,
                null, null, 16, 1, 1f, TextFormattingMode.Ideal, props,
                out clusterMap, out glyphs, out _, out _);
        }

        Assert.Equal(0, clusterMap[0]);
        Assert.Equal(clusterMap.Order(), clusterMap);
        Assert.True(clusterMap[^1] < glyphs.Length);
        Assert.True(clusterMap[^1] > 0);
    }

    [Fact]
    public void AMarkOfARightToLeftRunIsMovedAgainstTheDirectionOfTheText()
    {
        GlyphTypeface face = Load("trado.ttf");
        const string text = "\u0628\u064E"; // BEH with FATHA
        ushort[] glyphs;
        int[] advances;
        GlyphOffset[] offsets;
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag("arab"), true);
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, face.FontDWrite, 0, false, true, CultureInfo.InvariantCulture,
                null, null, 1000, 1, 1f, TextFormattingMode.Ideal, props,
                out _, out glyphs, out advances, out offsets);
        }

        // The letter comes first and keeps its place; the mark takes no room.
        Assert.Equal(2, glyphs.Length);
        Assert.Equal(0, offsets[0].du);
        Assert.True(advances[0] > 0);
        Assert.Equal(0, advances[1]);
        Assert.True(offsets[1].du <= 0, $"{offsets[1].du}");
    }

    // The numbers are those of DirectWrite.
    [Theory]
    [InlineData("\u0E01\u0E33\u0E25\u0E31\u0E07", "thai", new[] { 0, 0, 3, 3, 5 })]
    [InlineData("x\u0301\u0302y", "latn", new[] { 0, 0, 0, 3 })]
    public void AClusterIsALetterWithItsMarks(string text, string script, int[] expected)
    {
        ShapeAt1000(text, script, out ushort[] clusterMap, out _);
        Assert.Equal(expected, clusterMap.Select(c => (int)c));
    }

    [Fact]
    public void AMarkAboveAHigherLetterIsMovedUp()
    {
        ShapeAt1000("x\u0301", "latn", out _, out GlyphOffset[] low);
        ShapeAt1000("X\u0301", "latn", out _, out GlyphOffset[] high);
        Assert.Equal(2, high.Length);
        Assert.True(high[1].dv > low[1].dv, $"{low[1].dv} {high[1].dv}");
    }

    private static void ShapeAt1000(string text, string script, out ushort[] clusterMap, out GlyphOffset[] offsets)
    {
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag(script), true);
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, Load("Inter-Medium.ttf").FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                null, null, 1000, 1, 1f, TextFormattingMode.Ideal, props,
                out clusterMap, out _, out _, out offsets);
        }
    }

    // The flags of Microsoft's itemizer: in Arabic the caret stops inside a ligature, in Thai and Hindi only between clusters.
    [Theory]
    [InlineData("\u0644\u0627", false, false, false)]
    [InlineData("\u05E9\u05DC", true, false, false)]
    [InlineData("\u0E01\u0E07", true, false, false)]
    [InlineData("\u0939\u0926", true, false, true)]
    [InlineData("\u4E2D\u6587", false, false, false)]
    [InlineData("abc", false, false, false)]
    [InlineData("\U0001F600", false, true, false)]
    public void ItemizeTellsHowTheCaretMoves(string text, bool needsCaretInfo, bool hasExtendedCharacter, bool isIndic)
    {
        ItemProps props;
        fixed (char* p = text)
        {
            props = (ItemProps)TextAnalyzer.Itemize(
                p, (uint)text.Length, CultureInfo.InvariantCulture, null, false,
                CultureInfo.InvariantCulture, false, 0, null, null, null, null, null).Single().element;
        }

        Assert.Equal((needsCaretInfo, hasExtendedCharacter, isIndic), (props.NeedsCaretInfo, props.HasExtendedCharacter, props.IsIndic));
    }

    // A list of features names those that are on; without a list the font has its usual ones. The arrow of "Inter" is made
    // by its contextual alternates.
    [Fact]
    public void FeaturesMissingInAListAreOff()
    {
        GlyphTypeface face = Load("Inter-Medium.ttf");
        const string text = "a->b AV";
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag("latn"), false);

        (ushort[] Glyphs, int Width) Shape(params DWriteFontFeatureTag[] tags)
        {
            DWriteFontFeature[][] features = tags == null ? null : [tags.Select(tag => new DWriteFontFeature(tag, 1)).ToArray()];
            fixed (char* p = text)
            {
                new TextAnalyzer().GetGlyphsAndTheirPlacements(
                    p, (uint)text.Length, face.FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                    features, features == null ? null : [(uint)text.Length], 100, 1, 1f, TextFormattingMode.Ideal, props,
                    out _, out ushort[] glyphs, out int[] advances, out _);
                return (glyphs, advances.Sum());
            }
        }

        ushort[] nominal = text.Select(c => face.CharacterToGlyphMap[c]).ToArray();
        var usual = Shape(null);
        var all = Shape(DWriteFontFeatureTag.StandardLigatures, DWriteFontFeatureTag.ContextualLigatures,
            DWriteFontFeatureTag.ContextualAlternates, DWriteFontFeatureTag.Kerning);
        var kerningOnly = Shape(DWriteFontFeatureTag.Kerning);
        var none = Shape();

        usual.Glyphs.Should().NotEqual(nominal);
        all.Glyphs.Should().Equal(usual.Glyphs);
        all.Width.Should().Be(usual.Width);
        kerningOnly.Glyphs.Should().Equal(nominal);
        none.Glyphs.Should().Equal(nominal);
        kerningOnly.Width.Should().BeLessThan(none.Width);
    }

    // Line Services measures with these advances and the drawn glyph run rounds each one to a device pixel, so
    // fractional Display advances drew the end of a long word over the text that follows it.
    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void DisplayAdvancesAreWholeDevicePixelsSoTheMeasuredWidthIsTheDrawnWidth(float pixelsPerDip)
    {
        GlyphTypeface face = Load("Inter-Medium.ttf");
        const string text = "schemas.microsoft.com/winfx/2006/xaml/presentation";
        const double emSize = 13;
        const double toIdeal = 300;
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag("latn"), false);
        var analyzer = new TextAnalyzer();

        int[] Shape(TextFormattingMode mode, out ushort[] clusterMap, out ushort[] glyphs)
        {
            fixed (char* p = text)
            {
                analyzer.GetGlyphsAndTheirPlacements(
                    p, (uint)text.Length, face.FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                    null, null, emSize, toIdeal, pixelsPerDip, mode, props,
                    out clusterMap, out glyphs, out int[] advances, out _);
                return advances;
            }
        }

        double Drawn(int ideal) => Math.Round(ideal / toIdeal * pixelsPerDip) / pixelsPerDip;

        int[] ideal = Shape(TextFormattingMode.Ideal, out _, out _);
        int[] display = Shape(TextFormattingMode.Display, out ushort[] clusters, out ushort[] glyphs);

        // The face really has fractional advances at this size; Ideal keeps them.
        Assert.Contains(ideal, a => Math.Abs(a / toIdeal - Drawn(a)) > 0.01);
        Assert.All(display, a => Assert.Equal(Drawn(a), a / toIdeal, 0.005));
        Assert.Equal(ideal.Select(Drawn).Sum(), display.Sum() / toIdeal, 0.1);

        // The second entry point, which Line Services uses, gives the same advances.
        int[] placed = new int[glyphs.Length];
        ushort* textProps = stackalloc ushort[text.Length];
        uint* glyphProps = stackalloc uint[glyphs.Length];
        fixed (char* p = text)
        fixed (ushort* pClusters = clusters)
        fixed (ushort* pGlyphs = glyphs)
        fixed (int* pPlaced = placed)
        {
            analyzer.GetGlyphPlacements(
                p, pClusters, textProps, (uint)text.Length, pGlyphs, glyphProps, (uint)glyphs.Length,
                face.FontDWrite, emSize, toIdeal, false, false, CultureInfo.InvariantCulture,
                null, null, TextFormattingMode.Display, props, pixelsPerDip, pPlaced, out _);
        }

        Assert.Equal(display, placed);
    }

    [Fact]
    public void TwoPhaseShapingMatchesTheSinglePassResult()
    {
        GlyphTypeface face = Load("Inter-Medium.ttf");
        const string text = "Wave AV e\u0301 fi\u200B\u200Dx";
        const uint maxGlyphs = 64;
        var props = new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag("latn"), true);
        var analyzer = new TextAnalyzer();

        ushort[] oneClusters, oneGlyphs;
        int[] oneAdvances;
        GlyphOffset[] oneOffsets;
        ushort* clusterMap = stackalloc ushort[text.Length];
        ushort* textProps = stackalloc ushort[text.Length];
        ushort* glyphIndices = stackalloc ushort[(int)maxGlyphs];
        uint* glyphProps = stackalloc uint[(int)maxGlyphs];
        int* canAlone = stackalloc int[text.Length];
        int* advances = stackalloc int[(int)maxGlyphs];
        uint glyphCount;
        GlyphOffset[] twoOffsets;
        fixed (char* p = text)
        {
            analyzer.GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, face.FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                null, null, 20, 1, 1f, TextFormattingMode.Ideal, props,
                out oneClusters, out oneGlyphs, out oneAdvances, out oneOffsets);

            analyzer.GetGlyphs(
                p, (uint)text.Length, face.FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                null, null, maxGlyphs, TextFormattingMode.Ideal, props,
                clusterMap, textProps, glyphIndices, glyphProps, canAlone, out glyphCount);
            analyzer.GetGlyphPlacements(
                p, clusterMap, textProps, (uint)text.Length, glyphIndices, glyphProps, glyphCount,
                face.FontDWrite, 20, 1, false, false, CultureInfo.InvariantCulture,
                null, null, TextFormattingMode.Ideal, props, 1f, advances, out twoOffsets);
        }

        Assert.Equal(oneGlyphs.Length, (int)glyphCount);
        for (int i = 0; i < glyphCount; i++)
        {
            Assert.Equal(oneGlyphs[i], glyphIndices[i]);
            Assert.Equal(oneAdvances[i], advances[i]);
            Assert.Equal(oneOffsets[i].du, twoOffsets[i].du);
            Assert.Equal(oneOffsets[i].dv, twoOffsets[i].dv);
        }

        for (int i = 0; i < text.Length; i++)
        {
            Assert.Equal(oneClusters[i], clusterMap[i]);
        }
    }

    [Fact]
    public void GetGlyphsReportsTheNeededCountWithoutWritingPastTheBuffers()
    {
        // Line Services retries with larger buffers when actualGlyphCount > maxGlyphCount.
        GlyphTypeface face = Load("Inter-Medium.ttf");
        const string text = "abcdef";
        ushort* clusterMap = stackalloc ushort[text.Length];
        ushort* textProps = stackalloc ushort[text.Length];
        ushort* glyphIndices = stackalloc ushort[2];
        glyphIndices[0] = glyphIndices[1] = 0xFFFF;
        uint* glyphProps = stackalloc uint[2];
        int* canAlone = stackalloc int[text.Length];
        uint glyphCount;
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphs(
                p, (uint)text.Length, face.FontDWrite, 0, false, false, CultureInfo.InvariantCulture,
                null, null, 2, TextFormattingMode.Ideal, new ItemProps(CultureInfo.InvariantCulture),
                clusterMap, textProps, glyphIndices, glyphProps, canAlone, out glyphCount);
        }

        Assert.Equal((uint)text.Length, glyphCount);
        Assert.Equal(0xFFFF, glyphIndices[0]);
        Assert.Equal(0xFFFF, glyphIndices[1]);
    }

    [Fact]
    public void DefaultIgnorableCharactersBecomeBlankZeroAdvanceGlyphs()
    {
        GlyphTypeface face = Load("Inter-Medium.ttf");
        // ZWSP, ZWJ, left-to-right mark, BOM, word joiner between visible letters.
        const string text = "a\u200Bb\u200D\u200Ec\uFEFFd\u2060e";
        const ushort blank = 7;
        ushort[] clusterMap, glyphs;
        int[] advances;
        GlyphOffset[] offsets;
        fixed (char* p = text)
        {
            new TextAnalyzer().GetGlyphsAndTheirPlacements(
                p, (uint)text.Length, face.FontDWrite, blank, false, false, CultureInfo.InvariantCulture,
                null, null, 20, 1, 1f, TextFormattingMode.Ideal,
                new ItemProps(CultureInfo.InvariantCulture, new ProGPU.Text.Shaping.OpenTypeTag("latn"), false),
                out clusterMap, out glyphs, out advances, out offsets);
        }

        Assert.Equal(text.Length, glyphs.Length);
        for (int i = 0; i < text.Length; i++)
        {
            bool ignorable = "\u200B\u200D\u200E\uFEFF\u2060".Contains(text[i]);
            if (ignorable)
            {
                // ZWJ/ZWNJ are grapheme extenders, so they may share the previous letter's cluster.
                Assert.True(clusterMap[i] <= i);
                Assert.Equal(blank, glyphs[i]);
                Assert.Equal(0, advances[i]);
            }
            else
            {
                Assert.Equal(i, clusterMap[i]);
                Assert.NotEqual(blank, glyphs[i]);
                Assert.True(advances[i] > 0);
            }
        }
    }

    [Fact]
    public void AdapterGlyphExtentsUseTheEngineConvention()
    {
        // The engine decodes extents as yMin = YBearing + Height (hb_glyph_extents_t style: the box is
        // anchored at its top-left and Height is negative). Cross-check against the font's own metrics.
        GlyphTypeface face = Load("Inter-Medium.ttf");
        MS.Internal.Text.TextInterface.PortableFontData data = face.FontDWrite.FontData;
        var adapter = PortableShapingFontFace.For(data);

        foreach (char c in "Hgx\u00E9")
        {
            uint glyph = adapter.GetNominalGlyph(c);
            Assert.True(adapter.TryGetGlyphExtents(glyph, out ProGPU.Text.Shaping.ShapingGlyphExtents extents));
            GlyphMetrics metrics = data.GetGlyphMetrics((ushort)glyph);
            int ascent = data.Metrics.Ascent;
            int yMax = ascent - metrics.TopSideBearing;
            int yMin = metrics.BottomSideBearing - (int)metrics.AdvanceHeight + ascent;

            Assert.True(extents.Width > 0);
            Assert.True(extents.Height < 0);
            Assert.Equal(yMax, extents.YBearing);
            Assert.Equal(yMin, extents.YBearing + extents.Height);
        }
    }
}
