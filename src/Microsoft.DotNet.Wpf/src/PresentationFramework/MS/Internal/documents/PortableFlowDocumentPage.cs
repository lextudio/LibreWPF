// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using ProGPU.Wpf.Interop;

namespace MS.Internal.Documents;

// A real DocumentPage consumed by the existing DocumentPageView/TextView wrapper.
// Borrows one immutable source generation; only the paginator disposes its lines.
internal sealed class PortableFlowDocumentPage : DocumentPage, IServiceProvider
{
    internal PortableFlowDocumentPaginator Owner { get; }
    internal PortableFlowDocumentLayout Layout { get; }
    internal int Number { get; }
    internal int FirstUnit { get; }
    internal int EndUnit { get; }
    internal int FirstLine { get; }
    internal int EndLine { get; }
    internal bool IsDisposed { get; private set; }
    internal bool IsValid => !IsDisposed && Owner.LayoutValid && ReferenceEquals(Layout, Owner.Layout);
    internal PortableFlowDocumentTextView TextView { get; }
    internal TextSegment TextSegment => new(
        Owner.Document.TextContainer.CreatePointerAtOffset(Owner.PageStartOffset(Number), LogicalDirection.Forward),
        Owner.Document.TextContainer.CreatePointerAtOffset(Owner.PageStartOffset(Number + 1), LogicalDirection.Backward), true);
    internal UIElement RenderScope
    {
        get
        {
            Visual current = Visual;
            while (current != null && current is not UIElement) current = VisualTreeHelper.GetParent(current) as Visual;
            return current as UIElement;
        }
    }
    private readonly int[] _columnStarts;
    private readonly uint[] _columns;
    internal PortableFlowDocumentPage(PortableFlowDocumentPaginator owner, int number) : base(null)
    {
        Owner = owner; Number = number; Layout = owner.Layout;
        FirstUnit = owner.PageStarts[number]; EndUnit = owner.PageStarts[number + 1];
        if (FirstUnit < EndUnit) { FirstLine = owner.Units[FirstUnit].LineStart; EndLine = owner.Units[EndUnit - 1].LineEnd; }
        var starts = new List<int>(); var columns = new List<uint>();
        for (int index = FirstUnit; index < EndUnit; ++index)
            if (index == FirstUnit || owner.Positions[index].Column != owner.Positions[index - 1].Column)
            { starts.Add(index); columns.Add(owner.Positions[index].Column); }
        starts.Add(EndUnit); _columnStarts = starts.ToArray(); _columns = columns.ToArray();
        SetSize(owner.ActualPageSize); SetBleedBox(new Rect(Size));
        SetContentBox(new(owner.Padding.Left, owner.Padding.Top,
            Size.Width - owner.Padding.Left - owner.Padding.Right, Size.Height - owner.Padding.Top - owner.Padding.Bottom));
        TextView = new(null, owner.Document, this);
        var visual = new PageVisual(this);
        SetVisual(visual);
        Draw(visual);
        AttachChildren(visual);
    }

    private static void PushBottomClip(DrawingContext drawing, double bottom)
    {
        var clip = new RectangleGeometry(new(-1e6, -1e6, 2e6, 1e6 + bottom));
        clip.Freeze();
        drawing.PushClip(clip);
    }

