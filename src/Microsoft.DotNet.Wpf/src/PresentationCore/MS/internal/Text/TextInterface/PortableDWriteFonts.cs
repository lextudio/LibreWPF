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
        private static readonly Dictionary<(string Path, uint FaceIndex, FontSimulations Simulations), (IntPtr Font, IntPtr FontFace)> s_cache =
            new Dictionary<(string, uint, FontSimulations), (IntPtr, IntPtr)>();

        /// <summary>
        /// The shared DirectWrite font and font face for face <paramref name="faceIndex"/> of the font file at
        /// <paramref name="filePath"/>. The pointers are owned by this cache (callers AddRef what they hand out). False
        /// (both zero) when DirectWrite is unavailable, the file is not a supported font, or the font is not in the
        /// system font collection.
        /// </summary>
        internal static bool TryGet(string filePath, uint faceIndex, FontSimulations simulations, out IntPtr font, out IntPtr fontFace)
        {
            font = IntPtr.Zero;
            fontFace = IntPtr.Zero;
            if (string.IsNullOrEmpty(filePath))
            {
                return false;
            }

            var key = (filePath, faceIndex, simulations);
            lock (s_cache)
            {
                if (!s_cache.TryGetValue(key, out (IntPtr Font, IntPtr FontFace) entry))
                {
                    TryCreate(filePath, faceIndex, simulations, out entry.Font, out entry.FontFace);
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
        private static bool TryCreate(string filePath, uint faceIndex, FontSimulations simulations, out IntPtr font, out IntPtr fontFace)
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

                if (s_factory->CreateFontFace(faceType, 1, &file, faceIndex, (DWRITE_FONT_SIMULATIONS)(int)simulations, &face) < 0 || face == null)
                {
                    return false;
                }

                if (s_systemCollection->GetFontFromFontFace(face, &dwriteFont) < 0 || dwriteFont == null)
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
