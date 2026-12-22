// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ProGPU.Wpf.Interop;

namespace System.Windows.Controls;

[Collection("Sequential")]
public sealed class TextBlockTests
{
    [Fact]
    public void PortableRtlFinalInsertionUsesPhysicalParagraphEdge() => OwnDispatcherThread.Run(() =>
    {
        using var registration = PortableWpfServiceRegistry.RegisterTextFormatting(new TextProvider());
        TextBlock textBlock = new()
        {
            Text = "English 1234 — שלום עולם — العربية 5678 — mixed direction text",
            FlowDirection = FlowDirection.RightToLeft,
            TextWrapping = TextWrapping.Wrap,
            Width = 300,
        };

        textBlock.Measure(new Size(300, double.PositiveInfinity));
        textBlock.Arrange(new Rect(textBlock.DesiredSize));

        TextPointer finalPosition = textBlock.ContentEnd.GetInsertionPosition(LogicalDirection.Backward)!;
        Rect finalCaret = finalPosition.GetCharacterRect(LogicalDirection.Forward);
        TextPointer previousPosition = finalPosition.GetNextInsertionPosition(LogicalDirection.Backward)!;
        Rect previousCaret = previousPosition.GetCharacterRect(LogicalDirection.Forward);

        Assert.Equal(0, finalCaret.X);
        Assert.Equal(5, previousCaret.X);
    });

    // The lines of one paragraph share its formatted text. A brush that changes is no reason to measure again, but all lines show it.
    [Fact]
    public void ChangedForeground_IsOnEveryLineOfWrappedText() => OwnDispatcherThread.Run(() =>
    {
        using var registration = PortableWpfServiceRegistry.RegisterTextFormatting(new TextProvider(LineLength));
        TextBlock textBlock = new() { Text = "one two three four five six seven", TextWrapping = TextWrapping.Wrap, Width = 60, Foreground = Brushes.Black };
        Assert.True(Draw(textBlock).Count > 2);

        textBlock.Foreground = Brushes.White;
        Assert.True(textBlock.IsMeasureValid);

        List<Brush> brushes = Draw(textBlock);
        Assert.True(brushes.Count > 2);
        Assert.All(brushes, brush => Assert.Same(Brushes.White, brush));
    });

    [Fact]
    public void ChangedForeground_LeavesTheRestOfWrappedInlines() => OwnDispatcherThread.Run(() =>
    {
        using var registration = PortableWpfServiceRegistry.RegisterTextFormatting(new TextProvider(LineLength));
        Run own = new("five six seven") { Foreground = Brushes.Red };
        TextBlock textBlock = new() { TextWrapping = TextWrapping.Wrap, Width = 60, Foreground = Brushes.Black };
        textBlock.Inlines.Add(new Span(new Run("one two three four ")) { TextDecorations = TextDecorations.Underline });
        textBlock.Inlines.Add(own);
        List<Brush> before = Draw(textBlock);
        int lines = before.FindAll(brush => brush == Brushes.Black).Count, owned = before.FindAll(brush => brush == Brushes.Red).Count;
        Assert.True(lines > 2 && owned > 1, string.Join(" ", before));

        textBlock.Foreground = Brushes.White;
        List<Brush> after = Draw(textBlock);
        Assert.Equal(lines, after.FindAll(brush => brush == Brushes.White).Count);
        Assert.Equal(owned, after.FindAll(brush => brush == Brushes.Red).Count);
        Assert.Equal(before.Count, after.Count);

        own.Foreground = Brushes.Blue;
        after = Draw(textBlock);
        Assert.Equal(lines, after.FindAll(brush => brush == Brushes.White).Count);
        Assert.Equal(owned, after.FindAll(brush => brush == Brushes.Blue).Count);
    });

    // A selection divides a run in the middle of a line. A client that keeps its cache, or has none, keeps the brushes.
    [Fact]
    public void NextLine_TakesTheRunsOfAnotherCache() => OwnDispatcherThread.Run(() =>
    {
        using var registration = PortableWpfServiceRegistry.RegisterTextFormatting(new TextProvider(4));
        using TextFormatter formatter = TextFormatter.Create();
        DividedSource source = new();
        TextRunCache cache = new();
        using TextLine first = formatter.FormatLine(source, 0, 20, source, null, cache);
        using TextLineBreak next = first.GetTextLineBreak();
        source.SelectionStart = 6;

        Assert.Equal([Brushes.Black], Draw(formatter.FormatLine(source, 4, 20, source, next, cache)));
        Assert.Equal([Brushes.Black], Draw(formatter.FormatLine(source, 4, 20, source, next)));
        Assert.Equal([Brushes.Black, Brushes.White], Draw(formatter.FormatLine(source, 4, 20, source, next, new TextRunCache())));
        cache.Change(0, 0, 0);
        Assert.Equal([Brushes.Black, Brushes.White], Draw(formatter.FormatLine(source, 4, 20, source, next, cache)));

        static List<Brush> Draw(TextLine line)
        {
            DrawingGroup drawing = new();
            using (line)
            using (DrawingContext context = drawing.Open()) line.Draw(context, new Point(), InvertAxes.None);
            return GetBrushes(drawing);
        }
    });

    // The brushes of all glyphs, and of what is drawn around them, in the order of the lines.
    private static List<Brush> Draw(TextBlock textBlock)
    {
        textBlock.Measure(new Size(60, double.PositiveInfinity));
        textBlock.Arrange(new Rect(textBlock.DesiredSize));
        textBlock.UpdateLayout();
        return GetBrushes(VisualTreeHelper.GetDrawing(textBlock));
    }