    // The source controls of this page. A control has one parent, so it leaves the visual that showed it before.
    private void AttachChildren(PageVisual visual)
    {
        for (int index = 0; index < Layout.HostedChildren.Count; ++index)
        {
            var embedded = Layout.HostedChildren[index];
            int unit = embedded.LineIndex >= 0 ? Owner.FindUnit(embedded.LineIndex) : Owner.BlockUnits[embedded.BlockIndex];
            if (unit == Owner.Units.Length) continue;
            double top = Layout.HostedChildBounds(index).Top;
            while (unit + 1 < Owner.Units.Length && Owner.Units[unit + 1].IsContinuation && Owner.Units[unit + 1].Top <= top) ++unit;
            if (unit < FirstUnit || unit >= EndUnit) continue;
            if (embedded.LineIndex < 0 && Layout.HostedChildBounds(index).Height <= 0) continue;
            if (VisualTreeHelper.GetParent(embedded.Child) is ContainerVisual previous) previous.Children.Remove(embedded.Child);
            visual.Children.Add(embedded.Child);
            Rect bounds = Layout.HostedChildBounds(index);
            bounds.Offset(UnitOffset(unit));
            embedded.Child.Arrange(bounds);
        }
    }
    internal PortableDocumentLinePosition Position(int index)
    {
        Vector offset = UnitOffset(Owner.FindUnit(index));
        var position = Layout.Positions[index];
        return new() { X = position.X + offset.X, Y = position.Y + offset.Y };
    }
    internal double ColumnOffset(int index) => Owner.Positions[Owner.FindUnit(index)].Column * (Owner.ColumnWidth + Owner.ColumnGap);
    /// <summary>From the layout without pages to this page.</summary>
    internal Vector UnitOffset(int unit)
    {
        var position = Owner.Positions[unit];
        return new(Owner.Padding.Left + position.Column * (Owner.ColumnWidth + Owner.ColumnGap),
            Owner.Padding.Top + position.Y - Owner.Units[unit].Top);
    }
    internal bool ContainsBlock(int block) => Owner.BlockUnits[block] >= FirstUnit && Owner.BlockUnits[block] < EndUnit;
    internal Vector BlockOffset(int block) => UnitOffset(Owner.BlockUnits[block]);
    /// <summary>The nearest point of the layout without pages that is on this page.</summary>
    internal Point ToLayoutPoint(Point point, out bool isInside)
    {
        FindColumn(point, out int first, out int end);
        isInside = false;
        if (first == end) return point;
        Point result = point - UnitOffset(first);
        double top = Owner.Units[first].Top, bottom = Owner.Units[end - 1].Bottom;
        isInside = result.Y >= top && result.Y < bottom;
        return new(result.X, Math.Clamp(result.Y, top, Math.Max(top, Math.BitDecrement(bottom))));
    }
    internal bool Contains(ITextPointer position)
    {
        int start = Owner.PageStartOffset(Number), end = Owner.PageStartOffset(Number + 1);
        return position.Offset >= start && position.Offset <= end &&
            (position.Offset != start || Number == 0 || position.LogicalDirection == LogicalDirection.Forward) &&
            (position.Offset != end || Number + 1 == Owner.PageCount || position.LogicalDirection == LogicalDirection.Backward);
    }
    internal void PointLineRange(Point point, out int first, out int end)
    {
        FindColumn(point, out first, out end);
        if (first == end) return;
        (first, end) = (Owner.Units[first].LineStart, Owner.Units[end - 1].LineEnd);
    }
    private void FindColumn(Point point, out int first, out int end)
    {
        first = FirstUnit; end = EndUnit;
        if (_columns.Length == 0) return;
        int nearest = 0; double distance = double.PositiveInfinity;
        for (int i = 0; i < _columns.Length; ++i)
        {
            double x = Owner.Padding.Left + _columns[i] * (Owner.ColumnWidth + Owner.ColumnGap);
            double dx = point.X < x ? x - point.X : Math.Max(0, point.X - x - Owner.ColumnWidth);
            if (dx < distance) { distance = dx; nearest = i; }
        }
        first = _columnStarts[nearest]; end = _columnStarts[nearest + 1];
    }

