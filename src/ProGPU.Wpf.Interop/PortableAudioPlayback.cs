namespace ProGPU.Wpf.Interop;

/// <summary>Plays sounds where WPF has neither Windows Media Player nor PlaySound.</summary>
public interface IPortableAudioPlaybackService
{
    /// <summary>Opens a local file. The result for a video is an <see cref="IPortableVideoPlayback"/>.</summary>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The system cannot decode the file.</exception>
    /// <exception cref="NotSupportedException">The file contains video, which the service does not play.</exception>
    IPortableAudioPlayback Open(string path);

    /// <summary>Opens the content of a sound file.</summary>
    /// <exception cref="InvalidDataException">The system cannot decode the content.</exception>
    IPortableAudioPlayback Open(ReadOnlySpan<byte> data);
}

/// <summary>One opened sound, paused at its beginning. It is used by one thread at a time.</summary>
public interface IPortableAudioPlayback : IDisposable
{
    TimeSpan Duration { get; }

    /// <summary>Where the sound is. At its end the sound stops, and the position is the beginning again.</summary>
    TimeSpan Position { get; set; }

    /// <summary>False after <see cref="Pause"/> and at the end of the sound.</summary>
    bool IsPlaying { get; }

    /// <summary>From 0 to 1.</summary>
    double Volume { set; }

    /// <summary>From -1, the left side only, to 1, the right side only.</summary>
    double Balance { set; }

    /// <summary>More than 0; 1 is the normal speed. A player uses the nearest speed it supports.</summary>
    double SpeedRatio { set; }

    /// <exception cref="InvalidOperationException">The sound cannot start, for example without a sound device.</exception>
    void Play();

    void Pause();
}

public static partial class PortableWpfServiceRegistry
{
    private static readonly PortableDefaultServiceSlot<IPortableAudioPlaybackService> s_audioPlayback = new();

    public static bool TryGetAudioPlayback(out IPortableAudioPlaybackService service)
    {
        service = s_audioPlayback.Current!;
        return service != null;
    }

    /// <summary>Replaces the explicit override; disposal reveals the installed default, if any.</summary>
    public static IDisposable RegisterAudioPlayback(IPortableAudioPlaybackService service) => s_audioPlayback.Register(service);

    /// <summary>Installs a default without overriding an explicit provider; performs no native work.</summary>
    public static void EnsureAudioPlayback(IPortableAudioPlaybackService service) => s_audioPlayback.EnsureDefault(service);
}
