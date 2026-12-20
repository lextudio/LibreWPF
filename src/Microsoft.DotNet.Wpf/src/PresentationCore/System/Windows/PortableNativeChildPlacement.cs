// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using MS.Internal;
using ProGPU.Wpf.Interop;
using System.Windows.Media;

namespace System.Windows
{
    /// <summary>
    /// Where a native view placed over an element lies in the client area, and what its containers leave to be seen of it. On Windows the
    /// windows of the containers clip a child window; outside Windows the native view lies above everything the window draws, so the clips
    /// of the element and its ancestors are applied to it here, by their bounds.
    /// </summary>
    internal static class PortableNativeChildPlacement
    {
        // The clip of each visual is the one UIElement.ensureClip gives it in arrange: the layout clip (ClipToBounds, an element larger than
        // its slot, the viewport of a ScrollContentPresenter) intersected with the Clip property. It lies in the space of the visual's
        // content, which its transform and offset map into the parent.
        internal static bool TryGet(PresentationSource source, object target, double clientWidth, double clientHeight, out PortableRect bounds, out PortableRect visible)
        {
            bounds = visible = default;
            if (target is not UIElement element ||
                source.RootVisual is not Visual root ||
                source.CompositionTarget == null ||
                !element.IsVisible ||
                element.RenderSize is not { Width: > 0, Height: > 0 } size ||
                !(clientWidth > 0 && clientHeight > 0))
            {
                return false;
            }

            Rect seen = new Rect(size);
            Rect area = seen;
            Visual visual = element;
            while (true)
            {
                if (visual.VisualClip is Geometry clip)
                {
                    seen.Intersect(clip.Bounds);
                }

                if (ReferenceEquals(visual, root))
                {
                    break;
                }

                // A visual outside the tree of the root, or below a 3D one, is not placed in the window.
                if (visual.InternalVisualParent is not Visual parent)
                {
                    return false;
                }

                Matrix toParent = PointUtil.GetVisualTransform(visual);
                area = Rect.Transform(area, toParent);
                if (!seen.IsEmpty)
                {
                    seen = Rect.Transform(seen, toParent);
                }

                visual = parent;
            }

            Rect client = PointUtil.RootToClient(area, source);
            Rect shown = seen.IsEmpty ? Rect.Empty : PointUtil.RootToClient(seen, source);
            shown.Intersect(client);
            shown.Intersect(new Rect(0, 0, clientWidth, clientHeight));
            bounds = new PortableRect(client.X, client.Y, client.Width, client.Height);
            visible = shown.IsEmpty || shown.Width <= 0 || shown.Height <= 0
                ? new PortableRect(client.X, client.Y, 0, 0, isEmpty: true)
                : new PortableRect(shown.X, shown.Y, shown.Width, shown.Height);
            return true;
        }
    }
}
