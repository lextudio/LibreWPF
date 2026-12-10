using System.IO;
using System.Runtime.InteropServices;
using ProGPU.Wpf.Interop;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>Plays sounds with AVAudioPlayer and videos with AVPlayer of macOS and iOS, in the formats that the system decodes.</summary>
internal sealed unsafe partial class AppleAudioPlaybackService : IPortableAudioPlaybackService
{
    private const string ObjectiveCLibrary = "/usr/lib/libobjc.A.dylib";
    private const string AVFoundationLibrary = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";

    private static readonly AppleAudioPlaybackService s_default = new();

    internal static void EnsureRegistered()
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
        {
            PortableWpfServiceRegistry.EnsureAudioPlayback(s_default);
        }
    }

    public IPortableAudioPlayback Open(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(null, path);
        }

        Load();
        nint pool = PushPool();
        try
        {
            nint url = SendObject(GetClass("NSURL"), GetSelector("fileURLWithPath:"), ToNSString(path));
            nint asset = SendObject(GetClass("AVURLAsset"), GetSelector("assetWithURL:"), url);
            nint videoTracks = SendObject(asset, GetSelector("tracksWithMediaType:"), ToNSString("vide"));
            if (videoTracks != 0 && SendNInt(videoTracks, GetSelector("count")) != 0)
            {
                if (SendBool(asset, GetSelector("isPlayable")) == 0)
                {
                    throw new InvalidDataException("The system cannot play this video.");
                }

                return new VideoPlayback(asset, SendObject(videoTracks, GetSelector("firstObject")));
            }

            nint error = 0;
            return Create(SendInit(SendObject(GetClass("AVAudioPlayer"), GetSelector("alloc")), GetSelector("initWithContentsOfURL:error:"), url, &error), error);
        }
        finally
        {
            PopPool(pool);
        }
    }

    public IPortableAudioPlayback Open(ReadOnlySpan<byte> data)
    {
        Load();
        nint pool = PushPool();
        try
        {
            fixed (byte* bytes = data)
            {
                nint copy = SendBytes(GetClass("NSData"), GetSelector("dataWithBytes:length:"), bytes, (nuint)data.Length);
                nint error = 0;
                return Create(SendInit(SendObject(GetClass("AVAudioPlayer"), GetSelector("alloc")), GetSelector("initWithData:error:"), copy, &error), error);
            }
        }
        finally
        {
            PopPool(pool);
        }
    }

    private static Playback Create(nint player, nint error)
    {
        if (player == 0)
        {
            throw new InvalidDataException("The system cannot play this sound. " + GetErrorText(error));
        }

        return new Playback(player);
    }

    private static string? GetErrorText(nint error) =>
        error == 0 ? null : Marshal.PtrToStringUTF8(SendObject(SendObject(error, GetSelector("localizedDescription")), GetSelector("UTF8String")));

    // The classes are found only after their framework is in the process.
    private static void Load() => NativeLibrary.Load(AVFoundationLibrary);

    private static nint ToNSString(string value)
    {
        fixed (char* characters = value)
        {
            return SendCharacters(GetClass("NSString"), GetSelector("stringWithCharacters:length:"), characters, (nuint)value.Length);
        }
    }

    private sealed class Playback : IPortableAudioPlayback
    {
        private nint _player;

        internal Playback(nint player)
        {
            _player = player;
            SendVoidBool(player, GetSelector("setEnableRate:"), 1); // has to come before the player is prepared
        }

        // Releasing the player stops the sound.
        ~Playback() => Release();

        public TimeSpan Duration => ToTimeSpan(SendDouble(Player, GetSelector("duration")));

        public TimeSpan Position
        {
            get => ToTimeSpan(SendDouble(Player, GetSelector("currentTime")));
            set => SendVoidDouble(Player, GetSelector("setCurrentTime:"), Math.Clamp(value.TotalSeconds, 0, Duration.TotalSeconds));
        }

        public bool IsPlaying => SendBool(Player, GetSelector("isPlaying")) != 0;

        public double Volume
        {
            set => SendVoidFloat(Player, GetSelector("setVolume:"), (float)value);
        }

        public double Balance
        {
            set => SendVoidFloat(Player, GetSelector("setPan:"), (float)value);
        }

        public double SpeedRatio
        {
            set => SendVoidFloat(Player, GetSelector("setRate:"), (float)Math.Clamp(value, 0.5, 2));
        }

        public void Play()
        {
            if (SendBool(Player, GetSelector("play")) == 0)
            {
                throw new InvalidOperationException("The system did not start the sound.");
            }
        }

        public void Pause() => SendVoid(Player, GetSelector("pause"));

        public void Dispose()
        {
            Release();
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
                SendVoid(player, GetSelector("stop"));
                SendVoid(player, GetSelector("release"));
            }
        }

    }

    private static TimeSpan ToTimeSpan(double seconds) => seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_autoreleasePoolPush")]
    private static partial nint PushPool();

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_autoreleasePoolPop")]
    private static partial void PopPool(nint pool);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetClass(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetSelector(string name);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendObject(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendInit(nint receiver, nint selector, nint source, nint* error);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendBytes(nint receiver, nint selector, byte* bytes, nuint length);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendCharacters(nint receiver, nint selector, char* characters, nuint length);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial nint SendNInt(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial double SendDouble(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial byte SendBool(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendVoid(nint receiver, nint selector);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendVoidBool(nint receiver, nint selector, byte value);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendVoidFloat(nint receiver, nint selector, float value);

    [LibraryImport(ObjectiveCLibrary, EntryPoint = "objc_msgSend")]
    private static partial void SendVoidDouble(nint receiver, nint selector, double value);
}
