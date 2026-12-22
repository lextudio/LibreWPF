// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Windows.Media;
using System.Windows.Media.TextFormatting;

namespace MS.Internal.TextFormatting;

internal sealed partial class PortableTextLine
{
    // The modifiers that are open where the paragraph starts.
    private TextModifierScope StartScope { get; init; }

    // The run cache of the client that the properties of the runs came from, and its version then.
    private TextRunCacheImp RunCache { get; init; }
    private int RunCacheVersion { get; init; }

    // A line break keeps the formatted paragraph, so that the next line has the same breaks and glyphs. Line Services keeps no run
    // properties in it: they come from the run cache of the client again. A client that changes a brush invalidates that cache and draws its
    // lines with the line breaks that it has (TextBlock.OnRender), so the brushes and decorations must be those of the runs as they are now.
    private SourceStyle[] GetCurrentStyles(FormatSettings settings)
    {
        // A client without a cache formats its lines at one go.
        if (settings.RunCache.IsLocal || settings.RunCache == RunCache && settings.RunCache.Version == RunCacheVersion) return _styles;

        var segments = new List<(int End, TextRunProperties Properties)>();
        var scope = StartScope;
        int length = 0;
        foreach (var run in _runs) length += run.Length;
        bool isChanged = false;
        int old = 0, oldEnd = _runs.Count == 0 ? 0 : _runs[0].Length;
        for (int offset = 0, position = 0; offset < length && position < _text.Length;)
        {
            settings.FetchTextRun(_paragraphStart + offset, _paragraphStart, out TextRun run, out int runLength);
            if (runLength <= 0) return _styles;
            while (offset >= oldEnd) oldEnd += _runs[++old].Length;
            isChanged |= run != _runs[old].Value;
            offset += Math.Min(runLength, length - offset);
            switch (run)
            {
                case TextModifier modifier:
                    scope = new TextModifierScope(scope, modifier, _paragraphStart + offset - runLength);
                    break;
                case TextEndOfSegment:
                    if (scope == null) return _styles;
                    scope = scope.ParentScope;
                    break;
                case TextHidden:
                    break;
                case TextCharacters or TextEmbeddedObject:
                    var properties = scope == null ? run.Properties : scope.ModifyProperties(run.Properties);
                    if (properties == null) return _styles;
                    position += run is TextEmbeddedObject ? 1 : runLength;
                    segments.Add((position, properties));
                    break;
                default:
                    return _styles; // the text has changed: the client must format it anew
            }
        }
        if (!isChanged) return _styles;

        var paragraphDecorations = settings.Pap.TextDecorations is { Count: > 0 } decorations ? decorations : null;
        var styles = new List<SourceStyle>(_styles.Length);
        int next = 0;
        foreach (SourceStyle style in _styles)
        {
            for (int start = style.Start; start < style.End;)
            {
                while (next < segments.Count && segments[next].End <= start) next++;
                if (next == segments.Count) return _styles;
                int end = Math.Min(style.End, segments[next].End);
                var properties = segments[next].Properties;
                // Another font needs another layout, which the client asks for itself.
                if (!properties.Typeface.Equals(style.Properties.Typeface) || properties.FontRenderingEmSize != style.Properties.FontRenderingEmSize)
                    properties = style.Properties;
                styles.Add(style with
                {
                    Start = start,
                    End = end,
                    Properties = properties,
                    ParagraphDecorations = paragraphDecorations,
                    ParagraphBrush = paragraphDecorations == null ? null : settings.Pap.DefaultTextDecorationsBrush,
                    // A selection, for one, divides a run. The paragraph was formatted with the whole.
                    IsPart = style.IsPart || start != style.Start,
                });
                start = end;
            }
        }
        return styles.ToArray();
    }
}
