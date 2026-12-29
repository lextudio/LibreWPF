// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using MS.Internal.Interop.DWrite;
using System.Collections.Generic;
using ProGPU.Wpf.Interop;

namespace MS.Internal.Text.TextInterface
{
    /// <summary>
    /// DirectWrite objects for portable fonts, so the Windows MIL renderer can draw their glyph runs itself (with
    /// ClearType) instead of as outline geometry. Only fonts of the system font collection get them: the face is
    /// created from the font's file and matched back to the collection's <c>IDWriteFont</c>, which is what MIL takes.
    /// Calls DirectWrite through raw vtables (no built-in COM), so it works under NativeAOT.
    /// </summary>
    internal static unsafe class PortableDWriteFonts
    {
        // IID_IDWriteFactory
        private static readonly Guid s_iidFactory = new Guid(0xb859ee5a, 0xd838, 0x4b5b, 0xa2, 0xe8, 0x1a, 0xdc, 0x7d, 0x93, 0xdb, 0x48);
        // IID_IDWriteFactory3 (Windows 10)
        private static readonly Guid s_iidFactory3 = new Guid(0x9a1b41c3, 0xd3bb, 0x466a, 0x87, 0xfc, 0xfe, 0x67, 0x55, 0x6a, 0x3b, 0x65);
        // IID_IDWriteLocalFontFileLoader
        private static readonly Guid s_iidLocalFontFileLoader = new Guid(0xb2d9f3ec, 0xc9fe, 0x4a11, 0xa2, 0xec, 0xd8, 0x62, 0x08, 0xf7, 0xc0, 0xa2);
        private const int DWRITE_FACTORY_TYPE_SHARED = 0;

        private static readonly object s_lock = new object();
        private static bool s_initialized;
        private static IDWriteFactory* s_factory;
        private static IDWriteFontCollection* s_systemCollection;

        /// <summary>True on Windows when MIL draws (the Windows MIL media backend).</summary>
        internal static bool IsEnabled =>
            OperatingSystem.IsWindows() &&
            PortableWpfRuntime.GetMediaBackendAndFreeze() == PortableWpfMediaBackend.WindowsMil;

        // One entry per (file, face, simulations), failures included; the pointers are owned here for the life of the
        // process. The set is bounded by the fonts the process uses, as DirectWrite's own font-face cache is.
        private static readonly Dictionary<(string Path, uint FaceIndex, FontSimulations Simulations, int VariableWeight), (IntPtr Font, IntPtr FontFace)> s_cache =
            new();

        /// <summary>
        /// The shared DirectWrite font and font face for face <paramref name="faceIndex"/> of the font file at
        /// <paramref name="filePath"/>. The pointers are owned by this cache (callers AddRef what they hand out). False
        /// (both zero) when DirectWrite is unavailable, the file is not a supported font, or the font is not in the
        /// system font collection.
        /// </summary>
        internal static bool TryGet(string filePath, uint faceIndex, FontSimulations simulations, int variableWeight, out IntPtr font, out IntPtr fontFace)
        {
            font = IntPtr.Zero;
            fontFace = IntPtr.Zero;
            if (string.IsNullOrEmpty(filePath))
            {
                return false;
            }

            var key = (filePath, faceIndex, simulations, variableWeight);
            lock (s_cache)
            {
                if (!s_cache.TryGetValue(key, out (IntPtr Font, IntPtr FontFace) entry))
                {
                    TryCreate(filePath, faceIndex, simulations, variableWeight, out entry.Font, out entry.FontFace);
                    s_cache.Add(key, entry);
                }

                font = entry.Font;
                fontFace = entry.FontFace;
            }

            return font != IntPtr.Zero;
        }

