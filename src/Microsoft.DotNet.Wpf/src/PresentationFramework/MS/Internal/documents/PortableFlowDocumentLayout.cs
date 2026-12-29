// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using MS.Internal.PtsHost;
using MS.Internal.Text;
using MS.Internal.TextFormatting;
using ProGPU.Wpf.Interop;
using DocumentList = System.Windows.Documents.List;
using Section = System.Windows.Documents.Section;

namespace MS.Internal.Documents;

// Immutable source layout generation. WPF owns properties, text positions and
// TextLines; ProGPU owns paragraph shaping and all block-placement arithmetic.
internal sealed class PortableFlowDocumentLayout : IDisposable
{
    internal sealed record BlockEntry(TextElement Element, MbpInfo Box, DocumentList MarkerList, int MarkerIndex);
    internal sealed record LineEntry(Paragraph Paragraph, TextLine Line, int Start, int BlockIndex, double Advance,
        PortableTextFragment? Fragment = null);
    internal sealed record MarkerEntry(ListItem Item, TextLine Line, int TargetLine, double Offset);
    internal sealed record ObjectEntry(BlockUIContainer Container, UIElement Child, int BlockIndex,
        int Start, int End, int ContentStart, int ContentEnd);
    internal readonly record struct FlowItem(int LineIndex, int ObjectIndex);
    internal sealed record HostedChild(TextElement Owner, UIElement Child, int BlockIndex, int LineIndex, Rect LineBounds,
        Rect? DocumentBounds = null);
    private readonly List<HostedChild> _hostedChildren = new();
    private readonly Dictionary<TextElement, int> _hostedOwners = new();
    internal IReadOnlyList<HostedChild> HostedChildren => _hostedChildren;
    internal sealed record AnchoredParagraph(int BlockIndex, PortableDocumentAnchorLayout Owner,
        PortableDocumentAnchorLayout.PlacedBatch Placement);
    private readonly List<AnchoredParagraph> _anchors = new();
    internal IReadOnlyList<AnchoredParagraph> Anchors => _anchors;
    private readonly record struct TablePolicy(int ColumnStart, int ColumnCount, double Spacing);

    private readonly List<BlockEntry> _entries = new();
    private readonly List<PortableDocumentBlock> _blocks = new();
    private readonly List<LineEntry> _lines = new();
    private readonly List<ObjectEntry> _objects = new();
    private List<FlowItem> _items;
    private readonly List<PortableDocumentRow> _rows = new();
    private readonly List<PortableDocumentCell> _cells = new();
    private readonly List<PortableDocumentPositionedParagraph> _positionedParagraphs = new();
    internal bool HasPositionedParagraphs => _positionedParagraphs.Count != 0;
    private readonly List<double> _columns = new();
    private int[] _firstItems, _childStarts, _children, _siblingSlots;
    internal bool HasTables => _rows.Count != 0;
    internal IReadOnlyList<PortableDocumentRow> Rows => _rows;
    internal IReadOnlyList<PortableDocumentCell> Cells => _cells;
    internal IReadOnlyList<ObjectEntry> Objects => _objects;
    internal IReadOnlyList<FlowItem> Items => _items ?? (IReadOnlyList<FlowItem>)Array.Empty<FlowItem>();
    private readonly List<MarkerEntry> _markers = new();
    private bool _disposed;
    internal bool IsDisposed => _disposed;
    internal IReadOnlyList<BlockEntry> Blocks => _entries;
    internal IReadOnlyList<LineEntry> Lines => _lines;
    internal IReadOnlyList<MarkerEntry> Markers => _markers;
    internal ReadOnlySpan<PortableDocumentBlock> BlockDescriptors => CollectionsMarshal.AsSpan(_blocks);
    internal PortableDocumentBox[] Boxes { get; private set; }
    internal PortableDocumentLinePosition[] Positions { get; private set; }
    internal Size Size { get; private set; }
    internal double? MeasuredContentWidth { get; private set; }

    internal Rect HostedChildBounds(int index)
    {
        var child = _hostedChildren[index];
        if (child.DocumentBounds is { } documentBounds) return documentBounds;
        if (child.LineIndex < 0)
        {
            var box = Boxes[child.BlockIndex];
            return new(box.X, box.Y, box.Width, box.Height);
        }
        var position = Positions[child.LineIndex];
        Rect bounds = child.LineBounds;
        bounds.Offset(position.X, position.Y);
        return bounds;
    }

    internal bool TryGetHostedChildBounds(TextElement owner, out Rect bounds)
    {
        if (_hostedOwners.TryGetValue(owner, out int index)) { bounds = HostedChildBounds(index); return true; }
        bounds = Rect.Empty; return false;
    }

    private void AddHostedChild(HostedChild child)
    {
        _hostedOwners.Add(child.Owner, _hostedChildren.Count);
        _hostedChildren.Add(child);
    }