    private static List<Brush> GetBrushes(DrawingGroup drawings)
    {
        List<Brush> brushes = [];
        Add(drawings);
        return brushes;

        void Add(System.Windows.Media.Drawing drawing)
        {
            if (drawing is DrawingGroup group) foreach (System.Windows.Media.Drawing child in group.Children) Add(child);
            else if (drawing is GlyphRunDrawing glyphs) brushes.Add(glyphs.ForegroundBrush);
            else if (drawing is GeometryDrawing shape && (shape.Brush ?? shape.Pen?.Brush) is { } brush && brush != Brushes.Transparent) brushes.Add(brush);
        }
    }

    [Fact]
    public void GetRectangles_MultilineContent_UsesPrecedingLineHeights() => OwnDispatcherThread.Run(() =>
    {
        TextBlock textBlock = new()
        {
            TextWrapping = TextWrapping.Wrap,
            Width = 200,
        };
        Hyperlink firstLink = new(new Run("First")) { FontSize = 48 };
        Hyperlink secondLink = new(new Run("Second")) { FontSize = 12 };
        Hyperlink thirdLink = new(new Run("Third")) { FontSize = 12 };
        textBlock.Inlines.Add(firstLink);
        textBlock.Inlines.Add(new LineBreak());
        textBlock.Inlines.Add(secondLink);
        textBlock.Inlines.Add(new LineBreak());
        textBlock.Inlines.Add(thirdLink);

        textBlock.Measure(new Size(200, double.PositiveInfinity));
        textBlock.Arrange(new Rect(textBlock.DesiredSize));

        IContentHost contentHost = (IContentHost)textBlock;
        Rect first = Assert.Single(contentHost.GetRectangles(firstLink));
        Rect second = Assert.Single(contentHost.GetRectangles(secondLink));
        Rect third = Assert.Single(contentHost.GetRectangles(thirdLink));

        Assert.True(second.Top >= first.Bottom);
        Assert.True(third.Top >= second.Bottom);
    });

    private const int LineLength = 12;

    private sealed class DividedSource : TextSource
    {
        private const string Text = "abcdefgh";
        private readonly Properties _plain = new(Brushes.Black), _selected = new(Brushes.White);

        internal int SelectionStart { get; set; } = Text.Length;

        public static implicit operator TextParagraphProperties(DividedSource source) => new Paragraph(source._plain);

        public override TextRun GetTextRun(int index) => index >= Text.Length ? new TextEndOfParagraph(1)
            : index < SelectionStart ? new TextCharacters(Text, index, SelectionStart - index, _plain)
            : new TextCharacters(Text, index, Text.Length - index, _selected);

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int limit) =>
            new(limit, new(CultureInfo.InvariantCulture, new CharacterBufferRange(Text, 0, Math.Min(limit, Text.Length))));

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int index) => index;

        private sealed class Properties(Brush brush) : TextRunProperties
        {
            public override Typeface Typeface { get; } = new("Arial");
            public override double FontRenderingEmSize => 12;
            public override double FontHintingEmSize => 12;
            public override TextDecorationCollection TextDecorations => null!;
            public override Brush ForegroundBrush => brush;
            public override Brush BackgroundBrush => null!;
            public override CultureInfo CultureInfo => CultureInfo.InvariantCulture;
            public override TextEffectCollection TextEffects => null!;
        }

        private sealed class Paragraph(TextRunProperties properties) : TextParagraphProperties
        {
            public override FlowDirection FlowDirection => FlowDirection.LeftToRight;
            public override TextAlignment TextAlignment => TextAlignment.Left;
            public override double LineHeight => 0;
            public override bool FirstLineInParagraph => true;
            public override TextRunProperties DefaultTextRunProperties => properties;
            public override TextWrapping TextWrapping => TextWrapping.Wrap;
            public override TextMarkerProperties TextMarkerProperties => null!;
            public override double Indent => 0;
        }
    }

    // Every character is 5 wide. A line ends after so many of them.
    private sealed class TextProvider(int lineLength = int.MaxValue) : IPortableTextFormatting
    {
        public IPortableTextParagraph Format(in PortableTextParagraphRequest request) => new Paragraph(request, lineLength);
    }

    private sealed class Paragraph : IPortableTextParagraph
    {
        internal Paragraph(in PortableTextParagraphRequest request, int lineLength)
        {
            var glyphs = new PortableTextGlyph[request.Text.Length];
            for (int i = 0; i < glyphs.Length; i++)
            {
                glyphs[i] = new(0, i, i + 1, i % lineLength * 5, 0, 5, 0);
            }

            Glyphs = glyphs;
            List<PortableTextLineInfo> lines = [];
            do
            {
                int start = lines.Count == 0 ? 0 : lines[^1].InputEnd, length = Math.Min(lineLength, glyphs.Length - start);
                lines.Add(new(start, length, start, start + length, length * 5, lines.Count * request.LineHeight, request.LineHeight));
            }
            while (lines[^1].InputEnd < glyphs.Length);
            Lines = lines.ToArray();
        }

        public ReadOnlyMemory<PortableTextGlyph> Glyphs { get; }
        public ReadOnlyMemory<PortableTextLineInfo> Lines { get; }
        public PortableTextHit HitTest(int lineIndex, float distance) => new(Math.Clamp((int)(distance / 5), 0, Glyphs.Length), false);
        public float GetCaretDistance(int lineIndex, PortableTextHit hit) => hit.Position * 5;
        public int GetNextLogicalCaret(int lineIndex, int position, bool previous) => Math.Clamp(position + (previous ? -1 : 1), 0, Glyphs.Length);
        public int GetSelection(int lineIndex, int start, int end, Span<PortableRect> rectangles)
        {
            if (end <= start)
            {
                return 0;
            }

            rectangles[0] = new((start - Lines.Span[lineIndex].InputStart) * 5, 0, (end - start) * 5, Lines.Span[0].Height);
            return 1;
        }
    }
}
