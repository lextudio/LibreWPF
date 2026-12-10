using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// The current picture of a video, opaque BGRA pixels in memory, as a texture of each graphics device that draws it. A texture is filled when it is
/// drawn, so pictures that are never shown are not uploaded.
/// </summary>
internal sealed class VideoFrameTexture : IProGpuContextTextureLeaseSource, IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<WgpuContext, Upload> _uploads = [];
    private byte[] _pixels = [];
    private bool _isDisposed;

    internal int Width { get; private set; }

    internal int Height { get; private set; }

    /// <summary>0 as long as there is no picture.</summary>
    internal ulong Version { get; private set; }

    /// <summary>Copies a picture whose rows are <paramref name="stride"/> bytes apart.</summary>
    internal void Update(ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        int row = checked(width * 4);
        lock (_lock)
        {
            int size = checked(row * height);
            if (_pixels.Length != size)
            {
                _pixels = new byte[size];
            }

            for (int y = 0; y < height; y++)
            {
                pixels.Slice(y * stride, row).CopyTo(_pixels.AsSpan(y * row));
            }

            (Width, Height) = (width, height);
            Version++;
        }
    }

    public bool TryGetGpuTexture(WgpuContext requiredContext, out GpuTexture texture)
    {
        texture = null!;
        return GetSource(requiredContext) is { } source && source.TryGetGpuTexture(out texture);
    }

    public bool TryAcquireGpuTextureLease(WgpuContext requiredContext, out IProGpuTextureLease lease)
    {
        lease = null!;
        return GetSource(requiredContext) is { } source && source.TryAcquireGpuTextureLease(out lease);
    }

    // Only the consumer knows the device.
    public bool TryGetGpuTexture(out GpuTexture texture)
    {
        texture = null!;
        return false;
    }

    public bool TryAcquireGpuTextureLease(out IProGpuTextureLease lease)
    {
        lease = null!;
        return false;
    }

    private SharedGpuTextureSource? GetSource(WgpuContext context)
    {
        lock (context.RenderLock)
        {
            lock (_lock)
            {
                if (_isDisposed || Version == 0)
                {
                    return null;
                }

                if (!_uploads.TryGetValue(context, out Upload? upload) || upload.Texture.IsDisposed || upload.Texture.Width != Width || upload.Texture.Height != Height)
                {
                    upload?.Source.Dispose(); // what still draws it has a lease
                    var texture = new GpuTexture(
                        context, (uint)Width, (uint)Height, TextureFormat.Bgra8Unorm,
                        TextureUsage.CopyDst | TextureUsage.CopySrc | TextureUsage.TextureBinding, "Video frame"); // an effect may copy it
                    _uploads[context] = upload = new Upload(texture, new SharedGpuTextureSource(texture));
                }

                if (upload.Version != Version)
                {
                    upload.Texture.WritePixels<byte>(_pixels);
                    upload.Version = Version;
                }

                return upload.Source;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _isDisposed = true;
            foreach (Upload upload in _uploads.Values)
            {
                upload.Source.Dispose();
            }

            _uploads.Clear();
        }
    }

    private sealed record Upload(GpuTexture Texture, SharedGpuTextureSource Source)
    {
        public ulong Version { get; set; }
    }
}
