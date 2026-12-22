// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Runtime.InteropServices;
using System.Text;

namespace MS.Internal.Text.TextInterface
{
    /// <summary>
    /// Asks the operating system which font it would draw a character with: CoreText on Apple systems and fontconfig on
    /// Linux, which are also what Skia's SKFontManager.MatchCharacter asks there.
    /// </summary>
    internal static unsafe class PortableSystemFontFallback
    {
        private static volatile bool s_unavailable;

        /// <summary>
        /// Gets the file and the family name of the system's font for <paramref name="codePoint"/>. False when the system
        /// has no such service or no answer. The font need not have the character: fontconfig answers with its nearest font.
        /// </summary>
        internal static bool TryFindFont(uint codePoint, string language, out string path, out string familyName)
        {
            path = null;
            familyName = null;
            if (s_unavailable)
            {
                return false;
            }

            try
            {
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst())
                {
                    return CoreText.TryFindFont(codePoint, out path, out familyName);
                }

                if (OperatingSystem.IsLinux())
                {
                    return FontConfig.TryFindFont(codePoint, language, out path, out familyName);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                s_unavailable = true;
            }

            return false;
        }

        private static class CoreText
        {
            private const string CoreTextLibrary = "/System/Library/Frameworks/CoreText.framework/CoreText";
            private const string CoreFoundationLibrary = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

            // CTFont is immutable and may be used from any thread; this one lives as long as the process.
            private static nint s_baseFont;

            internal static bool TryFindFont(uint codePoint, out string path, out string familyName)
            {
                path = null;
                familyName = null;
                if (s_baseFont == 0)
                {
                    nint name = CreateString("Helvetica");
                    s_baseFont = CTFontCreateWithName(name, 12, 0);
                    CFRelease(name);
                }

                string text = char.ConvertFromUtf32(checked((int)codePoint));
                nint characters = CreateString(text);
                nint font = CTFontCreateForString(s_baseFont, characters, new CFRange { Length = text.Length });
                CFRelease(characters);
                if (font == 0)
                {
                    return false;
                }

                nint urlKey = CreateString("NSCTFontFileURLAttribute");
                nint url = CTFontCopyAttribute(font, urlKey);
                CFRelease(urlKey);
                if (url != 0)
                {
                    byte* buffer = stackalloc byte[1024];
                    if (CFURLGetFileSystemRepresentation(url, 1, buffer, 1024) != 0)
                    {
                        path = Marshal.PtrToStringUTF8((nint)buffer);
                    }

                    CFRelease(url);
                }

                nint family = CTFontCopyFamilyName(font);
                if (family != 0)
                {
                    char[] value = new char[checked((int)CFStringGetLength(family))];
                    fixed (char* destination = value)
                    {
                        CFStringGetCharacters(family, new CFRange { Length = value.Length }, destination);
                    }

                    familyName = new string(value);
                    CFRelease(family);
                }

                CFRelease(font);
                return path != null;
            }

            private static nint CreateString(string value)
            {
                fixed (char* characters = value)
                {
                    return CFStringCreateWithCharacters(0, characters, value.Length);
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CFRange
            {
                internal nint Location;
                internal nint Length;
            }

            [DllImport(CoreFoundationLibrary)] private static extern nint CFStringCreateWithCharacters(nint allocator, char* characters, nint length);
            [DllImport(CoreFoundationLibrary)] private static extern nint CFStringGetLength(nint value);
            [DllImport(CoreFoundationLibrary)] private static extern void CFStringGetCharacters(nint value, CFRange range, char* buffer);
            [DllImport(CoreFoundationLibrary)] private static extern byte CFURLGetFileSystemRepresentation(nint url, byte resolveAgainstBase, byte* buffer, nint length);
            [DllImport(CoreFoundationLibrary)] private static extern void CFRelease(nint value);
            [DllImport(CoreTextLibrary)] private static extern nint CTFontCreateWithName(nint name, double size, nint matrix);
            [DllImport(CoreTextLibrary)] private static extern nint CTFontCreateForString(nint font, nint value, CFRange range);
            [DllImport(CoreTextLibrary)] private static extern nint CTFontCopyAttribute(nint font, nint attribute);
            [DllImport(CoreTextLibrary)] private static extern nint CTFontCopyFamilyName(nint font);
        }

        private static class FontConfig
        {
            private const string Library = "libfontconfig.so.1";

            // Fontconfig is thread safe only from 2.10.91; a question is asked once per character, so one lock costs nothing.
            private static readonly object s_lock = new object();

            internal static bool TryFindFont(uint codePoint, string language, out string path, out string familyName)
            {
                path = null;
                familyName = null;
                lock (s_lock)
                {
                    nint pattern = FcPatternCreate();
                    nint characters = FcCharSetCreate();
                    FcCharSetAddChar(characters, codePoint);
                    FcPatternAddCharSet(pattern, "charset", characters);
                    FcCharSetDestroy(characters);

                    // "und-zsye" is how fontconfig names emoji: it prefers a color font to a text font that also has them.
                    string wanted = codePoint is >= 0x1F000 and <= 0x1FAFF ? "und-zsye" : language;
                    if (!string.IsNullOrEmpty(wanted))
                    {
                        FcPatternAddString(pattern, "lang", wanted);
                    }

                    FcConfigSubstitute(0, pattern, 0 /* FcMatchPattern */);
                    FcDefaultSubstitute(pattern);
                    nint match = FcFontMatch(0, pattern, out _);
                    if (match != 0)
                    {
                        path = GetString(match, "file");
                        familyName = GetString(match, "family");
                        FcPatternDestroy(match);
                    }

                    FcPatternDestroy(pattern);
                }

                return path != null;
            }

            private static string GetString(nint pattern, string name) =>
                FcPatternGetString(pattern, name, 0, out nint value) == 0 ? Marshal.PtrToStringUTF8(value) : null;

            [DllImport(Library)] private static extern nint FcPatternCreate();
            [DllImport(Library)] private static extern void FcPatternDestroy(nint pattern);
            [DllImport(Library)] private static extern int FcPatternAddCharSet(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nint characters);
            [DllImport(Library)] private static extern int FcPatternAddString(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
            [DllImport(Library)] private static extern int FcPatternGetString(nint pattern, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int index, out nint value);
            [DllImport(Library)] private static extern nint FcCharSetCreate();
            [DllImport(Library)] private static extern void FcCharSetDestroy(nint characters);
            [DllImport(Library)] private static extern int FcCharSetAddChar(nint characters, uint codePoint);
            [DllImport(Library)] private static extern int FcConfigSubstitute(nint config, nint pattern, int kind);
            [DllImport(Library)] private static extern void FcDefaultSubstitute(nint pattern);
            [DllImport(Library)] private static extern nint FcFontMatch(nint config, nint pattern, out int result);
        }
    }
}
