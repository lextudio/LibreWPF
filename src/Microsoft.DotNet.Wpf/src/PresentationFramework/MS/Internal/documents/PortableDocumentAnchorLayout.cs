// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using MS.Internal.PtsHost;
using MS.Internal.TextFormatting;
using ProGPU.Wpf.Interop;

namespace MS.Internal.Documents;

// Generation-owned original child layouts. Source policy is resolved once; native
// width policy is invoked twice for the whole paragraph, not once per anchor.
internal sealed class PortableDocumentAnchorLayout : IDisposable
{
    internal sealed record Entry(PortableDocumentAnchorSource Source, MbpInfo Box,
        PortableFlowDocumentLayout Layout, Size OuterSize);
    internal sealed record Placement(Entry Child, Rect OuterBounds, Point ContentOrigin);
    internal sealed record PlacedBatch(IReadOnlyList<Placement> Children, PortableTextExclusionRequest Exclusions);
    // The native layout counts each line as an attempt, so this also limits the lines of a paragraph.
    internal const uint MaximumAttempts = 1U << 20;
    private IReadOnlyList<Entry> _entries;
    private readonly Paragraph _paragraph;
    private readonly uint _generation;
    private readonly IPortableAnchoredDocumentFlow _flow;
    private PortableDocumentAnchorLayout(Paragraph paragraph, uint generation, Entry[] entries, IPortableAnchoredDocumentFlow flow)
    { _paragraph = paragraph; _generation = generation; _entries = Array.AsReadOnly(entries); _flow = flow; }
    internal IReadOnlyList<Entry> Entries => _entries ?? throw new ObjectDisposedException(nameof(PortableDocumentAnchorLayout));

    internal PortableTextSourceFloat[] GetFloatingChildren(int start, int length)
    {
        ValidateFor(_paragraph);
        int end = checked(start + length);
        var children = new List<PortableTextSourceFloat>();
        foreach (var child in _entries)
        {
            if (child.Source.End <= start) continue;
            if (child.Source.Start >= end) break;
            if (child.Source.Start < start || child.Source.End > end)
                throw new InvalidOperationException("A floating child crossed its source hard segment.");
            PortableTextFloatAlignment alignment;
            if (child.Source.Anchor is Figure figure)
            {
                alignment = figure.HorizontalAnchor switch
                {
                    FigureHorizontalAnchor.ColumnLeft or FigureHorizontalAnchor.ContentLeft or FigureHorizontalAnchor.PageLeft => PortableTextFloatAlignment.Left,
                    FigureHorizontalAnchor.ColumnCenter or FigureHorizontalAnchor.ContentCenter or FigureHorizontalAnchor.PageCenter => PortableTextFloatAlignment.Center,
                    FigureHorizontalAnchor.ColumnRight or FigureHorizontalAnchor.ContentRight or FigureHorizontalAnchor.PageRight => PortableTextFloatAlignment.Right,
                    _ => throw new PlatformNotSupportedException("Unknown Figure horizontal reference.")
                };
            }
            else if (child.Source.Anchor is Floater floater)
                alignment = floater.HorizontalAlignment switch
                {
                    HorizontalAlignment.Left or HorizontalAlignment.Stretch => PortableTextFloatAlignment.Left,
                    HorizontalAlignment.Center => PortableTextFloatAlignment.Center,
                    HorizontalAlignment.Right => PortableTextFloatAlignment.Right,
                    _ => throw new PlatformNotSupportedException("Unknown Floater horizontal alignment.")
                };
            else throw new PlatformNotSupportedException("Unknown floating source child.");
            children.Add(new(child.Source.Start - start, child.Source.End - child.Source.Start,
                (float)child.OuterSize.Width, (float)child.OuterSize.Height, alignment));
        }
        return children.ToArray();
    }

    internal PlacedBatch RetainFloatingPlacements(IReadOnlyList<PortableTextFloatPlacement> native)
    {
        ValidateFor(_paragraph);
        if (native.Count != _entries.Count) throw new InvalidOperationException("Native floating placement lost source children.");
        var children = new Placement[native.Count];
        var exclusions = new PortableTextExclusion[native.Count];
        for (int i = 0; i < native.Count; i++)
        {
            var p = native[i]; var child = _entries[i]; var box = child.Box;
            if (p.Position != child.Source.Start || !float.IsFinite(p.Left) || !float.IsFinite(p.Top) ||
                !float.IsFinite(p.Right) || !float.IsFinite(p.Bottom) || p.Right <= p.Left || p.Bottom <= p.Top)
                throw new InvalidOperationException("Native floating placement changed source identity or returned invalid bounds.");
            children[i] = new(child, new(p.Left, p.Top, p.Right - p.Left, p.Bottom - p.Top),
                new(p.Left + box.Margin.Left + box.Border.Left + box.Padding.Left,
                    p.Top + box.Margin.Top + box.Border.Top + box.Padding.Top));
            exclusions[i] = new(p.Left, p.Top, p.Right, p.Bottom);
        }
        return new(Array.AsReadOnly(children), new(new PortableTextExclusionOptions(MaximumAttempts), exclusions));
    }

