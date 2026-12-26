using System;
using System.Collections.Generic;
using System.Numerics;
using ProGpuDrawingContext = global::ProGPU.Scene.DrawingContext;
using ProGpuRect = global::ProGPU.Scene.Rect;
using ProGpuRenderCommand = global::ProGPU.Scene.RenderCommand;
using ProGpuRenderCommandType = global::ProGPU.Scene.RenderCommandType;
using ProGpuVisual = global::ProGPU.Scene.Visual;

namespace System.Windows.Media.ProGPU.Composition;

/// <summary>
/// Opacity and opacity masks apply to what they cover as a whole: WPF draws it opaque into a layer and then the layer with the
/// opacity. The compositor multiplies the opacity into each draw, which is the same, and cheaper, as long as no two draws
/// overlap. This finds out whether they do, and which layer is needed. The layer itself is the input of an effect that does
/// nothing (a blur without a radius): the compositor captures it at the scale of the screen, keeps it while nothing in it
/// changes and applies opacity, mask and clip when it draws it.
/// </summary>
internal static class ProGpuOpacityGroup
{
    // More draws than this are taken to overlap; comparing each with each other would cost more than the layer.
    private const int MaximumCompared = 48;

    // 64 MB of pixels. Larger content (a long page scrolled in a half transparent list) keeps the opacity per draw.
    private const float MaximumPixels = 16f * 1024 * 1024;
    private const float MaximumSide = 8192f;

    internal static global::ProGPU.Scene.EffectBase CreateLayerEffect() => new global::ProGPU.Scene.BlurEffect(0f);

    /// <summary>A mask of one color is an opacity.</summary>
    internal static bool TryGetUniformMask(global::ProGPU.Vector.Brush? mask, out float alpha)
    {
        alpha = mask is global::ProGPU.Vector.SolidColorBrush solid ? Math.Clamp(solid.Color.W * solid.Opacity, 0f, 1f) : 1f;
        return mask is global::ProGPU.Vector.SolidColorBrush;
    }

    /// <summary>The layer for a visual and everything below it, in the visual's own coordinates; null when none is needed.</summary>
    internal static ProGpuRect? FindLayer(ProGpuRetainedDrawingVisual visual, double dpiScale)
    {
        var draws = new Draws();
        ProGpuRect? clip = visual.ClipBounds;
        ReadContent(visual, Matrix4x4.Identity, clip, ref draws, 0);
        return draws.GetLayer(visual.GetGlobalTransformMatrix(), dpiScale);
    }

    /// <summary>The layer for recorded commands, in the coordinates of the recording; null when none is needed.</summary>
    internal static ProGpuRect? FindLayer(ProGpuDrawingContext context, Matrix4x4 worldTransform, double dpiScale)
    {
        var draws = new Draws();
        ReadCommands(context.Commands.Count, context, null, Matrix4x4.Identity, null, ref draws, 0);
        return draws.GetLayer(worldTransform, dpiScale);
    }

    private static void ReadVisual(ProGpuVisual visual, Matrix4x4 parent, ProGpuRect? clip, ref Draws draws, int depth)
    {
        if (!visual.IsVisible || visual.Opacity <= 0f || draws.IsUnknown)
        {
            return;
        }

        if (visual is not ProGpuRetainedDrawingVisual || depth > 256)
        {
            draws.IsUnknown = true;
            return;
        }

        Matrix4x4 transform = visual.GetLocalTransform() * parent;
        clip = Clip(clip, visual.OuterClipBounds, parent);
        clip = Clip(clip, visual.ClipBounds, transform);
        if (visual.Effect is { } effect)
        {
            AddEffect(visual, effect, transform, clip, ref draws);
            return;
        }

        if (visual.CacheAsLayer)
        {
            draws.Add(Transform(new ProGpuRect(Vector2.Zero, visual.Size), transform), 0f, clip);
            return;
        }

        ReadContent((ProGpuRetainedDrawingVisual)visual, transform, clip, ref draws, depth);
    }

