// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using MS.Internal.PtsHost;
using MS.Internal.Text;
using ProGPU.Wpf.Interop;

namespace MS.Internal.Documents;

// Source document/page policy and lifetime only. ProGPU owns paragraph shaping,
// block layout and page/column fitting. No PTS context, cloned document or fake root.
internal sealed class PortableFlowDocumentPaginator : DynamicDocumentPaginator,
    IServiceProvider, IFlowDocumentFormatter
{
    private readonly FlowDocument document;
    private Size _pageSize = new(816, 1056);
    private bool _dirty = true, _suspended, _background;
    private DispatcherOperation _pending;
    private PortableFlowDocumentPage[] _pages = Array.Empty<PortableFlowDocumentPage>();
    internal PortableFlowDocumentPaginator(FlowDocument document)
    {
        this.document = document;
        _background = true;
        Schedule();
    }
    internal FlowDocument Document => document;
    internal PortableFlowDocumentLayout Layout { get; private set; }
    /// <summary>The pieces that pages and columns are made of. They are in document order and contain all lines.</summary>
    internal Unit[] Units { get; private set; }
    /// <summary>For each block the first unit of it or after it.</summary>
    internal int[] BlockUnits { get; private set; }
    internal PortableDocumentFragmentPosition[] Positions { get; private set; }
    internal int[] PageStarts { get; private set; }
    internal Size ActualPageSize { get; private set; }
    internal Thickness Padding { get; private set; }
    internal double ColumnWidth { get; private set; }
    internal double ColumnGap { get; private set; }
    internal int Columns { get; private set; }
    internal bool LayoutValid => !_dirty && !_suspended && Layout != null &&
        !document.StructuralCache.IsFormattingInProgress && !document.StructuralCache.IsContentChangeInProgress;
    public override IDocumentPaginatorSource Source => document;
    public override bool IsPageCountValid => LayoutValid;
    public override int PageCount => _pages.Length;
    public override Size PageSize
    {
        get => _pageSize;
        set
        {
            document.Dispatcher.VerifyAccess();
            if (double.IsNaN(value.Width)) value.Width = 816;
            if (double.IsNaN(value.Height)) value.Height = 1056;
            if (!double.IsFinite(value.Width) || value.Width <= 0 || !double.IsFinite(value.Height) || value.Height <= 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_pageSize != value) { _pageSize = value; Invalidate(); }
        }
    }
    public override bool IsBackgroundPaginationEnabled
    {
        get => _background;
        set { document.Dispatcher.VerifyAccess(); _background = value; Schedule(); }
    }

    public override DocumentPage GetPage(int pageNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageNumber);
        EnsureLayout();
        if (pageNumber >= _pages.Length) return DocumentPage.Missing;
        var page = _pages[pageNumber];
        if (page == null || page.IsDisposed) _pages[pageNumber] = page = new(this, pageNumber);
        return page;
    }
    public override void ComputePageCount() => EnsureLayout();
    public override int GetPageNumber(ContentPosition contentPosition)
    {
        EnsureLayout();
        if (contentPosition is not TextPointer pointer || !ReferenceEquals(pointer.TextContainer, document.TextContainer))
            throw new ArgumentException("Position belongs to another document.", nameof(contentPosition));
        int low = 0, high = _pages.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            int offset = PageStartOffset(middle);
            if (offset < pointer.Offset || (offset == pointer.Offset && pointer.LogicalDirection == LogicalDirection.Forward)) low = middle + 1;
            else high = middle;
        }
        return Math.Max(0, low - 1);
    }
    public override ContentPosition GetPagePosition(DocumentPage page)
    {
        document.Dispatcher.VerifyAccess();
        ArgumentNullException.ThrowIfNull(page);
        return page is PortableFlowDocumentPage source && ReferenceEquals(source.Owner, this) && source.IsValid
            ? document.TextContainer.CreatePointerAtOffset(PageStartOffset(source.Number), LogicalDirection.Forward)
            : ContentPosition.Missing;
    }
    public override ContentPosition GetObjectPosition(object value)
    {
        document.Dispatcher.VerifyAccess(); ArgumentNullException.ThrowIfNull(value);
        return document.GetObjectPosition(value);
    }
    internal int PageStartOffset(int page) => page == 0 ? document.TextContainer.Start.Offset :
        page >= _pages.Length ? document.TextContainer.End.Offset : StartOffset(Units[PageStarts[page]]);
    private int StartOffset(Unit unit)
    {
        if (unit.LineStart < unit.LineEnd) return Layout.Lines[unit.LineStart].Start;
        var element = Layout.Blocks[unit.Block].Element;
        return (unit.IsContinuation ? element.ElementEnd : element.ElementStart).Offset;
    }
    internal int EndUnit(int block)
    {
        int unit = BlockUnits[block];
        if (unit == Units.Length) return unit;
        int owner = Units[unit++].Block;
        while (unit < Units.Length && Units[unit].IsContinuation && Units[unit].Block == owner) ++unit;
        return unit;
    }
    internal int FindUnit(int line)
    {
        int low = 0, high = Units.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (Units[middle].LineEnd <= line) low = middle + 1; else high = middle;
        }
        return low;
    }
    /// <summary>
    /// A line, a whole table row, a control, a paragraph with floating blocks in it, or an empty box. Top and Bottom are those of the layout without
    /// pages, with the border and padding of a row or box, but not those of the blocks around it. A row or paragraph that is higher than a page is cut
    /// into several units. The first one of a row has all its lines, as the lines of its cells are side by side.
    /// </summary>
    internal readonly record struct Unit(int Block, int LineStart, int LineEnd, double Top, double Bottom, bool IsContinuation = false);

    object IServiceProvider.GetService(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type == typeof(ITextContainer) || type == typeof(TextContainer) ? document.TextContainer : null;
    }

    private void EnsureLayout()
    {
        document.Dispatcher.VerifyAccess();
        if (_suspended) throw new InvalidOperationException("This paginator no longer owns the document formatter.");
        if (document.StructuralCache.IsFormattingInProgress) throw new InvalidOperationException(SR.FlowDocumentFormattingReentrancy);
        if (document.StructuralCache.IsContentChangeInProgress) throw new InvalidOperationException(SR.TextContainerChangingReentrancyInvalid);
        if (LayoutValid) return;
        if (!PortableWpfServiceRegistry.TryGetDocumentFlow(out var flow))
            throw new PlatformNotSupportedException("A native document provider is required before pagination.");
        PortableFlowDocumentLayout next = null;
        PortableDocumentFragmentPosition[] placed;
        PortableFlowDocumentPage[] pages;
        int[] pageStarts, blockUnits;
        Unit[] units;
        int pageCount;
        using (document.Dispatcher.DisableProcessing())
        using (document.StructuralCache.BeginPortableFormat())
        {
            try
            {
                ActualPageSize = FlowDocumentPaginator.ComputePageSize(document, _pageSize);
                Padding = FitPadding(document.ComputePageMargin(), ActualPageSize);
                // Nothing is left on a page that is smaller than its padding. The content is still laid out, as a viewer can be that small.
                double width = Math.Max(1, ActualPageSize.Width - Padding.Left - Padding.Right);
                double height = Math.Max(1, ActualPageSize.Height - Padding.Top - Padding.Bottom);
                var columns = new ColumnPropertiesGroup(document);
                double lineHeight = DynamicPropertyReader.GetLineHeightValue(document);
                Columns = PtsHelper.CalculateColumnCount(columns, lineHeight, width, document.FontSize, document.FontFamily, true);
                PtsHelper.GetColumnMetrics(columns, width, document.FontSize, document.FontFamily, true, Columns,
                    ref lineHeight, out double columnWidth, out double free, out double gap);
                ColumnWidth = columnWidth + (columns.IsColumnWidthFlexible ? free / Columns : 0);
                ColumnGap = gap;
                next = PortableFlowDocumentLayout.Create(document, ColumnWidth, document.PixelsPerDip,
                    TextOptions.GetTextFormattingMode(document), new Thickness());
                units = CreateUnits(next, height, out blockUnits);
                var input = CreateFragmentLines(next, units, blockUnits, height);
                placed = new PortableDocumentFragmentPosition[input.Length];
                var result = flow.Paginate(input, height, (uint)Columns, placed);
                // An empty source document has one real blank page, no synthetic text line.
                pageCount = Math.Max(1, checked((int)result.PageCount));
                if (pageCount > Math.Max(1, input.Length)) throw new InvalidOperationException("Document provider returned an invalid page count.");
                ValidatePositions(units, input, placed, pageCount, result.FragmentCount, height);
                pages = new PortableFlowDocumentPage[pageCount];
                pageStarts = new int[pageCount + 1];
                int cursor = 0;
                for (int page = 0; page < pageCount; ++page)
                {
                    pageStarts[page] = cursor;
                    while (cursor < placed.Length && placed[cursor].Page == page) ++cursor;
                }
                pageStarts[pageCount] = cursor;
                if (cursor != placed.Length) throw new InvalidOperationException("Document provider returned unordered page assignments.");
                document.StructuralCache.DetectInvalidOperation();
            }
            catch { next?.Dispose(); throw; }
        }
        ReleasePages(); Layout?.Dispose();
        Layout = next; Positions = placed; Units = units; BlockUnits = blockUnits;
        _pages = pages; PageStarts = pageStarts;
        _dirty = false;
        document.StructuralCache.ClearUpdateInfo(false);
        OnPaginationProgress(new(0, pageCount)); OnPaginationCompleted(EventArgs.Empty);
    }

    private static Thickness FitPadding(Thickness padding, Size size)
    {
        if (padding.Left + padding.Right > size.Width)
        { double scale = size.Width / (padding.Left + padding.Right); padding.Left *= scale; padding.Right *= scale; }
        if (padding.Top + padding.Bottom > size.Height)
        { double scale = size.Height / (padding.Top + padding.Bottom); padding.Top *= scale; padding.Bottom *= scale; }
        return padding;
    }

    // The provider adds line heights up within a page and the source layout within the document, so with line heights that are
    // no exact binary fractions the two differ by rounding, which grows with the length of the document.
    private const double PositionTolerance = 0.001;

    private void ValidatePositions(Unit[] units, PortableDocumentFragmentLine[] input,
        PortableDocumentFragmentPosition[] positions, int pages, uint expectedFragments, double height)
    {
        uint fragments = 0;
        for (int i = 0; i < positions.Length; ++i)
        {
            var current = positions[i];
            if (current.Page >= pages || current.Column >= Columns || !double.IsFinite(current.Y) || current.Y < 0 ||
                current.Y + input[i].Height > height + PositionTolerance || (i == 0 && (current.Page != 0 || current.Column != 0)))
                throw new InvalidOperationException("Document provider returned invalid page geometry.");
            bool first = i == 0 || current.Page != positions[i - 1].Page || current.Column != positions[i - 1].Column;
            if (first)
            {
                ++fragments;
                if (current.Y < input[i].LeadingSpace - PositionTolerance)
                    throw new InvalidOperationException("Document provider omitted leading block insets.");
            }
            if (i == 0) continue;
            var previous = positions[i - 1];
            if (current.Page < previous.Page || current.Page > previous.Page + 1 ||
                (current.Page == previous.Page && (current.Column < previous.Column ||
                    (current.Column == previous.Column && current.Y < previous.Y + Math.Min(height, units[i - 1].Bottom - units[i - 1].Top) - PositionTolerance))))
                throw new InvalidOperationException("Document provider returned unordered page geometry.");
            // The fragment visual translates retained source drawing once.
            // Its interaction positions must retain the same interior spacing.
            if (!first && Math.Abs(current.Y - previous.Y - (units[i].Top - units[i - 1].Top)) > PositionTolerance)
                throw new InvalidOperationException("Document provider changed retained fragment spacing.");
        }
        if (fragments != expectedFragments)
            throw new InvalidOperationException("Document provider returned an invalid fragment count.");
        if (positions.Length > 0 && positions[^1].Page != pages - 1)
            throw new InvalidOperationException("Document provider omitted a declared page.");
    }

    private static Unit[] CreateUnits(PortableFlowDocumentLayout layout, double height, out int[] blockUnits)
    {
        var blocks = layout.BlockDescriptors;
        var units = new List<Unit>(layout.Lines.Count);
        blockUnits = new int[blocks.Length];
        var objects = new HashSet<int>();
        foreach (var entry in layout.Objects) objects.Add(entry.BlockIndex);
        var anchored = new HashSet<int>();
        foreach (var anchor in layout.Anchors) anchored.Add(anchor.BlockIndex);
        for (int i = 1; i < blocks.Length; ++i)
        {
            blockUnits[i] = units.Count;
            int lineStart = checked((int)blocks[i].LineStart), lineEnd = lineStart + checked((int)blocks[i].LineCount);
            var box = layout.Boxes[i];
            double top = box.Y - blocks[i].InsetTop, bottom = box.Y + box.Height + blocks[i].InsetBottom;
            if (layout.IsHorizontalRow(i))
            {
                int end = checked((int)blocks[i].SubtreeEnd);
                lineEnd = end < blocks.Length ? checked((int)blocks[end].LineStart) : layout.Lines.Count;
                if (bottom > top) AddSlices(layout, units, new(i, lineStart, lineEnd, top, bottom), height);
                else if (lineEnd > lineStart) throw new InvalidOperationException("A table row with text has no height.");
                for (++i; i < end; ++i) blockUnits[i] = blockUnits[i - 1];
                --i;
            }
            else if (objects.Contains(i) || anchored.Contains(i) || (lineStart == lineEnd && blocks[i].SubtreeEnd == i + 1))
            {
                if (bottom > top) AddSlices(layout, units, new(i, lineStart, lineEnd, top, bottom), height);
                else if (lineEnd > lineStart) throw new InvalidOperationException("A paragraph with text has no height.");
            }
            else
                for (int line = lineStart; line < lineEnd; ++line)
                    units.Add(new(i, line, line + 1, layout.Positions[line].Y, layout.Positions[line].Y + layout.Lines[line].Advance));
        }
        return units.ToArray();
    }

    private static void AddSlices(PortableFlowDocumentLayout layout, List<Unit> units, Unit whole, double height)
    {
        // A control has one place in the visual tree, so it is on one page and is clipped there.
        if (whole.LineStart == whole.LineEnd || whole.Bottom - whole.Top <= height || (whole.Bottom - whole.Top) / height > 1 << 16) { units.Add(whole); return; }
        bool isRow = layout.IsHorizontalRow(whole.Block);
        int lineStart = whole.LineStart;
        for (double top = whole.Top; top < whole.Bottom;)
        {
            double bottom = Math.Min(whole.Bottom, top + height);
            // Do not cut through a line, unless it is higher than the page. Lines of floating blocks can be cut.
            for (bool moved = bottom < whole.Bottom; moved;)
            {
                moved = false;
                for (int line = whole.LineStart; line < whole.LineEnd; ++line)
                {
                    double y = layout.Positions[line].Y;
                    if (y > top && y < bottom && y + layout.Lines[line].Line.Height > bottom && y - top >= 1) { bottom = y; moved = true; }
                }
            }
            if (!(bottom > top)) bottom = whole.Bottom;
            int lineEnd = whole.LineEnd;
            if (!isRow && bottom < whole.Bottom)
                for (lineEnd = lineStart; lineEnd < whole.LineEnd && layout.Positions[lineEnd].Y < bottom;) ++lineEnd;
            units.Add(new(whole.Block, lineStart, lineEnd, top, bottom, top > whole.Top));
            lineStart = lineEnd;
            top = bottom;
        }
    }

    private static PortableDocumentFragmentLine[] CreateFragmentLines(PortableFlowDocumentLayout layout, Unit[] units, int[] blockUnits, double height)
    {
        var blocks = layout.BlockDescriptors;
        var result = new PortableDocumentFragmentLine[units.Length];
        for (int i = 0; i < units.Length; ++i)
        {
            bool allowed = true;
            int block = units[i].Block;
            if (i > 0 && units[i - 1].Block != block)
                allowed = layout.Blocks[units[i - 1].Block].Element is not Paragraph { KeepWithNext: true };
            else if (i > 0 && !units[i].IsContinuation && layout.Blocks[block].Element is Paragraph paragraph)
            {
                int line = i - blockUnits[block], count = checked((int)blocks[block].LineCount);
                allowed = !paragraph.KeepTogether && line >= paragraph.MinOrphanLines && count - line >= paragraph.MinWidowLines;
            }
            result[i] = new() { AllowBreakBefore = allowed ? 1U : 0U, Height = units[i].Bottom - units[i].Top,
                LeadingSpace = i == 0 ? units[i].Top : 0 };
        }
        // Ancestor break-before properties apply at their first actual unit.
        for (int i = 1; i < blocks.Length; ++i)
        {
            if (layout.IsHorizontalRow(i))
            {
                i = checked((int)blocks[i].SubtreeEnd) - 1; // a row is one unit with all its insets
                continue;
            }
            int first = blockUnits[i];
            int end = blocks[i].SubtreeEnd < blocks.Length ? blockUnits[(int)blocks[i].SubtreeEnd] : units.Length;
            if (first >= end) continue;
            // Native boxes already resolve nested content placement. Preserve
            // their border/padding extents at first/last units, without
            // inventing glyphs or re-running block layout in the source adapter.
            var box = layout.Boxes[i];
            result[first].LeadingSpace = Math.Max(result[first].LeadingSpace,
                units[first].Top - (box.Y - blocks[i].InsetTop));
            result[end - 1].Height = Math.Max(result[end - 1].Height,
                box.Y + box.Height + blocks[i].InsetBottom - units[end - 1].Top);
            if (layout.Blocks[i].Element is Block block)
            {
                if (block.BreakPageBefore) { result[first].ForcePageBefore = 1; result[first].ForceColumnBefore = 0; }
                else if (block.BreakColumnBefore && result[first].ForcePageBefore == 0) result[first].ForceColumnBefore = 1;
            }
        }
        for (int i = 0; i < result.Length; ++i)
            result[i].SpaceBefore = i == 0 ? units[i].Top : Math.Max(0, units[i].Top - units[i - 1].Top - result[i - 1].Height);
        // What is higher than a page gets a page and is cut there.
        for (int i = 0; i < result.Length; ++i)
        {
            result[i].Height = Math.Min(result[i].Height, height);
            result[i].LeadingSpace = Math.Min(result[i].LeadingSpace, height - result[i].Height);
        }
        // What has to stay together but does not fit on a page can break anywhere.
        for (int start = 0; start < result.Length;)
        {
            double used = result[start].LeadingSpace + result[start].Height;
            int end = start + 1;
            while (end < result.Length && result[end].AllowBreakBefore == 0 && result[end].ForcePageBefore == 0 && result[end].ForceColumnBefore == 0)
            {
                used += result[end].SpaceBefore + result[end].Height;
                ++end;
            }
            if (used > height)
                for (int i = start + 1; i < end; ++i) result[i].AllowBreakBefore = 1;
            start = end;
        }
        return result;
    }

    private void ReleasePages()
    {
        foreach (var page in _pages) page?.Dispose();
        _pages = Array.Empty<PortableFlowDocumentPage>();
    }
    private void Invalidate()
    {
        _dirty = true;
        ReleasePages(); Layout?.Dispose(); Layout = null;
        OnPagesChanged(new(0, int.MaxValue)); Schedule();
    }
    private void Schedule()
    {
        if (!_background || _suspended) { _pending?.Abort(); _pending = null; return; }
        if (_pending != null || !_dirty) return;
        _pending = document.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        { _pending = null; if (_background && !_suspended && _dirty) EnsureLayout(); }));
    }
    void IFlowDocumentFormatter.OnContentInvalidated(bool affectsLayout) => Invalidate();
    void IFlowDocumentFormatter.OnContentInvalidated(bool affectsLayout, ITextPointer start, ITextPointer end) => Invalidate();
    void IFlowDocumentFormatter.Suspend() { _suspended = true; _background = false; Schedule(); Invalidate(); }
    bool IFlowDocumentFormatter.IsLayoutDataValid => LayoutValid;
}
