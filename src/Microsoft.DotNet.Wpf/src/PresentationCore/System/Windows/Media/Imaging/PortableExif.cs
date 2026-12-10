// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace System.Windows.Media.Imaging
{
    /// <summary>
    /// The metadata of photos where no WIC metadata reader exists: the tags of a TIFF page, and the same structure within a JPEG file (Exif). The names
    /// and types of the values are those of WIC, such as "/app1/ifd/{ushort=274}" and a ushort. A preview image within the metadata is not read.
    /// </summary>
    internal static class PortableExif
    {
        internal const string JpegRoot = "/app1/ifd";
        internal const string TiffRoot = "/ifd";

        private const ushort ExifDirectory = 34665, GpsDirectory = 34853, InteroperabilityDirectory = 40965;

        private static readonly int[] s_sizes = [0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8];
        private static readonly UTF8Encoding s_strictUtf8 = new(false, throwOnInvalidBytes: true);

        /// <summary>A tag of a directory. <see cref="Data"/> is little-endian.</summary>
        internal readonly record struct Entry(ushort Tag, ushort Type, byte[] Data);

        // ---- Reading -------------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Adds the values of the directory at <paramref name="offset"/>, counted from <paramref name="origin"/>, and of its Exif and GPS directories.
        /// Values that are not valid are left out: they must not keep the image from being shown.
        /// </summary>
        internal static void Read(Stream stream, long origin, uint offset, bool littleEndian, string root, Dictionary<string, object> queries)
        {
            long budget = stream.Length - origin; // several tags could name the same large block
            Read(stream, origin, offset, littleEndian, root, queries, isSubdirectory: false, ref budget);
        }

        /// <summary>Reads the Exif block of a JPEG file, which is a TIFF file without pixels.</summary>
        internal static void Read(byte[] block, string root, Dictionary<string, object> queries)
        {
            if (block.Length >= 8 && (block.AsSpan(0, 4).SequenceEqual("II*\0"u8) || block.AsSpan(0, 4).SequenceEqual("MM\0*"u8)))
            {
                bool littleEndian = block[0] == 'I';
                Read(new MemoryStream(block), 0, ReadUInt32(block.AsSpan(4), littleEndian), littleEndian, root, queries);
            }
        }

        private static void Read(
            Stream stream, long origin, uint offset, bool littleEndian, string root, Dictionary<string, object> queries, bool isSubdirectory, ref long budget)
        {
            Span<byte> buffer = stackalloc byte[12];
            if (!TryRead(stream, origin + offset, buffer.Slice(0, 2)))
            {
                return;
            }

            // Each directory is read once: a file could name the same long one in every entry.
            bool hasExif = isSubdirectory, hasGps = isSubdirectory;
            int count = ReadUInt16(buffer, littleEndian);
            for (int i = 0; i < count; i++)
            {
                long position = origin + offset + 2 + (i * 12L);
                if (!TryRead(stream, position, buffer))
                {
                    return;
                }

                ushort tag = ReadUInt16(buffer, littleEndian), type = ReadUInt16(buffer.Slice(2), littleEndian);
                uint number = ReadUInt32(buffer.Slice(4), littleEndian), value = ReadUInt32(buffer.Slice(8), littleEndian);
                if (tag is ExifDirectory or GpsDirectory or InteroperabilityDirectory)
                {
                    if (tag == ExifDirectory && !hasExif)
                    {
                        hasExif = true;
                        Read(stream, origin, value, littleEndian, root + "/exif", queries, isSubdirectory: true, ref budget);
                    }
                    else if (tag == GpsDirectory && !hasGps)
                    {
                        hasGps = true;
                        Read(stream, origin, value, littleEndian, root + "/gps", queries, isSubdirectory: true, ref budget);
                    }

                    continue;
                }

                long length = type < s_sizes.Length ? (long)number * s_sizes[type] : 0;
                if (length <= 0 || length > budget)
                {
                    continue;
                }

                byte[] data = new byte[length];
                if (TryRead(stream, length <= 4 ? position + 8 : origin + value, data))
                {
                    budget -= length;
                    queries.TryAdd(GetQuery(root, tag), ToValue(type, data, littleEndian));
                }
            }
        }

        private static bool TryRead(Stream stream, long position, Span<byte> buffer)
        {
            if (position > stream.Length - buffer.Length)
            {
                return false;
            }

            stream.Position = position;
            return stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length;
        }

        private static ushort ReadUInt16(ReadOnlySpan<byte> data, bool littleEndian) =>
            littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

        private static uint ReadUInt32(ReadOnlySpan<byte> data, bool littleEndian) =>
            littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);

        private static object ToValue(ushort type, byte[] data, bool littleEndian)
        {
            if (type == 2)
            {
                return ToText(data);
            }

            if (type == 7)
            {
                return new BitmapMetadataBlob(data);
            }

            // A rational is two numbers of 32 bits, the first one in the low half of a number of 64 bits.
            int unit = type is 5 or 10 ? 4 : s_sizes[type];
            if (!littleEndian)
            {
                for (int i = 0; i < data.Length; i += unit)
                {
                    Array.Reverse(data, i, unit);
                }
            }

            return type switch
            {
                1 => ToNumbers<byte>(data),
                3 => ToNumbers<ushort>(data),
                4 => ToNumbers<uint>(data),
                5 => ToNumbers<ulong>(data),
                6 => ToNumbers<sbyte>(data),
                8 => ToNumbers<short>(data),
                9 => ToNumbers<int>(data),
                10 => ToNumbers<long>(data),
                11 => ToNumbers<float>(data),
                _ => ToNumbers<double>(data),
            };
        }

        private static object ToNumbers<T>(byte[] data) where T : unmanaged
        {
            T[] numbers = MemoryMarshal.Cast<byte, T>(data).ToArray();
            return numbers.Length == 1 ? numbers[0] : numbers;
        }

        // The specification asks for ASCII, but files have UTF-8 and other encodings too.
        private static string ToText(byte[] data)
        {
            ReadOnlySpan<byte> text = data.AsSpan().TrimEnd((byte)0);
            try
            {
                return s_strictUtf8.GetString(text);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(text);
            }
        }

        // ---- Writing -------------------------------------------------------------------------------------------------------------------------

        /// <summary>The Exif block for a JPEG file, or null if there are no values for it.</summary>
        internal static byte[] Write(IReadOnlyDictionary<string, object> queries)
        {
            using var file = new MemoryStream();
            file.Write([(byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0]);
            List<Entry> entries = GetEntries(queries, JpegRoot, file);
            if (entries.Count == 0)
            {
                return null;
            }

            WriteDirectory(file, entries, 4);
            return file.ToArray();
        }

        /// <summary>The tags below <paramref name="root"/>. Appends the Exif and GPS directories to <paramref name="file"/>, which starts at offset 0.</summary>
        internal static List<Entry> GetEntries(IReadOnlyDictionary<string, object> queries, string root, MemoryStream file)
        {
            List<Entry> entries = GetEntries(queries, root);
            foreach ((string name, ushort tag) in new[] { ("/exif", ExifDirectory), ("/gps", GpsDirectory) })
            {
                List<Entry> directory = GetEntries(queries, root + name);
                if (directory.Count > 0)
                {
                    entries.Add(new Entry(tag, 4, GetBytes(WriteDirectory(file, directory, -1))));
                }
            }

            return entries;
        }

        private static List<Entry> GetEntries(IReadOnlyDictionary<string, object> queries, string root)
        {
            var entries = new List<Entry>();
            foreach ((string query, object value) in queries)
            {
                if (query.StartsWith(root, StringComparison.Ordinal) && TryGetTag(query.AsSpan(root.Length), out ushort tag) &&
                    tag is not (ExifDirectory or GpsDirectory or InteroperabilityDirectory) && TryGetData(value, out ushort type, out byte[] data))
                {
                    entries.Add(new Entry(tag, type, data));
                }
            }

            return entries;
        }

        /// <summary>
        /// Appends a directory, and stores its offset at <paramref name="pointer"/> if that is not negative. Returns the offset. The last four bytes of
        /// the file are then the offset of the next directory, 0.
        /// </summary>
        internal static uint WriteDirectory(MemoryStream file, List<Entry> entries, long pointer)
        {
            entries.Sort((first, second) => first.Tag.CompareTo(second.Tag));

            // Values of more than four bytes stand outside the directory.
            var values = new byte[entries.Count][];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = entries[i].Data;
                if (values[i].Length > 4)
                {
                    uint place = Align(file);
                    file.Write(values[i]);
                    values[i] = GetBytes(place);
                }
            }

            uint offset = Align(file);
            Span<byte> entry = stackalloc byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(entry, checked((ushort)entries.Count));
            file.Write(entry.Slice(0, 2));
            for (int i = 0; i < values.Length; i++)
            {
                entry.Clear();
                BinaryPrimitives.WriteUInt16LittleEndian(entry, entries[i].Tag);
                BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(2), entries[i].Type);
                BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(4), (uint)(entries[i].Data.Length / s_sizes[entries[i].Type]));
                values[i].CopyTo(entry.Slice(8));
                file.Write(entry);
            }

            file.Write(stackalloc byte[4]);
            if (pointer >= 0)
            {
                file.Position = pointer;
                file.Write(GetBytes(offset));
                file.Position = file.Length;
            }

            return offset;
        }

        private static uint Align(MemoryStream file)
        {
            if ((file.Position & 1) != 0)
            {
                file.WriteByte(0);
            }

            return checked((uint)file.Position);
        }

        private static byte[] GetBytes(uint value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            return bytes;
        }

        /// <summary>False if no tag can have a value of this type.</summary>
        private static bool TryGetData(object value, out ushort type, out byte[] data)
        {
            switch (value)
            {
                case string text:
                    (type, data) = (2, [.. Encoding.UTF8.GetBytes(text), 0]);
                    return true;
                case BitmapMetadataBlob blob:
                    (type, data) = (7, blob.InternalGetBlobValue());
                    return data is { Length: > 0 };
            }

            (int code, data) = value switch
            {
                byte number => (1, [number]),
                byte[] numbers => (1, numbers),
                ushort number => (3, GetBytes([number])),
                ushort[] numbers => (3, GetBytes(numbers)),
                uint number => (4, GetBytes([number])),
                uint[] numbers => (4, GetBytes(numbers)),
                ulong number => (5, GetBytes([number])),
                ulong[] numbers => (5, GetBytes(numbers)),
                sbyte number => (6, GetBytes([number])),
                sbyte[] numbers => (6, GetBytes(numbers)),
                short number => (8, GetBytes([number])),
                short[] numbers => (8, GetBytes(numbers)),
                int number => (9, GetBytes([number])),
                int[] numbers => (9, GetBytes(numbers)),
                long number => (10, GetBytes([number])),
                long[] numbers => (10, GetBytes(numbers)),
                float number => (11, GetBytes([number])),
                float[] numbers => (11, GetBytes(numbers)),
                double number => (12, GetBytes([number])),
                double[] numbers => (12, GetBytes(numbers)),
                _ => (0, null),
            };
            type = (ushort)code;
            return data is { Length: > 0 };
        }

        private static byte[] GetBytes<T>(T[] numbers) where T : unmanaged => MemoryMarshal.AsBytes<T>(numbers).ToArray();

        // ---- Queries -------------------------------------------------------------------------------------------------------------------------

        private static string GetQuery(string root, ushort tag) => $"{root}/{{ushort={tag}}}";

        private static bool TryGetTag(ReadOnlySpan<char> query, out ushort tag)
        {
            const string Start = "/{ushort=";
            tag = 0;
            return query.StartsWith(Start) && query[^1] == '}' && ushort.TryParse(query[Start.Length..^1], out tag);
        }

        /// <summary>
        /// Gives the spellings that WIC accepts for a tag one form: "/app1/{ushort=0}/{ushort=34665}/{ushort=36867}" and "/app1/ifd/exif:{uint=36867}"
        /// are "/app1/ifd/exif/{ushort=36867}". Other queries are returned as they are.
        /// </summary>
        private static string Normalize(string query, string root)
        {
            string result = query.ToLowerInvariant().Replace(":{", "/{").Replace("{uint=", "{ushort=").Replace("{ulong=", "{ushort=").Replace("/subifd/", "/");
            if (root == JpegRoot && result.StartsWith("/app1/{ushort=0}/", StringComparison.Ordinal))
            {
                result = string.Concat(JpegRoot, result.AsSpan("/app1/{ushort=0}".Length));
            }

            foreach ((string name, ushort tag) in new[] { ("/exif", ExifDirectory), ("/gps", GpsDirectory) })
            {
                string number = GetQuery(root, tag) + "/";
                if (result.StartsWith(number, StringComparison.Ordinal))
                {
                    result = string.Concat(root, name, result.AsSpan(number.Length - 1));
                }
            }

            foreach (string directory in new[] { root, root + "/exif", root + "/gps" })
            {
                if (result.StartsWith(directory, StringComparison.Ordinal) && TryGetTag(result.AsSpan(directory.Length), out ushort tag))
                {
                    return GetQuery(directory, tag);
                }
            }

            return query;
        }

        // ---- Names that stand for tags (the photo metadata policies of Windows) ----------------------------------------------------------------

        private enum Kind
        {
            Value,
            Text,    // also if the tag has another type
            Texts,   // separated by semicolons
            Date,
        }

        // The first tag that is there gives the value, and all of them are written. The tags from 40091 to 40095 hold UTF-16 in bytes.
        private static (Kind Kind, string[] Tags)? GetPolicy(string name) => name.ToLowerInvariant() switch
        {
            "system.title" => (Kind.Text, ["/{ushort=40091}", "/{ushort=270}"]),
            "system.subject" => (Kind.Text, ["/{ushort=40095}"]),
            "system.comment" => (Kind.Text, ["/{ushort=40092}"]),
            "system.author" => (Kind.Texts, ["/{ushort=40093}", "/{ushort=315}"]),
            "system.keywords" => (Kind.Texts, ["/{ushort=40094}"]),
            "system.simplerating" => (Kind.Value, ["/{ushort=18246}"]),
            "system.applicationname" => (Kind.Text, ["/{ushort=305}"]),
            "system.copyright" => (Kind.Text, ["/{ushort=33432}"]),
            "system.photo.cameramanufacturer" => (Kind.Text, ["/{ushort=271}"]),
            "system.photo.cameramodel" => (Kind.Text, ["/{ushort=272}"]),
            "system.photo.orientation" => (Kind.Value, ["/{ushort=274}"]),
            "system.photo.datetaken" => (Kind.Date, ["/exif/{ushort=36867}", "/exif/{ushort=36868}"]),
            _ => null,
        };

        private static bool HoldsUtf16(string tag) => tag.StartsWith("/{ushort=4009", StringComparison.Ordinal);

        /// <summary>The value of a query, or null.</summary>
        internal static object Get(Dictionary<string, object> queries, string root, string query)
        {
            if (GetPolicy(query) is not var (kind, tags))
            {
                return queries.GetValueOrDefault(Normalize(query, root));
            }

            foreach (string tag in tags)
            {
                object value = queries.GetValueOrDefault(root + tag);
                if (kind != Kind.Value)
                {
                    string text = value is byte[] bytes && HoldsUtf16(tag) ? Encoding.Unicode.GetString(bytes).TrimEnd('\0') : value as string;
                    value = text == null ? null : kind switch
                    {
                        Kind.Texts => text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                        Kind.Date => ToFileTime(text),
                        _ => text,
                    };
                }

                if (value != null)
                {
                    return value;
                }
            }

            return null;
        }

        /// <exception cref="ArgumentException">A tag cannot have this value.</exception>
        internal static void Set(Dictionary<string, object> queries, string root, string query, object value)
        {
            if (GetPolicy(query) is not var (kind, tags))
            {
                string normalized = Normalize(query, root);
                if (!ReferenceEquals(normalized, query) && !TryGetData(value, out _, out _))
                {
                    throw new ArgumentException($"A tag cannot have a value of the type {value.GetType()}.", nameof(value));
                }

                queries[normalized] = value;
                return;
            }

            object stored = (kind, value) switch
            {
                (Kind.Value, ushort) => value,
                (Kind.Text, string) => value,
                (Kind.Texts, string[] texts) => string.Join(';', texts),
                (Kind.Date, ComTypes.FILETIME time) => ToExifDate(time),
                _ => throw new ArgumentException($"{query} cannot have a value of the type {value.GetType()}.", nameof(value)),
            };
            foreach (string tag in tags)
            {
                queries[root + tag] = HoldsUtf16(tag) ? Encoding.Unicode.GetBytes((string)stored + '\0') : stored;
            }
        }

        internal static void Remove(Dictionary<string, object> queries, string root, string query)
        {
            foreach (string name in GetPolicy(query) is var (_, tags) ? tags.Select(tag => root + tag) : [Normalize(query, root)])
            {
                queries.Remove(name);
            }
        }

        // Exif has the local time without a zone, and so do the properties of WPF.
        private static object ToFileTime(string text)
        {
            if (!DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime date) || date.Year < 1602)
            {
                return null;
            }

            long time = date.ToFileTime();
            return new ComTypes.FILETIME { dwLowDateTime = (int)time, dwHighDateTime = (int)(time >> 32) };
        }

        private static string ToExifDate(ComTypes.FILETIME time) =>
            DateTime.FromFileTime(((long)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime).ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