    private static void ReadContent(
        ProGpuRetainedDrawingVisual visual, Matrix4x4 transform, ProGpuRect? clip, ref Draws draws, int depth)
    {
        ReadCommands(visual.Context.Commands.Count, visual.Context, null, transform, clip, ref draws, depth);
        var children = visual.Children;
        for (int i = 0; i < children.Count && !draws.IsUnknown; i++)
        {
            ReadVisual(children[i], transform, clip, ref draws, depth + 1);
        }
    }

    private static void AddEffect(
        ProGpuVisual visual, global::ProGPU.Scene.EffectBase effect, Matrix4x4 transform, ProGpuRect? clip, ref Draws draws)
    {
        ProGpuRect content = visual.EffectContentBounds ?? new ProGpuRect(Vector2.Zero, visual.Size);
        switch (effect)
        {
            case global::ProGPU.Scene.BlurEffect blur:
                draws.Add(Transform(Inflate(content, blur.BlurRadius * 2f), transform), 0f, clip);
                break;
            case global::ProGPU.Scene.DropShadowEffect shadow:
                ProGpuRect shade = Inflate(content, MathF.Max(shadow.BlurRadiusX, shadow.BlurRadiusY) * 2f);
                draws.Add(Transform(new ProGpuRect(shade.Position + shadow.Offset, shade.Size), transform), 0f, clip);
                draws.Add(Transform(content, transform), 0f, clip);
                break;
            default:
                draws.IsUnknown = true;
                break;
        }
    }

    private static void ReadCommands(
        int count, ProGpuDrawingContext? context, global::ProGPU.Scene.GpuPicture? picture, Matrix4x4 transform,
        ProGpuRect? clip, ref Draws draws, int depth)
    {
        Stack<ProGpuRect?>? clips = null;
        for (int i = 0; i < count && !draws.IsUnknown; i++)
        {
            ProGpuRenderCommand command = context is not null ? context.Commands[i] : picture!.Commands[i];
            Matrix4x4 local = command.Transform == default ? Matrix4x4.Identity : command.Transform;
            Matrix4x4 active = local * transform;
            switch (command.Type)
            {
                case ProGpuRenderCommandType.PushClip:
                    (clips ??= new()).Push(clip);
                    // A scope for hit testing only clips nothing.
                    clip = command.IsImageHitTestScope ? clip : Clip(clip, command.Rect, active);
                    break;
                case ProGpuRenderCommandType.PushGeometryClip:
                    (clips ??= new()).Push(clip);
                    if (command.Path is { } path && path.TryGetBounds(out Vector2 low, out Vector2 high))
                    {
                        clip = Clip(clip, new ProGpuRect(low, high - low), active);
                    }

                    break;
                case ProGpuRenderCommandType.PopClip:
                case ProGpuRenderCommandType.PopGeometryClip:
                    clip = clips is { Count: > 0 } ? clips.Pop() : clip;
                    break;
                case ProGpuRenderCommandType.PushOpacity:
                case ProGpuRenderCommandType.PopOpacity:
                case ProGpuRenderCommandType.PushOpacityMask:
                case ProGpuRenderCommandType.PopOpacityMask:
                    break;
                case ProGpuRenderCommandType.DrawPicture:
                    if (command.UseGpuTransforms || depth > 256)
                    {
                        draws.IsUnknown = true;
                    }
                    else if (command.Picture is { } nested)
                    {
                        ReadCommands(nested.Commands.Length, null, nested, active, clip, ref draws, depth + 1);
                    }

                    break;
                case ProGpuRenderCommandType.DrawVisual:
                    if (command.Visual is { Effect: { } effect } embedded)
                    {
                        AddEffect(embedded, effect, embedded.GetLocalTransform() * active, clip, ref draws);
                    }
                    else
                    {
                        draws.IsUnknown = true;
                    }

                    break;
                default:
                    AddDraw(command, context is not null ? context : picture!, transform, active, clip, ref draws);
                    break;
            }
        }
    }