    internal void ValidateFor(Paragraph paragraph)
    {
        paragraph.Dispatcher.VerifyAccess();
        _ = Entries;
        if (!ReferenceEquals(paragraph, _paragraph) || paragraph.TextContainer.Generation != _generation)
            throw new InvalidOperationException("Anchored content does not belong to the current paragraph generation.");
    }

    // Only the parent's text stream skips these ranges. Their real content stays
    // in the owned child layouts and must be routed there for drawing/input.
    internal bool TryGetSourceRange(int position, out int start, out int end)
    {
        ValidateFor(_paragraph);
        int low = 0, high = _entries.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (_entries[middle].Source.Start <= position) low = middle + 1;
            else high = middle;
        }
        if (low > 0 && position < _entries[low - 1].Source.End)
        {
            var source = _entries[low - 1].Source;
            start = source.Start; end = source.End; return true;
        }
        start = end = 0; return false;
    }

    // Reference frames are paragraph-local and source-resolved in anchor order.
    // In particular, the caller supplies a Floater's actual line top; this method
    // must not substitute the Figure ParagraphTop default or a viewport guess.
    internal PlacedBatch Place(IReadOnlyList<PortableDocumentAnchorRectangle> frames, uint maximumAttempts)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ValidateFor(_paragraph);
        if (frames.Count != _entries.Count) throw new ArgumentException("Each source anchor requires one reference frame.", nameof(frames));
        if (maximumAttempts == 0 || maximumAttempts > 1U << 20)
            throw new ArgumentOutOfRangeException(nameof(maximumAttempts));
        var requests = new PortableDocumentAnchorRequest[_entries.Count];
        var results = new PortableDocumentAnchorRectangle[_entries.Count];
        for (int i = 0; i < requests.Length; ++i)
        {
            var child = _entries[i]; var frame = frames[i];
            PortableDocumentAnchorAlignment alignment;
            bool delay = true;
            if (child.Source.Anchor is Figure figure)
            {
                alignment = figure.HorizontalAnchor switch
                {
                    FigureHorizontalAnchor.ColumnLeft or FigureHorizontalAnchor.ContentLeft or FigureHorizontalAnchor.PageLeft => PortableDocumentAnchorAlignment.Left,
                    FigureHorizontalAnchor.ColumnCenter or FigureHorizontalAnchor.ContentCenter or FigureHorizontalAnchor.PageCenter => PortableDocumentAnchorAlignment.Center,
                    FigureHorizontalAnchor.ColumnRight or FigureHorizontalAnchor.ContentRight or FigureHorizontalAnchor.PageRight => PortableDocumentAnchorAlignment.Right,
                    _ => throw new PlatformNotSupportedException("Unknown Figure horizontal reference.")
                };
                delay = figure.CanDelayPlacement;
            }
            else if (child.Source.Anchor is Floater floater)
                alignment = floater.HorizontalAlignment switch
                {
                    HorizontalAlignment.Left or HorizontalAlignment.Stretch => PortableDocumentAnchorAlignment.Left,
                    HorizontalAlignment.Center => PortableDocumentAnchorAlignment.Center,
                    HorizontalAlignment.Right => PortableDocumentAnchorAlignment.Right,
                    _ => throw new PlatformNotSupportedException("Unknown Floater horizontal alignment.")
                };
            else throw new PlatformNotSupportedException("Unknown source anchor.");
            requests[i] = new() { Left = frame.Left, Top = frame.Top, Right = frame.Right, Bottom = frame.Bottom,
                Width = (float)child.OuterSize.Width, Height = (float)child.OuterSize.Height,
                Alignment = alignment, AllowDelay = delay ? 1U : 0U, MaximumAttempts = maximumAttempts };
        }
        _flow.PlaceAnchors(requests, ReadOnlySpan<PortableDocumentAnchorRectangle>.Empty, results);
        ValidateFor(_paragraph);
        var placements = new Placement[results.Length];
        var exclusions = new PortableTextExclusion[results.Length];
        for (int i = 0; i < results.Length; ++i)
        {
            var rectangle = results[i]; var child = _entries[i]; var box = child.Box;
            placements[i] = new(child, new(rectangle.Left, rectangle.Top, rectangle.Right - rectangle.Left, rectangle.Bottom - rectangle.Top),
                new(rectangle.Left + box.Margin.Left + box.Border.Left + box.Padding.Left,
                    rectangle.Top + box.Margin.Top + box.Border.Top + box.Padding.Top));
            exclusions[i] = new(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
        }
        return new(Array.AsReadOnly(placements), new(new PortableTextExclusionOptions(maximumAttempts), exclusions));
    }

    // The outer width, or NaN. The column is the only frame of reference here, also for lengths in parts of the content or of the page.
    private static double GetFixedWidth(AnchoredBlock anchor, double columnWidth)
    {
        if (anchor is Floater floater) return floater.Width;
        FigureLength width = ((Figure)anchor).Width;
        return width.IsAuto ? double.NaN : width.IsAbsolute ? width.Value : width.Value * columnWidth;
    }

    internal static PortableDocumentAnchorLayout Create(FlowDocument document, Paragraph paragraph,
        double availableWidth, double pixelsPerDip, TextFormattingMode formattingMode)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(paragraph);
        paragraph.Dispatcher.VerifyAccess();
        if (!ReferenceEquals(paragraph.TextContainer, document.TextContainer))
            throw new InvalidOperationException("Anchors must retain the original source document.");
        if (!double.IsFinite(availableWidth) || availableWidth <= 0 || availableWidth > float.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(availableWidth));
        if (!double.IsFinite(pixelsPerDip) || pixelsPerDip <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelsPerDip));
        if (PortableWpfRuntime.GetMediaBackendAndFreeze() != PortableWpfMediaBackend.Portable ||
            !PortableWpfServiceRegistry.TryGetDocumentFlow(out var flow) || flow is not IPortableAnchoredDocumentFlow sizing)
            throw new PlatformNotSupportedException("Automatic anchors require the native document sizing service.");
        uint generation = document.TextContainer.Generation;
        var sources = PortableDocumentAnchorSource.Collect(paragraph);
        if (sources.Count == 0) return new(paragraph, generation, Array.Empty<Entry>(), sizing);
        var requests = new PortableDocumentAnchorWidthRequest[sources.Count];
        var widths = new PortableDocumentAnchorWidthResult[sources.Count];
        var boxes = new MbpInfo[sources.Count];
        var layouts = new PortableFlowDocumentLayout[sources.Count];
        // Validate every policy before formatting any child. Non-auto FigureLength
        // needs its parent's actual reference frames, not this local width.
        for (int i = 0; i < sources.Count; ++i)
        {
            AnchoredBlock anchor = sources[i].Anchor;
            double fixedWidth = GetFixedWidth(anchor, availableWidth);
            var box = boxes[i] = MbpInfo.FromElement(anchor, pixelsPerDip);
            double horizontal = box.Margin.Left + box.Border.Left + box.Padding.Left +
                box.Margin.Right + box.Border.Right + box.Padding.Right;
            requests[i] = new() { AvailableWidth = (float)availableWidth, HorizontalInsets = (float)horizontal,
                SpecifiedWidth = double.IsNaN(fixedWidth) ? 0 : (float)fixedWidth,
                Mode = !double.IsNaN(fixedWidth) ? PortableDocumentAnchorWidthMode.Fixed :
                    anchor is Floater { HorizontalAlignment: HorizontalAlignment.Stretch }
                    ? PortableDocumentAnchorWidthMode.Fill : PortableDocumentAnchorWidthMode.FitContent };
        }
        sizing.ResolveAnchorWidths(requests, widths);
        try
        {
            for (int i = 0; i < sources.Count; ++i)
            {
                layouts[i] = PortableFlowDocumentLayout.CreateAnchored(document, sources[i].Anchor,
                    Math.Max(1, widths[i].ContentWidth), pixelsPerDip, formattingMode);
                requests[i].MeasuredWidth = (float)layouts[i].MeasuredContentWidth.Value;
                requests[i].HasMeasurement = 1;
            }
            sizing.ResolveAnchorWidths(requests, widths);
            for (int i = 0; i < sources.Count; ++i)
                if (widths[i].RequiresRemeasure != 0)
                {
                    var previous = layouts[i];
                    layouts[i] = PortableFlowDocumentLayout.CreateAnchored(document, sources[i].Anchor,
                        Math.Max(1, widths[i].ContentWidth), pixelsPerDip, formattingMode);
                    previous.Dispose();
                }
            if (generation != document.TextContainer.Generation)
                throw new InvalidOperationException("Source changed during anchored child measurement.");
            var entries = new Entry[sources.Count];
            for (int i = 0; i < entries.Length; ++i)
            {
                var box = boxes[i];
                double vertical = box.Margin.Top + box.Border.Top + box.Padding.Top +
                    box.Margin.Bottom + box.Border.Bottom + box.Padding.Bottom;
                double height = layouts[i].Size.Height;
                if (sources[i].Anchor is Figure { Height.IsAbsolute: true } figure) height = Math.Max(height, figure.Height.Value - vertical);
                // The native placement needs a size, which an empty block without padding does not have, and one that fits into the paragraph. Margins
                // and padding that are wider than that overflow. The line has a width in whole ideal units, which can be a little less.
                entries[i] = new(sources[i], box, layouts[i],
                    new(Math.Clamp(widths[i].OuterWidth, 1, Math.Max(1, availableWidth - 0.01)), Math.Max(1, height + vertical)));
            }
            return new(paragraph, generation, entries, sizing);
        }
        catch
        {
            foreach (var layout in layouts) layout?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_entries == null) return;
        var entries = _entries;
        _entries = null;
        foreach (var entry in entries) entry.Layout.Dispose();
    }
}
