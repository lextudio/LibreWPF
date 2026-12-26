using ProGPU.Backend.Native;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Composition;

/// <summary>
/// Trims one line of a paragraph with measured lines (inline objects, or fonts with different heights) and makes room for
/// the collapsing symbol. The native engine trims only lines of one height. The glyphs that stay keep their shapes and
/// order, and the line keeps its height and baseline.
/// </summary>
internal sealed class WpfMeasuredLineCollapse
{
    internal NativePositionedTextGlyph[] Glyphs { get; }
    /// <summary>The lines up to and including the collapsed one.</summary>
    internal NativePositionedTextLine[] Lines { get; }
    internal int[] ClusterEnds { get; }
    internal sbyte[] BidiLevels { get; }
    internal ReadOnlyMemory<NativeTextClusterBox> Boxes { get; }
    internal ReadOnlyMemory<NativeTextCaretStop> Carets { get; }
    internal PortableTextInlineObjectPlacement[] InlineObjects { get; }
    internal PortableTextCollapsedRange Range { get; }

    internal WpfMeasuredLineCollapse(NativeTextParagraphSnapshot original, in PortableTextParagraphRequest paragraph,
        in PortableTextCollapseRequest request)
    {
        if ((uint)request.LineIndex >= (uint)original.Lines.Length || !float.IsFinite(request.Width) || request.Width < 0 ||
            !float.IsFinite(request.SymbolWidth) || request.SymbolWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(request));
        var source = original.Glyphs.Span;
        var line = original.Lines.Span[request.LineIndex];
        int lineStart = checked((int)line.GlyphStart), lineEnd = checked(lineStart + (int)line.GlyphCount);
        if (lineStart == lineEnd) throw new InvalidOperationException("A line without content cannot be collapsed.");

        // The engine numbers the glyphs in logical order.
        var logical = new int[lineEnd - lineStart];
        for (int i = 0; i < logical.Length; i++) logical[i] = lineStart + i;
        var glyphMemory = original.Glyphs;
        Array.Sort(logical, (a, b) => glyphMemory.Span[a].GlyphIndex.CompareTo(glyphMemory.Span[b].GlyphIndex));
        int kept = CountKeptGlyphs(original, paragraph.Text.Span, in request, logical, out float keptWidth);
        int hiddenStart = source[logical[kept]].Cluster;
        int[] visual = GetVisualOrder(original, paragraph.Text.Span, logical.AsSpan(0, kept), paragraph.RightToLeft);

        int count = lineStart + kept + 1;
        Glyphs = new NativePositionedTextGlyph[count];
        ClusterEnds = new int[count];
        BidiLevels = new sbyte[count];
        source[..lineStart].CopyTo(Glyphs);
        original.ClusterEnds.Span[..lineStart].CopyTo(ClusterEnds);
        original.BidiLevels.Span[..lineStart].CopyTo(BidiLevels);
        Lines = original.Lines.Span[..(request.LineIndex + 1)].ToArray();
        ref var collapsed = ref Lines[request.LineIndex];
        collapsed.GlyphCount = (uint)(kept + 1);
        collapsed.Width = keptWidth + request.SymbolWidth;
        collapsed.LayoutFlags = NativePositionedTextLineFlags.None;

        // The symbol is at the end of the line in the direction of the paragraph.
        float origin = GetOrigin(in paragraph, in collapsed);
        int symbol = paragraph.RightToLeft ? lineStart : count - 1;
        int next = paragraph.RightToLeft ? lineStart + 1 : lineStart;
        var pens = new float[logical.Length];
        float pen = GetOrigin(in paragraph, in line);
        for (int i = 0; i < pens.Length; i++) { pens[i] = pen; pen += source[lineStart + i].AdvanceX; }
        pen = paragraph.RightToLeft ? origin + request.SymbolWidth : origin;
        foreach (int i in visual)
        {
            Glyphs[next] = source[i];
            Glyphs[next].X = pen + (source[i].X - pens[i - lineStart]);
            pen += source[i].AdvanceX;
            ClusterEnds[next] = original.ClusterEnds.Span[i];
            BidiLevels[next++] = original.BidiLevels.Span[i];
        }
        Glyphs[symbol] = new()
        {
            GlyphIndex = uint.MaxValue, Cluster = hiddenStart, X = paragraph.RightToLeft ? origin : origin + keptWidth,
            Y = line.BaselineY, AdvanceX = request.SymbolWidth
        };
        ClusterEnds[symbol] = line.InputEnd;
        BidiLevels[symbol] = (sbyte)(paragraph.RightToLeft ? 1 : 0);
        Range = new(request.LineIndex, hiddenStart, line.InputEnd, symbol);

        InlineObjects = PlaceInlineObjects(original, hiddenStart, request.LineIndex);
        var origins = new float[Lines.Length];
        for (int i = 0; i < origins.Length; i++) origins[i] = GetOrigin(in paragraph, in Lines[i]);
        var interaction = new NativeTextInteractionInput(Glyphs, Lines, ClusterEnds, BidiLevels);
        Check(NativeTextInteractionInterop.GetMeasuredRequirements(in interaction, out var required));
        var boxes = new NativeTextClusterBox[checked((int)required.ClusterBoxCapacity)];
        var carets = new NativeTextCaretStop[checked((int)required.CaretStopCapacity)];
        Check(NativeTextInteractionInterop.BuildMeasuredAdvance(in interaction, origins, boxes, carets, out var result));
        Boxes = boxes.AsMemory(0, checked((int)result.ClusterBoxCount));
        Carets = carets.AsMemory(0, checked((int)result.CaretStopCount));
    }

