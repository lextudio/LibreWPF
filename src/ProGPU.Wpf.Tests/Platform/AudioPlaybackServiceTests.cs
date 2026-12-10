using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using ProGPU.Wpf.Interop;
using System.Windows.Media.ProGPU.Platform;
using Xunit;

namespace ProGPU.Wpf.Tests.Platform;

/// <summary>Opens and plays sounds with the player of the system, with volume 0. A machine without a sound device skips what needs one.</summary>
public sealed class AudioPlaybackServiceTests
{
    private static IPortableAudioPlaybackService? Service => OperatingSystem.IsMacOS() ? new AppleAudioPlaybackService()
        : OperatingSystem.IsLinux() ? new AlsaAudioPlaybackService() : null;

    [Fact]
    public void ASoundIsOpenedMovedAndPlayedToItsEnd()
    {
        if (Service is not { } service)
        {
            return;
        }

        string path = Path.Combine(Path.GetTempPath(), $"sound é {Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, Wave(0.4));
        try
        {
            using IPortableAudioPlayback sound = service.Open(path);
            Play(sound);
            using IPortableAudioPlayback other = service.Open(File.ReadAllBytes(path));
            Play(other);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WhatIsNotASoundIsRefused()
    {
        if (Service is not { } service)
        {
            return;
        }

        Assert.Throws<FileNotFoundException>(() => service.Open(Path.Combine(Path.GetTempPath(), "missing sound.wav")));
        Assert.Throws<InvalidDataException>(() => service.Open(new byte[100]));
        Assert.Throws<InvalidDataException>(() => service.Open(ReadOnlySpan<byte>.Empty));
    }

    private static void Play(IPortableAudioPlayback sound)
    {
        Assert.Equal(0.4, sound.Duration.TotalSeconds, 2);
        Assert.Equal(TimeSpan.Zero, sound.Position);
        Assert.False(sound.IsPlaying);
        sound.Volume = 0;
        sound.Balance = -1;
        sound.SpeedRatio = 1;
        sound.Position = TimeSpan.FromSeconds(0.2);
        Assert.Equal(0.2, sound.Position.TotalSeconds, 2);
        try
        {
            sound.Play();
        }
        catch (InvalidOperationException)
        {
            return; // no sound device
        }

        Assert.True(sound.IsPlaying);
        sound.Pause();
        Assert.False(sound.IsPlaying);
        Assert.InRange(sound.Position.TotalSeconds, 0.19, 0.4);
        sound.Play();
        var watch = Stopwatch.StartNew();
        while (sound.IsPlaying && watch.ElapsedMilliseconds < 5000)
        {
            Thread.Sleep(5);
        }

        Assert.False(sound.IsPlaying);
        Assert.Equal(TimeSpan.Zero, sound.Position);
        sound.Dispose();
        Assert.Throws<ObjectDisposedException>(() => sound.Play());
    }

    [Theory]
    [InlineData(1, 8, new byte[] { 0, 128, 255 }, new[] { -1f, 0f, 0.9921875f })]
    [InlineData(1, 16, new byte[] { 0, 0x80, 0, 0, 0, 0x40 }, new[] { -1f, 0f, 0.5f })]
    [InlineData(1, 24, new byte[] { 0, 0, 0x80, 0, 0, 0, 0, 0, 0x40 }, new[] { -1f, 0f, 0.5f })]
    [InlineData(3, 32, new byte[] { 0, 0, 0, 0xC0, 0, 0, 0xC0, 0x7F, 0, 0, 0, 0x3F }, new[] { -1f, 0f, 0.5f })] // -2 and NaN
    public void WaveSamplesAreRead(int format, int bits, byte[] samples, float[] expected)
    {
        byte[] wave = [.. Wave(0).AsSpan(0, 44), .. samples];
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(20), (short)format);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(34), (short)bits);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40), samples.Length + 5); // more than there is
        var sound = new WaveSound(wave);
        Assert.Equal(3, sound.FrameCount);
        Assert.Equal(22050, sound.Rate);
        Assert.Equal(expected, Enumerable.Range(0, 3).Select(i => sound.GetSample(i, 1)));
    }

    [Fact]
    public void AWaveWithoutReadableSamplesIsRefused()
    {
        byte[] compressed = Wave(0.1);
        compressed[20] = 2; // ADPCM
        Assert.Throws<InvalidDataException>(() => new WaveSound(compressed));
        Assert.Throws<InvalidDataException>(() => new WaveSound(Wave(0.1).AsSpan(0, 40).ToArray()));
        byte[] noChannels = Wave(0.1);
        noChannels[22] = 0;
        Assert.Throws<InvalidDataException>(() => new WaveSound(noChannels));
    }

    [Fact]
    public void TheSamplesMayStandBeforeTheFormat()
    {
        byte[] wave = Wave(0.1);
        var expected = new WaveSound(wave);
        var sound = new WaveSound([.. wave.AsSpan(0, 12), .. wave.AsSpan(36), .. wave.AsSpan(12, 24)]);
        Assert.Equal(expected.FrameCount, sound.FrameCount);
        Assert.Equal(expected.Rate, sound.Rate);
        Assert.Equal(expected.GetSample(100, 0), sound.GetSample(100, 0));
        Assert.NotEqual(0, sound.GetSample(100, 0));
    }

    /// <summary>A sine of 440 Hz, 16 bits, mono.</summary>
    internal static byte[] Wave(double seconds)
    {
        const int Rate = 22050;
        int size = (int)(seconds * Rate) * 2;
        byte[] wave = new byte[44 + size];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), 36 + size);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(24), Rate);
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(28), Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(40), size);
        for (int i = 0; i < size / 2; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(44 + (i * 2)), (short)(8000 * Math.Sin(i * 2 * Math.PI * 440 / Rate)));
        }

        return wave;
    }
}
