using System.Windows.Media.ProGPU.Composition;
using ProGPU.Text;
using ProGPU.Wpf.Interop;
using Xunit;

namespace ProGPU.Wpf.Tests.Composition;

public sealed class WpfPortableTextFormattingTests
{
    [Fact]
    public void TheEngineReleasesTheBytesOfAFontThatIsNoLongerUsed()
    {
        (WeakReference first, WeakReference second) = FormatWithTwoFonts();
        for (int i = 0; i < 20 && (first.IsAlive || second.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(first.IsAlive);
        Assert.False(second.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference First, WeakReference Second) FormatWithTwoFonts()
    {
        byte[] firstData = ReadArabicFont().ToArray();
        byte[] secondData = firstData.ToArray();
        ushort unitsPerEm = new TtfFont(firstData).UnitsPerEm;
        var first = new PortableTextFont(firstData, 0, unitsPerEm);
        var second = new PortableTextFont(secondData, 0, unitsPerEm);
        var provider = new WpfPortableTextFormatting();
        const string source = "123 A456";
        PortableTextStyle[] styles = [new(0, 4, first, 24), new(4, 4, second, 24)];
        var mixed = provider.Format(new PortableTextParagraphRequest(source.AsMemory(),
            first, 24, 36, 0, false, PortableTextAlignment.Left, Styles: styles));
        var single = provider.Format(new PortableTextParagraphRequest(source.AsMemory(),
            first, 24, 36, 0, false, PortableTextAlignment.Left));
        Assert.Equal(single.Lines.Span[0].Width, mixed.Lines.Span[0].Width, 3);
        return (new WeakReference(firstData), new WeakReference(secondData));
    }

    [Fact]
    public void ContextualArabicDigitsRetainStockWpfRtlTerminalAffinity()
    {
        byte[] data = ReadArabicFont();
        var face = new TtfFont(data);
        var font = new PortableTextFont(data, 0, face.UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        const string source = "123 A456 \u0627 789\n123 A456 \u0627 789";
        var paragraph = provider.Format(new PortableTextParagraphRequest(source.AsMemory(),
            font, 24, 35.87f, 240, true, PortableTextAlignment.Left,
            Styles: new PortableTextStyle[] {
                new(0, source.Length, font, 24, DigitZero: 0x0660,
                    ContextualDigits: true, PreserveSourceDigitBidi: true) }));
        var lines = paragraph.Lines.ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(source.Length, lines[1].InputEnd);
        float physicalCaret = paragraph.GetCaretDistance(1, new(lines[1].InputEnd, false));
        float logicalCaret = lines[1].Width - physicalCaret;
        Assert.InRange(logicalCaret, 105.8f, 106.0f);
    }

    [Fact]
    public void ContextualArabicShapedLineEndDiffersFromHardBreakEdge()
    {
        byte[] data = ReadArabicFont();
        var face = new TtfFont(data);
        var font = new PortableTextFont(data, 0, face.UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        const string source = "123 A456 \u0627 789";
        var paragraph = provider.Format(new PortableTextParagraphRequest(source.AsMemory(),
            font, 24, 35.87f, 240, true, PortableTextAlignment.Left,
            Styles: new PortableTextStyle[] {
                new(0, source.Length, font, 24, DigitZero: 0x0660,
                    ContextualDigits: true, PreserveSourceDigitBidi: true) }));
        var lines = paragraph.Lines.ToArray();
        int position = lines[0].InputEnd;
        float leading = paragraph.GetCaretDistance(0, new(position, false));
        Assert.Equal(source.Length, position);
        Assert.InRange(lines[0].Width - leading, 105.8f, 106.0f);
        Assert.InRange(lines[0].Width, 139.0f, 139.3f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditorQueriesStayInsideTheirOwnLine(bool measured)
    {
        byte[] data = ReadArabicFont();
        var font = new PortableTextFont(data, 0, new TtfFont(data).UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        const string source = "AAA BBB CCC DDD EEE\n\nFFF";
        var request = new PortableTextParagraphRequest(source.AsMemory(), font, 24, 30, 120, false,
            PortableTextAlignment.Left, Styles: new PortableTextStyle[] { new(0, source.Length, font, 24) });
        IPortableTextParagraph paragraph = measured
            ? provider.FormatInline(in request, [new PortableTextStyleMetrics(22, 8)], [])
            : provider.Format(in request);
        var lines = paragraph.Lines.ToArray();
        Assert.True(lines.Length >= 4);
        int line = 0;
        foreach (var info in lines)
        {
            var stops = new List<int> { info.InputStart };
            for (int next; (next = paragraph.GetNextLogicalCaret(line, stops[^1], false)) != stops[^1];) stops.Add(next);
            Assert.Equal(info.InputEnd, stops[^1]);
            Assert.Equal(stops.Count > 1 ? stops[^2] : stops[0], paragraph.GetNextLogicalCaret(line, info.InputEnd, true));
            float previous = -1;
            foreach (int stop in stops.Where(stop => stop < info.InputEnd && source[stop] != '\n'))
            {
                float distance = paragraph.GetCaretDistance(line, new(stop, false));
                Assert.True(distance > previous);
                Assert.Equal(stop, paragraph.HitTest(line, distance + 0.5f).Position);
                previous = distance;
            }

            var rectangles = new PortableRect[8];
            int count = paragraph.GetSelection(line, 0, source.Length, rectangles);
            for (int i = 0; i < count; i++)
            {
                Assert.InRange(rectangles[i].Y, -0.01, info.Height);
                Assert.InRange(rectangles[i].X + rectangles[i].Width, 0, 121);
            }
            Assert.Equal(0, paragraph.GetSelection(line, info.InputEnd, source.Length, rectangles));
            line++;
        }
    }

    [Theory]
    [InlineData("Text with some words, and-more", false, PortableTextAlignment.Left)]
    [InlineData("Text with some words, and-more", false, PortableTextAlignment.Center)]
    [InlineData("A \u0628\u062A\u062B 123 \u062B\u062C more", false, PortableTextAlignment.Right)]
    [InlineData("\u0628\u062A\u062B \u062B\u062C\u062D one two \u062E\u062F", true, PortableTextAlignment.Left)]
    [InlineData("\u0628\u062A\u062B \u062B\u062C\u062D one two \u062E\u062F", true, PortableTextAlignment.Right)]
    public void AMeasuredLineIsCollapsedLikeALineOfTheEngine(string source, bool rightToLeft, PortableTextAlignment alignment)
    {
        byte[] data = ReadArabicFont();
        var font = new PortableTextFont(data, 0, new TtfFont(data).UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        var request = new PortableTextParagraphRequest(source.AsMemory(), font, 24, 30, 2000, rightToLeft, alignment,
            Styles: new PortableTextStyle[] { new(0, source.Length, font, 24) });
        var plain = provider.Format(in request);
        var measured = provider.FormatInline(in request, [new(22, 8)], []);
        foreach (var trimming in Enum.GetValues<PortableTextTrimming>())
            for (float width = 0; width < plain.Lines.Span[0].Width; width += 23)
            {
                var collapse = new PortableTextCollapseRequest(0, width, 20, trimming);
                var expected = plain.Collapse(in collapse);
                var actual = measured.Collapse(in collapse);
                Assert.Equal(expected.CollapsedRange, actual.CollapsedRange);
                Assert.Equal(expected.Lines.Span[0].Width, actual.Lines.Span[0].Width, 2);
                Assert.Equal(expected.Glyphs.Length, actual.Glyphs.Length);
                for (int i = 0; i < expected.Glyphs.Length; i++)
                {
                    var one = expected.Glyphs.Span[i];
                    var other = actual.Glyphs.Span[i];
                    Assert.Equal((one.Cluster, one.ClusterEnd, one.BidiLevel, one.IsCollapseSymbol),
                        (other.Cluster, other.ClusterEnd, other.BidiLevel, other.IsCollapseSymbol));
                    Assert.Equal(one.X, other.X, 2);
                }
                for (int position = 0; position <= source.Length; position++)
                    Assert.Equal(expected.GetCaretDistance(0, new(position, false)), actual.GetCaretDistance(0, new(position, false)), 2);
            }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACollapsedLineKeepsTheObjectsBeforeTheSymbol(bool rightToLeft)
    {
        byte[] data = ReadArabicFont();
        var font = new PortableTextFont(data, 0, new TtfFont(data).UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        const string source = "AA \uFFFC BB \uFFFC CC";
        var request = new PortableTextParagraphRequest(source.AsMemory(), font, 24, 0, 2000, rightToLeft, PortableTextAlignment.Left,
            Styles: new PortableTextStyle[] { new(0, source.Length, font, 24) });
        var paragraph = provider.FormatInline(in request, [new(22, 8)], [new(3, 40, 50, 0), new(8, 40, 10, 0)]);
        var original = paragraph.Lines.Span[0];

        var collapsed = (IPortableInlineTextParagraph)paragraph.Collapse(new(0, original.Width - 30, 20, PortableTextTrimming.Character));
        var placement = Assert.Single(collapsed.InlineObjects.ToArray());
        var glyph = collapsed.Glyphs.Span[placement.GlyphIndex];
        Assert.True(glyph.IsInlineObject);
        Assert.Equal((3, 3, glyph.X), (placement.InputPosition, glyph.Cluster, placement.X));
        Assert.Equal(8, collapsed.CollapsedRange!.Value.Start);
        Assert.Equal(source.Length, collapsed.CollapsedRange.Value.End);
        Assert.Equal(original.Height, collapsed.Lines.Span[0].Height);
        Assert.Equal(paragraph.GetBaselineOffset(0), collapsed.GetBaselineOffset(0));

        // Nothing fits: the symbol stands alone.
        var empty = (IPortableInlineTextParagraph)paragraph.Collapse(new(0, 5, 20, PortableTextTrimming.Word));
        Assert.True(Assert.Single(empty.Glyphs.ToArray()).IsCollapseSymbol);
        Assert.Empty(empty.InlineObjects.ToArray());
    }

    [Fact]
    public void DigitContextAdapterPreservesNativeStrongContextAndGraphemeBoundaries()
    {
        IPortableTextDigitContext provider = new WpfPortableTextFormatting();
        char[] source = "\u06271\u064E2 A3".ToCharArray();
        byte[] context = new byte[source.Length];
        byte[] withGraphemes = new byte[source.Length];
        byte[] graphemes = new byte[source.Length];

        Assert.False(provider.ResolveDigitContext(source, false, context));
        Assert.False(provider.ResolveDigitContext(source, false, withGraphemes, graphemes));

        Assert.Equal(new byte[] { 1, 1, 1, 1, 1, 0, 0 }, context);
        Assert.Equal(context, withGraphemes);
        Assert.Equal(new byte[] { 1, 1, 0, 1, 1, 1, 1 }, graphemes);
        Assert.Equal("\u06271\u064E2 A3", new string(source));

        // The returned context also connects a preceding source chunk to the
        // current hard segment before WPF resolves physical font ranges.
        byte[] prefixContext = new byte[1];
        bool preceding = provider.ResolveDigitContext("\u0627", false, prefixContext);
        byte[] digits = new byte[3];
        Assert.True(provider.ResolveDigitContext("123", preceding, digits));
        Assert.Equal(new byte[] { 1, 1, 1 }, digits);

        Array.Fill(withGraphemes, (byte)0xA5);
        Assert.Throws<ArgumentException>(() => provider.ResolveDigitContext(
            source, false, withGraphemes, new byte[source.Length - 1]));
        Assert.All(withGraphemes, value => Assert.Equal((byte)0xA5, value));
        Assert.Equal("\u06271\u064E2 A3", new string(source));
    }

    [Fact]
    public void StyledDigitAdapterMatchesDirectNativeArabicGlyphsAndSourcePositions()
    {
        byte[] data = ReadArabicFont();
        var face = new TtfFont(data);
        var font = new PortableTextFont(data, 0, face.UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        char[] source = ['1', '2', '3'];
        var original = new PortableTextParagraphRequest(source, font, 24, 32, 1000,
            false, PortableTextAlignment.Left,
            Styles: new PortableTextStyle[] { new(0, source.Length, font, 24, DigitZero: 0x0660) });
        var direct = original with
        {
            Text = "\u0661\u0662\u0663".AsMemory(),
            Styles = new PortableTextStyle[] { new(0, source.Length, font, 24) }
        };

        IPortableTextParagraph substituted = provider.Format(original);
        IPortableTextParagraph expected = provider.Format(direct);

        Assert.Equal(new[] { '1', '2', '3' }, source);
        Assert.Equal(expected.Lines.ToArray(), substituted.Lines.ToArray());
        Assert.Equal(expected.Glyphs.ToArray(), substituted.Glyphs.ToArray());
        var line = Assert.Single(substituted.Lines.ToArray());
        Assert.Equal((0, 3), (line.InputStart, line.InputEnd));
        Assert.True(line.Width > 0);
        var glyphs = substituted.Glyphs.ToArray();
        Assert.Equal(3, glyphs.Length);
        Assert.Equal(new[] { 0, 1, 2 }, glyphs.Select(glyph => glyph.Cluster).Order().ToArray());
        foreach (var glyph in glyphs)
        {
            uint expectedGlyph = face.GetGlyphIndex(0x0660U + (uint)(source[glyph.Cluster] - '0'));
            Assert.NotEqual(0U, expectedGlyph);
            Assert.Equal(expectedGlyph, glyph.GlyphId);
            Assert.Equal(glyph.Cluster + 1, glyph.ClusterEnd);
            Assert.Equal(0U, glyph.FontIndex);
        }
        Assert.Same(expected.GetNativeFont(0), substituted.GetNativeFont(0));
        Assert.NotNull(substituted.GetNativeFont(0));
        for (int position = 0; position <= source.Length; position++)
        {
            var hit = new PortableTextHit(position, false);
            Assert.Equal(expected.GetCaretDistance(0, hit), substituted.GetCaretDistance(0, hit));
        }
    }

    [Fact]
    public void StyledNumberSymbolsKeepAsciiSourceAndShapeCultureGlyphs()
    {
        byte[] data = ReadArabicFont();
        var face = new TtfFont(data);
        var font = new PortableTextFont(data, 0, face.UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        char[] source = ['%', ',', '.'];
        uint[] replacements = ['!', ';', ':'];
        var request = new PortableTextParagraphRequest(source, font, 24, 32, 1000,
            false, PortableTextAlignment.Left,
            Styles: new PortableTextStyle[] { new(0, source.Length, font, 24,
                DigitZero: 0x0660, PreserveSourceDigitBidi: true,
                Percent: replacements[0], GroupSeparator: replacements[1],
                DecimalSeparator: replacements[2]) });

        var paragraph = provider.Format(request);

        Assert.Equal(new[] { '%', ',', '.' }, source);
        Assert.Equal((0, source.Length), (Assert.Single(paragraph.Lines.ToArray()).InputStart,
            paragraph.Lines.Span[0].InputEnd));
        var glyphs = paragraph.Glyphs.ToArray();
        Assert.Equal(source.Length, glyphs.Length);
        for (int i = 0; i < glyphs.Length; i++)
        {
            var glyph = Assert.Single(glyphs, glyph => glyph.Cluster == i);
            uint expected = face.GetGlyphIndex(replacements[i]);
            Assert.NotEqual(0U, expected);
            Assert.Equal(expected, glyph.GlyphId);
            Assert.Equal(i + 1, glyph.ClusterEnd);
        }
    }

    [Theory]
    [InlineData(false, 31.3f)]
    [InlineData(true, 31.3f)]
    [InlineData(false, 32f)]
    [InlineData(true, 32f)]
    public void EveryTabOfALineReachesTheNextStop(bool measured, float tab)
    {
        byte[] data = ReadArabicFont();
        var font = new PortableTextFont(data, 0, new TtfFont(data).UnitsPerEm);
        var provider = new WpfPortableTextFormatting();
        for (int before = 0; before < 9; before++)
        {
            for (int after = 0; after < 9; after++)
            {
                // As an editor with coloured words asks for a line.
                string first = new string('\t', before) + "x" + new string('\t', after);
                string source = first + "namespace Sample;";
                PortableTextStyle[] styles = [new(0, first.Length, font, 13), new(first.Length, 9, font, 13), new(first.Length + 9, 8, font, 13)];
                var request = new PortableTextParagraphRequest(source.AsMemory(), font, 13, 16, 0, false,
                    PortableTextAlignment.Left, Styles: styles, IncrementalTab: tab);
                IPortableTextParagraph paragraph = measured
                    ? provider.FormatInline(in request, [new(12, 4), new(12, 4), new(12, 4)], [])
                    : provider.Format(in request);
                float word = paragraph.Glyphs.ToArray().Single(glyph => glyph.Cluster == first.Length).X;
                if (after > 0)
                {
                    Assert.Equal((before + after) * tab, word, 0.01f); // the x takes less than one interval
                }
            }
        }
    }

    internal static byte[] ReadArabicFont()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "src", "Microsoft.DotNet.Wpf", "src",
                "PresentationCore", "Fonts", "trado.ttf");
            if (File.Exists(path)) return File.ReadAllBytes(path);
        }
        throw new InvalidOperationException("The repository Traditional Arabic font fixture is required.");
    }
}