    private static void AddDraw(
        in ProGpuRenderCommand command, global::ProGPU.Scene.IRenderDataProvider provider, Matrix4x4 transform, Matrix4x4 active,
        ProGpuRect? clip, ref Draws draws)
    {
        bool isShape = command.Type is ProGpuRenderCommandType.DrawRect or ProGpuRenderCommandType.DrawRoundedRect or
            ProGpuRenderCommandType.DrawEllipse or ProGpuRenderCommandType.DrawCircle or ProGpuRenderCommandType.DrawPath;
        bool fills = IsSeen(command.Brush), strokes = IsSeen(command.Pen?.Brush);
        if (isShape && !fills && !strokes)
        {
            return;
        }

        if (command.Type is ProGpuRenderCommandType.DrawGlyphRun or ProGpuRenderCommandType.DrawHintedGlyphs)
        {
            if (!IsSeen(command.Brush))
            {
                return;
            }

            // The recorded box is that of the lines; ink may stand out of it.
            float ink = MathF.Max(2f, command.Rect.Height * 0.5f);
            if (!command.Rect.IsEmpty)
            {
                draws.Add(Transform(command.Rect, active), ink * MeasureScale(active), clip);
                return;
            }

            if (command.GlyphPositions is not { Length: > 0 } positions || command.FontSize <= 0f)
            {
                draws.IsUnknown = true;
                return;
            }

            Vector2 low = positions[0], high = positions[0];
            foreach (Vector2 position in positions)
            {
                low = Vector2.Min(low, position);
                high = Vector2.Max(high, position);
            }

            float size = command.FontSize;
            low += command.Position + new Vector2(0f, -0.8f * size);
            high += command.Position + new Vector2(0.4f * size, 0.2f * size);
            draws.Add(Transform(new ProGpuRect(low, high - low), active), 2f * size * MeasureScale(active), clip);
            return;
        }

        if (!ProGpuSceneBoundsReader.TryGetCommandBounds(command, provider, transform, out ProGpuRect bounds))
        {
            draws.IsUnknown |= !IsEmptyShape(command);
            return;
        }

        // The stroke lies over a half of its width of the fill.
        draws.Overlaps |= isShape && fills && strokes;
        // Joins of a path may stand out much further than half of the pen.
        float beyond = command.Type is ProGpuRenderCommandType.DrawPath or ProGpuRenderCommandType.DrawPolyline && command.Pen is { } pen
            ? MathF.Max(1f, pen.MiterLimit) * pen.Thickness * MeasureScale(active) : 1f;
        draws.Add(bounds, beyond, clip);
    }

    private static bool IsEmptyShape(in ProGpuRenderCommand command) => command.Type switch
    {
        ProGpuRenderCommandType.DrawRect or ProGpuRenderCommandType.DrawRoundedRect or ProGpuRenderCommandType.DrawTexture
            => command.Rect.IsEmpty,
        ProGpuRenderCommandType.DrawPath => command.Path is not { } path || !path.TryGetBounds(out _, out _),
        _ => false,
    };

    private static bool IsSeen(global::ProGPU.Vector.Brush? brush) => brush switch
    {
        null => false,
        global::ProGPU.Vector.SolidColorBrush solid => solid.Color.W > 0f,
        _ => true,
    };

    private static float MeasureScale(Matrix4x4 transform) => MathF.Max(
        MathF.Sqrt((transform.M11 * transform.M11) + (transform.M12 * transform.M12)),
        MathF.Sqrt((transform.M21 * transform.M21) + (transform.M22 * transform.M22)));

    private static ProGpuRect Inflate(ProGpuRect rect, float by) =>
        new(rect.X - by, rect.Y - by, rect.Width + (2f * by), rect.Height + (2f * by));

    private static ProGpuRect? Clip(ProGpuRect? clip, ProGpuRect? other, Matrix4x4 transform)
    {
        if (other is not { } value)
        {
            return clip;
        }

        ProGpuRect bounds = Transform(value, transform);
        return clip is { } current ? Intersect(current, bounds) : bounds;
    }

    private static ProGpuRect Intersect(ProGpuRect one, ProGpuRect other)
    {
        float left = MathF.Max(one.X, other.X), top = MathF.Max(one.Y, other.Y);
        return new ProGpuRect(left, top, MathF.Max(0f, MathF.Min(one.Right, other.Right) - left),
            MathF.Max(0f, MathF.Min(one.Bottom, other.Bottom) - top));
    }