    /// <summary>The number of glyphs, in logical order, that fit before the symbol. At least one glyph is hidden.</summary>
    private static int CountKeptGlyphs(NativeTextParagraphSnapshot original, ReadOnlySpan<char> text,
        in PortableTextCollapseRequest request, int[] logical, out float width)
    {
        bool byWord = request.Trimming switch
        {
            PortableTextTrimming.Character => false,
            PortableTextTrimming.Word => true,
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
        bool[] canBreakBefore = byWord ? FindLineBreaks(text) : [];
        var glyphs = original.Glyphs.Span;
        int characters = 0, words = 0;
        float characterWidth = 0, wordWidth = 0, total = 0;
        for (int i = 0; i + 1 < logical.Length; i++)
        {
            total += glyphs[logical[i]].AdvanceX;
            int next = glyphs[logical[i + 1]].Cluster;
            if (next == glyphs[logical[i]].Cluster || total + request.SymbolWidth > request.Width) continue;
            // Joined letters would keep the shapes of the middle of a word.
            if (IsJoining(text[next]) && IsJoining(text[next - 1])) continue;
            characters = i + 1; characterWidth = total;
            if (byWord && canBreakBefore[next]) { words = characters; wordWidth = total; }
        }
        // A first word that does not fit is cut inside, as the native engine does.
        width = words > 0 ? wordWidth : characterWidth;
        return words > 0 ? words : characters;
    }

    /// <summary>Letters and marks of Arabic, Syriac, Thaana and N'Ko.</summary>
    private static bool IsJoining(char value) =>
        value is >= '\u0610' and <= '\u08FF' && (char.IsLetter(value) || char.GetUnicodeCategory(value) == Globalization.UnicodeCategory.NonSpacingMark);

    /// <summary>
    /// The visual order of the glyphs that stay (rules L1 and L2 of the Unicode bidirectional algorithm). White space that is
    /// now at the end of the line goes to the side where the paragraph ends.
    /// </summary>
    private static int[] GetVisualOrder(NativeTextParagraphSnapshot original, ReadOnlySpan<char> text, ReadOnlySpan<int> logical, bool rightToLeft)
    {
        var glyphs = original.Glyphs.Span;
        // The glyphs of one cluster keep their order.
        var clusters = new List<(int Start, int Count, int Level)>();
        for (int i = 0; i < logical.Length; i++)
        {
            if (i > 0 && glyphs[logical[i]].Cluster == glyphs[logical[i - 1]].Cluster)
                clusters[^1] = clusters[^1] with { Count = clusters[^1].Count + 1 };
            else
                clusters.Add((i, 1, original.BidiLevels.Span[logical[i]]));
        }
        for (int i = clusters.Count - 1; i >= 0 && char.IsWhiteSpace(text[glyphs[logical[clusters[i].Start]].Cluster]); i--)
            clusters[i] = clusters[i] with { Level = rightToLeft ? 1 : 0 };
        int highest = 0;
        foreach (var cluster in clusters) highest = Math.Max(highest, cluster.Level);
        for (int level = highest; level > 0; level--)
            for (int start = 0; start < clusters.Count; start++)
            {
                int end = start;
                while (end < clusters.Count && clusters[end].Level >= level) end++;
                if (end == start) continue;
                clusters.Reverse(start, end - start);
                start = end;
            }

        var result = new int[logical.Length];
        int next = 0;
        foreach (var (start, count, _) in clusters)
        {
            int first = next;
            foreach (int glyph in logical.Slice(start, count)) result[next++] = glyph;
            Array.Sort(result, first, count);
        }
        return result;
    }

    private static bool[] FindLineBreaks(ReadOnlySpan<char> text)
    {
        var scalars = new NativeTextScalar[text.Length];
        int count = 0;
        for (int i = 0; i < text.Length;)
        {
            var status = Text.Rune.DecodeFromUtf16(text[i..], out var rune, out int length);
            // An unpaired surrogate is one replacement character.
            uint value = status == Buffers.OperationStatus.Done ? (uint)rune.Value : 0xFFFDu;
            scalars[count++] = new(value, (uint)i, checked((ushort)length));
            i += length;
        }
        var input = scalars.AsSpan(0, count);
        Check(NativeTextLineBreakInterop.GetRequirements(input, out var required));
        var breaks = new NativeTextLineBreakKind[checked((int)required.BreakCapacity)];
        Check(NativeTextLineBreakInterop.Resolve(input, breaks, new byte[checked((int)required.ScratchBytes)], out _));
        var result = new bool[text.Length + 1];
        for (int i = 0; i < count; i++)
            result[input[i].InputIndex + input[i].InputLength] = breaks[i] != NativeTextLineBreakKind.Prohibited;
        return result;
    }

    private PortableTextInlineObjectPlacement[] PlaceInlineObjects(NativeTextParagraphSnapshot original, int hiddenStart, int lineIndex)
    {
        var placements = new List<PortableTextInlineObjectPlacement>();
        foreach (var item in original.InlineObjects.Span)
        {
            // The objects are in source order.
            if (item.LineIndex > lineIndex || (item.LineIndex == lineIndex && item.InputPosition >= hiddenStart)) break;
            int glyph = item.GlyphIndex;
            if (item.LineIndex == lineIndex)
            {
                glyph = checked((int)Lines[lineIndex].GlyphStart);
                while (Glyphs[glyph].GlyphIndex == uint.MaxValue || Glyphs[glyph].Cluster != item.InputPosition) glyph++;
            }
            placements.Add(new(item.InputPosition, glyph, item.LineIndex, Glyphs[glyph].X, item.Y, item.Width, item.Height));
        }
        return [.. placements];
    }

    /// <summary>Where the engine starts a line: <c>NativeTextParagraphSnapshot.BuildInteractionLineOrigins</c>.</summary>
    private static float GetOrigin(in PortableTextParagraphRequest paragraph, in NativePositionedTextLine line)
    {
        float space = paragraph.MaximumWidth - line.Width;
        if ((line.LayoutFlags & NativePositionedTextLineFlags.RightToLeftJustified) != 0) return space;
        if (space <= 0) return 0;
        return paragraph.Alignment switch
        {
            PortableTextAlignment.Center => space * 0.5f,
            PortableTextAlignment.Right => space,
            _ => 0
        };
    }

    private static void Check(NativeRendererStatus status)
    {
        if (status != NativeRendererStatus.Success) throw new InvalidOperationException($"Native text query failed: {status}.");
    }
}
