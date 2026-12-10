using System.Buffers.Binary;
using System.IO;

namespace System.Windows.Media.ProGPU.Platform;

/// <summary>The samples of a WAV file: integers of 8 to 32 bits and floating point numbers, without compression.</summary>
internal sealed class WaveSound
{
    private const int Pcm = 1, Float = 3, Extensible = 0xFFFE;

    private readonly byte[] _data;
    private readonly int _start;
    private readonly int _format;
    private readonly int _sampleSize;
    private readonly int _frameSize;

    /// <exception cref="InvalidDataException">The content is not a WAV file, or is compressed.</exception>
    internal WaveSound(byte[] data)
    {
        _data = data;
        ReadOnlySpan<byte> bytes = data;
        if (bytes.Length < 12 || !bytes.Slice(0, 4).SequenceEqual("RIFF"u8) || !bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("Only WAV files can be played on this system.");
        }

        // The format usually comes first, but players accept both orders.
        ReadOnlySpan<byte> format = default;
        int samples = -1, sampleBytes = 0;
        for (long offset = 12; offset + 8 <= bytes.Length;)
        {
            int start = (int)offset + 8;
            ReadOnlySpan<byte> name = bytes.Slice((int)offset, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice((int)offset + 4));
            int available = (int)Math.Min(size, (uint)(bytes.Length - start)); // a recording that was cut off still plays
            if (name.SequenceEqual("fmt "u8))
            {
                format = bytes.Slice(start, available);
            }
            else if (name.SequenceEqual("data"u8) && samples < 0)
            {
                (samples, sampleBytes) = (start, available);
            }

            if (samples >= 0 && format.Length >= 16)
            {
                _format = BinaryPrimitives.ReadUInt16LittleEndian(format);
                if (_format == Extensible && format.Length >= 26)
                {
                    _format = BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(24));
                }

                Channels = BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(2));
                Rate = BinaryPrimitives.ReadInt32LittleEndian(format.Slice(4));
                int bits = BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(14));
                _sampleSize = (bits + 7) / 8;
                _frameSize = _sampleSize * Channels;
                _start = samples;
                if (Channels == 0 || Rate is < 1000 or > 768000 || !(_format == Pcm ? _sampleSize is >= 1 and <= 4 : _format == Float && bits is 32 or 64))
                {
                    break;
                }

                FrameCount = sampleBytes / _frameSize;
                return;
            }

            offset = start + (long)size + (size & 1);
        }

        throw new InvalidDataException("The WAV file has no samples in a format that can be played.");
    }

    internal int Channels { get; }

    /// <summary>The number of frames for each second.</summary>
    internal int Rate { get; }

    internal int FrameCount { get; }

    internal TimeSpan Duration => TimeSpan.FromSeconds(FrameCount / (double)Rate);

    /// <summary>The sample from -1 to 1 for the left (0) or right (1) side. A mono sound has the same on both.</summary>
    internal float GetSample(int frame, int side)
    {
        ReadOnlySpan<byte> sample = _data.AsSpan(_start + (frame * _frameSize) + (Math.Min(side, Channels - 1) * _sampleSize), _sampleSize);
        if (_format == Float)
        {
            float value = _sampleSize == 8 ? (float)BinaryPrimitives.ReadDoubleLittleEndian(sample) : BinaryPrimitives.ReadSingleLittleEndian(sample);
            return float.IsNaN(value) ? 0 : Math.Clamp(value, -1, 1);
        }

        return _sampleSize switch
        {
            1 => (sample[0] - 128) / 128f, // the only size without a sign
            2 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            3 => ((sample[2] << 24) | (sample[1] << 16) | (sample[0] << 8)) / 2147483648f,
            _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
        };
    }
}