        /// <summary>
        /// Creates the DirectWrite font and font face for face <paramref name="faceIndex"/> of the font file at
        /// <paramref name="filePath"/>. Each returned pointer carries one reference owned by the caller. False (both
        /// zero) when DirectWrite is unavailable, the file is not a supported font, or the font is not in the system
        /// font collection.
        /// </summary>
        private static bool TryCreate(string filePath, uint faceIndex, FontSimulations simulations, int variableWeight, out IntPtr font, out IntPtr fontFace)
        {
            font = IntPtr.Zero;
            fontFace = IntPtr.Zero;

            if (string.IsNullOrEmpty(filePath) || !EnsureInitialized())
            {
                return false;
            }

            IDWriteFontFile* file = null;
            IDWriteFontFace* face = null;
            IDWriteFont* dwriteFont = null;
            try
            {
                fixed (char* path = filePath)
                {
                    if (s_factory->CreateFontFileReference(path, null, &file) < 0 || file == null)
                    {
                        return false;
                    }
                }

                int supported;
                int fileType;
                DWRITE_FONT_FACE_TYPE faceType;
                uint faceCount;
                if (file->Analyze(&supported, &fileType, &faceType, &faceCount) < 0 || supported == 0 || faceIndex >= faceCount)
                {
                    return false;
                }

                // For a weight of a variable font this is only the way to its family.
                DWRITE_FONT_SIMULATIONS faceSimulations = variableWeight > 0 ? 0 : (DWRITE_FONT_SIMULATIONS)(int)simulations;
                if (s_factory->CreateFontFace(faceType, 1, &file, faceIndex, faceSimulations, &face) < 0 || face == null)
                {
                    return false;
                }

                if (s_systemCollection->GetFontFromFontFace(face, &dwriteFont) < 0 || dwriteFont == null)
                {
                    return false;
                }

                if (variableWeight > 0 && !TrySelectWeight(ref dwriteFont, ref face, variableWeight, simulations))
                {
                    return false;
                }

                font = (IntPtr)dwriteFont;
                fontFace = (IntPtr)face;
                dwriteFont = null;
                face = null;
                return true;
            }
            finally
            {
                if (dwriteFont != null) dwriteFont->Release();
                if (face != null) face->Release();
                if (file != null) file->Release();
            }
        }

        /// <summary>The width of the glyph in whole pixels as GDI has it, or -1.</summary>
        internal static int GetDeviceAdvance(IntPtr fontFace, ushort glyphIndex, float pixelsPerEm, int designUnitsPerEm)
        {
            GlyphMetrics metrics;
            // IDWriteFontFace::GetGdiCompatibleGlyphMetrics(emSize, pixelsPerDip, transform, useGdiNatural, glyphs, count, metrics,
            // isSideways), slot 17.
            return ((delegate* unmanaged<IntPtr, float, float, void*, int, ushort*, uint, GlyphMetrics*, int, int>)(*(void***)fontFace)[17])(
                fontFace, pixelsPerEm, 1, null, 0, &glyphIndex, 1, &metrics, 0) < 0
                ? -1
                : (int)Math.Round(metrics.AdvanceWidth * (double)pixelsPerEm / designUnitsPerEm);
        }

        /// <summary>
        /// Replaces a font of a variable font file, and its face, by the one of the same family with the weight and simulations.
        /// False, with both unchanged, when the family has no such font.
        /// </summary>
        private static bool TrySelectWeight(ref IDWriteFont* font, ref IDWriteFontFace* face, int weight, FontSimulations simulations)
        {
            void* family = null;
            void* match = null;
            void* matchFace = null;
            try
            {
                // IDWriteFont: GetFontFamily, slot 3; GetWeight, 4; GetStretch, 5; GetStyle, 6; GetSimulations, 10;
                // CreateFontFace, 13. IDWriteFontFamily: GetFirstMatchingFont(weight, stretch, style, IDWriteFont**), slot 7.
                void** table = *(void***)font;
                int stretch = ((delegate* unmanaged<void*, int>)table[5])(font);
                int style = (simulations & FontSimulations.Oblique) != 0 ? (int)FontStyle.Oblique : ((delegate* unmanaged<void*, int>)table[6])(font);
                if (((delegate* unmanaged<void*, void**, int>)table[3])(font, &family) < 0 || family == null ||
                    ((delegate* unmanaged<void*, int, int, int, void**, int>)(*(void***)family)[7])(family, weight, stretch, style, &match) < 0 || match == null)
                {
                    return false;
                }

                void** matchTable = *(void***)match;
                if (((delegate* unmanaged<void*, int>)matchTable[4])(match) != weight ||
                    ((delegate* unmanaged<void*, int>)matchTable[10])(match) != (int)simulations ||
                    ((delegate* unmanaged<void*, void**, int>)matchTable[13])(match, &matchFace) < 0 || matchFace == null)
                {
                    return false;
                }

                font->Release();
                face->Release();
                font = (IDWriteFont*)match;
                face = (IDWriteFontFace*)matchFace;
                match = matchFace = null;
                return true;
            }
            finally
            {
                Release(matchFace);
                Release(match);
                Release(family);
            }
        }