    internal static PortableFlowDocumentLayout Create(FlowDocument document, double pageWidth, double pixelsPerDip,
        TextFormattingMode formattingMode, Thickness? pagePadding = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return CreateCore(document, document.Blocks, pageWidth, pixelsPerDip, formattingMode, pagePadding, false);
    }

    // Measure original anchored blocks with the same native document/paragraph
    // services. Explicit requests are source-owned and scoped to actual paragraphs.
    internal static PortableFlowDocumentLayout CreateWithExclusions(FlowDocument document, double pageWidth,
        double pixelsPerDip, TextFormattingMode formattingMode,
        IReadOnlyDictionary<Paragraph, PortableTextExclusionRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(requests);
        var snapshot = new Dictionary<Paragraph, PortableTextExclusionRequest>(requests);
        foreach (var pair in snapshot)
            if (pair.Value == null || !ReferenceEquals(pair.Key.TextContainer, document.TextContainer))
                throw new InvalidOperationException("Excluded paragraphs must retain their actual source document.");
        return CreateCore(document, document.Blocks, pageWidth, pixelsPerDip, formattingMode, null, false, snapshot);
    }

    internal static PortableFlowDocumentLayout CreateWithAnchorFrames(FlowDocument document, double pageWidth,
        double pixelsPerDip, TextFormattingMode formattingMode,
        IReadOnlyDictionary<Paragraph, PortableDocumentAnchorRectangle[]> frames)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(frames);
        var snapshot = new Dictionary<Paragraph, PortableDocumentAnchorRectangle[]>();
        foreach (var pair in frames)
        {
            if (pair.Value == null || !ReferenceEquals(pair.Key.TextContainer, document.TextContainer))
                throw new InvalidOperationException("Anchor reference frames must belong to the original document.");
            snapshot.Add(pair.Key, (PortableDocumentAnchorRectangle[])pair.Value.Clone());
        }
        return CreateCore(document, document.Blocks, pageWidth, pixelsPerDip, formattingMode, null, false, null, snapshot);
    }

    // Measure original anchored blocks with the same native document/paragraph
    // services. The parent owns anchor margins/insets and placement; this local
    // generation owns only child TextLines and their original document offsets.
    internal static PortableFlowDocumentLayout CreateAnchored(FlowDocument document, AnchoredBlock anchor,
        double contentWidth, double pixelsPerDip, TextFormattingMode formattingMode)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(anchor);
        if (!ReferenceEquals(anchor.TextContainer, document.TextContainer))
            throw new InvalidOperationException("Anchored content must belong to the original source document.");
        return CreateCore(document, anchor.Blocks, contentWidth, pixelsPerDip, formattingMode, new Thickness(0), true);
    }


    private const double MinimumTextWidth = 1;

    private static PortableFlowDocumentLayout CreateCore(FlowDocument document, BlockCollection sourceBlocks,
        double pageWidth, double pixelsPerDip, TextFormattingMode formattingMode, Thickness? pagePadding,
        bool requiresAnchoredFlow, IReadOnlyDictionary<Paragraph, PortableTextExclusionRequest> exclusions = null,
        IReadOnlyDictionary<Paragraph, PortableDocumentAnchorRectangle[]> anchorFrames = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (PortableWpfRuntime.GetMediaBackendAndFreeze() != PortableWpfMediaBackend.Portable)
            throw new InvalidOperationException("Portable document layout requires portable media ownership.");
        if (!double.IsFinite(pageWidth) || pageWidth <= 0) throw new ArgumentOutOfRangeException(nameof(pageWidth));
        if (!double.IsFinite(pixelsPerDip) || pixelsPerDip <= 0) throw new ArgumentOutOfRangeException(nameof(pixelsPerDip));
        if (!PortableWpfServiceRegistry.TryGetDocumentFlow(out var flow) ||
            !PortableWpfServiceRegistry.TryGetTextFormatting(out _))
            throw new PlatformNotSupportedException("Portable FlowDocument requires registered native document and text services before layout.");
        if (requiresAnchoredFlow && flow is not IPortableAnchoredDocumentFlow)
            throw new PlatformNotSupportedException("Anchored document measurement requires the explicit native anchor capability.");
        if (requiresAnchoredFlow && flow is not IPortableMeasuredDocumentFlow)
            throw new PlatformNotSupportedException("Anchored document measurement requires native content extent measurement.");
        if ((exclusions is { Count: > 0 } || anchorFrames is { Count: > 0 }) && flow is not IPortablePositionedDocumentFlow)
            throw new PlatformNotSupportedException("Excluded source paragraphs require native positioned document arrangement.");
        var layout = new PortableFlowDocumentLayout();
        try
        {
            Thickness padding = pagePadding ?? document.ComputePageMargin();
            // PagePadding policy is source-owned. Proportional reduction is the
            // documented FlowDocument behavior when padding exhausts page width.
            double horizontal = padding.Left + padding.Right;
            if (horizontal > pageWidth)
            {
                double scale = pageWidth / horizontal;
                padding.Left *= scale; padding.Right *= scale;
            }
            layout._entries.Add(new(null, null, null, 0));
            layout._blocks.Add(new() { ParentIndex = PortableDocumentBlock.NoParent,
                InsetLeft = padding.Left, InsetTop = padding.Top, InsetRight = padding.Right, InsetBottom = padding.Bottom });
            double contentWidth = Math.Max(0, pageWidth - padding.Left - padding.Right);
            foreach (Block block in sourceBlocks) layout.AddBlock(block, 0, 1, pixelsPerDip, contentWidth);
            layout.CloseSubtree(0);
            layout.SuppressOuterMargins();
            layout.Boxes = new PortableDocumentBox[layout._blocks.Count];
            if (layout.HasTables)
            {
                layout._items = new();
                layout._firstItems = new int[layout._blocks.Count + 1];
                flow.ResolveWidthsWithRows(CollectionsMarshal.AsSpan(layout._blocks), pageWidth,
                    CollectionsMarshal.AsSpan(layout._rows), CollectionsMarshal.AsSpan(layout._columns),
                    CollectionsMarshal.AsSpan(layout._cells), layout.Boxes);
            }
            else flow.ResolveWidths(CollectionsMarshal.AsSpan(layout._blocks), pageWidth, layout.Boxes);
            TextFormatter formatter = TextFormatter.FromCurrentDispatcher(formattingMode);
            var metrics = new List<PortableDocumentLine>();
            var objects = new List<PortableDocumentObject>();
            int consumedExclusions = 0;
            int consumedAnchors = 0;
            for (int i = 0; i < layout._entries.Count; ++i)
            {
                PortableDocumentBlock descriptor = layout._blocks[i];
                if (layout.HasTables) layout._firstItems[i] = layout._items.Count;
                descriptor.LineStart = checked((uint)layout._lines.Count);
                if (layout._entries[i].Element is Paragraph paragraph)
                {
                    // Margins and padding can use up the width. A zero width would mean no wrapping at all, so the text wraps at each character.
                    layout.Boxes[i].Width = Math.Max(layout.Boxes[i].Width, MinimumTextWidth);
                    PortableTextExclusionRequest request = null;
                    if (exclusions != null && exclusions.TryGetValue(paragraph, out request)) ++consumedExclusions;
                    PortableDocumentAnchorLayout anchors = null;
                    PortableDocumentAnchorLayout.PlacedBatch placed = null;
                    if (anchorFrames != null && anchorFrames.TryGetValue(paragraph, out var frames))
                    {
                        anchors = PortableDocumentAnchorLayout.Create(document, paragraph, layout.Boxes[i].Width, pixelsPerDip, formattingMode);
                        try
                        {
                            if (anchors.Entries.Count == 0) throw new InvalidOperationException("Anchor frames targeted a paragraph without anchors.");
                            placed = anchors.Place(frames, PortableDocumentAnchorLayout.MaximumAttempts);
                            layout._anchors.Add(new(i, anchors, placed));
                        }
                        catch { anchors.Dispose(); throw; }
                        request = placed.Exclusions;
                        ++consumedAnchors;
                    }
                    List<PortableTextFloatPlacement> floating = null;
                    if (anchors == null && PortableDocumentAnchorSource.Collect(paragraph).Count != 0)
                    {
                        if (request != null || flow is not IPortablePositionedDocumentFlow ||
                            !PortableWpfServiceRegistry.TryGetTextFormatting(out var textService) || textService is not IPortableFloatingTextFormatting)
                            throw new PlatformNotSupportedException("Automatic source anchors require native floating text and positioned document services.");
                        anchors = PortableDocumentAnchorLayout.Create(document, paragraph, layout.Boxes[i].Width, pixelsPerDip, formattingMode);
                        floating = new();
                    }
                    int positionedIndex;
                    try
                    {
                        positionedIndex = layout.FormatParagraph(document, paragraph, i, pixelsPerDip, formatter, metrics, request, anchors, floating);
                        if (floating != null)
                        {
                            placed = anchors.RetainFloatingPlacements(floating);
                            layout._anchors.Add(new(i, anchors, placed));
                        }
                    }
                    catch { if (floating != null) anchors.Dispose(); throw; }
                    if (placed != null)
                    {
                        if (positionedIndex < 0) throw new InvalidOperationException("Anchored parent lost its native paragraph extent.");
                        var occupied = layout._positionedParagraphs[positionedIndex];
                        foreach (var child in placed.Children)
                        {
                            occupied.Width = Math.Max(occupied.Width, child.OuterBounds.Right);
                            occupied.Height = Math.Max(occupied.Height, child.OuterBounds.Bottom);
                        }
                        layout._positionedParagraphs[positionedIndex] = occupied;
                    }
                }
                else if (layout._entries[i].Element is BlockUIContainer container && container.Child is UIElement child)
                {
                    // Measure the original control at the native constraint. Its
                    // UI tree and source symbol are borrowed, never flattened into
                    // a text line or cloned into a substitute document.
                    child.Measure(new Size(layout.Boxes[i].Width, double.PositiveInfinity));
                    Size desired = child.DesiredSize;
                    objects.Add(new() { BlockIndex = checked((uint)i), Width = desired.Width, Height = desired.Height });
                    if (layout._items == null)
                    {
                        layout._items = new(layout._lines.Count + 1);
                        for (int lineIndex = 0; lineIndex < layout._lines.Count; ++lineIndex)
                            layout._items.Add(new(lineIndex, -1));
                    }
                    layout._items.Add(new(-1, layout._objects.Count));
                    layout._objects.Add(new(container, child, i, container.ElementStart.Offset, container.ElementEnd.Offset,
                        container.ContentStart.Offset, container.ContentEnd.Offset));
                    layout.AddHostedChild(new(container, child, i, -1, Rect.Empty));
                }
                descriptor.LineCount = checked((uint)layout._lines.Count - descriptor.LineStart);
                layout._blocks[i] = descriptor;
            }
            layout.Positions = new PortableDocumentLinePosition[layout._lines.Count];
            if (consumedExclusions != (exclusions?.Count ?? 0))
                throw new InvalidOperationException("An exclusion request did not target a formatted source paragraph.");
            if (consumedAnchors != (anchorFrames?.Count ?? 0))
                throw new InvalidOperationException("Anchor frames did not target formatted source paragraphs.");
            PortableDocumentExtent extent;
            if (layout.HasPositionedParagraphs || requiresAnchoredFlow)
            {
                var local = layout.HasPositionedParagraphs
                    ? new PortableDocumentLinePosition[layout._lines.Count]
                    : Array.Empty<PortableDocumentLinePosition>();
                for (int i = 0; i < local.Length; ++i)
                    if (layout._lines[i].Fragment is { } fragment)
                        local[i].Y = fragment.Top; // X already belongs to TextLine.Start/native origin.
                if (requiresAnchoredFlow)
                {
                    extent = ((IPortableMeasuredDocumentFlow)flow).ArrangeWithContentMeasurement(
                        CollectionsMarshal.AsSpan(layout._blocks), pageWidth,
                        CollectionsMarshal.AsSpan(metrics), CollectionsMarshal.AsSpan(objects),
                        CollectionsMarshal.AsSpan(layout._rows), CollectionsMarshal.AsSpan(layout._columns),
                        CollectionsMarshal.AsSpan(layout._cells), CollectionsMarshal.AsSpan(layout._positionedParagraphs),
                        local, layout.Boxes, layout.Positions, out double measuredWidth);
                    layout.MeasuredContentWidth = measuredWidth;
                }
                else extent = ((IPortablePositionedDocumentFlow)flow).ArrangeWithPositionedParagraphs(
                    CollectionsMarshal.AsSpan(layout._blocks), pageWidth,
                    CollectionsMarshal.AsSpan(metrics), CollectionsMarshal.AsSpan(objects),
                    CollectionsMarshal.AsSpan(layout._rows), CollectionsMarshal.AsSpan(layout._columns),
                    CollectionsMarshal.AsSpan(layout._cells), CollectionsMarshal.AsSpan(layout._positionedParagraphs),
                    local, layout.Boxes, layout.Positions);
            }
            else extent = layout.HasTables
                ? flow.ArrangeWithRows(CollectionsMarshal.AsSpan(layout._blocks), pageWidth,
                    CollectionsMarshal.AsSpan(metrics), CollectionsMarshal.AsSpan(objects),
                    CollectionsMarshal.AsSpan(layout._rows), CollectionsMarshal.AsSpan(layout._columns),
                    CollectionsMarshal.AsSpan(layout._cells), layout.Boxes, layout.Positions)
                : flow.ArrangeWithObjects(CollectionsMarshal.AsSpan(layout._blocks), pageWidth,
                    CollectionsMarshal.AsSpan(metrics), CollectionsMarshal.AsSpan(objects), layout.Boxes, layout.Positions);
            layout.Size = new(extent.Width, extent.Height);
            foreach (var anchor in layout._anchors)
            {
                var parentBox = layout.Boxes[anchor.BlockIndex];
                foreach (var placement in anchor.Placement.Children)
                {
                    var childLayout = placement.Child.Layout;
                    for (int childIndex = 0; childIndex < childLayout.HostedChildren.Count; ++childIndex)
                    {
                        Rect bounds = childLayout.HostedChildBounds(childIndex);
                        bounds.Offset(parentBox.X + placement.ContentOrigin.X, parentBox.Y + placement.ContentOrigin.Y);
                        layout.AddHostedChild(childLayout.HostedChildren[childIndex] with
                        { DocumentBounds = bounds, BlockIndex = anchor.BlockIndex, LineIndex = -1 });
                    }
                }
            }
            if (layout.HasTables)
            {
                layout._firstItems[^1] = layout._items.Count;
                layout.BuildNavigation();
            }
            layout.FormatMarkers(document, pixelsPerDip, formatter);
            return layout;
        }
        catch
        {
            layout.Dispose();
            throw;
        }
    }

    // As in PTS, there is no margin above the first content of a page or anchored block (fSuppressTopSpace, also inside of a block with a border
    // or padding) and none below the last content: nobody uses the margin collapsing state that is left at the end.
    private void SuppressOuterMargins()
    {
        Span<PortableDocumentBlock> blocks = CollectionsMarshal.AsSpan(_blocks);
        for (int i = 1; i < blocks.Length; ++i)
        {
            blocks[i].MarginTop = 0;
            if (_entries[i].Element is Paragraph or BlockUIContainer or Table) break;
        }
        for (int parent = 0; parent == 0 || blocks[parent].InsetBottom == 0;)
        {
            int last = -1;
            for (int child = parent + 1; child < (int)blocks[parent].SubtreeEnd; child = (int)blocks[child].SubtreeEnd) last = child;
            if (last < 0) break;
            blocks[last].MarginBottom = 0;
            if (_entries[last].Element is Table) break;
            parent = last;
        }
    }

    private static bool IsRightToLeft(DependencyObject element) =>
        (FlowDirection)element.GetValue(FrameworkElement.FlowDirectionProperty) == FlowDirection.RightToLeft;

    internal Point MarkerPosition(MarkerEntry marker)
    {
        var target = _lines[marker.TargetLine]; var position = Positions[marker.TargetLine];
        double x = position.X + target.Line.Start + (IsRightToLeft(target.Paragraph)
            ? target.Line.WidthIncludingTrailingWhitespace - marker.Offset
            : marker.Offset - marker.Line.Width);
        return new(x, position.Y + target.Line.Baseline - marker.Line.Baseline);
    }

    // availableWidth is the width of the containing block. Only the columns of a table depend on it here.
    private void AddBlock(TextElement element, int parent, int depth, double pixelsPerDip, double availableWidth,
        DocumentList markerList = null, int markerIndex = 0, TablePolicy? tablePolicy = null, int nativeRow = -1)
    {
        if (depth >= 128 || _entries.Count >= 1 << 20)
            throw new PlatformNotSupportedException("Portable document block budget exceeded.");
        if (element is not Paragraph and not Section and not DocumentList and not ListItem and not BlockUIContainer
            and not Table and not TableRowGroup and not TableRow and not TableCell)
            throw new PlatformNotSupportedException("This portable document block requires its native layout contract.");
        MbpInfo box = MbpInfo.FromElement(element, pixelsPerDip);
        // All boxes are placed from the left. In content from right to left, the left values are those of the side where the text ends.
        if (element.Parent is DependencyObject container && IsRightToLeft(container)) box.MirrorMargin();
        if (IsRightToLeft(element)) box.MirrorBP();
        int index = _entries.Count;
        _entries.Add(new(element, box, markerList, markerIndex));
        _blocks.Add(new() { ParentIndex = checked((uint)parent),
            MarginLeft = box.Margin.Left, MarginTop = box.Margin.Top,
            MarginRight = box.Margin.Right, MarginBottom = box.Margin.Bottom,
            InsetLeft = box.Padding.Left + box.Border.Left, InsetTop = box.Padding.Top + box.Border.Top,
            InsetRight = box.Padding.Right + box.Border.Right, InsetBottom = box.Padding.Bottom + box.Border.Bottom });
        double contentWidth = Math.Max(0, availableWidth - box.Margin.Left - box.Margin.Right -
            box.Padding.Left - box.Padding.Right - box.Border.Left - box.Border.Right);
        switch (element)
        {
            case Table table:
                int columnStart = _columns.Count, firstRow = _rows.Count;
                if (Math.Max(table.ColumnCount, table.Columns.Count) > (1 << 20) - columnStart)
                    throw new PlatformNotSupportedException("Portable table column budget exceeded.");
                double[] columnWidths = ResolveColumnWidths(table, contentWidth);
                _columns.AddRange(columnWidths);
                var policy = new TablePolicy(columnStart, columnWidths.Length, table.InternalCellSpacing);
                foreach (TableRowGroup group in table.RowGroups)
                    AddBlock(group, index, depth + 1, pixelsPerDip, contentWidth, tablePolicy: policy);
                if (_rows.Count == firstRow) _columns.RemoveRange(columnStart, columnWidths.Length);
                break;
            case TableRowGroup group:
                foreach (TableRow row in group.Rows)
                    AddBlock(row, index, depth + 1, pixelsPerDip, contentWidth, tablePolicy: tablePolicy);
                break;
            case TableRow row:
                var rowPolicy = tablePolicy.Value;
                if (rowPolicy.ColumnCount == 0) break; // no row of the table has a cell
                int rowIndex = _rows.Count;
                _rows.Add(new() { BlockIndex = checked((uint)index),
                    ColumnStart = checked((uint)rowPolicy.ColumnStart), ColumnCount = checked((uint)rowPolicy.ColumnCount),
                    CellSpacing = rowPolicy.Spacing });
                foreach (TableCell cell in row.Cells)
                {
                    double cellWidth = rowPolicy.Spacing * (cell.ColumnSpan - 1);
                    for (int column = 0; column < cell.ColumnSpan; ++column)
                        cellWidth += _columns[rowPolicy.ColumnStart + cell.ColumnIndex + column];
                    AddBlock(cell, index, depth + 1, pixelsPerDip, cellWidth, nativeRow: rowIndex);
                }
                break;
            case TableCell cell:
                // A cell over several rows takes its whole height in the first one: the native rows have no shared heights.
                _cells.Add(new() { BlockIndex = checked((uint)index), RowIndex = checked((uint)nativeRow),
                    ColumnStart = checked((uint)cell.ColumnIndex), ColumnCount = checked((uint)cell.ColumnSpan) });
                foreach (Block child in cell.Blocks) AddBlock(child, index, depth + 1, pixelsPerDip, contentWidth);
                break;
            case Section section:
                foreach (Block child in section.Blocks) AddBlock(child, index, depth + 1, pixelsPerDip, contentWidth);
                break;
            case ListItem item:
                foreach (Block child in item.Blocks) AddBlock(child, index, depth + 1, pixelsPerDip, contentWidth);
                break;
            case DocumentList list:
                long ordinal = list.StartIndex;
                foreach (ListItem child in list.ListItems)
                    AddBlock(child, index, depth + 1, pixelsPerDip, contentWidth, list, checked((int)ordinal++));
                break;
        }
        CloseSubtree(index);
    }

    // TableParaClient.ValidateTableWidths for the only minimum and maximum widths that WPF uses: those of a column in pixels are its width, others
    // have 1 and 10e5. A star value is a percentage of the table, as in HTML, so columns without a width take the rest.
    internal static double[] ResolveColumnWidths(Table table, double contentWidth)
    {
        var widths = new double[table.ColumnCount];
        var units = new GridLength[widths.Length];
        double percent = 0, absolute = 0, stars = 0, autos = 0;
        for (int i = 0; i < units.Length; ++i)
        {
            GridLength unit = units[i] = i < table.Columns.Count ? table.Columns[i].Width : TableColumn.DefaultWidth;
            if (unit.IsAuto) ++autos;
            else if (unit.IsAbsolute) absolute += unit.Value;
            else
            {
                ++stars;
                units[i] = new(Math.Clamp(unit.Value, 0, 100 - percent), GridUnitType.Star);
                percent += units[i].Value;
            }
        }

        double spacing = table.InternalCellSpacing * widths.Length, minimum = absolute + stars + autos;
        double available = Math.Max(contentWidth - spacing, minimum);
        if (stars + autos == 0) available = absolute; // a table of pixel columns is not stretched
        double remaining = Math.Max((100 - percent) * available / 100, absolute + autos);
        remaining = absolute + autos > 0 ? Math.Min(remaining, available - stars) : 0;
        double absoluteWidth = Math.Min(absolute, remaining), autoWidth = 0;
        if (autos > 0)
        {
            absoluteWidth = absolute;
            autoWidth = Math.Max(autos, remaining - absolute);
        }
        else if (absolute > 0) absoluteWidth = remaining;

        double starWidth = available - absoluteWidth - autoWidth;
        for (int i = 0; i < widths.Length; ++i)
            widths[i] = units[i].IsAuto ? autoWidth / autos
                : units[i].IsAbsolute ? (absolute > 0 ? units[i].Value * absoluteWidth / absolute : 0)
                : Math.Max(1, percent > 0 ? starWidth * units[i].Value / percent : 0);
        return widths;
    }

    private void CloseSubtree(int index)
    {
        var block = _blocks[index]; block.SubtreeEnd = checked((uint)_blocks.Count); _blocks[index] = block;
    }

    // Navigation annotates this same source forest; it never computes layout
    // or sorts source text into a second document. Empty structural blocks have
    // no caret item. Native row boxes choose X; other containers choose Y.
    private void BuildNavigation()
    {
        int count = _blocks.Count;
        _childStarts = new int[count + 1];
        _siblingSlots = new int[count];
        Array.Fill(_siblingSlots, -1);
        for (int i = 1; i < count; ++i)
            if (FirstItem(i) != EndItem(i)) ++_childStarts[checked((int)_blocks[i].ParentIndex) + 1];
        for (int i = 1; i <= count; ++i) _childStarts[i] += _childStarts[i - 1];
        _children = new int[_childStarts[^1]];
        int[] next = (int[])_childStarts.Clone();
        for (int i = 1; i < count; ++i)
            if (FirstItem(i) != EndItem(i))
            {
                int slot = next[checked((int)_blocks[i].ParentIndex)]++;
                _children[slot] = i; _siblingSlots[i] = slot;
            }
    }

    internal int FirstItem(int block) => _firstItems[block];
    internal int EndItem(int block) => _firstItems[checked((int)_blocks[block].SubtreeEnd)];
    internal int ItemBlock(int item) => _items[item].ObjectIndex >= 0
        ? _objects[_items[item].ObjectIndex].BlockIndex : _lines[_items[item].LineIndex].BlockIndex;
    internal int ParentBlock(int block) => _blocks[block].ParentIndex == PortableDocumentBlock.NoParent
        ? -1 : checked((int)_blocks[block].ParentIndex);
    internal bool IsHorizontalRow(int block) => _entries[block].Element is TableRow;
    internal ReadOnlySpan<int> NavigationChildren(int block)
        => _children.AsSpan(_childStarts[block], _childStarts[block + 1] - _childStarts[block]);
    internal int SiblingIndex(int block) => _siblingSlots[block] - _childStarts[ParentBlock(block)];

    private int FormatParagraph(FlowDocument document, Paragraph paragraph, int blockIndex, double pixelsPerDip,
        TextFormatter formatter, List<PortableDocumentLine> metrics, PortableTextExclusionRequest exclusions = null,
        PortableDocumentAnchorLayout anchors = null, List<PortableTextFloatPlacement> floating = null)
    {
        var source = new PortableDocumentParagraphSource(paragraph, pixelsPerDip, Boxes[blockIndex].Width, exclusions, anchors, floating != null);
        var properties = new LineProperties(paragraph, document,
            new TextProperties(paragraph, paragraph.StaticElementStart, false, false, pixelsPerDip), null);
        // The native paragraph has one width for all its lines. So with an indent the first line is formatted on its own, and the text after it
        // begins a new native paragraph. Around floating blocks there is no indent.
        bool indented = paragraph.TextIndent != 0 && exclusions == null && floating == null;
        var cache = new TextRunCache();
        TextLineBreak continuation = null;
        int extentIndex = -1;
        try
        {
            int position = source.Start;
            while (position < source.End)
            {
                if (_lines.Count >= 1 << 20) throw new PlatformNotSupportedException("Portable document line budget exceeded.");
                TextLine line = formatter.FormatLine(source, position, Boxes[blockIndex].Width,
                    position == source.Start && indented ? properties.FirstLineProps : properties, continuation, cache);
                try
                {
                    if (line.Length <= 0 || line.Length > source.End - position)
                        throw new InvalidOperationException("Formatted paragraph line did not preserve its source range.");
                    double advance = properties.CalcLineAdvance(line.Height);
                    PortableTextFragment? fragment = (line as PortableTextLine)?.Fragment;
                    if ((exclusions != null || floating != null) && !fragment.HasValue)
                        throw new InvalidOperationException("Excluded source formatting lost its fragment frame.");
                    if (fragment.HasValue)
                    {
                        if (advance != line.Height)
                            throw new PlatformNotSupportedException("Excluded source row stacking requires matching native line-height policy.");
                        var nativeLine = (PortableTextLine)line;
                        if (extentIndex < 0)
                        {
                            extentIndex = _positionedParagraphs.Count;
                            _positionedParagraphs.Add(new() { BlockIndex = checked((uint)blockIndex),
                                Width = Math.Max(Boxes[blockIndex].Width, nativeLine.FragmentContentWidth),
                                Height = nativeLine.FragmentContentHeight });
                        }
                        else
                        {
                            var extent = _positionedParagraphs[extentIndex];
                            extent.Width = Math.Max(extent.Width, nativeLine.FragmentContentWidth);
                            extent.Height = Math.Max(extent.Height, nativeLine.FragmentContentHeight);
                            _positionedParagraphs[extentIndex] = extent;
                        }
                    }
                    if (source.HasInlineObjects)
                        foreach (TextBounds bounds in line.GetTextBounds(position, line.Length))
                            if (bounds.TextRunBounds != null)
                                foreach (TextRunBounds run in bounds.TextRunBounds)
                                    if (run.TextRun is PortableDocumentInlineObject embedded)
                                        AddHostedChild(new(embedded.Container, embedded.Child, blockIndex, _lines.Count, run.Rectangle));
                    metrics.Add(new() { Width = line.Start + line.WidthIncludingTrailingWhitespace, Height = advance });
                    _items?.Add(new(_lines.Count, -1));
                    _lines.Add(new(paragraph, line, position, blockIndex, advance, fragment));
                }
                catch { line.Dispose(); throw; }
                TextLineBreak next = line.GetTextLineBreak();
                continuation?.Dispose(); continuation = next;
                if (indented && position == source.Start)
                {
                    continuation = next?.CloneScope();
                    next?.Dispose();
                    cache = new TextRunCache();
                }
                position += line.Length;
                if (floating != null && line is PortableTextLine { IsLastFragment: true } floated)
                {
                    foreach (var placement in floated.SourceFloats.Span) floating.Add(placement);
                    source.AdvanceFloatingSegment(position, floated.FragmentContentHeight, floated.SourceFloats.Span);
                }
                if (exclusions != null && position < source.End && line is PortableTextLine { IsLastFragment: true } segment)
                    source.AdvanceExcludedSegment(position, segment.FragmentContentHeight);
            }
        }
        finally { continuation?.Dispose(); }
        return extentIndex;
    }

    private void FormatMarkers(FlowDocument document, double pixelsPerDip, TextFormatter formatter)
    {
        for (int index = 0; index < _entries.Count; ++index)
        {
            var entry = _entries[index];
            if (entry.MarkerList == null || entry.MarkerList.MarkerStyle == TextMarkerStyle.None) continue;
            int first = checked((int)_blocks[index].LineStart);
            int subtreeEnd = checked((int)_blocks[index].SubtreeEnd);
            int end = subtreeEnd < _blocks.Count ? checked((int)_blocks[subtreeEnd].LineStart) : _lines.Count;
            if (first == end) continue; // an item without text has no line that could carry the marker
            int low = 0, high = _objects.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (_objects[middle].BlockIndex <= index) low = middle + 1; else high = middle;
            }
            if (low < _objects.Count && _objects[low].BlockIndex < _lines[first].BlockIndex) continue; // the same before a control
            Paragraph paragraph = _lines[first].Paragraph;
            var properties = new LineProperties(paragraph, document,
                new TextProperties(paragraph, paragraph.StaticElementStart, false, false, pixelsPerDip), null);
            TextMarkerProperties marker = new MarkerProperties(entry.MarkerList, entry.MarkerIndex).GetTextMarkerProperties(properties);
            if (entry.MarkerList.MarkerStyle is TextMarkerStyle.Disc or TextMarkerStyle.Circle or TextMarkerStyle.Square or TextMarkerStyle.Box)
            {
                Typeface markerTypeface = marker.TextSource.GetTextRun(0).Properties.Typeface;
                if (!markerTypeface.TryGetGlyphTypeface(out GlyphTypeface face) || !face.Symbol)
                    throw new PlatformNotSupportedException("A source symbol-list marker requires its actual symbol face; ordinary-font fallback is not marker coverage.");
            }
            // Generated marker content is separate from document source positions.
            // Reuse WPF's marker source and actual font, never a substituted shape.
            TextLine line = formatter.FormatLine(marker.TextSource, 0, 0, new MarkerLineProperties(properties), null);
            try { _markers.Add(new((ListItem)entry.Element, line, first, marker.Offset)); }
            catch { line.Dispose(); throw; }
        }
    }

    private sealed class MarkerLineProperties(LineProperties source) : TextParagraphProperties
    {
        public override FlowDirection FlowDirection => source.FlowDirection;
        public override TextAlignment TextAlignment => TextAlignment.Left;
        public override double LineHeight => 0;
        public override bool FirstLineInParagraph => true;
        public override TextRunProperties DefaultTextRunProperties => source.DefaultTextRunProperties;
        public override TextWrapping TextWrapping => TextWrapping.NoWrap;
        public override TextMarkerProperties TextMarkerProperties => null;
        public override double Indent => 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var marker in _markers) marker.Line.Dispose();
        foreach (var line in _lines) line.Line.Dispose();
        foreach (var anchor in _anchors) anchor.Owner.Dispose();
        _anchors.Clear();
        _markers.Clear(); _lines.Clear(); _entries.Clear(); _blocks.Clear();
        _objects.Clear(); _items?.Clear();
        _hostedChildren.Clear(); _hostedOwners.Clear();
        _rows.Clear(); _cells.Clear(); _columns.Clear();
        _firstItems = _childStarts = _children = _siblingSlots = null;
    }
}
