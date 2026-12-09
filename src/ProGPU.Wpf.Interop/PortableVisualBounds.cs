namespace ProGPU.Wpf.Interop;

public interface IPortableVisualBoundsSource
{
    bool TryGetPortableVisualBounds(out PortableVisualBounds bounds);
}

public sealed class PortableVisualBounds
{
    public bool HasContentBounds { get; set; }

    public PortableRect ContentBounds { get; set; } = PortableRect.Empty;

    public bool HasDescendantBounds { get; set; }

    public PortableRect DescendantBounds { get; set; } = PortableRect.Empty;

    /// <summary>
    /// The subgraph's bounds in the visual's outer space: <see cref="DescendantBounds"/> with the visual's own effect, clip,
    /// transform, offset and scroll clip applied, as WPF's <c>Visual.CalculateSubgraphBoundsOuterSpace</c>. A VisualBrush's
    /// content lives in this space (WPF <c>VisualBrush.GetContentBounds</c>), because the brush draws its root with that
    /// state.
    /// </summary>
    public bool HasOuterSpaceBounds { get; set; }

    public PortableRect OuterSpaceBounds { get; set; } = PortableRect.Empty;
}
