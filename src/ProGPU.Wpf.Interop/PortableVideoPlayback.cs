namespace ProGPU.Wpf.Interop;

/// <summary>An opened file with pictures, which <see cref="IPortableAudioPlaybackService.Open(string)"/> returns for a video.</summary>
public interface IPortableVideoPlayback : IPortableAudioPlayback, IPortableMediaPlayerSource
{
    bool HasAudio { get; }

    /// <summary>The size at which the video is meant to be shown, upright and with square pixels.</summary>
    int NaturalWidth { get; }

    /// <inheritdoc cref="NaturalWidth"/>
    int NaturalHeight { get; }

    /// <summary>Takes the picture that belongs to the current position. False if it is the one that was taken last, or not decoded yet.</summary>
    bool UpdateFrame();
}
