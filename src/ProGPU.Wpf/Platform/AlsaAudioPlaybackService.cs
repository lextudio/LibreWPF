using System.IO;
using System.Runtime.InteropServices;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>
/// Plays WAV files through ALSA, whose default device leads to PulseAudio or PipeWire on a desktop. Linux has no decoder for other formats that is
/// always there.
/// </summary>
internal sealed partial class AlsaAudioPlaybackService : IPortableAudioPlaybackService
{
    private const string AlsaLibrary = "libasound.so.2";

    private static readonly AlsaAudioPlaybackService s_default = new();

    internal static void EnsureRegistered()
    {
        if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
        {
            PortableWpfServiceRegistry.EnsureAudioPlayback(s_default);
        }
    }

    public IPortableAudioPlayback Open(string path) => new Playback(new WaveSound(File.ReadAllBytes(path)));

    public IPortableAudioPlayback Open(ReadOnlySpan<byte> data) => new Playback(new WaveSound(data.ToArray()));

    private sealed class Playback(WaveSound sound) : IPortableAudioPlayback
    {
        private const int ChunkSize = 512;

        private readonly Lock _gate = new();
        private Run? _run;
        private double _next;    // the frame to write next
        private double _heard;   // the frame that the device plays now
        private double _volume = 1;
        private double _balance;
        private double _speed = 1;
        private bool _isDisposed;

        // One start of the sound, with its own thread and device. It ends when it is no longer the current one.
        private sealed class Run
        {
            internal nint Device;
        }

        public TimeSpan Duration => sound.Duration;

        public TimeSpan Position
        {
            get
            {
                lock (_gate)
                {
                    ThrowIfDisposed();
                    return TimeSpan.FromSeconds(_heard / sound.Rate);
                }
            }
            set
            {
                lock (_gate)
                {
                    ThrowIfDisposed();
                    _next = _heard = Math.Clamp(value.TotalSeconds * sound.Rate, 0, sound.FrameCount);
                }
            }
        }

        public bool IsPlaying
        {
            get
            {
                lock (_gate)
                {
                    ThrowIfDisposed();
                    return _run != null;
                }
            }
        }

        public double Volume
        {
            set
            {
                lock (_gate)
                {
                    _volume = Math.Clamp(value, 0, 1);
                }
            }
        }

        public double Balance
        {
            set
            {
                lock (_gate)
                {
                    _balance = Math.Clamp(value, -1, 1);
                }
            }
        }

        // Faster sounds are also higher.
        public double SpeedRatio
        {
            set
            {
                lock (_gate)
                {
                    _speed = Math.Clamp(value, 0.0625, 16);
                }
            }
        }

        public void Play()
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_run == null)
                {
                    _run = new Run { Device = OpenDevice(sound.Rate) };
                    new Thread(Write) { IsBackground = true, Name = "Sound" }.Start(_run);
                }
            }
        }

        public void Pause()
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                Stop();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                Stop();
                _isDisposed = true;
            }
        }

        private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_isDisposed, this);

        // What is written but not heard yet is written again after the next start.
        private void Stop()
        {
            _run = null;
            _next = _heard;
        }

        private void Write(object? state)
        {
            var run = (Run)state!;
            short[] chunk = new short[ChunkSize * 2];
            bool isAtEnd = false;
            while (!isAtEnd)
            {
                int count;
                lock (_gate)
                {
                    if (_run != run)
                    {
                        break;
                    }

                    count = Fill(chunk);
                }

                isAtEnd = count < ChunkSize;
                for (int written = 0; written < count;)
                {
                    nint result = WriteFrames(run.Device, ref chunk[written * 2], (nuint)(count - written));
                    if (result < 0 && Recover(run.Device, (int)result, 1) < 0)
                    {
                        isAtEnd = true; // the device is gone
                        break;
                    }

                    written += (int)Math.Max(result, 0);
                }

                if (GetDelay(run.Device, out nint delay) < 0)
                {
                    delay = 0;
                }

                lock (_gate)
                {
                    if (_run == run)
                    {
                        _heard = Math.Clamp(_next - (delay * _speed), _heard, _next);
                    }
                }
            }

            if (isAtEnd)
            {
                Drain(run.Device);
            }
            else
            {
                Drop(run.Device);
            }

            Close(run.Device);
            lock (_gate)
            {
                if (_run == run)
                {
                    _run = null;
                    _next = _heard = 0;
                }
            }
        }

        private int Fill(short[] chunk)
        {
            double left = _volume * Math.Min(1, 1 - _balance), right = _volume * Math.Min(1, 1 + _balance);
            int count = 0;
            for (; count < ChunkSize && _next < sound.FrameCount; count++, _next += _speed)
            {
                int frame = (int)_next, following = Math.Min(frame + 1, sound.FrameCount - 1);
                float fraction = (float)(_next - frame);
                for (int side = 0; side < 2; side++)
                {
                    float value = sound.GetSample(frame, side);
                    value += (sound.GetSample(following, side) - value) * fraction;
                    chunk[(count * 2) + side] = (short)Math.Round(value * (side == 0 ? left : right) * short.MaxValue);
                }
            }

            return count;
        }
    }

    private static nint OpenDevice(int rate)
    {
        try
        {
            int error = Open(out nint device, "default", stream: 0, mode: 0);
            if (error >= 0)
            {
                error = SetParameters(device, format: 2 /* S16_LE */, access: 3 /* interleaved */, channels: 2, (uint)rate, softResample: 1, latency: 100_000);
                if (error >= 0)
                {
                    return device;
                }

                Close(device);
            }

            throw new InvalidOperationException("The sound device did not open: " + Marshal.PtrToStringUTF8(GetErrorText(error)));
        }
        catch (DllNotFoundException exception)
        {
            throw new InvalidOperationException("Playing sounds needs the ALSA library (libasound2).", exception);
        }
    }

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(out nint device, string name, int stream, int mode);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_set_params")]
    private static partial int SetParameters(nint device, int format, int access, uint channels, uint rate, int softResample, uint latency);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_writei")]
    private static partial nint WriteFrames(nint device, ref short samples, nuint count);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_recover")]
    private static partial int Recover(nint device, int error, int silent);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_delay")]
    private static partial int GetDelay(nint device, out nint frames);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_drain")]
    private static partial int Drain(nint device);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_drop")]
    private static partial int Drop(nint device);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_pcm_close")]
    private static partial int Close(nint device);

    [LibraryImport(AlsaLibrary, EntryPoint = "snd_strerror")]
    private static partial nint GetErrorText(int error);
}
