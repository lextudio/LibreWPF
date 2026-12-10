using System.IO;
using ProGPU.Backend;
using ProGPU.Wpf.Interop;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

/// <summary>Opens a video with the player of macOS, and hands pictures to the graphics device.</summary>
public sealed class VideoPlaybackTests
{
    // Nothing is decoded here: AVPlayer gets ready only while the main thread runs the run loop of the system, as an application does.
    [Fact]
    public void AVideoIsOpenedWithItsUprightSize()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        string path = Path.Combine(Path.GetTempPath(), $"video é {Guid.NewGuid():N}.mp4");
        File.WriteAllBytes(path, Convert.FromBase64String(Video));
        try
        {
            using var video = Assert.IsAssignableFrom<IPortableVideoPlayback>(new AppleAudioPlaybackService().Open(path));
            Assert.Equal(2, video.Duration.TotalSeconds, 2);
            Assert.False(video.HasAudio);
            Assert.Equal((48, 64), (video.NaturalWidth, video.NaturalHeight)); // stored as 64 x 48 with a rotation
            Assert.False(video.IsPlaying);
            Assert.False(video.UpdateFrame());
            Assert.False(video.TryGetPortableMediaPlayerFrame(out _));
            video.Position = TimeSpan.FromSeconds(1.5);
            Assert.Equal(1.5, video.Position.TotalSeconds, 2);
            video.Play();
            Assert.True(video.IsPlaying);
            video.Pause();
            Assert.False(video.IsPlaying);
            video.Dispose();
            Assert.Throws<ObjectDisposedException>(() => video.Play());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void APictureIsUploadedForTheDeviceThatDrawsIt()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var frame = new VideoFrameTexture();
        Assert.False(frame.TryAcquireGpuTextureLease(context, out _));
        frame.Update([1, 2, 3, 255, 4, 5, 6, 255, 0, 0, 0, 0, 7, 8, 9, 255, 10, 11, 12, 255], 2, 2, 12);
        Assert.True(frame.TryAcquireGpuTextureLease(context, out IProGpuTextureLease lease));
        GpuTexture texture = lease.Texture;
        Assert.Equal([1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255], texture.ReadPixels());

        // The next picture of the same size takes the place of the old one.
        frame.Update(new byte[16], 2, 2, 8);
        Assert.True(frame.TryGetGpuTexture(context, out GpuTexture next));
        Assert.Same(texture, next);
        Assert.Equal(new byte[16], texture.ReadPixels());

        // A texture stays as long as something draws it.
        frame.Update(new byte[4], 1, 1, 4);
        Assert.True(frame.TryGetGpuTexture(context, out next));
        Assert.NotSame(texture, next);
        Assert.False(texture.IsDisposed);
        lease.Dispose();
        Assert.True(texture.IsDisposed);
        frame.Dispose();
        Assert.True(next.IsDisposed);
        Assert.False(frame.TryAcquireGpuTextureLease(context, out _));
    }

    // One second red and one second blue, 64 x 48, with the mark to turn it by 90 degrees. Made with ffmpeg from its color source.
    private const string Video =
        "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";
}