    private static ProGpuRect Transform(ProGpuRect rect, Matrix4x4 transform)
    {
        Vector2 a = Vector2.Transform(new Vector2(rect.X, rect.Y), transform);
        Vector2 b = Vector2.Transform(new Vector2(rect.Right, rect.Y), transform);
        Vector2 c = Vector2.Transform(new Vector2(rect.X, rect.Bottom), transform);
        Vector2 d = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), transform);
        Vector2 low = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        return new ProGpuRect(low, Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d)) - low);
    }

    private struct Draws
    {
        private List<ProGpuRect>? _parts;
        private Vector2 _low;
        private Vector2 _high;
        private int _count;

        /// <summary>Something is drawn whose size is not known here (3D, video, a shader): the opacity stays per draw.</summary>
        public bool IsUnknown;

        public bool Overlaps;

        /// <param name="box">What is compared with the others.</param>
        /// <param name="beyond">How far it may reach over the box, for the size of the layer.</param>
        public void Add(ProGpuRect box, float beyond, ProGpuRect? clip)
        {
            if (!float.IsFinite(box.X) || !float.IsFinite(box.Y) || !float.IsFinite(box.Width) || !float.IsFinite(box.Height))
            {
                IsUnknown = true;
                return;
            }

            ProGpuRect all = Inflate(box, beyond);
            if (clip is { } limit)
            {
                all = Intersect(all, limit);
                box = Intersect(box, limit);
            }

            if (all.Width <= 0f || all.Height <= 0f)
            {
                return;
            }

            var low = new Vector2(all.X, all.Y);
            var high = new Vector2(all.Right, all.Bottom);
            _low = _count == 0 ? low : Vector2.Min(_low, low);
            _high = _count == 0 ? high : Vector2.Max(_high, high);
            _count++;
            if (Overlaps || box.Width <= 0f || box.Height <= 0f)
            {
                return;
            }

            _parts ??= [];
            Overlaps = _parts.Count >= MaximumCompared;
            // Neighbors that share an edge do not overlap.
            const float shared = 0.02f;
            for (int i = 0; i < _parts.Count && !Overlaps; i++)
            {
                ProGpuRect other = _parts[i];
                Overlaps = box.X + shared < other.Right && other.X + shared < box.Right &&
                    box.Y + shared < other.Bottom && other.Y + shared < box.Bottom;
            }

            _parts.Add(box);
        }

        // The layer begins and ends on whole pixels of the screen, so that drawing it does not blur text and edges.
        public readonly ProGpuRect? GetLayer(Matrix4x4 world, double dpiScale)
        {
            if (IsUnknown || !Overlaps || _count == 0)
            {
                return null;
            }

            float scale = dpiScale > 0 && double.IsFinite(dpiScale) ? (float)dpiScale : 1f;
            Vector2 low = _low, high = _high;
            Vector2 pixels = new(world.M11 * scale, world.M22 * scale);
            Vector2 origin = new(world.M41 * scale, world.M42 * scale);
            if (world.M12 == 0f && world.M21 == 0f && pixels.X > 0f && pixels.Y > 0f &&
                float.IsFinite(pixels.X) && float.IsFinite(pixels.Y) && float.IsFinite(origin.X) && float.IsFinite(origin.Y))
            {
                low = (Floor((low * pixels) + origin) - origin) / pixels;
                high = (Ceiling((high * pixels) + origin) - origin) / pixels;
            }
            else
            {
                low = Floor(low);
                high = Ceiling(high);
            }

            // The compositor captures at a scale in steps of an eighth and over a whole number of units, and draws the
            // capture over the size given here. Only a multiple of eight is whole in units and in pixels.
            Vector2 extent = Ceiling((high - low) / 8f) * 8f;
            Vector2 size = extent * MathF.Max(1f, MeasureScale(world)) * scale;
            return size.X <= MaximumSide && size.Y <= MaximumSide && size.X * size.Y <= MaximumPixels
                ? new ProGpuRect(low, extent)
                : null;
        }

        // A hundredth of a pixel is an error of the calculation, not content.
        private static Vector2 Floor(Vector2 value) => new(MathF.Floor(value.X + 0.01f), MathF.Floor(value.Y + 0.01f));

        private static Vector2 Ceiling(Vector2 value) => new(MathF.Ceiling(value.X - 0.01f), MathF.Ceiling(value.Y - 0.01f));
    }
}
