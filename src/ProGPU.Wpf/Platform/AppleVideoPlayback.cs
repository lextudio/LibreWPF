using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

// Plays videos with AVPlayer of macOS and iOS.
internal sealed unsafe partial class AppleAudioPlaybackService
{
    private const string CoreVideoLibrary = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    private const uint Bgra = 0x42475241; // kCVPixelFormatType_32BGRA

    private sealed class VideoPlayback : IPortableVideoPlayback
    {
        private readonly VideoFrameTexture _frame = new();
        private nint _player, _item, _output;
        private double _speed = 1;
        private bool _isPlaying;
        private TimeSpan? _seekTarget;
        private long _seekStart;

        internal VideoPlayback(nint asset, nint videoTrack)
        {
            Duration = ToTimeSpan(GetTime(asset, GetSelector("duration")).Seconds);
            HasAudio = SendNInt(SendObject(asset, GetSelector("tracksWithMediaType:"), ToNSString("soun")), GetSelector("count")) != 0;
            Size size = SendSize(videoTrack, GetSelector("naturalSize"));
            nint composition = 0;
            if (!GetTransform(videoTrack).IsTranslation)
            {
                // Phones store the picture as the sensor sees it, with a rotation that only a composition applies to the frames.
                composition = SendObject(GetClass("AVVideoComposition"), GetSelector("videoCompositionWithPropertiesOfAsset:"), asset);
                size = SendSize(composition, GetSelector("renderSize"));
            }

            (NaturalWidth, NaturalHeight) = ((int)Math.Round(size.Width), (int)Math.Round(size.Height));

            _item = SendObject(SendObject(GetClass("AVPlayerItem"), GetSelector("alloc")), GetSelector("initWithAsset:"), asset);
            if (composition != 0)
            {
                SendObject(_item, GetSelector("setVideoComposition:"), composition);
            }

            nint key = *(nint*)NativeLibrary.GetExport(NativeLibrary.Load(CoreVideoLibrary), "kCVPixelBufferPixelFormatTypeKey");
            nint format = SendUInt(GetClass("NSNumber"), GetSelector("numberWithUnsignedInt:"), Bgra);
            nint attributes = SendObject(GetClass("NSDictionary"), GetSelector("dictionaryWithObject:forKey:"), format, key);
            _output = SendObject(SendObject(GetClass("AVPlayerItemVideoOutput"), GetSelector("alloc")), GetSelector("initWithPixelBufferAttributes:"), attributes);
            SendObject(_item, GetSelector("addOutput:"), _output);
            _player = SendObject(SendObject(GetClass("AVPlayer"), GetSelector("alloc")), GetSelector("initWithPlayerItem:"), _item);
            SendVoidBool(_player, GetSelector("setAutomaticallyWaitsToMinimizeStalling:"), 0); // the file is here
        }

        // Releasing the player stops it.
        ~VideoPlayback() => Release();

        public TimeSpan Duration { get; }

        public bool HasAudio { get; }

        public int NaturalWidth { get; }

        public int NaturalHeight { get; }

        public TimeSpan Position
        {
            get
            {
                TimeSpan position = ToTimeSpan(GetTime(Player, GetSelector("currentTime")).Seconds);
                if (_seekTarget is { } target)
                {
                    // Seeking goes on in the background, and the player keeps the old time until it is done.
                    // Once it is done, the time goes on from the target.
                    TimeSpan elapsed = Stopwatch.GetElapsedTime(_seekStart), tolerance = TimeSpan.FromSeconds(0.25);
                    TimeSpan latest = target + tolerance + (_isPlaying ? elapsed * _speed : TimeSpan.Zero);
                    if ((position < target - tolerance || position > latest) && elapsed < TimeSpan.FromSeconds(2))
                    {
                        return target;
                    }

                    _seekTarget = null;
                }

                return position;
            }
            set
            {
                nint player = Player;
                TimeSpan target = value < TimeSpan.Zero ? TimeSpan.Zero : value > Duration ? Duration : value;
                Time time = Time.FromTimeSpan(target);
                SendSeek(player, GetSelector("seekToTime:toleranceBefore:toleranceAfter:"), time, Time.Zero, Time.Zero);
                (_seekTarget, _seekStart) = (target, Stopwatch.GetTimestamp());
                if (_isPlaying)
                {
                    SendVoidFloat(player, GetSelector("setRate:"), (float)_speed); // it stops at the end
                }
            }
        }

        public bool IsPlaying => _isPlaying && SendNInt(_item, GetSelector("status")) != Failed &&
            (SendFloat(Player, GetSelector("rate")) != 0 || Position < Duration - TimeSpan.FromSeconds(0.1));

        public double Volume
        {
            set => SendVoidFloat(Player, GetSelector("setVolume:"), (float)value);
        }

        // AVPlayer has no setting for it.
        public double Balance
        {
            set { }
        }

        public double SpeedRatio
        {
            set
            {
                _speed = value;
                if (_isPlaying)
                {
                    SendVoidFloat(Player, GetSelector("setRate:"), (float)value);
                }
            }
        }

        public void Play()
        {
            if (SendNInt(_item, GetSelector("status")) == Failed)
            {
                throw new InvalidOperationException("The system cannot play this video. " + GetErrorText(SendObject(_item, GetSelector("error"))));
            }

            _isPlaying = true;
            SendVoidFloat(Player, GetSelector("setRate:"), (float)_speed);
        }