    private void Draw(PageVisual visual)
    {
        using var drawing = visual.RenderOpen();
        drawing.DrawRectangle(Owner.Document.Background ?? Brushes.Transparent, null, new Rect(Size));
        var blocks = Layout.BlockDescriptors;
        for (int fragment = 0; fragment < _columns.Length; ++fragment)
        {
            int first = _columnStarts[fragment], end = _columnStarts[fragment + 1];
            var clip = new RectangleGeometry(new(Owner.Padding.Left + _columns[fragment] * (Owner.ColumnWidth + Owner.ColumnGap),
                ContentBox.Top, Owner.ColumnWidth, ContentBox.Height)); clip.Freeze();
            drawing.PushClip(clip);
            Vector offset = UnitOffset(first);
            var transform = new TranslateTransform(offset.X, offset.Y); transform.Freeze();
            drawing.PushTransform(transform);
            // Collect only this fragment's blocks and their ancestors.
            // Preorder index sorting preserves parent-before-child paint order.
            var visited = new HashSet<int>(); var visibleBlocks = new List<int>();
            for (int unit = first; unit < end; ++unit)
            {
                int index = Owner.Units[unit].Block;
                if (Layout.IsHorizontalRow(index))
                    for (int inner = index + 1; inner < blocks[index].SubtreeEnd; ++inner) visibleBlocks.Add(inner);
                while (index != 0 && visited.Add(index))
                { visibleBlocks.Add(index); index = checked((int)blocks[index].ParentIndex); }
            }
            visibleBlocks.Sort();
            // A row or paragraph that is higher than the page goes on in the next column.
            bool isCut = end < Owner.Units.Length && Owner.Units[end].IsContinuation;
            if (isCut) PushBottomClip(drawing, Owner.Units[end - 1].Bottom);
            foreach (int index in visibleBlocks)
            {
                // The box of a block that goes on in the next column ends with its last line here. Its start, if it is in an earlier column, is
                // above the clip.
                int next = checked((int)blocks[index].SubtreeEnd);
                bool continues = (next < blocks.Length ? Owner.BlockUnits[next] : Owner.Units.Length) > end;
                if (continues) PushBottomClip(drawing, Owner.Units[end - 1].Bottom);
                PortableFlowDocumentVisual.DrawBlock(drawing, Layout.Blocks[index], Layout.Boxes[index]);
                if (continues) drawing.Pop();
            }
            int rowStart = first;
            while (Owner.Units[rowStart].IsContinuation) --rowStart;
            int firstLine = Owner.Units[rowStart].LineStart, endLine = Owner.Units[end - 1].LineEnd;
            for (int index = firstLine; index < endLine; ++index)
            {
                var p = Layout.Positions[index];
                Layout.Lines[index].Line.Draw(drawing, new Point(p.X, p.Y), InvertAxes.None);
            }
            int low = 0, high = Layout.Markers.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (Layout.Markers[middle].TargetLine < firstLine) low = middle + 1; else high = middle;
            }
            for (int index = low; index < Layout.Markers.Count && Layout.Markers[index].TargetLine < endLine; ++index)
                Layout.Markers[index].Line.Draw(drawing, Layout.MarkerPosition(Layout.Markers[index]), InvertAxes.None);
            foreach (var anchor in Layout.Anchors)
                if (Owner.EndUnit(anchor.BlockIndex) > first && Owner.BlockUnits[anchor.BlockIndex] < end)
                    PortableFlowDocumentVisual.DrawAnchor(drawing, Layout, anchor, 0);
            if (isCut) drawing.Pop();
            drawing.Pop(); drawing.Pop();
        }
        if (Owner.Document.ColumnRuleBrush != null && Owner.Document.ColumnRuleWidth > 0)
            for (int column = 1; column < Owner.Columns; ++column)
            {
                double x = Owner.Padding.Left + column * (Owner.ColumnWidth + Owner.ColumnGap) - Owner.ColumnGap * 0.5;
                drawing.DrawRectangle(Owner.Document.ColumnRuleBrush, null,
                    new Rect(x - Owner.Document.ColumnRuleWidth * 0.5, ContentBox.Top, Owner.Document.ColumnRuleWidth, ContentBox.Height));
            }
    }
    object IServiceProvider.GetService(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type == typeof(ITextView) ? TextView : null;
    }
    public override void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        if (Visual is DrawingVisual drawing)
        {
            drawing.Children.Clear();
            using (drawing.RenderOpen()) { }
        }
        base.Dispose();
    }

    private sealed class PageVisual(PortableFlowDocumentPage page) : DrawingVisual, IContentHost
    {
        IInputElement IContentHost.InputHitTest(Point point)
        {
            if (!page.IsValid) return null;
            return page.TextView.GetTextPositionFromPoint(point, false)?.CreateStaticPointer().Parent as IInputElement;
        }
        ReadOnlyCollection<Rect> IContentHost.GetRectangles(ContentElement child)
        {
            ArgumentNullException.ThrowIfNull(child);
            if (!page.IsValid) return ReadOnlyCollection<Rect>.Empty;
            if (ReferenceEquals(child, page.Owner.Document)) return new(new[] { page.ContentBox });
            if (child is not TextElement element || !ReferenceEquals(element.TextContainer, page.Owner.Document.TextContainer))
                throw new ArgumentException("Content belongs to another document.", nameof(child));
            return page.TextView.GetDocumentRectangles(element.ContentStart, element.ContentEnd, false);
        }
        IEnumerator<IInputElement> IContentHost.HostedElements => Elements().GetEnumerator();
        private IEnumerable<IInputElement> Elements()
        {
            if (!page.IsValid) yield break;
            var segment = page.TextSegment;
            var position = segment.Start.CreatePointer();
            // A continuation can begin inside a Run/Hyperlink/Paragraph. Its
            // already-open source ancestors are hosted here too, even though
            // their ElementStart edges belong to an earlier page.
            var ancestors = new Stack<IInputElement>();
            for (DependencyObject parent = position.CreateStaticPointer().Parent; parent is TextElement element; parent = element.Parent)
                ancestors.Push(element);
            while (ancestors.Count != 0) yield return ancestors.Pop();
            while (position.CompareTo(segment.End) < 0)
            {
                if (position.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart &&
                    position.GetAdjacentElement(LogicalDirection.Forward) is IInputElement element) yield return element;
                else if (position.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.EmbeddedElement &&
                    position.GetAdjacentElement(LogicalDirection.Forward) is IInputElement child) yield return child;
                if (!position.MoveToNextContextPosition(LogicalDirection.Forward)) yield break;
            }
        }
        void IContentHost.OnChildDesiredSizeChanged(UIElement child)
        {
            // The measure pass of the layout itself already uses the new size.
            if (page.IsValid && ReferenceEquals(VisualTreeHelper.GetParent(child), this))
                ((IFlowDocumentFormatter)page.Owner).OnContentInvalidated(true);
        }
    }
}
