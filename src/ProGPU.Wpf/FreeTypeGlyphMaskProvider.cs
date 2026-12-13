using System.Runtime.InteropServices;
using global::ProGPU.Text;

namespace System.Windows.Media.ProGPU;

/// <summary>Linux grayscale masks for the managed compositor. Layout and glyph selection stay in ProGPU.</summary>
internal sealed unsafe class FreeTypeGlyphMaskProvider : IGlyphMaskProvider, IDisposable
{
    private const string Library = "libfreetype.so.6";
    private const int NoHinting = 1 << 1;
    private const int NoBitmap = 1 << 3;
    private const uint OutlineFormat = 0x6f75746c; // FT_GLYPH_FORMAT_OUTLINE ('outl')
    private const int MaxBytes = 64 * 1024 * 1024;
    private const int MaxFaces = 12;
    private readonly List<(TtfFont Font, byte[] Bytes, nint Handle)> _faces = new();
    private readonly object _gate = new();
    private nint _library;
    private int _bytes;

    private FreeTypeGlyphMaskProvider(nint library) => _library = library;

    internal static FreeTypeGlyphMaskProvider? TryCreate()
    {
        // The public FreeType record prefixes below use the Linux LP64 ABI.
        if (!OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() || IntPtr.Size != 8 ||
            !NativeLibrary.TryLoad(Library, out nint module)) return null;
        try
        {
            foreach (string symbol in new[] { nameof(FT_Init_FreeType), nameof(FT_Done_FreeType),
                nameof(FT_New_Memory_Face), nameof(FT_Done_Face), nameof(FT_Set_Char_Size),
                nameof(FT_Set_Transform), nameof(FT_Load_Glyph), nameof(FT_Outline_EmboldenXY),
                nameof(FT_Outline_Translate), nameof(FT_Render_Glyph) })
            {
                if (!NativeLibrary.TryGetExport(module, symbol, out _)) return null;
            }
            return FT_Init_FreeType(out nint library) == 0 ? new(library) : null;
        }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }
        finally { NativeLibrary.Free(module); }
    }

    public bool CanRasterize(TtfFont font, ushort glyphIndex, float pixelSize) =>
        pixelSize is >= 6 and <= 48 && font.VariationSettings.Count == 0 &&
        !font.HasColorLayers(glyphIndex) && font.FontData.Length is > 0 and <= MaxBytes;

    public bool TryRasterize(in GlyphMaskRequest request, Span<byte> coverage)
    {
        if (!CanRasterize(request.Font, request.GlyphIndex, request.PixelSize) ||
            request.Width == 0 || request.Height == 0 ||
            (ulong)request.Width * request.Height > (ulong)coverage.Length) return false;

        lock (_gate)
        {
            if (_library == 0) return false;
            Face* face = GetFace(request.Font);
            if (face == null || FT_Set_Char_Size(face, 0, (nint)MathF.Round(request.PixelSize * 64), 72, 72) != 0)
                return false;

            // Match the atlas phase. Never compensate for a caller's baseline rounding.
            Vector delta = new() { X = (nint)MathF.Round(request.SubpixelX * 64) };
            FT_Set_Transform(face, null, &delta);
            if (FT_Load_Glyph(face, request.GlyphIndex, NoHinting | NoBitmap) != 0) return false;
            Slot* slot = face->Glyph;
            if (slot == null || slot->Format != OutlineFormat) return false;

            // Interpolate the two measured sizes (15 and 30 physical pixels).
            // Even 26.6 widths keep the stem centers on the original outline.
            float t = Math.Clamp((request.PixelSize - 15) / 15, 0, 1);
            int growth = 6 + 2 * (int)MathF.Round(8 * t);
            if (FT_Outline_EmboldenXY(&slot->Outline, growth, growth) != 0) return false;
            FT_Outline_Translate(&slot->Outline, -growth / 2, -growth / 2);
            if (FT_Render_Glyph(slot, 0) != 0) return false;

            Bitmap bitmap = slot->Bitmap;
            long x = (long)slot->Left - request.OriginX;
            long y = -(long)slot->Top - request.OriginY;
            if (bitmap.PixelMode != 2 || bitmap.Grays != 256 || bitmap.Buffer == null ||
                x < 0 || y < 0 || x + bitmap.Width > request.Width || y + bitmap.Rows > request.Height)
                return false;

            int width = (int)request.Width;
            coverage[..(width * (int)request.Height)].Clear();
            var table = Coverage[(growth - 6) / 2];
            for (int row = 0; row < bitmap.Rows; row++)
            {
                byte* src = bitmap.Buffer + row * bitmap.Pitch;
                int dst = ((int)y + row) * width + (int)x;
                for (int col = 0; col < bitmap.Width; col++) coverage[dst + col] = table[src[col]];
            }
            return true;
        }
    }

    private static readonly byte[][] Coverage = Enumerable.Range(0, 9).Select(step =>
        Enumerable.Range(0, 256).Select(i =>
            (byte)Math.Round(255 * Math.Pow(i / 255.0, 0.85 + 0.15 * step / 8))).ToArray()).ToArray();

    private Face* GetFace(TtfFont font)
    {
        for (int i = 0; i < _faces.Count; i++)
        {
            var entry = _faces[i];
            if (!ReferenceEquals(entry.Font, font)) continue;
            if (i != 0)
            {
                _faces.RemoveAt(i);
                _faces.Insert(0, entry);
            }
            return (Face*)entry.Handle;
        }

        // FreeType borrows the buffer until Done_Face. Own a pinned copy even
        // when the original TtfFont points into a disposable memory mapping.
        var data = font.FontData;
        while (_faces.Count >= MaxFaces || _bytes + data.Length > MaxBytes) Evict();
        byte[] bytes = GC.AllocateUninitializedArray<byte>(data.Length, pinned: true);
        data.Span.CopyTo(bytes);
        fixed (byte* p = bytes)
        {
            if (FT_New_Memory_Face(_library, p, bytes.Length, font.FaceIndex, out nint handle) != 0)
                return null;
            _faces.Insert(0, (font, bytes, handle));
            _bytes += bytes.Length;
            return (Face*)handle;
        }
    }

    private void Evict()
    {
        var entry = _faces[^1];
        FT_Done_Face(entry.Handle);
        _bytes -= entry.Bytes.Length;
        _faces.RemoveAt(_faces.Count - 1);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_library == 0) return;
            while (_faces.Count > 0) Evict();
            FT_Done_FreeType(_library);
            _library = 0;
        }
    }

    // Public FT_FaceRec and FT_GlyphSlotRec prefixes from freetype.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct Face
    {
        public nint NumFaces, FaceIndex, Flags, StyleFlags, NumGlyphs, Family, Style;
        public int NumSizes;
        public nint Sizes;
        public int NumCharmaps;
        public nint Charmaps, GenericData, Finalizer, XMin, YMin, XMax, YMax;
        public ushort UnitsPerEm;
        public short Ascender, Descender, Height, MaxWidth, MaxHeight, Underline, Thickness;
        public Slot* Glyph;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Slot
    {
        public nint Library, Face, Next;
        public uint GlyphIndex;
        public nint GenericData, Finalizer;
        public fixed long Metrics[8];
        public nint LinearHorizontal, LinearVertical;
        public Vector Advance;
        public uint Format;
        public Bitmap Bitmap;
        public int Left, Top;
        public Outline Outline;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vector { public nint X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public uint Rows, Width;
        public int Pitch;
        public byte* Buffer;
        public ushort Grays;
        public byte PixelMode, PaletteMode;
        public nint Palette;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Outline
    {
        public short Contours, Points;
        public nint Coordinates, Tags, Ends;
        public int Flags;
    }

    [DllImport(Library)] private static extern int FT_Init_FreeType(out nint library);
    [DllImport(Library)] private static extern int FT_Done_FreeType(nint library);
    [DllImport(Library)] private static extern int FT_New_Memory_Face(nint library, byte* data, nint length, nint index, out nint face);
    [DllImport(Library)] private static extern int FT_Done_Face(nint face);
    [DllImport(Library)] private static extern int FT_Set_Char_Size(Face* face, nint width, nint height, uint dpiX, uint dpiY);
    [DllImport(Library)] private static extern void FT_Set_Transform(Face* face, void* matrix, Vector* delta);
    [DllImport(Library)] private static extern int FT_Load_Glyph(Face* face, uint glyphIndex, int flags);
    [DllImport(Library)] private static extern int FT_Outline_EmboldenXY(Outline* outline, nint x, nint y);
    [DllImport(Library)] private static extern void FT_Outline_Translate(Outline* outline, nint x, nint y);
    [DllImport(Library)] private static extern int FT_Render_Glyph(Slot* slot, int mode);
}