        public void Pause()
        {
            _isPlaying = false;
            SendVoid(Player, GetSelector("pause"));
        }

        public bool UpdateFrame()
        {
            nint pool = PushPool();
            try
            {
                return CopyFrame();
            }
            finally
            {
                PopPool(pool);
            }
        }

        private bool CopyFrame()
        {
            Time time = GetTime(Player, GetSelector("currentTime"));
            if (SendTimeBool(_output, GetSelector("hasNewPixelBufferForItemTime:"), time) == 0)
            {
                return false;
            }

            nint buffer = SendCopyFrame(_output, GetSelector("copyPixelBufferForItemTime:itemTimeForDisplay:"), time, 0);
            if (buffer == 0)
            {
                return false;
            }

            try
            {
                const ulong ReadOnly = 1;
                if (CVPixelBufferLockBaseAddress(buffer, ReadOnly) != 0)
                {
                    return false;
                }

                try
                {
                    int width = checked((int)CVPixelBufferGetWidth(buffer)), height = checked((int)CVPixelBufferGetHeight(buffer));
                    int stride = checked((int)CVPixelBufferGetBytesPerRow(buffer));
                    byte* pixels = CVPixelBufferGetBaseAddress(buffer);
                    if (pixels == null || width == 0 || height == 0)
                    {
                        return false;
                    }

                    _frame.Update(new ReadOnlySpan<byte>(pixels, checked(stride * height)), width, height, stride);
                    return true;
                }
                finally
                {
                    _ = CVPixelBufferUnlockBaseAddress(buffer, ReadOnly);
                }
            }
            finally
            {
                CVPixelBufferRelease(buffer);
            }
        }

        public bool TryGetPortableMediaPlayerFrame(out PortableMediaPlayerFrame frame)
        {
            frame = new PortableMediaPlayerFrame(_frame.Width, _frame.Height, _frame.Version, _frame);
            return _player != 0 && _frame.Version != 0;
        }

        public void Dispose()
        {
            Release();
            _frame.Dispose();
            GC.SuppressFinalize(this);
        }

        private nint Player
        {
            get
            {
                ObjectDisposedException.ThrowIf(_player == 0, this);
                return _player;
            }
        }

        private void Release()
        {
            nint player = Interlocked.Exchange(ref _player, 0);
            if (player != 0)
            {
                SendVoid(player, GetSelector("pause"));
                SendVoid(player, GetSelector("release"));
            }

            foreach (nint instance in new[] { Interlocked.Exchange(ref _output, 0), Interlocked.Exchange(ref _item, 0) })
            {
                if (instance != 0)
                {
                    SendVoid(instance, GetSelector("release"));
                }
            }
        }

        private const nint Failed = 2; // AVPlayerItemStatusFailed
    }

    /// <summary>CMTime.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Time
    {
        private long _value;
        private int _scale;
        private uint _flags;
        private long _epoch;

        internal static Time Zero => new() { _scale = 1, _flags = 1 };

        internal static Time FromTimeSpan(TimeSpan time) => new() { _value = time.Ticks, _scale = (int)TimeSpan.TicksPerSecond, _flags = 1 };

        /// <summary>0 if the time is not a number, as for a stream.</summary>
        internal readonly double Seconds => (_flags & 0b11101) == 1 && _scale > 0 ? (double)_value / _scale : 0;
    }

    /// <summary>CGSize.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        internal double Width, Height;
    }

    /// <summary>CGAffineTransform.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Transform
    {
        internal double A, B, C, D, X, Y;

        internal readonly bool IsTranslation => (A, B, C, D) == (1, 0, 0, 1);
    }

    // Intel processors have an own entry point for results that do not fit into registers.
    private static Time GetTime(nint receiver, nint selector) =>
        RuntimeInformation.ProcessArchitecture == Architecture.X64 ? SendTimeIntel(receiver, selector) : SendTime(receiver, selector);

    private static Transform GetTransform(nint track) => RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? SendTransformIntel(track, GetSelector("preferredTransform"))
        : SendTransform(track, GetSelector("preferredTransform"));

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial Time SendTime(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend_stret")]
    private static partial Time SendTimeIntel(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial Transform SendTransform(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend_stret")]
    private static partial Transform SendTransformIntel(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial Size SendSize(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial float SendFloat(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendUInt(nint receiver, nint selector, uint argument);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector, nint first, nint second);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendSeek(nint receiver, nint selector, Time time, Time before, Time after);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial byte SendTimeBool(nint receiver, nint selector, Time time);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendCopyFrame(nint receiver, nint selector, Time time, nint displayTime);

    [LibraryImport(CoreVideoLibrary)]
    private static partial int CVPixelBufferLockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(CoreVideoLibrary)]
    private static partial int CVPixelBufferUnlockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(CoreVideoLibrary)]
    private static partial nuint CVPixelBufferGetWidth(nint buffer);

    [LibraryImport(CoreVideoLibrary)]
    private static partial nuint CVPixelBufferGetHeight(nint buffer);

    [LibraryImport(CoreVideoLibrary)]
    private static partial nuint CVPixelBufferGetBytesPerRow(nint buffer);

    [LibraryImport(CoreVideoLibrary)]
    private static partial byte* CVPixelBufferGetBaseAddress(nint buffer);

    [LibraryImport(CoreVideoLibrary)]
    private static partial void CVPixelBufferRelease(nint buffer);
}