        /// <summary>
        /// The files of all fonts that Windows offers to applications, each once, in DirectWrite's order. Unlike the font
        /// folders it has the fonts that Store applications share. No font is opened for it. Empty before Windows 10 or
        /// when DirectWrite is unavailable.
        /// </summary>
        internal static IReadOnlyList<string> GetSystemFontFiles()
        {
            var files = new List<string>();
            if (!EnsureInitialized())
            {
                return files;
            }

            void* factory3 = null;
            void* fontSet = null;
            try
            {
                Guid iid = s_iidFactory3;
                if (s_factory->QueryInterface(&iid, &factory3) < 0 || factory3 == null)
                {
                    return files;
                }

                // dwrite_3.h: IDWriteFactory3::GetSystemFontSet(IDWriteFontSet**), slot 35.
                if (((delegate* unmanaged<void*, void**, int>)(*(void***)factory3)[35])(factory3, &fontSet) < 0 || fontSet == null)
                {
                    return files;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // IDWriteFontSet: GetFontCount, slot 3; GetFontFaceReference(index, IDWriteFontFaceReference**), slot 4.
                void** fontSetTable = *(void***)fontSet;
                uint count = ((delegate* unmanaged<void*, uint>)fontSetTable[3])(fontSet);
                for (uint index = 0; index < count; index++)
                {
                    void* face = null;
                    IDWriteFontFile* file = null;
                    try
                    {
                        // IDWriteFontFaceReference::GetFontFile(IDWriteFontFile**), slot 8.
                        if (((delegate* unmanaged<void*, uint, void**, int>)fontSetTable[4])(fontSet, index, &face) >= 0 && face != null &&
                            ((delegate* unmanaged<void*, IDWriteFontFile**, int>)(*(void***)face)[8])(face, &file) >= 0 && file != null &&
                            GetLocalPath(file) is { } path && seen.Add(path))
                        {
                            files.Add(path);
                        }
                    }
                    finally
                    {
                        if (file != null) file->Release();
                        Release(face);
                    }
                }
            }
            finally
            {
                Release(fontSet);
                Release(factory3);
            }

            return files;
        }

        /// <summary>The path of a font file on this computer; null for another kind, such as a font not downloaded yet.</summary>
        private static string GetLocalPath(IDWriteFontFile* file)
        {
            void* loader = null;
            void* localLoader = null;
            try
            {
                // IDWriteFontFile: GetReferenceKey(void const**, UINT32*), slot 3; GetLoader(IDWriteFontFileLoader**), slot 4.
                void* key;
                uint keySize;
                if (((delegate* unmanaged<IDWriteFontFile*, void**, uint*, int>)file->lpVtbl[3])(file, &key, &keySize) < 0 ||
                    ((delegate* unmanaged<IDWriteFontFile*, void**, int>)file->lpVtbl[4])(file, &loader) < 0 || loader == null)
                {
                    return null;
                }

                Guid iid = s_iidLocalFontFileLoader;
                if (((delegate* unmanaged<void*, Guid*, void**, int>)(*(void***)loader)[0])(loader, &iid, &localLoader) < 0 || localLoader == null)
                {
                    return null;
                }

                // IDWriteLocalFontFileLoader: GetFilePathLengthFromKey(key, size, UINT32*), slot 4;
                // GetFilePathFromKey(key, size, WCHAR*, UINT32 with the terminating null), slot 5.
                void** loaderTable = *(void***)localLoader;
                uint length;
                if (((delegate* unmanaged<void*, void*, uint, uint*, int>)loaderTable[4])(localLoader, key, keySize, &length) < 0 || length == 0)
                {
                    return null;
                }

                char[] path = new char[length + 1];
                fixed (char* buffer = path)
                {
                    return ((delegate* unmanaged<void*, void*, uint, char*, uint, int>)loaderTable[5])(localLoader, key, keySize, buffer, length + 1) < 0
                        ? null
                        : new string(path, 0, (int)length);
                }
            }
            finally
            {
                Release(localLoader);
                Release(loader);
            }
        }

        private static void Release(void* unknown)
        {
            if (unknown != null)
            {
                ((delegate* unmanaged<void*, uint>)(*(void***)unknown)[2])(unknown);
            }
        }

        private static bool EnsureInitialized()
        {
            lock (s_lock)
            {
                if (s_initialized)
                {
                    return s_factory != null && s_systemCollection != null;
                }

                s_initialized = true;
                try
                {
                    delegate* unmanaged<int, void*, void*, int> createFactory = DWriteLoader.GetDWriteCreateFactoryFunctionPointer();
                    if (createFactory == null)
                    {
                        DWriteLoader.LoadDWrite();
                        createFactory = DWriteLoader.GetDWriteCreateFactoryFunctionPointer();
                    }

                    if (createFactory == null)
                    {
                        return false;
                    }

                    Guid iid = s_iidFactory;
                    IDWriteFactory* factory = null;
                    if (createFactory(DWRITE_FACTORY_TYPE_SHARED, &iid, &factory) < 0 || factory == null)
                    {
                        return false;
                    }

                    IDWriteFontCollection* collection = null;
                    if (factory->GetSystemFontCollection(&collection, 0) < 0 || collection == null)
                    {
                        factory->Release();
                        return false;
                    }

                    // Kept for the life of the process, like the DirectWrite module itself (see DWriteLoader).
                    s_factory = factory;
                    s_systemCollection = collection;
                    return true;
                }
                catch (Exception)
                {
                    // No DirectWrite (or it failed to load): portable fonts stay on the outline-geometry path.
                    return false;
                }
            }
        }
    }
}
