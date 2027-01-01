// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using ProGpuMappedFontData = ProGPU.Text.MappedFontData;
using ProGpuSfntFontFace = ProGPU.Text.SfntFontFace;
using ProGpuOpenTypeScriptResolver = ProGPU.Text.OpenTypeScriptResolver;
using ProGpuOpenTypeTag = ProGPU.Text.Shaping.OpenTypeTag;
using ProGpuUnicodeShapingProperties = ProGPU.Text.UnicodeShapingProperties;
using ProGpuSfntGlyphBounds = ProGPU.Text.SfntGlyphBounds;
using ProGpuSfntFontSubsetter = ProGPU.Text.SfntFontSubsetter;
using ProGpuSfntHorizontalGlyphMetrics = ProGPU.Text.SfntHorizontalGlyphMetrics;
using ProGpuSfntSimpleGlyphMetrics = ProGPU.Text.SfntSimpleGlyphMetrics;
using ProGpuSfntSimpleGlyphRun = ProGPU.Text.SfntSimpleGlyphRun;
using ProGpuSfntSimpleGlyphShaper = ProGPU.Text.SfntSimpleGlyphShaper;

namespace MS.Internal.Text.TextInterface
{
    internal enum FactoryType
    {
        Shared,
        Isolated
    }

    internal enum FontWeight
    {
        Thin = 100,
        ExtraLight = 200,
        UltraLight = 200,
        Light = 300,
        Normal = 400,
        Regular = 400,
        Medium = 500,
        DemiBold = 600,
        SemiBOLD = 600,
        Bold = 700,
        ExtraBold = 800,
        UltraBold = 800,
        Black = 900,
        Heavy = 900,
        ExtraBlack = 950,
        UltraBlack = 950
    }

    internal enum FontStyle
    {
        Normal = 0,
        Oblique = 1,
        Italic = 2
    }

    internal enum FontStretch
    {
        Undefined = 0,
        UltraCondensed = 1,
        ExtraCondensed = 2,
        Condensed = 3,
        SemiCondensed = 4,
        Normal = 5,
        Medium = 5,
        SemiExpanded = 6,
        Expanded = 7,
        ExtraExpanded = 8,
        UltraExpanded = 9
    }

    [Flags]
    internal enum FontSimulations
    {
        None = 0x0000,
        Bold = 0x0001,
        Oblique = 0x0002
    }

    internal enum FontFaceType
    {
        CFF,
        TrueType,
        TrueTypeCollection,
        Type1,
        Vector,
        Bitmap,
        Unknown
    }

    internal enum OpenTypeTableTag
    {
        TTO_GSUB = 0x47535542,
        TTO_GPOS = 0x47504F53,
        TTO_GDEF = 0x47444546
    }

    internal enum InformationalStringID
    {
        CopyrightNotice,
        VersionStrings,
        Trademark,
        Manufacturer,
        Designer,
        DesignerURL,
        Description,
        FontVendorURL,
        LicenseDescription,
        SampleText,
        Win32SubFamilyNames,
        WIN32FamilyNames,
        PreferredSubFamilyNames,
        PreferredFamilyNames
    }

    internal enum DWriteFontFeatureTag
    {
        AlternateAnnotationForms,
        AlternateHalfWidth,
        AlternativeFractions,
        CapitalSpacing,
        CaseSensitiveForms,
        ContextualAlternates,
        ContextualLigatures,
        ContextualSwash,
        DiscretionaryLigatures,
        ExpertForms,
        Fractions,
        FullWidth,
        HalfWidth,
        HistoricalForms,
        HistoricalLigatures,
        HojoKanjiForms,
        JIS04Forms,
        JIS78Forms,
        JIS83Forms,
        JIS90Forms,
        Kerning,
        LiningFigures,
        MathematicalGreek,
        NLCKanjiForms,
        OldStyleFigures,
        Ordinals,
        PetiteCapitals,
        PetiteCapitalsFromCapitals,
        ProportionalAlternateWidth,
        ProportionalFigures,
        ProportionalWidths,
        QuarterWidths,
        RubyNotationForms,
        ScientificInferiors,
        SimplifiedForms,
        SlashedZero,
        SmallCapitals,
        SmallCapitalsFromCapitals,
        StandardLigatures,
        StylisticAlternates,
        StylisticSet1,
        StylisticSet2,
        StylisticSet3,
        StylisticSet4,
        StylisticSet5,
        StylisticSet6,
        StylisticSet7,
        StylisticSet8,
        StylisticSet9,
        StylisticSet10,
        StylisticSet11,
        StylisticSet12,
        StylisticSet13,
        StylisticSet14,
        StylisticSet15,
        StylisticSet16,
        StylisticSet17,
        StylisticSet18,
        StylisticSet19,
        StylisticSet20,
        Subscript,
        Superscript,
        Swash,
        TabularFigures,
        ThirdWidths,
        Titling,
        TraditionalForms,
        TraditionalNameForms,
        Unicase
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DWriteFontFeature
    {
        internal DWriteFontFeatureTag nameTag;
        internal uint parameter;

        internal DWriteFontFeature(DWriteFontFeatureTag nameTag, uint parameter)
        {
            this.nameTag = nameTag;
            this.parameter = parameter;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GlyphOffset
    {
        internal int du;
        internal int dv;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GlyphMetrics
    {
        internal int LeftSideBearing;
        internal uint AdvanceWidth;
        internal int RightSideBearing;
        internal int TopSideBearing;
        internal uint AdvanceHeight;
        internal int BottomSideBearing;
        internal int VerticalOriginY;
    }

    internal sealed class FontMetrics
    {
        internal ushort DesignUnitsPerEm = 1;
        internal ushort Ascent;
        internal ushort Descent;
        internal short LineGap;
        internal ushort CapHeight;
        internal ushort XHeight;
        internal short UnderlinePosition;
        internal ushort UnderlineThickness;
        internal short StrikethroughPosition;
        internal ushort StrikethroughThickness;

        /// <summary>
        /// Takes ascent, descent and line gap from the OS/2 table as DirectWrite does, and with it WPF: the typographic
        /// values where the font asks for them (USE_TYPO_METRICS, whatever the version of the table: Cambria Math), else the Windows values and what the
        /// hhea values this instance holds have above them.
        /// </summary>
        internal void UseDirectWriteLineMetrics(ReadOnlySpan<byte> os2)
        {
            const ushort UseTypoMetrics = 1 << 7;

            ushort selection = BinaryPrimitives.ReadUInt16BigEndian(os2.Slice(62));
            if ((selection & UseTypoMetrics) != 0)
            {
                Ascent = (ushort)Math.Max((short)0, BinaryPrimitives.ReadInt16BigEndian(os2.Slice(68)));
                Descent = (ushort)Math.Max(0, -BinaryPrimitives.ReadInt16BigEndian(os2.Slice(70)));
                LineGap = BinaryPrimitives.ReadInt16BigEndian(os2.Slice(72));
                return;
            }

            int hheaHeight = Ascent + Descent + LineGap;
            ushort winAscent = BinaryPrimitives.ReadUInt16BigEndian(os2.Slice(74));
            ushort winDescent = BinaryPrimitives.ReadUInt16BigEndian(os2.Slice(76));
            if (winAscent == 0 && winDescent == 0)
            {
                return;
            }

            // Some fonts store a negative descent in this unsigned field.
            if (winDescent > short.MaxValue)
            {
                winDescent = (ushort)-(short)winDescent;
            }

            Ascent = winAscent;
            Descent = winDescent;
            LineGap = (short)Math.Clamp(hheaHeight - winAscent - winDescent, 0, short.MaxValue);
        }

        /// <summary>
        /// The metrics of the text at a size in pixels, as GDI has them: ascent, descent and line gap are whole pixels, and
        /// the VDMX table of the font, where it has one, says how high its hinted glyphs are.
        /// </summary>
        internal FontMetrics GetGdiCompatibleMetrics(double pixelsPerEm, ReadOnlySpan<byte> vdmx)
        {
            if (!(pixelsPerEm > 0) || !double.IsFinite(pixelsPerEm) || DesignUnitsPerEm == 0)
            {
                return this;
            }

            double scale = pixelsPerEm / DesignUnitsPerEm;
            double ascent = Round(Ascent * scale);
            double descent = Round(Descent * scale);
            if (TryGetVerticalDeviceMetrics(vdmx, Round(pixelsPerEm), out int deviceAscent, out int deviceDescent))
            {
                (ascent, descent) = (deviceAscent, deviceDescent);
            }

            var metrics = (FontMetrics)MemberwiseClone();
            metrics.Ascent = (ushort)Math.Clamp(Round(ascent / scale), 0, ushort.MaxValue);
            metrics.Descent = (ushort)Math.Clamp(Round(descent / scale), 0, ushort.MaxValue);
            metrics.LineGap = (short)Math.Clamp(Round(Round(LineGap * scale) / scale), short.MinValue, short.MaxValue);
            return metrics;

            static double Round(double value) => Math.Floor(value + 0.5);
        }

        private static bool TryGetVerticalDeviceMetrics(ReadOnlySpan<byte> vdmx, double pixelsPerEm, out int ascent, out int descent)
        {
            ascent = descent = 0;
            if (vdmx.Length < 6)
            {
                return false;
            }

            int ratioCount = BinaryPrimitives.ReadUInt16BigEndian(vdmx.Slice(4));
            int groupOffsets = 6 + ratioCount * 4;
            if (vdmx.Length < groupOffsets + ratioCount * 2)
            {
                return false;
            }

            for (int ratio = 0; ratio < ratioCount; ratio++)
            {
                // The character set, then the ratio x : yStart..yEnd; 0 : 0..0 stands for every ratio. DirectWrite leaves
                // out character set 0 (Tahoma has only that one). Pixels are square here.
                ReadOnlySpan<byte> record = vdmx.Slice(6 + ratio * 4, 4);
                bool everyRatio = record[1] == 0 && record[2] == 0 && record[3] == 0;
                if (record[0] != 1 || !(everyRatio || (record[2] <= record[1] && record[1] <= record[3])))
                {
                    continue;
                }

                int group = BinaryPrimitives.ReadUInt16BigEndian(vdmx.Slice(groupOffsets + ratio * 2));
                if (vdmx.Length < group + 4)
                {
                    return false;
                }

                int count = BinaryPrimitives.ReadUInt16BigEndian(vdmx.Slice(group));
                for (int index = 0; index < count && vdmx.Length >= group + 10 + index * 6; index++)
                {
                    ReadOnlySpan<byte> entry = vdmx.Slice(group + 4 + index * 6, 6);
                    if (BinaryPrimitives.ReadUInt16BigEndian(entry) == pixelsPerEm)
                    {
                        ascent = BinaryPrimitives.ReadInt16BigEndian(entry.Slice(2));
                        descent = -BinaryPrimitives.ReadInt16BigEndian(entry.Slice(4));
                        return true;
                    }
                }

                return false;
            }

            return false;
        }

        internal double Baseline => DesignUnitsPerEm == 0 ? 0 : (Ascent + LineGap * 0.5) / DesignUnitsPerEm;

        internal double LineSpacing => DesignUnitsPerEm == 0 ? 0 : (double)(Ascent + Descent + LineGap) / DesignUnitsPerEm;
    }

    internal interface IClassification
    {
        void GetCharAttribute(
            int unicodeScalar,
            out bool isCombining,
            out bool needsCaretInfo,
            out bool isIndic,
            out bool isDigit,
            out bool isLatin,
            out bool isStrong);
    }

    internal interface IFontSource
    {
        bool IsFile { get; }
        bool IsComposite { get; }
        Uri Uri { get; }
        bool IsAppSpecific { get; }
        string GetUriString();
        string ToStringUpperInvariant();
        DateTime GetLastWriteTimeUtc();
        UnmanagedMemoryStream GetUnmanagedStream();
        void TestFileOpenable();
        Stream GetStream();
    }

    internal interface IFontSourceFactory
    {
        IFontSource Create(string uriString);
    }

    internal static class LocalizedErrorMsgs
    {
        internal static string EnumeratorNotStarted { get; set; }
        internal static string EnumeratorReachedEnd { get; set; }
    }

    internal sealed class LocalizedStrings : Dictionary<CultureInfo, string>
    {
        internal uint StringsCount => checked((uint)Count);

        internal bool FindLocaleName(string localeName, out uint index)
        {
            uint current = 0;
            foreach (CultureInfo cultureInfo in Keys)
            {
                if (string.Equals(cultureInfo.Name, localeName, StringComparison.OrdinalIgnoreCase))
                {
                    index = current;
                    return true;
                }

                current++;
            }

            index = uint.MaxValue;
            return false;
        }

        internal string GetLocaleName(uint index)
        {
            return GetAt(index).Key.Name;
        }

        internal string GetString(uint index)
        {
            return GetAt(index).Value;
        }

        private KeyValuePair<CultureInfo, string> GetAt(uint index)
        {
            uint current = 0;
            foreach (KeyValuePair<CultureInfo, string> pair in this)
            {
                if (current == index)
                {
                    return pair;
                }

                current++;
            }

            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    internal sealed unsafe class Factory
    {
        private readonly IFontSourceCollectionFactory _fontSourceCollectionFactory;
        private readonly IFontSourceFactory _fontSourceFactory;
        private FontCollection _systemFontCollection;
        private readonly object _systemFontCollectionLock = new object();

        private Factory(IFontSourceCollectionFactory fontSourceCollectionFactory, IFontSourceFactory fontSourceFactory)
        {
            _fontSourceCollectionFactory = fontSourceCollectionFactory;
            _fontSourceFactory = fontSourceFactory;
        }

        internal Native.IDWriteFactory* DWriteFactory => null;

        internal static Factory Create(
            FactoryType factoryType,
            IFontSourceCollectionFactory fontSourceCollectionFactory,
            IFontSourceFactory fontSourceFactory)
        {
            return new Factory(fontSourceCollectionFactory, fontSourceFactory);
        }

        internal FontFile CreateFontFile(Uri filePathUri)
        {
            CreateFontSource(filePathUri)?.TestFileOpenable();
            return new FontFile(filePathUri);
        }

        internal FontFace CreateFontFace(Uri filePathUri, uint faceIndex)
        {
            return CreateFontFace(filePathUri, faceIndex, FontSimulations.None);
        }

        internal FontFace CreateFontFace(Uri filePathUri, uint faceIndex, FontSimulations fontSimulationFlags)
        {
            PortableFontData fontData = PortableFontData.LoadFace(filePathUri, CreateFontSource(filePathUri), faceIndex);
            Font font = Font.CreateStandalone(fontData, fontSimulationFlags);
            return font.GetFontFace();
        }

        internal FontCollection GetSystemFontCollection()
        {
            if (_systemFontCollection == null)
            {
                lock (_systemFontCollectionLock)
                {
                    if (_systemFontCollection == null)
                    {
                        long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                        _systemFontCollection = FontCollection.FromSystemUris(GetSystemFontUris(), _fontSourceFactory);
                        if (Environment.GetEnvironmentVariable("LIBREWPF_TRACE_FONTS") != null)
                        {
                            Console.Error.WriteLine("LibreWPF system font collection built in " +
                                System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds.ToString("0") + " ms");
                        }
                    }
                }
            }

            return _systemFontCollection;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<(uint CodePoint, string Language), FontFamily> _characterFamilies = new();

        /// <summary>
        /// The font family for a character that no family of the text has: the one the operating system would use, else
        /// any font of the system collection with the character, else null. The answer is kept for the life of the process.
        /// </summary>
        internal FontFamily MatchCharacter(uint codePoint, CultureInfo culture)
        {
            switch (Rune.IsValid(codePoint) ? Rune.GetUnicodeCategory(new Rune(codePoint)) : UnicodeCategory.Surrogate)
            {
                // These have no glyph to find, or, in the private use area, a different one in every font.
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.Surrogate:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.SpaceSeparator:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                    return null;
            }

            return _characterFamilies.GetOrAdd((codePoint, culture?.IetfLanguageTag ?? string.Empty), FindCharacterFamily);
        }

        private FontFamily FindCharacterFamily((uint CodePoint, string Language) key)
        {
            FontCollection fonts = GetSystemFontCollection();
            if (PortableSystemFontFallback.TryFindFont(key.CodePoint, key.Language, out string path, out string familyName) &&
                PortableFontData.IsSupportedFontPath(path) && !PortableFontData.IsLastResortFont(path))
            {
                // The system may answer with a font outside the folders of the collection, such as a downloaded one.
                FontFamily family = fonts.FindFamilyOfFile(path, familyName, key.CodePoint) ??
                    FontCollection.FromUris(new[] { new Uri(path, UriKind.Absolute) }, _fontSourceFactory)
                        .FindFamilyOfFile(path, familyName, key.CodePoint);
                if (family != null)
                {
                    return family;
                }
            }

            return fonts.FindFamilyWithCharacter(key.CodePoint);
        }

        internal FontCollection GetFontCollection(Uri uri)
        {
            ArgumentNullException.ThrowIfNull(uri);

            IFontSourceCollection fontSources = _fontSourceCollectionFactory?.Create(uri.AbsoluteUri);
            if (fontSources != null)
            {
                return FontCollection.FromFontSources(fontSources);
            }

            return FontCollection.FromUris(new[] { uri }, _fontSourceFactory);
        }

        internal TextAnalyzer CreateTextAnalyzer()
        {
            return new TextAnalyzer();
        }

        internal static bool IsLocalUri(Uri uri)
        {
            return uri.IsFile && uri.IsLoopback && !uri.IsUnc;
        }

        private IFontSource CreateFontSource(Uri uri)
        {
            return _fontSourceFactory?.Create(uri.AbsoluteUri);
        }

        private static IEnumerable<Uri> GetSystemFontUris()
        {
            string bundledSymbolFont = Path.Combine(
                AppContext.BaseDirectory,
                "LibreWPF",
                "Fonts",
                "LibreWPF.FluentSymbols.ttf");

            // Fonts that come with a Store application, such as Cascadia Code with Windows Terminal, are in no font folder.
            return EnumerateSystemFontUris(
                bundledSymbolFont,
                GetSystemFontDirectories(),
                OperatingSystem.IsWindows() ? PortableDWriteFonts.GetSystemFontFiles() : Array.Empty<string>());
        }

        internal static IEnumerable<Uri> EnumerateSystemFontUris(
            string bundledSymbolFont, IEnumerable<string> directories, IEnumerable<string> otherFiles = null)
        {
            // Discovery roots may overlap, including the bundled source. Keep the
            // first exact source URI before opening/parsing files, without merging
            // distinct files, TTC faces or explicitly supplied custom collections.
            var sources = new HashSet<string>(StringComparer.Ordinal);
            if (File.Exists(bundledSymbolFont))
            {
                var uri = new Uri(bundledSymbolFont, UriKind.Absolute);
                sources.Add(uri.AbsoluteUri);
                yield return uri;
            }

            // Application fonts come before the OS directories so a payload that ships a family
            // gets the version it was tested with even when the same family is installed.
            foreach (Uri applicationFont in ApplicationFonts.GetFontUris())
            {
                if (sources.Add(applicationFont.AbsoluteUri))
                {
                    yield return applicationFont;
                }
            }

            var searchedDirectories = new List<string>();
            foreach (string directory in directories)
            {
                if (!Directory.Exists(directory))
                {
                    continue;
                }

                searchedDirectories.Add(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar);

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (string file in files)
                {
                    if (PortableFontData.IsSupportedFontPath(file))
                    {
                        var uri = new Uri(file, UriKind.Absolute);
                        if (sources.Add(uri.AbsoluteUri))
                        {
                            yield return uri;
                        }
                    }
                }
            }

            if (otherFiles == null)
            {
                yield break;
            }

            foreach (string file in otherFiles)
            {
                // DirectWrite writes the names of files in its own case (C:\WINDOWS\FONTS\ARIAL.TTF).
                if (PortableFontData.IsSupportedFontPath(file) &&
                    !searchedDirectories.Exists(directory => file.StartsWith(directory, StringComparison.OrdinalIgnoreCase)))
                {
                    var uri = new Uri(file, UriKind.Absolute);
                    if (sources.Add(uri.AbsoluteUri))
                    {
                        yield return uri;
                    }
                }
            }
        }

        private static IEnumerable<string> GetSystemFontDirectories()
        {
            if (OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst())
            {
                // Read-only system fonts, in subfolders (Core, CoreUI, ...): the enumeration above is recursive.
                yield return "/System/Library/Fonts";
            }
            else if (OperatingSystem.IsAndroid())
            {
                // OperatingSystem.IsLinux() is false on Android; its system fonts are in /system/fonts.
                yield return "/system/fonts";
            }
            else if (OperatingSystem.IsMacOS())
            {
                // With its subfolder Supplemental: the enumeration above is recursive.
                yield return "/System/Library/Fonts";
                yield return "/Library/Fonts";
                yield return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library",
                    "Fonts");
            }
            else if (OperatingSystem.IsLinux())
            {
                yield return "/usr/share/fonts";
                yield return "/usr/local/share/fonts";
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fonts");
                yield return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local",
                    "share",
                    "fonts");
            }
            else if (OperatingSystem.IsWindows())
            {
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
                // Fonts installed for the current user only (Windows 10 1809+).
                yield return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft",
                    "Windows",
                    "Fonts");
            }
        }
    }

    internal sealed class FontCollection
    {
        internal static readonly FontCollection Empty = new FontCollection(Array.Empty<FontFamily>());

        private static readonly (string FamilyName, string[] Candidates)[] s_portableFamilyAliases =
        {
            // No symbol font here: where none of these is installed, LastResortFamily picks a family that has letters.
            ("Arial", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Segoe UI", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Segoe UI Light", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Segoe UI Semibold", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Segoe Fluent Icons", new[] { "LibreWPF Fluent Symbols" }),
            ("Segoe MDL2 Assets", new[] { "LibreWPF Fluent Symbols" }),
            ("Calibri", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Cambria", new[] { "Georgia", "Times New Roman", "Times", "Liberation Serif", "DejaVu Serif", "Noto Serif" }),
            ("Consolas", new[] { "Menlo", "Monaco", "Courier New", "Courier", "Liberation Mono", "DejaVu Sans Mono", "Noto Sans Mono" }),
            ("Comic Sans MS", new[] { "Comic Sans MS", "Comic Sans", "Comic Relief", "Chilanka", "URW Chancery L", "Z003", "Arial", "Helvetica Neue", "Helvetica", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Courier New", new[] { "Courier New", "Courier", "Menlo", "Monaco", "Liberation Mono", "DejaVu Sans Mono", "Noto Sans Mono" }),
            ("Microsoft Sans Serif", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Tahoma", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Verdana", new[] { "Arial", "Helvetica Neue", "Helvetica", "SF Pro Text", ".SF NS Text", "Roboto", "Liberation Sans", "DejaVu Sans", "Noto Sans" }),
            ("Times New Roman", new[] { "Times New Roman", "Times", "Georgia", "Liberation Serif", "DejaVu Serif", "Noto Serif" })
        };

        private readonly IReadOnlyList<FontFamily> _families;

        internal FontCollection(IReadOnlyList<FontFamily> families)
        {
            _families = families;
        }

        internal static FontCollection FromUris(IEnumerable<Uri> uris, IFontSourceFactory fontSourceFactory)
        {
            var fonts = new List<PortableFontData>();

            foreach (Uri uri in uris)
            {
                IFontSource fontSource = fontSourceFactory?.Create(uri.AbsoluteUri);
                fonts.AddRange(LoadFaces(fontSource, uri));
            }

            return FromFontData(fonts);
        }

        internal static FontCollection FromSystemUris(IEnumerable<Uri> uris, IFontSourceFactory fontSourceFactory)
        {
            // Only this sealed, owned factory guarantees file sources without
            // custom callbacks. All custom factories and explicit collections
            // retain their original sequential opening and callback behavior.
            if (fontSourceFactory is not MS.Internal.FontCache.FontSourceFactory)
            {
                return FromUris(uris, fontSourceFactory);
            }

            var sources = new List<(Uri Uri, IFontSource Source, string Path)>();
            foreach (Uri uri in uris)
            {
                IFontSource source = fontSourceFactory.Create(uri.AbsoluteUri);
                sources.Add((uri, source, source.IsFile ? source.Uri.LocalPath : null));
            }

            var fonts = new List<PortableFontData>();
            if (sources.Count < 32 || Environment.ProcessorCount == 1 || OperatingSystem.IsBrowser() || sources.Exists(source => source.Path == null))
            {
                foreach (var source in sources)
                {
                    fonts.AddRange(LoadFaces(source.Source, source.Uri));
                }
                return FromFontData(fonts);
            }

            var faces = new IReadOnlyList<PortableFontData>[sources.Count];
            var failures = new ExceptionDispatchInfo[sources.Count];
            void ReadSource(int index)
            {
                var source = sources[index];
                try
                {
                    faces[index] = PortableFontData.LoadFileCatalogFaces(source.Uri, source.Source, source.Path);
                }
                catch (Exception ex) when (ex is FileFormatException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
                {
                    // Preserve the original per-file catalog rejection policy.
                }
                catch (Exception ex)
                {
                    failures[index] = ExceptionDispatchInfo.Capture(ex);
                }
            }

            Parallel.For(0, sources.Count,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) },
                ReadSource);

            // Completion order never selects a family or face. Publish original
            // source/TTC order, and rethrow the first original fatal error without
            // replacing its type with Parallel.For's AggregateException wrapper.
            for (int index = 0; index < sources.Count; index++)
            {
                failures[index]?.Throw();
                if (faces[index] != null) fonts.AddRange(faces[index]);
            }
            return FromFontData(fonts);
        }

        internal static FontCollection FromFontSources(IEnumerable<IFontSource> fontSources)
        {
            List<PortableFontData> fonts = new List<PortableFontData>();

            foreach (IFontSource fontSource in fontSources)
            {
                if (fontSource.IsComposite)
                {
                    continue;
                }

                fonts.AddRange(LoadFaces(fontSource, fontSource.Uri));
            }

            return FromFontData(fonts);
        }

        private static IReadOnlyList<PortableFontData> LoadFaces(IFontSource fontSource, Uri uri)
        {
            try
            {
                return PortableFontData.LoadFaces(uri, fontSource);
            }
            catch (Exception ex) when (ex is FileFormatException || ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                return Array.Empty<PortableFontData>();
            }
        }

        private static FontCollection FromFontData(IEnumerable<PortableFontData> fontData)
        {
            Dictionary<string, List<Font>> familyMap = new Dictionary<string, List<Font>>(StringComparer.OrdinalIgnoreCase);

            foreach (PortableFontData data in fontData)
            {
                string familyName = data.FamilyName;
                if (!familyMap.TryGetValue(familyName, out List<Font> familyFonts))
                {
                    familyFonts = new List<Font>();
                    familyMap.Add(familyName, familyFonts);
                }

                familyFonts.Add(new Font(data, FontSimulations.None));
            }

            List<FontFamily> families = new List<FontFamily>(familyMap.Count);
            foreach (KeyValuePair<string, List<Font>> pair in familyMap)
            {
                LocalizedStrings familyNames = pair.Value.Count > 0
                    ? pair.Value[0].FontData.GetNameStrings(PortableFontData.NameIdPreferredFamily, PortableFontData.NameIdFamily, pair.Key)
                    : PortableFontData.CreateInvariantStrings(pair.Key);

                FontFamily family = new FontFamily(pair.Key, familyNames, pair.Value);
                foreach (Font font in pair.Value)
                {
                    font.SetFamily(family);
                }

                families.Add(family);
            }

            families.Sort((left, right) => string.Compare(left.OrdinalName, right.OrdinalName, StringComparison.OrdinalIgnoreCase));
            return families.Count == 0 ? Empty : new FontCollection(families);
        }

        internal uint FamilyCount => checked((uint)_families.Count);

        internal FontFamily this[uint familyIndex] => _families[checked((int)familyIndex)];

        internal FontFamily this[string familyName]
        {
            get
            {
                return FindFamilyName(familyName, out uint index) ? this[index] : null;
            }
        }

        /// <summary>The family of exactly this name, without the stand-ins for a family that is not installed.</summary>
        internal FontFamily FindInstalledFamily(string familyName)
        {
            return TryFindFamilyName(familyName, out uint index) ? this[index] : null;
        }

        internal static bool HasStandIn(string familyName)
        {
            foreach ((string aliasName, _) in s_portableFamilyAliases)
            {
                if (string.Equals(aliasName, familyName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        internal bool FindFamilyName(string familyName, out uint index)
        {
            if (TryFindFamilyName(familyName, out index))
            {
                return true;
            }

            foreach ((string aliasName, string[] candidates) in s_portableFamilyAliases)
            {
                if (!string.Equals(aliasName, familyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (string candidate in candidates)
                {
                    if (TryFindFamilyName(candidate, out index))
                    {
                        return true;
                    }
                }

                break;
            }

            index = uint.MaxValue;
            return false;
        }

        /// <summary>
        /// The family to use where neither "Arial", WPF's last resort, nor one of its stand-ins is installed, as in a
        /// browser that has only the fonts the application registered: the first family that is not a symbol font,
        /// or null for an empty collection.
        /// </summary>
        internal FontFamily LastResortFamily
        {
            get
            {
                foreach (FontFamily family in _families)
                {
                    if (!family.OrdinalName.Contains("Symbol", StringComparison.OrdinalIgnoreCase))
                    {
                        return family;
                    }
                }

                return _families.Count > 0 ? _families[0] : null;
            }
        }

        /// <summary>
        /// The family with a face in the font file at <paramref name="path"/> that has the character. A collection file
        /// can hold several families; the one called <paramref name="familyName"/> is preferred.
        /// </summary>
        internal FontFamily FindFamilyOfFile(string path, string familyName, uint codePoint)
        {
            FontFamily found = null;
            foreach (FontFamily family in _families)
            {
                bool named = string.Equals(family.OrdinalName, familyName, StringComparison.OrdinalIgnoreCase);
                if (found != null && !named)
                {
                    continue;
                }

                foreach (Font font in family.InstalledFonts)
                {
                    if (font.FontData.SourceUri.IsFile &&
                        string.Equals(font.FontData.SourceUri.LocalPath, path, StringComparison.Ordinal) &&
                        font.HasCharacter(codePoint))
                    {
                        if (named)
                        {
                            return family;
                        }

                        found = family;
                        break;
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// The first family with the character, a color font first for an emoji, or null. It reads only the character map
        /// of each font: loading every font would keep them all in memory.
        /// </summary>
        internal FontFamily FindFamilyWithCharacter(uint codePoint)
        {
            bool wantsColor = codePoint is >= 0x1F000 and <= 0x1FAFF;
            FontFamily found = null;
            foreach (FontFamily family in _families)
            {
                foreach (Font font in family.InstalledFonts)
                {
                    if (found != null && !font.FontData.HasColorGlyphs || !font.FontData.MapsCharacter(codePoint))
                    {
                        continue;
                    }

                    if (!wantsColor || font.FontData.HasColorGlyphs)
                    {
                        return family;
                    }

                    found ??= family;
                }
            }

            return found;
        }

        private bool TryFindFamilyName(string familyName, out uint index)
        {
            for (int i = 0; i < _families.Count; i++)
            {
                if (string.Equals(_families[i].OrdinalName, familyName, StringComparison.OrdinalIgnoreCase))
                {
                    index = checked((uint)i);
                    return true;
                }
            }

            index = uint.MaxValue;
            return false;
        }

        internal Font GetFontFromFontFace(FontFace fontFace)
        {
            ArgumentNullException.ThrowIfNull(fontFace);

            Font faceFont = fontFace.Font;
            if (faceFont != null)
            {
                return faceFont;
            }

            for (int familyIndex = 0; familyIndex < _families.Count; familyIndex++)
            {
                foreach (Font font in _families[familyIndex])
                {
                    if (font.FontData.HasSameSource(fontFace.FontData))
                    {
                        return font;
                    }
                }
            }

            return Font.CreateStandalone(fontFace.FontData, fontFace.SimulationFlags);
        }
    }

    internal sealed class FontFamily : IEnumerable<Font>
    {
        private readonly IReadOnlyList<Font> _fonts;
        private readonly Dictionary<(PortableFontData Data, FontSimulations Simulations), Font> _weightFonts = new();
        private Font _regularFont;
        private IReadOnlyList<Font> _members;

        internal FontFamily(string ordinalName, LocalizedStrings familyNames, IReadOnlyList<Font> fonts)
        {
            OrdinalName = ordinalName;
            FamilyNames = familyNames;
            _fonts = fonts;
        }

        internal LocalizedStrings FamilyNames { get; }

        internal bool IsPhysical => true;

        internal bool IsComposite => false;

        internal string OrdinalName { get; }

        internal uint Count => checked((uint)Members.Count);

        /// <summary>The faces that are in font files.</summary>
        internal IReadOnlyList<Font> InstalledFonts => _fonts;

        /// <summary>The faces of the family as DirectWrite lists them: those of the files, then the simulated ones.</summary>
        private IReadOnlyList<Font> Members =>
            _members ?? System.Threading.Interlocked.CompareExchange(ref _members, AddSimulatedFonts(), null) ?? _members;

        // The regular face speaks for the family; the first one can be a light one (Yu Gothic).
        internal FontMetrics Metrics => RegularFont?.Metrics ?? new FontMetrics();

        private Font RegularFont =>
            _regularFont ??= FindNearestFont(FontWeight.Normal, FontStretch.Normal, FontStyle.Normal);

        internal FontMetrics DisplayMetrics(float emSize, float pixelsPerDip)
        {
            return RegularFont?.DisplayMetrics(emSize, pixelsPerDip) ?? new FontMetrics();
        }

        internal Font GetFirstMatchingFont(FontWeight weight, FontStretch stretch, FontStyle style)
        {
            Font font = FindNearestFont(weight, stretch, style);
            return font == null ? null : GetWeightedFont(font, weight);
        }

        /// <summary>
        /// The nearest face by the distance WPF uses for its own families (<see cref="MS.Internal.FontFace.MatchingStyle"/>), which is
        /// DirectWrite's too. Of two equally near ones the heavier wins, but never a simulated bold over a drawn face.
        /// </summary>
        private Font FindNearestFont(FontWeight weight, FontStretch stretch, FontStyle style)
        {
            MS.Internal.FontFace.MatchingStyle target = GetMatchingStyle(weight, stretch, style);
            MS.Internal.FontFace.MatchingStyle bestStyle = default;
            Font best = null;

            foreach (Font font in Members)
            {
                MS.Internal.FontFace.MatchingStyle fontStyle = GetMatchingStyle(font.Weight, font.Stretch, font.Style);
                if (best == null
                    || fontStyle.IsBetterMatch(target, bestStyle)
                        && (IsSimulatedBold(best) || !IsSimulatedBold(font) || !fontStyle.IsAsNear(target, bestStyle)))
                {
                    (best, bestStyle) = (font, fontStyle);
                }
            }

            return best;

            static bool IsSimulatedBold(Font font) => (font.SimulationFlags & FontSimulations.Bold) != 0;

            static MS.Internal.FontFace.MatchingStyle GetMatchingStyle(FontWeight weight, FontStretch stretch, FontStyle style) =>
                new(new System.Windows.FontStyle((int)style), new System.Windows.FontWeight((int)weight),
                    new System.Windows.FontStretch((int)stretch));
        }

        /// <summary>
        /// DirectWrite gives every upright face an oblique one, and faces of one stretch, of which the heaviest has a weight
        /// from 350 to 550, a bold one (700) in each style.
        /// </summary>
        private IReadOnlyList<Font> AddSimulatedFonts()
        {
            var members = new List<Font>(_fonts);
            foreach (Font font in _fonts)
            {
                if (font.Style == FontStyle.Normal)
                {
                    members.Add(CreateSimulatedFont(font, FontSimulations.Oblique));
                }
            }

            foreach (IGrouping<FontStretch, Font> stretch in members.GroupBy(font => font.Stretch).ToArray())
            {
                // The weights of a variable font are made when they are asked for (GetWeightedFont).
                if (stretch.Any(font => font.FontData.IsVariable) || (int)stretch.Max(font => font.Weight) is < 350 or > 550)
                {
                    continue;
                }

                foreach (IGrouping<FontStyle, Font> style in stretch.GroupBy(font => font.Style))
                {
                    Font heaviest = style.MaxBy(font => font.Weight);
                    if ((int)heaviest.Weight >= 350)
                    {
                        members.Add(CreateSimulatedFont(heaviest, heaviest.SimulationFlags | FontSimulations.Bold));
                    }
                }
            }

            return members;
        }

        private Font CreateSimulatedFont(Font font, FontSimulations simulations)
        {
            var simulated = new Font(font.FontData, simulations);
            simulated.SetFamily(this);
            return simulated;
        }

        /// <summary>
        /// The weight instance of a variable font, or a simulated bold where it cannot give a heavy weight; any other font
        /// as it is. Callers that pick a face themselves (character mapping) must route the result through here.
        /// </summary>
        internal Font GetWeightedFont(Font font, FontWeight weight)
        {
            if (!font.FontData.IsVariable)
            {
                return font;
            }

            font = ApplyVariableWeight(font, weight);
            if ((int)weight < (int)FontWeight.DemiBold || (int)font.Weight is < 350 or > 550)
            {
                return font;
            }

            lock (_weightFonts)
            {
                var key = (font.FontData, font.SimulationFlags | FontSimulations.Bold);
                if (!_weightFonts.TryGetValue(key, out Font bold))
                {
                    bold = CreateSimulatedFont(font, key.Item2);
                    _weightFonts.Add(key, bold);
                }

                return bold;
            }
        }
        /// <summary>
        /// Returns the static weight instance of <paramref name="font"/> when it is a variable font and
        /// <paramref name="weight"/> is not its default instance; otherwise the font itself.
        /// </summary>
        private Font ApplyVariableWeight(Font font, FontWeight weight)
        {
            // This is an enhancement: if the weight instance cannot be selected, written or built (source
            // font gone, read-only cache directory, unusual font), keep the default instance rather than
            // failing text layout. Failures are remembered per instance so they are not retried per run.
            PortableFontData instanceData;
            try
            {
                instanceData = font.FontData.GetWeightInstance((int)weight);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceWarning("Variable font weight instance unavailable: " + ex.Message);
                return font;
            }

            if (instanceData == null)
            {
                return font;
            }

            lock (_weightFonts)
            {
                if (!_weightFonts.TryGetValue((instanceData, font.SimulationFlags), out Font instanceFont))
                {
                    try
                    {
                        instanceData.EnsureMaterialized();
                        instanceFont = new Font(instanceData, font.SimulationFlags);
                        instanceFont.SetFamily(this);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        System.Diagnostics.Trace.TraceWarning("Variable font weight instance unavailable: " + ex.Message);
                        instanceFont = null;
                    }

                    _weightFonts.Add((instanceData, font.SimulationFlags), instanceFont);
                }

                return instanceFont ?? font;
            }
        }

        public IEnumerator<Font> GetEnumerator()
        {
            return Members.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    internal sealed class Font
    {
        private FontFamily _family;
        private readonly FontSimulations _simulationFlags;

        internal Font(PortableFontData fontData, FontSimulations simulationFlags)
        {
            FontData = fontData;
            _simulationFlags = simulationFlags;
            FaceNames = simulationFlags == FontSimulations.None
                ? fontData.GetNameStrings(PortableFontData.NameIdPreferredSubfamily, PortableFontData.NameIdSubfamily, fontData.FaceName)
                : PortableFontData.CreateInvariantStrings(GetSimulatedFaceName(fontData, simulationFlags));
        }

        // "Oblique", "Bold", "Bold Oblique"; with a face that has a name of its own "Light Oblique", "Italic Bold".
        private static string GetSimulatedFaceName(PortableFontData fontData, FontSimulations simulations)
        {
            string name = string.Equals(fontData.FaceName, "Regular", StringComparison.OrdinalIgnoreCase) ? "" : fontData.FaceName;
            name += (simulations & FontSimulations.Bold) != 0 ? " Bold" : "";
            name += (simulations & FontSimulations.Oblique) != 0 ? " Oblique" : "";
            return name.Trim();
        }

        internal PortableFontData FontData { get; }

        internal FontFamily Family => _family;

        internal FontWeight Weight => (_simulationFlags & FontSimulations.Bold) != 0 ? FontWeight.Bold : FontData.Weight;

        internal FontStretch Stretch => FontData.Stretch;

        internal FontStyle Style => (_simulationFlags & FontSimulations.Oblique) != 0 ? FontStyle.Oblique : FontData.Style;

        internal bool IsSymbolFont => FontData.IsSymbolFont;

        internal LocalizedStrings FaceNames { get; }

        internal FontSimulations SimulationFlags => _simulationFlags;

        internal FontMetrics Metrics => FontData.Metrics;

        internal double Version => FontData.Version;

        // DirectWrite objects for the Windows MIL renderer (see PortableDWriteFonts): 0 = not looked up yet,
        // 1 = none (other platforms or renderers, a font outside the system collection), 2 = available.
        private int _dwriteState;
        private IntPtr _dwriteFont;
        private IntPtr _dwriteFontFace;

        private bool EnsureDWriteFont()
        {
            if (System.Threading.Volatile.Read(ref _dwriteState) == 0)
            {
                lock (this)
                {
                    if (_dwriteState == 0)
                    {
                        bool created = false;
                        IntPtr dwriteFont = IntPtr.Zero;
                        IntPtr dwriteFontFace = IntPtr.Zero;
                        if (PortableDWriteFonts.IsEnabled)
                        {
                            try
                            {
                                // A variable-font instance is written to a cache file here; failing that leaves the
                                // font on the outline path rather than failing the render.
                                FontData.EnsureMaterialized();
                                Uri source = FontData.SourceUri;
                                if (source != null && source.IsFile)
                                {
                                    // Windows has no font for the file of a weight instance, but it has the same weight
                                    // of the variable font.
                                    created = PortableDWriteFonts.TryGet(FontData.VariableSourcePath ?? source.LocalPath, FontData.FaceIndex,
                                        _simulationFlags, FontData.VariableSourcePath != null ? (int)FontData.Weight : 0,
                                        out dwriteFont, out dwriteFontFace);
                                }
                            }
                            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                InvalidOperationException or NotSupportedException or ArgumentException)
                            {
                                created = false;
                            }
                        }

                        // Owned by PortableDWriteFonts' process-wide cache (one pair per font file, face and simulations),
                        // so Font instances that come and go do not each hold DirectWrite objects.
                        _dwriteFont = dwriteFont;
                        _dwriteFontFace = dwriteFontFace;
                        System.Threading.Volatile.Write(ref _dwriteState, created ? 2 : 1);
                    }
                }
            }

            return _dwriteState == 2;
        }

        internal bool HasDWriteFont => EnsureDWriteFont();

        /// <summary>The DirectWrite font with one added reference for the caller (MIL releases it), or zero.</summary>
        internal unsafe IntPtr DWriteFontAddRef
        {
            get
            {
                if (!EnsureDWriteFont())
                {
                    return IntPtr.Zero;
                }

                ((MS.Internal.Interop.DWrite.IDWriteFont*)_dwriteFont)->AddRef();
                return _dwriteFont;
            }
        }

        /// <summary>The DirectWrite font face with one added reference for the caller, or zero.</summary>
        internal unsafe IntPtr DWriteFontFaceAddRef
        {
            get
            {
                if (!EnsureDWriteFont())
                {
                    return IntPtr.Zero;
                }

                ((MS.Internal.Interop.DWrite.IDWriteFontFace*)_dwriteFontFace)->AddRef();
                return _dwriteFontFace;
            }
        }

        /// <summary>The device and design widths of the glyphs at one size, in pages of 256 glyphs that are filled on use.</summary>
        private sealed class DeviceAdvances
        {
            internal DeviceAdvances(float pixelsPerEm) => PixelsPerEm = pixelsPerEm;

            internal readonly float PixelsPerEm;
            internal readonly long[][] Pages = new long[256][];
        }

        private readonly Dictionary<float, DeviceAdvances> _deviceAdvances = new Dictionary<float, DeviceAdvances>();
        private DeviceAdvances _lastDeviceAdvances;

        /// <summary>
        /// The width in whole pixels that the instructions of the font give the glyph at this size, that of a simulated bold
        /// included, and its width in design units. Only DirectWrite knows it: false without a DirectWrite font, where the
        /// design width is rounded.
        /// </summary>
        internal bool TryGetDeviceAdvance(ushort glyphIndex, double pixelsPerEm, out int advance, out int designAdvance)
        {
            advance = designAdvance = 0;
            if (!(pixelsPerEm > 0) || !EnsureDWriteFont())
            {
                return false;
            }

            float size = (float)pixelsPerEm;
            DeviceAdvances advances = _lastDeviceAdvances;
            if (advances == null || advances.PixelsPerEm != size)
            {
                lock (_deviceAdvances)
                {
                    if (!_deviceAdvances.TryGetValue(size, out advances))
                    {
                        // A zoom goes through many sizes.
                        if (_deviceAdvances.Count >= 32)
                        {
                            _deviceAdvances.Clear();
                        }

                        advances = new DeviceAdvances(size);
                        _deviceAdvances.Add(size, advances);
                    }
                }

                _lastDeviceAdvances = advances;
            }

            // 0 is an entry not filled yet; two threads that fill it write the same value.
            long[] page = advances.Pages[glyphIndex >> 8] ??= new long[256];
            long entry = page[glyphIndex & 0xFF];
            if (entry == 0)
            {
                int device = PortableDWriteFonts.GetDeviceAdvance(_dwriteFontFace, glyphIndex, size, FontData.Metrics.DesignUnitsPerEm);
                entry = (long)(device + 2) << 32 | FontData.GetGlyphMetrics(glyphIndex).AdvanceWidth;
                page[glyphIndex & 0xFF] = entry;
            }

            advance = (int)(entry >> 32) - 2;
            designAdvance = (int)entry;
            return advance >= 0;
        }
        internal bool HasCharacter(uint unicodeScalar)
        {
            return FontData.GetGlyphIndex(unicodeScalar) != 0;
        }

        internal FontMetrics DisplayMetrics(float emSize, float pixelsPerDip)
        {
            return FontData.GetGdiCompatibleMetrics((double)emSize * pixelsPerDip);
        }

        internal static void ResetFontFaceCache()
        {
        }

        internal FontFace GetFontFace()
        {
            return new FontFace(this, FontData, _simulationFlags);
        }

        internal bool GetInformationalStrings(InformationalStringID informationalStringID, out LocalizedStrings localizedStrings)
        {
            return FontData.TryGetInformationalStrings(informationalStringID, out localizedStrings);
        }

        internal void SetFamily(FontFamily family)
        {
            _family = family;
        }

        internal static Font CreateStandalone(PortableFontData fontData, FontSimulations simulationFlags)
        {
            Font font = new Font(fontData, simulationFlags);
            FontFamily family = new FontFamily(
                fontData.FamilyName,
                fontData.GetNameStrings(PortableFontData.NameIdPreferredFamily, PortableFontData.NameIdFamily, fontData.FamilyName),
                new[] { font });

            font.SetFamily(family);
            return font;
        }
    }

    internal sealed unsafe class FontFace : IDisposable
    {
        private readonly Font _font;
        private readonly PortableFontData _fontData;
        private readonly FontSimulations _simulationFlags;

        internal FontFace(Font font, PortableFontData fontData, FontSimulations simulationFlags)
        {
            _font = font;
            _fontData = fontData;
            _simulationFlags = simulationFlags;
        }

        internal Font Font => _font;

        internal PortableFontData FontData => _fontData;

        internal FontFaceType Type => _fontData.FaceType;

        internal uint Index => _fontData.FaceIndex;

        internal FontSimulations SimulationFlags => _simulationFlags;

        internal bool IsSymbolFont => _fontData.IsSymbolFont;

        internal FontMetrics Metrics => _fontData.Metrics;

        internal ushort GlyphCount => _fontData.GlyphCount;

        // One added reference for the caller (MIL's glyph-outline call releases it); zero without a DirectWrite font.
        internal IntPtr DWriteFontFaceAddRef => _font?.DWriteFontFaceAddRef ?? IntPtr.Zero;

        internal FontFile GetFileZero()
        {
            _fontData.EnsureMaterialized();
            return new FontFile(_fontData.SourceUri);
        }

        internal void AddRef()
        {
        }

        internal void Release()
        {
            Dispose();
        }

        internal void GetDesignGlyphMetrics(ushort* pGlyphIndices, uint glyphCount, GlyphMetrics* pGlyphMetrics)
        {
            for (uint i = 0; i < glyphCount; i++)
            {
                GlyphMetrics metrics = _fontData.GetGlyphMetrics(pGlyphIndices[i]);
                // The black box grows with the advance, so the side bearings stay.
                metrics.AdvanceWidth += (uint)_fontData.GetSimulatedBoldWidening(
                    _simulationFlags, pGlyphIndices[i], checked((int)metrics.AdvanceWidth));
                pGlyphMetrics[i] = metrics;
            }
        }

        internal void GetDisplayGlyphMetrics(
            ushort* pGlyphIndices,
            uint glyphCount,
            GlyphMetrics* pGlyphMetrics,
            float emSize,
            bool useDisplayNatural,
            bool isSideways,
            float pixelsPerDip)
        {
            double unitsPerDip = emSize > 0 ? _fontData.Metrics.DesignUnitsPerEm / (double)emSize : 0;
            for (uint i = 0; i < glyphCount; i++)
            {
                GlyphMetrics metrics = _fontData.GetGlyphMetrics(pGlyphIndices[i]);
                if (!isSideways && metrics.AdvanceWidth > 0 && unitsPerDip > 0 && _font != null &&
                    _font.TryGetDeviceAdvance(pGlyphIndices[i], (double)emSize * pixelsPerDip, out int deviceAdvance, out _))
                {
                    metrics.AdvanceWidth = (uint)Math.Round(deviceAdvance / (double)pixelsPerDip * unitsPerDip);
                }
                else if ((_simulationFlags & FontSimulations.Bold) != 0 && metrics.AdvanceWidth > 0 && unitsPerDip > 0)
                {
                    // Display text has whole pixels, and a simulated bold one pixel more at every size, also in spaces.
                    double advance = MS.Internal.TextFormatting.TextFormatterImp.RoundDipForDisplayMode(
                        metrics.AdvanceWidth / unitsPerDip, pixelsPerDip) + 1.0 / pixelsPerDip;
                    metrics.AdvanceWidth = (uint)Math.Round(advance * unitsPerDip);
                }

                pGlyphMetrics[i] = metrics;
            }
        }

        internal void GetArrayOfGlyphIndices(uint* pCodePoints, uint glyphCount, ushort* pGlyphIndices)
        {
            for (uint i = 0; i < glyphCount; i++)
            {
                pGlyphIndices[i] = _fontData.GetGlyphIndex(pCodePoints[i]);
            }
        }

        internal bool TryGetFontTable(OpenTypeTableTag openTypeTableTag, out byte[] tableData)
        {
            return _fontData.TryGetTable((uint)openTypeTableTag, out tableData);
        }

        internal bool ReadFontEmbeddingRights(out ushort fsType)
        {
            return _fontData.TryGetEmbeddingRights(out fsType);
        }

        public void Dispose()
        {
        }
    }

    internal sealed class PortableFontData
    {
        internal const ushort NameIdCopyright = 0;
        internal const ushort NameIdFamily = 1;
        internal const ushort NameIdSubfamily = 2;
        internal const ushort NameIdUniqueIdentifier = 3;
        internal const ushort NameIdFullName = 4;
        internal const ushort NameIdVersion = 5;
        internal const ushort NameIdTrademark = 7;
        internal const ushort NameIdManufacturer = 8;
        internal const ushort NameIdDesigner = 9;
        internal const ushort NameIdDescription = 10;
        internal const ushort NameIdVendorUrl = 11;
        internal const ushort NameIdDesignerUrl = 12;
        internal const ushort NameIdLicense = 13;
        internal const ushort NameIdSampleText = 19;
        internal const ushort NameIdPreferredFamily = 16;
        internal const ushort NameIdPreferredSubfamily = 17;

        private const uint TagTrueTypeCollection = 0x74746366;
        private const uint TagHead = 0x68656164;
        private const uint TagHhea = 0x68686561;
        private const uint TagMaxp = 0x6D617870;
        private const uint TagHmtx = 0x686D7478;
        private const uint TagCmap = 0x636D6170;
        private const uint TagName = 0x6E616D65;
        private const uint TagOs2 = 0x4F532F32;
        private const uint TagPost = 0x706F7374;
        private const uint TagVdmx = 0x56444D58;
        private const uint TagCff = 0x43464620;
        private const uint TagFvar = 0x66766172;
        private const uint TagWght = 0x77676874;
        private const uint TagSbix = 0x73626978;
        private const uint TagCbdt = 0x43424454;
        private const uint TagColr = 0x434F4C52;

        // The whole file, which the faces of a collection and the text engine share.
        private ReadOnlyMemory<byte> _data;
        private volatile ProGpuSfntFontFace _sfntFace;
        private readonly IFontSource _fontSource;
        private readonly object _fontDataLock = new object();
        private readonly Dictionary<uint, TableRecord> _tables = new Dictionary<uint, TableRecord>();
        private readonly Dictionary<ushort, LocalizedStrings> _nameStrings = new Dictionary<ushort, LocalizedStrings>();
        private readonly uint _faceOffset;
        private readonly bool _isCollection;

        // The catalog keeps only the names that find a face. The others, among them whole licenses in many languages, are
        // read from the file when they are asked for.
        private readonly string _otherNamesPath;
        private readonly TableRecord _otherNamesTable;
        private Dictionary<ushort, LocalizedStrings> _otherNames;

        // Set only for a generated weight instance of a variable font (VariableFontInstancer).
        private readonly string _variableSourcePath;
        private readonly int _instanceWeight;

        private PortableFontData(
            ReadOnlyMemory<byte> data,
            Uri sourceUri,
            IFontSource fontSource,
            uint faceIndex,
            uint faceOffset,
            bool isCollection,
            bool retainFontData)
        {
            _data = data;
            _fontSource = fontSource;
            SourceUri = sourceUri;
            FaceIndex = faceIndex;
            _faceOffset = faceOffset;
            _isCollection = isCollection;
            _sfntFace = ProGpuSfntFontFace.Load(data, checked((int)faceIndex));

            ParseTableDirectory();
            ParseNames();

            FamilyName = GetFirstName(NameIdPreferredFamily, NameIdFamily)
                ?? Path.GetFileNameWithoutExtension(SourceUri.IsFile ? SourceUri.LocalPath : SourceUri.AbsoluteUri);
            FaceName = GetFirstName(NameIdPreferredSubfamily, NameIdSubfamily) ?? "Regular";
            FullName = GetFirstName(NameIdFullName) ?? string.Concat(FamilyName, " ", FaceName).Trim();

            (Metrics, Version) = ParseMetrics();
            (Weight, Stretch, Style) = ParseOs2AndStyle();
            Weight = GetNamedWeight(Weight, _nameStrings.ContainsKey(NameIdPreferredSubfamily) ? FaceName : null);
            FaceType = _isCollection ? FontFaceType.TrueTypeCollection : (_tables.ContainsKey(TagCff) ? FontFaceType.CFF : FontFaceType.TrueType);
            GlyphCount = ParseGlyphCount();
            IsSymbolFont = _sfntFace.UsesSymbolCharacterMap;

            // System font discovery needs only the compact metadata captured above. Keeping every
            // complete font file resident made the portable catalog retain hundreds of megabytes
            // (and multi-gigabyte TTC files on some systems). Rehydrate only the selected faces.
            if (!retainFontData)
            {
                _sfntFace = null;
                _data = default;
            }
        }

        private PortableFontData(
            Uri sourceUri,
            IFontSource fontSource,
            uint faceIndex,
            uint faceOffset,
            bool isCollection,
            CatalogFaceMetadata metadata)
        {
            SourceUri = sourceUri;
            FaceIndex = faceIndex;
            _faceOffset = faceOffset;
            _isCollection = isCollection;
            _fontSource = fontSource;

            foreach (KeyValuePair<uint, TableRecord> table in metadata.Tables)
            {
                _tables.Add(table.Key, table.Value);
            }

            foreach (KeyValuePair<ushort, LocalizedStrings> name in metadata.NameStrings)
            {
                _nameStrings.Add(name.Key, name.Value);
            }

            _otherNamesPath = GetFilePath(sourceUri, fontSource);
            _ = _tables.TryGetValue(TagName, out _otherNamesTable);

            FamilyName = metadata.FamilyName;
            FaceName = metadata.FaceName;
            FullName = metadata.FullName;
            Metrics = metadata.Metrics;
            Weight = metadata.Weight;
            Stretch = metadata.Stretch;
            Style = metadata.Style;
            FaceType = metadata.FaceType;
            GlyphCount = metadata.GlyphCount;
            IsSymbolFont = metadata.IsSymbolFont;
            Version = metadata.Version;
        }

        private PortableFontData(PortableFontData source, int weight, string sourcePath, string instancePath)
        {
            SourceUri = new Uri(instancePath);
            FaceIndex = 0;
            _faceOffset = 0;
            _isCollection = false;
            _fontSource = null;
            _variableSourcePath = sourcePath;
            _instanceWeight = weight;

            // The instance file lays its tables out differently, so table records are not copied;
            // table access goes through the sfnt face loaded from the instance file.
            foreach (KeyValuePair<ushort, LocalizedStrings> name in source._nameStrings)
            {
                _nameStrings.Add(name.Key, name.Value);
            }

            _otherNamesPath = source._otherNamesPath;
            _otherNamesTable = source._otherNamesTable;

            FamilyName = source.FamilyName;
            FaceName = VariableFontInstancer.GetFaceName(weight);
            FullName = string.Concat(source.FamilyName, " ", FaceName).Trim();
            Metrics = source.Metrics;
            Weight = (FontWeight)weight;
            Stretch = source.Stretch;
            Style = source.Style;
            FaceType = source.FaceType;
            GlyphCount = source.GlyphCount;
            IsSymbolFont = source.IsSymbolFont;
            Version = source.Version;
        }

        private readonly object _weightInstanceLock = new object();
        private Dictionary<int, PortableFontData> _weightInstances;
        private bool _hasWeightAxis;
        private bool _weightAxisKnown;
        private int _weightAxisMinimum;
        private int _weightAxisMaximum;
        private int _weightAxisDefault;
        private int[] _namedWeights;

        /// <summary>
        /// The weights of the font's named instances ("Light", "SemiBold") that keep every other axis at its default. They
        /// are the faces DirectWrite lists for the font.
        /// </summary>
        internal static int[] ReadNamedWeights(ReadOnlySpan<byte> fvar)
        {
            if (fvar.Length < 16)
            {
                return Array.Empty<int>();
            }

            int axes = BinaryPrimitives.ReadUInt16BigEndian(fvar.Slice(4));
            int axisCount = BinaryPrimitives.ReadUInt16BigEndian(fvar.Slice(8));
            int axisSize = BinaryPrimitives.ReadUInt16BigEndian(fvar.Slice(10));
            int instanceCount = BinaryPrimitives.ReadUInt16BigEndian(fvar.Slice(12));
            int instanceSize = BinaryPrimitives.ReadUInt16BigEndian(fvar.Slice(14));
            int instances = axes + axisCount * axisSize;
            if (axisSize < 20 || instanceSize < 4 + axisCount * 4 || fvar.Length < instances + instanceCount * instanceSize)
            {
                return Array.Empty<int>();
            }

            var weights = new SortedSet<int>();
            for (int instance = 0; instance < instanceCount; instance++)
            {
                int weight = 0;
                bool otherAxesAtDefault = true;
                for (int axis = 0; axis < axisCount; axis++)
                {
                    ReadOnlySpan<byte> record = fvar.Slice(axes + axis * axisSize);
                    int value = BinaryPrimitives.ReadInt32BigEndian(fvar.Slice(instances + instance * instanceSize + 4 + axis * 4));
                    if (BinaryPrimitives.ReadUInt32BigEndian(record) == TagWght)
                    {
                        weight = (int)Math.Round(value / 65536.0);
                    }
                    else
                    {
                        otherAxesAtDefault &= value == BinaryPrimitives.ReadInt32BigEndian(record.Slice(8));
                    }
                }

                if (weight > 0 && otherAxesAtDefault)
                {
                    weights.Add(weight);
                }
            }

            return weights.ToArray();
        }

        /// <summary>The variable font this static face was made from, or null.</summary>
        internal string VariableSourcePath => _variableSourcePath;

        /// <summary>
        /// For a variable font with a weight axis, returns the static face for the standard weight
        /// nearest <paramref name="requestedWeight"/>, so weight matching selects a real weight
        /// instead of simulating bold on the default instance. Returns null when this face is not
        /// variable or the default instance is already the right weight. The instance file is
        /// generated on first use (see <see cref="EnsureMaterialized"/>).
        /// </summary>
        internal PortableFontData GetWeightInstance(int requestedWeight)
        {
            if (_variableSourcePath != null
                || _isCollection
                || FaceIndex != 0
                || FaceType != FontFaceType.TrueType
                || _fontSource != null && !_fontSource.IsFile
                || !SourceUri.IsFile
                || !_tables.ContainsKey(TagFvar))
            {
                return null;
            }

            lock (_weightInstanceLock)
            {
                if (!_weightAxisKnown)
                {
                    bool found = VariableFontInstancer.TryGetWeightRange(
                        SourceUri.LocalPath, out int minimum, out int maximum, out int defaultWeight, out bool serviceAvailable);
                    if (!serviceAvailable)
                    {
                        // The instancer registers with the first portable window; ask again later.
                        return null;
                    }

                    _hasWeightAxis = found;
                    _weightAxisMinimum = minimum;
                    _weightAxisMaximum = maximum;
                    _weightAxisDefault = defaultWeight;
                    _weightAxisKnown = true;
                }

                if (!_hasWeightAxis)
                {
                    return null;
                }

                // The default instance is the file itself, and it is only reused when the file reports
                // that weight; otherwise the file's own weight class would misdescribe it.
                _namedWeights ??= ReadNamedWeights(TryGetTable(TagFvar, out byte[] fvar) ? fvar : null);
                int weight = VariableFontInstancer.SelectInstanceWeight(
                    requestedWeight, _weightAxisMinimum, _weightAxisMaximum, _weightAxisDefault, (int)Weight, _namedWeights);
                if (weight == 0)
                {
                    return null;
                }

                _weightInstances ??= new Dictionary<int, PortableFontData>();
                if (!_weightInstances.TryGetValue(weight, out PortableFontData instance))
                {
                    string path = SourceUri.LocalPath;
                    instance = new PortableFontData(this, weight, path, VariableFontInstancer.GetCachePath(path, weight));
                    _weightInstances.Add(weight, instance);
                }

                return instance;
            }
        }

        /// <summary>Creates the weight instance file on first use; no-op for ordinary faces.</summary>
        internal void EnsureMaterialized()
        {
            if (_variableSourcePath != null)
            {
                VariableFontInstancer.EnsureInstance(_variableSourcePath, _instanceWeight, SourceUri.LocalPath);
            }
        }

        internal Uri SourceUri { get; }

        internal uint FaceIndex { get; }

        internal string FamilyName { get; }

        internal string FaceName { get; }

        internal string FullName { get; }

        internal FontMetrics Metrics { get; }

        private byte[] _vdmx;
        private Tuple<double, FontMetrics> _gdiCompatibleMetrics;

        /// <summary>
        /// The metrics at a size in pixels. Lines ask for the same size again and again: the last answer is kept.
        /// </summary>
        internal FontMetrics GetGdiCompatibleMetrics(double pixelsPerEm)
        {
            Tuple<double, FontMetrics> last = _gdiCompatibleMetrics;
            if (last == null || last.Item1 != pixelsPerEm)
            {
                byte[] vdmx = _vdmx ??= TryGetTable(TagVdmx, out byte[] table) ? table : Array.Empty<byte>();
                last = Tuple.Create(pixelsPerEm, Metrics.GetGdiCompatibleMetrics(pixelsPerEm, vdmx));
                _gdiCompatibleMetrics = last;
            }

            return last.Item2;
        }

        internal FontWeight Weight { get; }

        internal FontStretch Stretch { get; }

        internal FontStyle Style { get; }

        internal FontFaceType FaceType { get; }

        internal ushort GlyphCount { get; }

        internal bool IsSymbolFont { get; }

        internal double Version { get; }

        internal bool IsFontDataResident => _sfntFace != null;

        internal static bool IsSupportedFontPath(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".ttf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".otf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".ttc", StringComparison.OrdinalIgnoreCase);
        }

        internal static IReadOnlyList<PortableFontData> LoadFaces(Uri uri, IFontSource fontSource)
        {
            if ((fontSource != null && fontSource.IsFile) || (fontSource == null && uri.IsFile))
            {
                return LoadFileCatalogFaces(uri, fontSource, fontSource != null ? fontSource.Uri.LocalPath : uri.LocalPath);
            }

            ReadOnlyMemory<byte> data = OpenFontData(uri, fontSource);
            uint[] faceOffsets = GetFaceOffsets(data);
            List<PortableFontData> faces = new List<PortableFontData>(faceOffsets.Length);
            bool isCollection = ReadUInt(data.Span, 0) == TagTrueTypeCollection;

            for (int i = 0; i < faceOffsets.Length; i++)
            {
                faces.Add(CreateFace(
                    data,
                    uri,
                    fontSource,
                    checked((uint)i),
                    faceOffsets[i],
                    isCollection,
                    retainFontData: false));
            }

            return faces;
        }

        internal static IReadOnlyList<PortableFontData> LoadFileCatalogFaces(Uri uri, IFontSource fontSource, string path)
        {
            using FileStream stream = OpenCatalogFile(path);

            (uint[] faceOffsets, bool isCollection) = ReadFileFaceOffsets(stream, uri);
            var faces = new List<PortableFontData>(faceOffsets.Length);
            for (int index = 0; index < faceOffsets.Length; index++)
            {
                CatalogFaceMetadata metadata = ReadCatalogFaceMetadata(stream, uri, faceOffsets[index], isCollection);
                faces.Add(new PortableFontData(
                    uri,
                    fontSource,
                    checked((uint)index),
                    faceOffsets[index],
                    isCollection,
                    metadata));
            }

            return faces;
        }

        private static string GetFilePath(Uri uri, IFontSource fontSource) =>
            fontSource != null ? fontSource.Uri.LocalPath : uri.LocalPath;

        private static FileStream OpenCatalogFile(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.RandomAccess);

        internal static PortableFontData LoadFace(Uri uri, IFontSource fontSource, uint faceIndex)
        {
            ReadOnlyMemory<byte> data = OpenFontData(uri, fontSource);
            uint[] faceOffsets = GetFaceOffsets(data);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(faceIndex, checked((uint)faceOffsets.Length), nameof(faceIndex));

            bool isCollection = ReadUInt(data.Span, 0) == TagTrueTypeCollection;
            return CreateFace(
                data,
                uri,
                fontSource,
                faceIndex,
                faceOffsets[checked((int)faceIndex)],
                isCollection,
                retainFontData: true);
        }

        internal static LocalizedStrings CreateInvariantStrings(string value)
        {
            LocalizedStrings strings = new LocalizedStrings();
            if (!string.IsNullOrEmpty(value))
            {
                strings[CultureInfo.InvariantCulture] = value;
            }

            return strings;
        }

        internal bool HasSameSource(PortableFontData other)
        {
            return other != null
                && FaceIndex == other.FaceIndex
                && string.Equals(SourceUri.AbsoluteUri, other.SourceUri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
        }

        internal LocalizedStrings GetNameStrings(ushort preferredNameId, ushort fallbackNameId, string fallback)
        {
            if (_nameStrings.TryGetValue(preferredNameId, out LocalizedStrings preferred) && preferred.Count > 0)
            {
                return preferred;
            }

            if (_nameStrings.TryGetValue(fallbackNameId, out LocalizedStrings fallbackStrings) && fallbackStrings.Count > 0)
            {
                return fallbackStrings;
            }

            return CreateInvariantStrings(fallback);
        }

        internal bool TryGetInformationalStrings(InformationalStringID informationalStringID, out LocalizedStrings localizedStrings)
        {
            ushort? nameId = informationalStringID switch
            {
                InformationalStringID.CopyrightNotice => NameIdCopyright,
                InformationalStringID.VersionStrings => NameIdVersion,
                InformationalStringID.Trademark => NameIdTrademark,
                InformationalStringID.Manufacturer => NameIdManufacturer,
                InformationalStringID.Designer => NameIdDesigner,
                InformationalStringID.DesignerURL => NameIdDesignerUrl,
                InformationalStringID.Description => NameIdDescription,
                InformationalStringID.FontVendorURL => NameIdVendorUrl,
                InformationalStringID.LicenseDescription => NameIdLicense,
                InformationalStringID.SampleText => NameIdSampleText,
                InformationalStringID.Win32SubFamilyNames => NameIdSubfamily,
                InformationalStringID.WIN32FamilyNames => NameIdFamily,
                InformationalStringID.PreferredSubFamilyNames => NameIdPreferredSubfamily,
                InformationalStringID.PreferredFamilyNames => NameIdPreferredFamily,
                _ => null
            };

            if (nameId is { } id &&
                (_nameStrings.TryGetValue(id, out localizedStrings) || GetOtherNames().TryGetValue(id, out localizedStrings)) &&
                localizedStrings.Count > 0)
            {
                return true;
            }

            localizedStrings = null;
            return false;
        }

        private Dictionary<ushort, LocalizedStrings> GetOtherNames()
        {
            lock (_fontDataLock)
            {
                if (_otherNames == null)
                {
                    var names = new Dictionary<ushort, LocalizedStrings>();
                    if (_otherNamesPath != null && _otherNamesTable.Length != 0)
                    {
                        try
                        {
                            using FileStream stream = OpenCatalogFile(_otherNamesPath);
                            ParseCatalogNames(ReadTable(stream, _otherNamesTable, SourceUri), names, isCatalog: false);
                        }
                        catch (Exception ex) when (ex is FileFormatException || ex is IOException || ex is UnauthorizedAccessException)
                        {
                            // The file is gone or changed since; the font has no more to say.
                        }
                    }

                    _otherNames = names;
                }

                return _otherNames;
            }
        }

        /// <summary>Apple's font of placeholder boxes maps every character.</summary>
        internal static bool IsLastResortFont(string path) =>
            Path.GetFileName(path).StartsWith("LastResort", StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether the weights of the font are made on request.</summary>
        internal bool IsVariable => _tables.ContainsKey(TagFvar);

        internal bool HasColorGlyphs =>
            _tables.ContainsKey(TagSbix) || _tables.ContainsKey(TagCbdt) || _tables.ContainsKey(TagColr);

        /// <summary>
        /// Whether the font has a glyph for the character, without keeping the font in memory if it is not there already.
        /// </summary>
        internal bool MapsCharacter(uint codePoint)
        {
            if (IsSymbolFont || SourceUri.IsFile && IsLastResortFont(SourceUri.LocalPath))
            {
                return false;
            }

            if (_sfntFace != null || !SourceUri.IsFile || _fontSource != null && !_fontSource.IsFile ||
                !_tables.TryGetValue(TagCmap, out TableRecord cmap))
            {
                return GetGlyphIndex(codePoint) != 0;
            }

            try
            {
                using var stream = new FileStream(SourceUri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 1, FileOptions.RandomAccess);
                byte[] table = new byte[checked((int)cmap.Length)];
                ReadExactly(stream, cmap.Offset, table, SourceUri);
                return ProGpuSfntFontFace.TryGetGlyphIndexFromCmap(table, codePoint, out ushort glyphIndex) && glyphIndex != 0;
            }
            catch (Exception ex) when (ex is FileFormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        internal ushort GetGlyphIndex(uint codePoint)
        {
            return GetSfntFace().TryGetGlyphIndex(codePoint, out ushort glyphIndex)
                ? glyphIndex
                : (ushort)0;
        }

        internal ProGpuSfntFontFace SfntFace => GetSfntFace();

        /// <summary>
        /// The design units that DirectWrite adds to the advance of a simulated bold: 1/50 em. A mark without an advance and
        /// a glyph without an outline (all spaces) stay as they are.
        /// </summary>
        internal int GetSimulatedBoldWidening(FontSimulations simulations, ushort glyphIndex, int advance) =>
            (simulations & FontSimulations.Bold) != 0 && advance > 0 && HasOutline(glyphIndex)
                ? (Metrics.DesignUnitsPerEm + 25) / 50
                : 0;

        private bool HasOutline(ushort glyphIndex)
        {
            if (GetSfntFace().TryGetGlyphBounds(glyphIndex, out ProGpuSfntGlyphBounds bounds))
            {
                return bounds.XMax > bounds.XMin || bounds.YMax > bounds.YMin;
            }

            // A font without the glyf table (CFF): only its spaces are known to be blank.
            return glyphIndex != GetGlyphIndex(' ') && glyphIndex != GetGlyphIndex(0x00A0) && glyphIndex != GetGlyphIndex(0x3000);
        }

        internal GlyphMetrics GetGlyphMetrics(ushort glyphIndex)
        {
            if (glyphIndex >= GlyphCount)
            {
                throw new ArgumentOutOfRangeException(nameof(glyphIndex));
            }

            ProGpuSfntFontFace sfntFace = GetSfntFace();
            ProGpuSfntHorizontalGlyphMetrics horizontalMetrics = sfntFace.TryGetHorizontalGlyphMetrics(glyphIndex, out ProGpuSfntHorizontalGlyphMetrics metrics)
                ? metrics
                : new ProGpuSfntHorizontalGlyphMetrics(checked((ushort)(Metrics.DesignUnitsPerEm / 2)), 0);
            ProGpuSfntGlyphBounds bounds = sfntFace.TryGetGlyphBounds(glyphIndex, out ProGpuSfntGlyphBounds glyphBounds)
                ? glyphBounds
                : default;

            int blackBoxWidth = bounds.XMax - bounds.XMin;
            int advanceHeight = Metrics.Ascent + Metrics.Descent + Math.Max(0, (int)Metrics.LineGap);
            if (advanceHeight <= 0)
            {
                advanceHeight = Metrics.DesignUnitsPerEm;
            }

            return new GlyphMetrics
            {
                LeftSideBearing = horizontalMetrics.LeftSideBearing,
                AdvanceWidth = horizontalMetrics.AdvanceWidth,
                RightSideBearing = horizontalMetrics.AdvanceWidth - horizontalMetrics.LeftSideBearing - blackBoxWidth,
                TopSideBearing = Metrics.Ascent - bounds.YMax,
                AdvanceHeight = checked((uint)advanceHeight),
                BottomSideBearing = advanceHeight - Metrics.Ascent + bounds.YMin,
                VerticalOriginY = Metrics.Ascent
            };
        }

        internal bool TryGetTable(uint tag, out byte[] tableData)
        {
            if (GetSfntFace().TryGetTable(TagToString(tag), out ReadOnlyMemory<byte> tableDataMemory))
            {
                tableData = tableDataMemory.ToArray();
                return true;
            }

            if (_tables.TryGetValue(tag, out TableRecord table))
            {
                tableData = GetFontData().Slice(checked((int)table.Offset), checked((int)table.Length)).ToArray();
                return true;
            }

            tableData = null;
            return false;
        }

        internal bool TryGetEmbeddingRights(out ushort fsType)
        {
            return GetSfntFace().TryGetEmbeddingRights(out fsType);
        }

        private static PortableFontData CreateFace(
            ReadOnlyMemory<byte> data,
            Uri uri,
            IFontSource fontSource,
            uint faceIndex,
            uint faceOffset,
            bool isCollection,
            bool retainFontData)
        {
            try
            {
                return new PortableFontData(data, uri, fontSource, faceIndex, faceOffset, isCollection, retainFontData);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is IndexOutOfRangeException || ex is OverflowException)
            {
                throw new FileFormatException(uri.AbsoluteUri, ex);
            }
        }

        // A mapped file or, where files cannot be mapped, its bytes; with the time when the file was changed.
        private static readonly Dictionary<string, (WeakReference<object> Bytes, DateTime Changed)> s_fontFiles = new(StringComparer.Ordinal);

        /// <summary>
        /// The bytes of the font. A file is mapped once for all of its faces: a collection of Chinese fonts has over a
        /// hundred megabytes, and only the pages that are read take memory.
        /// </summary>
        private static ReadOnlyMemory<byte> OpenFontData(Uri uri, IFontSource fontSource)
        {
            string path = fontSource != null
                ? fontSource.IsFile ? fontSource.Uri.LocalPath : null
                : uri.IsFile ? uri.LocalPath : null;
            if (path == null)
            {
                return ReadFontBytes(uri, fontSource);
            }

            lock (s_fontFiles)
            {
                DateTime changed = File.GetLastWriteTimeUtc(path);
                if (!s_fontFiles.TryGetValue(path, out (WeakReference<object> Bytes, DateTime Changed) known) ||
                    known.Changed != changed ||
                    !known.Bytes.TryGetTarget(out object bytes))
                {
                    // Reading also reports why a file cannot be opened.
                    bytes = ProGpuMappedFontData.TryOpen(path, out ProGpuMappedFontData mapped) ? mapped : File.ReadAllBytes(path);
                    s_fontFiles[path] = (new WeakReference<object>(bytes), changed);
                }

                return bytes is ProGpuMappedFontData file ? file.Memory : (byte[])bytes;
            }
        }

        private static byte[] ReadFontBytes(Uri uri, IFontSource fontSource)
        {
            if (fontSource != null)
            {
                using Stream stream = fontSource.GetStream();
                if (stream.CanSeek)
                {
                    long remainingLength = checked(stream.Length - stream.Position);
                    byte[] data = GC.AllocateUninitializedArray<byte>(checked((int)remainingLength));
                    stream.ReadExactly(data);
                    return data;
                }

                using MemoryStream memoryStream = new MemoryStream();
                stream.CopyTo(memoryStream);
                return memoryStream.ToArray();
            }

            throw new NotSupportedException("The portable WPF text interface only supports local font files when no font source factory is available.");
        }

        private static (uint[] faceOffsets, bool isCollection) ReadFileFaceOffsets(Stream stream, Uri uri)
        {
            Span<byte> header = stackalloc byte[12];
            ReadExactly(stream, 0, header, uri);
            if (ReadSpanUInt(header, 0) != TagTrueTypeCollection)
            {
                return (new[] { 0u }, false);
            }

            uint faceCountValue = ReadSpanUInt(header, 8);
            if (faceCountValue == 0 || faceCountValue > 4096)
            {
                throw new FileFormatException(uri.AbsoluteUri);
            }

            var faceOffsets = new uint[checked((int)faceCountValue)];
            Span<byte> offsetBytes = stackalloc byte[4];
            for (int index = 0; index < faceOffsets.Length; index++)
            {
                ReadExactly(stream, 12L + (index * 4L), offsetBytes, uri);
                faceOffsets[index] = ReadSpanUInt(offsetBytes, 0);
            }

            return (faceOffsets, true);
        }

        private static CatalogFaceMetadata ReadCatalogFaceMetadata(Stream stream, Uri uri, uint faceOffset, bool isCollection)
        {
            Span<byte> header = stackalloc byte[12];
            ReadExactly(stream, faceOffset, header, uri);
            uint sfntVersion = ReadSpanUInt(header, 0);
            if (sfntVersion != 0x00010000 && sfntVersion != 0x4F54544F)
            {
                throw new FileFormatException(uri.AbsoluteUri);
            }

            ushort tableCount = ReadSpanUShort(header, 4);
            if (tableCount > 4096)
            {
                throw new FileFormatException(uri.AbsoluteUri);
            }

            var tables = new Dictionary<uint, TableRecord>(tableCount);
            Span<byte> recordBytes = stackalloc byte[16];
            for (int index = 0; index < tableCount; index++)
            {
                ReadExactly(stream, checked((long)faceOffset + 12L + (index * 16L)), recordBytes, uri);
                uint tag = ReadSpanUInt(recordBytes, 0);
                uint offset = ReadSpanUInt(recordBytes, 8);
                uint length = ReadSpanUInt(recordBytes, 12);
                EnsureFileRange(stream, offset, length, uri);
                tables[tag] = new TableRecord(offset, length);
            }

            TableRecord head = RequireCatalogTable(tables, TagHead, uri);
            TableRecord hhea = RequireCatalogTable(tables, TagHhea, uri);
            TableRecord maxp = RequireCatalogTable(tables, TagMaxp, uri);
            _ = RequireCatalogTable(tables, TagHmtx, uri);
            TableRecord cmap = RequireCatalogTable(tables, TagCmap, uri);

            byte[] headData = ReadTablePrefix(stream, head, 54, uri);
            byte[] hheaData = ReadTablePrefix(stream, hhea, 12, uri);
            byte[] maxpData = ReadTablePrefix(stream, maxp, 6, uri);
            if (headData.Length < 54 || hheaData.Length < 12 || maxpData.Length < 6)
            {
                throw new FileFormatException(uri.AbsoluteUri);
            }

            byte[] os2Data = tables.TryGetValue(TagOs2, out TableRecord os2)
                ? ReadTablePrefix(stream, os2, 90, uri)
                : Array.Empty<byte>();
            byte[] postData = tables.TryGetValue(TagPost, out TableRecord post)
                ? ReadTablePrefix(stream, post, 12, uri)
                : Array.Empty<byte>();

            var metrics = new FontMetrics
            {
                DesignUnitsPerEm = ReadSpanUShort(headData, 18),
                Ascent = ToPositiveMetric(unchecked((short)ReadSpanUShort(hheaData, 4))),
                Descent = ToPositiveMetric(unchecked((short)ReadSpanUShort(hheaData, 6))),
                LineGap = unchecked((short)ReadSpanUShort(hheaData, 8)),
                CapHeight = 0,
                XHeight = 0,
                UnderlinePosition = 0,
                UnderlineThickness = 0,
                StrikethroughPosition = 0,
                StrikethroughThickness = 0
            };
            if (metrics.DesignUnitsPerEm == 0)
            {
                metrics.DesignUnitsPerEm = 1;
            }

            if (os2Data.Length >= 30)
            {
                metrics.StrikethroughThickness = ReadSpanUShort(os2Data, 26);
                metrics.StrikethroughPosition = unchecked((short)ReadSpanUShort(os2Data, 28));
            }

            if (os2Data.Length >= 78)
            {
                metrics.UseDirectWriteLineMetrics(os2Data);
            }

            if (os2Data.Length >= 90)
            {
                metrics.XHeight = ToPositiveMetric(unchecked((short)ReadSpanUShort(os2Data, 86)));
                metrics.CapHeight = ToPositiveMetric(unchecked((short)ReadSpanUShort(os2Data, 88)));
            }

            if (postData.Length >= 12)
            {
                metrics.UnderlinePosition = unchecked((short)ReadSpanUShort(postData, 8));
                metrics.UnderlineThickness = ToPositiveMetric(unchecked((short)ReadSpanUShort(postData, 10)));
            }

            if (metrics.CapHeight == 0)
            {
                metrics.CapHeight = checked((ushort)Math.Max(1, (metrics.DesignUnitsPerEm * 7) / 10));
            }

            if (metrics.XHeight == 0)
            {
                metrics.XHeight = checked((ushort)Math.Max(1, metrics.DesignUnitsPerEm / 2));
            }

            if (metrics.UnderlineThickness == 0)
            {
                metrics.UnderlineThickness = checked((ushort)Math.Max(1, metrics.DesignUnitsPerEm / 20));
            }

            FontWeight weight = FontWeight.Normal;
            FontStretch stretch = FontStretch.Normal;
            FontStyle style = FontStyle.Normal;
            if (os2Data.Length >= 10)
            {
                weight = (FontWeight)Math.Clamp((int)ReadSpanUShort(os2Data, 4), 1, 1000);
                ushort widthClass = ReadSpanUShort(os2Data, 6);
                if (widthClass is >= 1 and <= 9)
                {
                    stretch = (FontStretch)widthClass;
                }
            }

            if (os2Data.Length >= 64 && (ReadSpanUShort(os2Data, 62) & 0x0001) != 0)
            {
                style = FontStyle.Italic;
            }

            ushort macStyle = ReadSpanUShort(headData, 44);
            if ((macStyle & 0x0002) != 0)
            {
                style = FontStyle.Italic;
            }

            // Not a face that is semibold by its OS/2 table and has the bold bit too, such as Yu Gothic UI Semibold.
            if ((macStyle & 0x0001) != 0 && (int)weight < (int)FontWeight.DemiBold)
            {
                weight = FontWeight.Bold;
            }

            var nameStrings = new Dictionary<ushort, LocalizedStrings>();
            if (tables.TryGetValue(TagName, out TableRecord name))
            {
                ParseCatalogNames(ReadTable(stream, name, uri), nameStrings, isCatalog: true);
            }

            string fallbackName = Path.GetFileNameWithoutExtension(uri.IsFile ? uri.LocalPath : uri.AbsoluteUri);
            string familyName = GetFirstCatalogName(nameStrings, NameIdPreferredFamily, NameIdFamily) ?? fallbackName;
            string faceName = GetFirstCatalogName(nameStrings, NameIdPreferredSubfamily, NameIdSubfamily) ?? "Regular";
            string fullName = GetFirstCatalogName(nameStrings, NameIdFullName) ?? string.Concat(familyName, " ", faceName).Trim();

            return new CatalogFaceMetadata(
                tables,
                nameStrings,
                familyName,
                faceName,
                fullName,
                metrics,
                GetNamedWeight(weight, nameStrings.ContainsKey(NameIdPreferredSubfamily) ? faceName : null),
                stretch,
                style,
                isCollection ? FontFaceType.TrueTypeCollection : (tables.ContainsKey(TagCff) ? FontFaceType.CFF : FontFaceType.TrueType),
                ReadSpanUShort(maxpData, 4),
                HasSymbolCharacterMap(stream, cmap, uri),
                unchecked((short)ReadSpanUShort(headData, 4)) + (ReadSpanUShort(headData, 6) / 65536.0));
        }

        private static bool IsCatalogName(ushort nameId) =>
            nameId is NameIdFamily or NameIdSubfamily or NameIdFullName or NameIdPreferredFamily or NameIdPreferredSubfamily;

        private static void ParseCatalogNames(byte[] table, Dictionary<ushort, LocalizedStrings> nameStrings, bool isCatalog)
        {
            if (table.Length < 6)
            {
                return;
            }

            ushort count = ReadSpanUShort(table, 2);
            ushort stringOffset = ReadSpanUShort(table, 4);
            for (int index = 0; index < count; index++)
            {
                int recordOffset = checked(6 + (index * 12));
                if (recordOffset > table.Length - 12)
                {
                    break;
                }

                ushort platformId = ReadSpanUShort(table, recordOffset);
                ushort languageId = ReadSpanUShort(table, recordOffset + 4);
                ushort nameId = ReadSpanUShort(table, recordOffset + 6);
                if (IsCatalogName(nameId) != isCatalog)
                {
                    continue;
                }

                ushort length = ReadSpanUShort(table, recordOffset + 8);
                ushort nameOffset = ReadSpanUShort(table, recordOffset + 10);
                int valueOffset = checked(stringOffset + nameOffset);
                if (valueOffset < 0 || valueOffset > table.Length || length > table.Length - valueOffset)
                {
                    continue;
                }

                string value = DecodeName(table.AsSpan(valueOffset, length), platformId);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                if (!nameStrings.TryGetValue(nameId, out LocalizedStrings strings))
                {
                    strings = new LocalizedStrings();
                    nameStrings[nameId] = strings;
                }

                CultureInfo culture = GetCulture(platformId, languageId);
                if (!strings.ContainsKey(culture))
                {
                    strings[culture] = value.Trim();
                }
            }
        }

        private static string GetFirstCatalogName(Dictionary<ushort, LocalizedStrings> nameStrings, params ushort[] nameIds)
        {
            foreach (ushort nameId in nameIds)
            {
                if (!nameStrings.TryGetValue(nameId, out LocalizedStrings strings))
                {
                    continue;
                }

                if (strings.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out string english) && !string.IsNullOrEmpty(english))
                {
                    return english;
                }

                foreach (string value in strings.Values)
                {
                    if (!string.IsNullOrEmpty(value))
                    {
                        return value;
                    }
                }
            }

            return null;
        }

        private static bool HasSymbolCharacterMap(Stream stream, TableRecord cmap, Uri uri)
        {
            byte[] header = ReadTablePrefix(stream, cmap, 4, uri);
            if (header.Length < 4)
            {
                return false;
            }

            ushort subtableCount = ReadSpanUShort(header, 2);
            int prefixLength = checked(4 + (subtableCount * 8));
            byte[] records = ReadTablePrefix(stream, cmap, prefixLength, uri);
            if (records.Length < prefixLength)
            {
                return false;
            }

            bool hasUnicodeFormat4 = false;
            bool hasSymbolFormat4 = false;
            Span<byte> formatBytes = stackalloc byte[2];
            for (int index = 0; index < subtableCount; index++)
            {
                int offset = 4 + (index * 8);
                ushort platformId = ReadSpanUShort(records, offset);
                ushort encodingId = ReadSpanUShort(records, offset + 2);
                uint subtableOffset = ReadSpanUInt(records, offset + 4);
                if (subtableOffset > cmap.Length || cmap.Length - subtableOffset < 2)
                {
                    continue;
                }

                ReadExactly(stream, checked((long)cmap.Offset + subtableOffset), formatBytes, uri);
                ushort format = ReadSpanUShort(formatBytes, 0);
                bool isUnicode = platformId == 0 || (platformId == 3 && encodingId is 1 or 10);
                hasUnicodeFormat4 |= format == 4 && isUnicode;
                hasSymbolFormat4 |= format == 4 && platformId == 3 && encodingId == 0;
            }

            return !hasUnicodeFormat4 && hasSymbolFormat4;
        }

        private static TableRecord RequireCatalogTable(Dictionary<uint, TableRecord> tables, uint tag, Uri uri)
        {
            if (tables.TryGetValue(tag, out TableRecord table))
            {
                return table;
            }

            throw new FileFormatException(uri.AbsoluteUri);
        }

        private static byte[] ReadTable(Stream stream, TableRecord table, Uri uri)
        {
            byte[] data = GC.AllocateUninitializedArray<byte>(checked((int)table.Length));
            ReadExactly(stream, table.Offset, data, uri);
            return data;
        }

        private static byte[] ReadTablePrefix(Stream stream, TableRecord table, int maximumLength, Uri uri)
        {
            int length = checked((int)Math.Min(table.Length, checked((uint)maximumLength)));
            byte[] data = GC.AllocateUninitializedArray<byte>(length);
            ReadExactly(stream, table.Offset, data, uri);
            return data;
        }

        private static void EnsureFileRange(Stream stream, uint offset, uint length, Uri uri)
        {
            if (offset > stream.Length || length > stream.Length - offset)
            {
                throw new FileFormatException(uri.AbsoluteUri);
            }
        }

        private static void ReadExactly(Stream stream, long offset, Span<byte> destination, Uri uri)
        {
            if (offset < 0 || offset > stream.Length || destination.Length > stream.Length - offset)
            {
                throw new FileFormatException(uri.AbsoluteUri);
            }

            stream.Position = offset;
            stream.ReadExactly(destination);
        }

        private static ushort ReadSpanUShort(ReadOnlySpan<byte> data, int offset)
        {
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        private static uint ReadSpanUInt(ReadOnlySpan<byte> data, int offset)
        {
            return ((uint)data[offset] << 24)
                | ((uint)data[offset + 1] << 16)
                | ((uint)data[offset + 2] << 8)
                | data[offset + 3];
        }

        private static string DecodeName(ReadOnlySpan<byte> bytes, ushort platformId)
        {
            string value = platformId == 0 || platformId == 3
                ? Encoding.BigEndianUnicode.GetString(bytes)
                : Encoding.Latin1.GetString(bytes);

            return value.Replace("\0", string.Empty);
        }

        private ProGpuSfntFontFace GetSfntFace()
        {
            ProGpuSfntFontFace sfntFace = _sfntFace;
            if (sfntFace != null)
            {
                return sfntFace;
            }

            lock (_fontDataLock)
            {
                sfntFace = _sfntFace;
                if (sfntFace == null)
                {
                    EnsureMaterialized();
                    ReadOnlyMemory<byte> data = OpenFontData(SourceUri, _fontSource);
                    sfntFace = ProGpuSfntFontFace.Load(data, checked((int)FaceIndex));
                    _data = data;
                    _sfntFace = sfntFace;
                }
            }

            return sfntFace;
        }

        internal ReadOnlyMemory<byte> GetFontData()
        {
            _ = GetSfntFace();
            return _data;
        }

        private static uint[] GetFaceOffsets(ReadOnlyMemory<byte> data)
        {
            try
            {
                return ProGpuSfntFontFace.ReadFaceOffsets(data.Span);
            }
            catch (FormatException ex)
            {
                throw new FileFormatException("Invalid SFNT font data.", ex);
            }
        }

        private void ParseTableDirectory()
        {
            uint sfntVersion = ReadUInt(_faceOffset);
            if (sfntVersion != 0x00010000 && sfntVersion != 0x4F54544F)
            {
                throw new FileFormatException(SourceUri.AbsoluteUri);
            }

            ushort tableCount = ReadUShort(_faceOffset + 4);
            uint directoryOffset = _faceOffset + 12;
            for (int i = 0; i < tableCount; i++)
            {
                uint recordOffset = directoryOffset + checked((uint)(i * 16));
                uint tag = ReadUInt(recordOffset);
                uint tableOffset = ReadUInt(recordOffset + 8);
                uint tableLength = ReadUInt(recordOffset + 12);
                EnsureRange(tableOffset, tableLength);
                _tables[tag] = new TableRecord(tableOffset, tableLength);
            }

            RequireTable(TagHead);
            RequireTable(TagHhea);
            RequireTable(TagMaxp);
            RequireTable(TagHmtx);
            RequireTable(TagCmap);
        }

        private (FontMetrics metrics, double version) ParseMetrics()
        {
            TableRecord head = RequireTable(TagHead);
            TableRecord hhea = RequireTable(TagHhea);
            FontMetrics metrics = new FontMetrics
            {
                DesignUnitsPerEm = ReadUShort(head.Offset + 18),
                Ascent = ToPositiveMetric(ReadShort(hhea.Offset + 4)),
                Descent = ToPositiveMetric(ReadShort(hhea.Offset + 6)),
                LineGap = ReadShort(hhea.Offset + 8),
                CapHeight = 0,
                XHeight = 0,
                UnderlinePosition = 0,
                UnderlineThickness = 0,
                StrikethroughPosition = 0,
                StrikethroughThickness = 0
            };

            if (metrics.DesignUnitsPerEm == 0)
            {
                metrics.DesignUnitsPerEm = 1;
            }

            if (_tables.TryGetValue(TagOs2, out TableRecord os2))
            {
                metrics.StrikethroughThickness = ReadUShort(os2.Offset + 26);
                metrics.StrikethroughPosition = ReadShort(os2.Offset + 28);

                if (os2.Length >= 78)
                {
                    metrics.UseDirectWriteLineMetrics(_data.Span.Slice(checked((int)os2.Offset), 78));
                }

                if (os2.Length >= 90)
                {
                    short sxHeight = ReadShort(os2.Offset + 86);
                    short sCapHeight = ReadShort(os2.Offset + 88);
                    metrics.XHeight = ToPositiveMetric(sxHeight);
                    metrics.CapHeight = ToPositiveMetric(sCapHeight);
                }
            }

            if (_tables.TryGetValue(TagPost, out TableRecord post) && post.Length >= 12)
            {
                metrics.UnderlinePosition = ReadShort(post.Offset + 8);
                metrics.UnderlineThickness = ToPositiveMetric(ReadShort(post.Offset + 10));
            }

            if (metrics.CapHeight == 0)
            {
                metrics.CapHeight = checked((ushort)Math.Max(1, (metrics.DesignUnitsPerEm * 7) / 10));
            }

            if (metrics.XHeight == 0)
            {
                metrics.XHeight = checked((ushort)Math.Max(1, metrics.DesignUnitsPerEm / 2));
            }

            if (metrics.UnderlineThickness == 0)
            {
                metrics.UnderlineThickness = checked((ushort)Math.Max(1, metrics.DesignUnitsPerEm / 20));
            }

            double version = ReadFixed(head.Offset + 4);

            return (metrics, version);
        }

        /// <summary>
        /// A font that calls itself normal in the OS/2 table but light in its preferred face name is light, as in DirectWrite
        /// (Candara Light).
        /// </summary>
        private static FontWeight GetNamedWeight(FontWeight weight, string preferredFaceName)
        {
            if (weight != FontWeight.Normal || preferredFaceName == null)
            {
                return weight;
            }

            string name = preferredFaceName.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
            foreach ((string word, int value) in s_lightWeightNames)
            {
                if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    return (FontWeight)value;
                }
            }

            return weight;
        }

        // The longer names first: they contain the shorter one.
        private static readonly (string, int)[] s_lightWeightNames =
        {
            ("ExtraLight", 200), ("UltraLight", 200), ("SemiLight", 350), ("DemiLight", 350), ("Light", 300), ("Thin", 100)
        };

        private (FontWeight weight, FontStretch stretch, FontStyle style) ParseOs2AndStyle()
        {
            FontWeight weight = FontWeight.Normal;
            FontStretch stretch = FontStretch.Normal;
            FontStyle style = FontStyle.Normal;

            if (_tables.TryGetValue(TagOs2, out TableRecord os2))
            {
                if (os2.Length >= 10)
                {
                    ushort weightClass = ReadUShort(os2.Offset + 4);
                    weight = (FontWeight)Math.Clamp((int)weightClass, 1, 1000);
                    ushort widthClass = ReadUShort(os2.Offset + 6);
                    if (widthClass >= 1 && widthClass <= 9)
                    {
                        stretch = (FontStretch)widthClass;
                    }
                }

                if (os2.Length >= 64)
                {
                    ushort fsSelection = ReadUShort(os2.Offset + 62);
                    if ((fsSelection & 0x0001) != 0)
                    {
                        style = FontStyle.Italic;
                    }
                }
            }

            TableRecord head = RequireTable(TagHead);
            ushort macStyle = ReadUShort(head.Offset + 44);
            if ((macStyle & 0x0002) != 0)
            {
                style = FontStyle.Italic;
            }

            // Not a face that is semibold by its OS/2 table and has the bold bit too, such as Yu Gothic UI Semibold.
            if ((macStyle & 0x0001) != 0 && (int)weight < (int)FontWeight.DemiBold)
            {
                weight = FontWeight.Bold;
            }

            return (weight, stretch, style);
        }

        private ushort ParseGlyphCount()
        {
            return _sfntFace.TryGetGlyphCount(out ushort glyphCount) ? glyphCount : (ushort)0;
        }

        private void ParseNames()
        {
            if (!_tables.TryGetValue(TagName, out TableRecord name) || name.Length < 6)
            {
                return;
            }

            ushort count = ReadUShort(name.Offset + 2);
            ushort stringOffset = ReadUShort(name.Offset + 4);
            uint recordOffset = name.Offset + 6;

            for (int i = 0; i < count; i++)
            {
                uint offset = recordOffset + checked((uint)(i * 12));
                if (!CanRead(offset, 12))
                {
                    break;
                }

                ushort platformId = ReadUShort(offset);
                ushort languageId = ReadUShort(offset + 4);
                ushort nameId = ReadUShort(offset + 6);
                ushort length = ReadUShort(offset + 8);
                ushort nameOffset = ReadUShort(offset + 10);
                uint valueOffset = name.Offset + stringOffset + nameOffset;
                if (!CanRead(valueOffset, length))
                {
                    continue;
                }

                string value = DecodeName(platformId, valueOffset, length);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                if (!_nameStrings.TryGetValue(nameId, out LocalizedStrings strings))
                {
                    strings = new LocalizedStrings();
                    _nameStrings[nameId] = strings;
                }

                CultureInfo culture = GetCulture(platformId, languageId);
                if (!strings.ContainsKey(culture))
                {
                    strings[culture] = value.Trim();
                }
            }
        }

        private string GetFirstName(params ushort[] nameIds)
        {
            foreach (ushort nameId in nameIds)
            {
                if (_nameStrings.TryGetValue(nameId, out LocalizedStrings strings))
                {
                    if (strings.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out string english) && !string.IsNullOrEmpty(english))
                    {
                        return english;
                    }

                    foreach (string value in strings.Values)
                    {
                        if (!string.IsNullOrEmpty(value))
                        {
                            return value;
                        }
                    }
                }
            }

            return null;
        }

        private TableRecord RequireTable(uint tag)
        {
            if (_tables.TryGetValue(tag, out TableRecord table))
            {
                return table;
            }

            throw new FileFormatException(SourceUri.AbsoluteUri);
        }

        private ushort ReadUShort(uint offset)
        {
            return ReadUShort(_data.Span, offset);
        }

        private short ReadShort(uint offset)
        {
            return unchecked((short)ReadUShort(offset));
        }

        private uint ReadUInt(uint offset)
        {
            return ReadUInt(_data.Span, offset);
        }

        private double ReadFixed(uint offset)
        {
            short major = ReadShort(offset);
            ushort minor = ReadUShort(offset + 2);
            return major + (minor / 65536.0);
        }

        private bool CanRead(uint offset, int length)
        {
            return offset <= _data.Length && length >= 0 && offset + (uint)length <= _data.Length;
        }

        private void EnsureRange(uint offset, uint length)
        {
            if (offset > _data.Length || length > _data.Length || offset + length > _data.Length)
            {
                throw new FileFormatException(SourceUri.AbsoluteUri);
            }
        }

        private string DecodeName(ushort platformId, uint offset, ushort length)
        {
            ReadOnlySpan<byte> bytes = _data.Span.Slice(checked((int)offset), length);

            string value = platformId == 0 || platformId == 3
                ? Encoding.BigEndianUnicode.GetString(bytes)
                : Encoding.Latin1.GetString(bytes);

            return value.Replace("\0", string.Empty);
        }

        private static CultureInfo GetCulture(ushort platformId, ushort languageId)
        {
            // Kept, since a language that .NET does not know costs an exception.
            return platformId == 3
                ? s_cultures.GetOrAdd(languageId, static id =>
                {
                    try
                    {
                        return CultureInfo.GetCultureInfo(id);
                    }
                    catch (CultureNotFoundException)
                    {
                        return CultureInfo.InvariantCulture;
                    }
                })
                : CultureInfo.InvariantCulture;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, CultureInfo> s_cultures = new();

        private static ushort ToPositiveMetric(short value)
        {
            int positive = value < 0 ? -value : value;
            return checked((ushort)Math.Clamp(positive, 0, ushort.MaxValue));
        }

        private static ushort ReadUShort(ReadOnlySpan<byte> data, uint offset)
        {
            int index = checked((int)offset);
            return (ushort)((data[index] << 8) | data[index + 1]);
        }

        private static uint ReadUInt(ReadOnlySpan<byte> data, uint offset)
        {
            int index = checked((int)offset);
            return ((uint)data[index] << 24)
                | ((uint)data[index + 1] << 16)
                | ((uint)data[index + 2] << 8)
                | data[index + 3];
        }

        private static string TagToString(uint tag)
        {
            return new string(new[]
            {
                (char)((tag >> 24) & 0xFF),
                (char)((tag >> 16) & 0xFF),
                (char)((tag >> 8) & 0xFF),
                (char)(tag & 0xFF)
            });
        }

        private sealed class CatalogFaceMetadata
        {
            internal CatalogFaceMetadata(
                Dictionary<uint, TableRecord> tables,
                Dictionary<ushort, LocalizedStrings> nameStrings,
                string familyName,
                string faceName,
                string fullName,
                FontMetrics metrics,
                FontWeight weight,
                FontStretch stretch,
                FontStyle style,
                FontFaceType faceType,
                ushort glyphCount,
                bool isSymbolFont,
                double version)
            {
                Tables = tables;
                NameStrings = nameStrings;
                FamilyName = familyName;
                FaceName = faceName;
                FullName = fullName;
                Metrics = metrics;
                Weight = weight;
                Stretch = stretch;
                Style = style;
                FaceType = faceType;
                GlyphCount = glyphCount;
                IsSymbolFont = isSymbolFont;
                Version = version;
            }

            internal Dictionary<uint, TableRecord> Tables { get; }
            internal Dictionary<ushort, LocalizedStrings> NameStrings { get; }
            internal string FamilyName { get; }
            internal string FaceName { get; }
            internal string FullName { get; }
            internal FontMetrics Metrics { get; }
            internal FontWeight Weight { get; }
            internal FontStretch Stretch { get; }
            internal FontStyle Style { get; }
            internal FontFaceType FaceType { get; }
            internal ushort GlyphCount { get; }
            internal bool IsSymbolFont { get; }
            internal double Version { get; }
        }

        private readonly struct TableRecord
        {
            internal TableRecord(uint offset, uint length)
            {
                Offset = offset;
                Length = length;
            }

            internal uint Offset { get; }

            internal uint Length { get; }
        }

    }

    internal sealed class FontFile : IDisposable
    {
        private readonly Uri _uri;

        internal FontFile(Uri uri)
        {
            _uri = uri;
        }

        internal string GetUriPath()
        {
            return _uri.IsFile ? _uri.LocalPath : _uri.AbsoluteUri;
        }

        public void Dispose()
        {
        }
    }

    internal sealed unsafe class TextAnalyzer
    {
        internal const char CharHyphen = '\x002d';

        internal delegate int CreateTextAnalysisSource(
            char* text,
            uint length,
            char* culture,
            void* factory,
            bool isRightToLeft,
            char* numberCulture,
            bool ignoreUserOverride,
            uint numberSubstitutionMethod,
            void** ppTextAnalysisSource);

        internal delegate void* CreateTextAnalysisSink();

        internal delegate void* GetScriptAnalysisList(void* textAnalysisSink);

        internal delegate void* GetNumberSubstitutionList(void* textAnalysisSink);

        internal static IList<MS.Internal.Span> Itemize(
            char* text,
            uint length,
            CultureInfo culture,
            Native.IDWriteFactory* pDWriteFactory,
            bool isRightToLeftParagraph,
            CultureInfo numberCulture,
            bool ignoreUserOverride,
            uint numberSubstitutionMethod,
            IClassification classificationUtility,
            CreateTextAnalysisSink createTextAnalysisSink,
            GetScriptAnalysisList getScriptAnalysisList,
            GetNumberSubstitutionList getNumberSubstitutionList,
            CreateTextAnalysisSource createTextAnalysisSource)
        {
            return ItemizeByScript(text, checked((int)length), numberCulture);
        }

        // Splits the text into runs of one OpenType script (UAX #24 style): Common and Inherited
        // characters (spaces, punctuation, digits, combining marks) join the preceding script run,
        // and a leading Common run joins the first real script that follows.
        private static IList<MS.Internal.Span> ItemizeByScript(char* text, int length, CultureInfo numberCulture)
        {
            var spans = new List<MS.Internal.Span>();
            if (length == 0)
            {
                return spans;
            }

            // Line formatting itemizes every paragraph, so keep the per-character scratch off the heap
            // for ordinary run lengths.
            Span<ProGpuOpenTypeTag> scripts = length <= 256 ? stackalloc ProGpuOpenTypeTag[length] : new ProGpuOpenTypeTag[length];
            Span<bool> marks = length <= 256 ? stackalloc bool[length] : new bool[length];
            int firstReal = -1;
            ProGpuOpenTypeTag previous = ProGpuOpenTypeTag.DefaultScript;
            for (int i = 0; i < length;)
            {
                int unitCount = 1;
                uint codePoint = text[i];
                if (char.IsHighSurrogate(text[i]) && i + 1 < length && char.IsLowSurrogate(text[i + 1]))
                {
                    codePoint = (uint)char.ConvertToUtf32(text[i], text[i + 1]);
                    unitCount = 2;
                }

                ProGpuOpenTypeTag script = ProGpuOpenTypeScriptResolver.GetScript(codePoint);
                bool isMark = ProGpuUnicodeShapingProperties.IsMark(codePoint);
                if (script == ProGpuOpenTypeTag.DefaultScript)
                {
                    script = previous;
                }
                else if (firstReal < 0)
                {
                    firstReal = i;
                }

                previous = script;
                for (int k = 0; k < unitCount; k++)
                {
                    scripts[i + k] = script;
                    marks[i + k] = isMark;
                }

                i += unitCount;
            }

            if (firstReal > 0)
            {
                // Leading Common characters take the first real script.
                for (int i = 0; i < firstReal; i++)
                {
                    scripts[i] = scripts[firstReal];
                }
            }

            int runStart = 0;
            bool runHasMark = marks[0];
            bool runHasSurrogate = char.IsSurrogate(text[0]);
            for (int i = 1; i <= length; i++)
            {
                if (i == length || scripts[i] != scripts[runStart])
                {
                    spans.Add(new MS.Internal.Span(
                        new ItemProps(numberCulture, scripts[runStart], runHasMark, runHasSurrogate),
                        i - runStart));
                    if (i < length)
                    {
                        runStart = i;
                        runHasMark = marks[i];
                        runHasSurrogate = char.IsSurrogate(text[i]);
                    }
                }
                else
                {
                    runHasMark |= marks[i];
                    runHasSurrogate |= char.IsSurrogate(text[i]);
                }
            }

            return spans;
        }

        internal void GetGlyphsAndTheirPlacements(
            char* textString,
            uint textLength,
            Font font,
            ushort blankGlyphIndex,
            bool isSideways,
            bool isRightToLeft,
            CultureInfo cultureInfo,
            DWriteFontFeature[][] features,
            uint[] featureRangeLengths,
            double fontEmSize,
            double scalingFactor,
            float pixelsPerDip,
            TextFormattingMode textFormattingMode,
            ItemProps itemProps,
            out ushort[] clusterMap,
            out ushort[] glyphIndices,
            out int[] glyphAdvances,
            out GlyphOffset[] glyphOffsets)
        {
            ArgumentNullException.ThrowIfNull(font);

            PortableShapedRun shaped = isSideways
                ? null
                : PortableOpenTypeShaping.Shape(
                    textString, textLength, font, blankGlyphIndex, isRightToLeft, cultureInfo, itemProps,
                    features, featureRangeLengths, fontEmSize, scalingFactor,
                    widenSimulatedBold: textFormattingMode != TextFormattingMode.Display);
            if (shaped != null)
            {
                clusterMap = shaped.ClusterMap;
                glyphIndices = shaped.GlyphIndices;
                glyphAdvances = shaped.Advances;
                glyphOffsets = shaped.Offsets;
                if (textFormattingMode == TextFormattingMode.Display)
                {
                    RoundPlacementsForDisplay(font, glyphIndices, fontEmSize, glyphAdvances, glyphOffsets, scalingFactor, pixelsPerDip);
                }

                return;
            }

            ProGpuSfntSimpleGlyphRun glyphRun = ProGpuSfntSimpleGlyphShaper.CreateGlyphRun(
                new ReadOnlySpan<char>(textString, checked((int)textLength)),
                font.FontData.GetGlyphIndex,
                blankGlyphIndex,
                font.FontData.GetGlyphIndex(CharHyphen));
            clusterMap = glyphRun.ClusterMap;
            glyphIndices = glyphRun.GlyphIndices;
            glyphAdvances = new int[glyphIndices.Length];
            glyphOffsets = new GlyphOffset[glyphIndices.Length];

            FillGlyphPlacements(
                textString,
                clusterMap,
                textLength,
                glyphIndices,
                checked((uint)glyphIndices.Length),
                font,
                fontEmSize,
                scalingFactor,
                isSideways,
                textFormattingMode != TextFormattingMode.Display,
                glyphAdvances,
                glyphOffsets);
            if (textFormattingMode == TextFormattingMode.Display)
            {
                RoundPlacementsForDisplay(font, glyphIndices, fontEmSize, glyphAdvances, glyphOffsets, scalingFactor, pixelsPerDip);
            }
        }

        internal void GetGlyphs(
            char* textString,
            uint textLength,
            Font font,
            ushort blankGlyphIndex,
            bool isSideways,
            bool isRightToLeft,
            CultureInfo cultureInfo,
            DWriteFontFeature[][] features,
            uint[] featureRangeLengths,
            uint maxGlyphCount,
            TextFormattingMode textFormattingMode,
            ItemProps itemProps,
            ushort* clusterMap,
            ushort* textProps,
            ushort* glyphIndices,
            uint* glyphProps,
            int* pfCanGlyphAlone,
            out uint actualGlyphCount)
        {
            ArgumentNullException.ThrowIfNull(font);

            PortableShapedRun shaped = isSideways
                ? null
                : PortableOpenTypeShaping.Shape(
                    textString, textLength, font, blankGlyphIndex, isRightToLeft, cultureInfo, itemProps,
                    features, featureRangeLengths, 0, 0);
            if (shaped != null)
            {
                actualGlyphCount = checked((uint)shaped.GlyphIndices.Length);
                for (uint i = 0; i < textLength; i++)
                {
                    if (clusterMap != null)
                    {
                        clusterMap[i] = shaped.ClusterMap[i];
                    }

                    if (textProps != null)
                    {
                        textProps[i] = 0;
                    }

                    if (pfCanGlyphAlone != null)
                    {
                        pfCanGlyphAlone[i] = shaped.CanGlyphAlone[i] ? 1 : 0;
                    }
                }

                // Line Services protocol (see LineServicesCallbacks.GetGlyphsRedefined): when the glyph count
                // exceeds the buffers, the caller sees actualGlyphCount > maxGlyphCount, marks the buffers
                // unused and calls again with larger ones, so the glyph arrays are intentionally left alone.
                if (actualGlyphCount > maxGlyphCount)
                {
                    return;
                }

                for (uint i = 0; i < actualGlyphCount; i++)
                {
                    glyphIndices[i] = shaped.GlyphIndices[i];
                    if (glyphProps != null)
                    {
                        glyphProps[i] = 0;
                    }
                }

                return;
            }

            ProGpuSfntSimpleGlyphRun glyphRun = ProGpuSfntSimpleGlyphShaper.CreateGlyphRun(
                new ReadOnlySpan<char>(textString, checked((int)textLength)),
                font.FontData.GetGlyphIndex,
                blankGlyphIndex,
                font.FontData.GetGlyphIndex(CharHyphen));
            actualGlyphCount = checked((uint)glyphRun.GlyphIndices.Length);

            for (uint i = 0; i < textLength; i++)
            {
                if (clusterMap != null)
                {
                    clusterMap[i] = glyphRun.ClusterMap[i];
                }

                if (textProps != null)
                {
                    textProps[i] = 0;
                }

                if (pfCanGlyphAlone != null)
                {
                    pfCanGlyphAlone[i] = 1;
                }
            }

            if (actualGlyphCount > maxGlyphCount)
            {
                return;
            }

            for (uint i = 0; i < actualGlyphCount; i++)
            {
                glyphIndices[i] = glyphRun.GlyphIndices[i];
                if (glyphProps != null)
                {
                    glyphProps[i] = 0;
                }
            }
        }

        internal void GetGlyphPlacements(
            char* textString,
            ushort* clusterMap,
            ushort* textProps,
            uint textLength,
            ushort* glyphIndices,
            uint* glyphProps,
            uint glyphCount,
            Font font,
            double fontEmSize,
            double scalingFactor,
            bool isSideways,
            bool isRightToLeft,
            CultureInfo cultureInfo,
            DWriteFontFeature[][] features,
            uint[] featureRangeLengths,
            TextFormattingMode textFormattingMode,
            ItemProps itemProps,
            float pixelsPerDip,
            int* glyphAdvances,
            out GlyphOffset[] glyphOffsets)
        {
            ArgumentNullException.ThrowIfNull(font);

            // Placement is a second pass over the same text: reshape with the same inputs and use the
            // result when it lines up with the glyphs the caller already holds.
            PortableShapedRun shaped = isSideways
                ? null
                : PortableOpenTypeShaping.Shape(
                    textString, textLength, font, 0, isRightToLeft, cultureInfo, itemProps,
                    features, featureRangeLengths, fontEmSize, scalingFactor,
                    widenSimulatedBold: textFormattingMode != TextFormattingMode.Display);
            if (shaped != null && shaped.GlyphIndices.Length == glyphCount)
            {
                // Accept the reshaped placements only when they describe the glyphs the caller holds.
                // This API has no blank-glyph argument (the reshape above uses 0), so glyphs this layer
                // substituted - controls, default-ignorables, soft hyphen, flagged IsSubstitute - are
                // skipped in the comparison; all other glyphs must match exactly.
                bool sameGlyphs = true;
                for (uint i = 0; i < glyphCount && sameGlyphs; i++)
                {
                    sameGlyphs = shaped.IsSubstitute[i] || shaped.GlyphIndices[i] == glyphIndices[i];
                }

                if (sameGlyphs)
                {
                    for (uint i = 0; i < glyphCount; i++)
                    {
                        glyphAdvances[i] = shaped.Advances[i];
                    }

                    glyphOffsets = shaped.Offsets;
                    if (textFormattingMode == TextFormattingMode.Display)
                    {
                        RoundPlacementsForDisplay(
                            font, new ReadOnlySpan<ushort>(glyphIndices, checked((int)glyphCount)), fontEmSize,
                            new Span<int>(glyphAdvances, checked((int)glyphCount)), glyphOffsets, scalingFactor, pixelsPerDip);
                    }

                    return;
                }
            }

            glyphOffsets = new GlyphOffset[glyphCount];
            FillGlyphPlacements(
                textString,
                clusterMap,
                textLength,
                glyphIndices,
                glyphCount,
                font,
                fontEmSize,
                scalingFactor,
                isSideways,
                textFormattingMode != TextFormattingMode.Display,
                glyphAdvances,
                glyphOffsets);
            if (textFormattingMode == TextFormattingMode.Display)
            {
                RoundPlacementsForDisplay(
                    font, new ReadOnlySpan<ushort>(glyphIndices, checked((int)glyphCount)), fontEmSize,
                    new Span<int>(glyphAdvances, checked((int)glyphCount)), glyphOffsets, scalingFactor, pixelsPerDip);
            }
        }

        /// <summary>
        /// Puts placements on whole device pixels, as DirectWrite's GetGdiCompatibleGlyphPlacements does for Display
        /// text. Line Services measures the line with these advances and the glyph run rounds each of them again
        /// (TextFormatterImp.IdealToReal), so fractions kept here make a run wider or narrower than its measured place.
        /// </summary>
        private static void RoundPlacementsForDisplay(
            Font font,
            ReadOnlySpan<ushort> glyphIndices,
            double fontEmSize,
            Span<int> glyphAdvances,
            Span<GlyphOffset> glyphOffsets,
            double scalingFactor,
            double pixelsPerDip)
        {
            // A simulated bold gets one pixel at every size, also in spaces.
            int widening = (font.SimulationFlags & FontSimulations.Bold) != 0 ? (int)Math.Round(scalingFactor / pixelsPerDip) : 0;
            double idealPerDesignUnit = fontEmSize * scalingFactor / font.Metrics.DesignUnitsPerEm;
            for (int i = 0; i < glyphAdvances.Length; i++)
            {
                if (glyphAdvances[i] > 0 && font.TryGetDeviceAdvance(glyphIndices[i], fontEmSize * pixelsPerDip, out int deviceAdvance, out int designAdvance))
                {
                    // What the shaper added to the advance of the font (kerning) or took from it stays, in whole pixels.
                    int adjustment = glyphAdvances[i] - (int)Math.Round(designAdvance * idealPerDesignUnit);
                    glyphAdvances[i] = Math.Max(0, (int)Math.Round(deviceAdvance * scalingFactor / pixelsPerDip)
                        + (Math.Abs(adjustment) > 1 ? RoundForDisplay(adjustment, scalingFactor, pixelsPerDip) : 0));
                    continue;
                }

                glyphAdvances[i] = RoundForDisplay(glyphAdvances[i], scalingFactor, pixelsPerDip) + (glyphAdvances[i] > 0 ? widening : 0);
            }

            for (int i = 0; i < glyphOffsets.Length; i++)
            {
                glyphOffsets[i].du = RoundForDisplay(glyphOffsets[i].du, scalingFactor, pixelsPerDip);
                glyphOffsets[i].dv = RoundForDisplay(glyphOffsets[i].dv, scalingFactor, pixelsPerDip);
            }
        }

        private static int RoundForDisplay(int value, double scalingFactor, double pixelsPerDip) =>
            (int)Math.Round(MS.Internal.TextFormatting.TextFormatterImp.RoundDipForDisplayMode(
                value / scalingFactor, pixelsPerDip) * scalingFactor);

        private static void FillGlyphPlacements(
            char* textString,
            ushort* clusterMap,
            uint textLength,
            ushort* glyphIndices,
            uint glyphCount,
            Font font,
            double fontEmSize,
            double scalingFactor,
            bool isSideways,
            bool widenSimulatedBold,
            int* glyphAdvances,
            GlyphOffset[] glyphOffsets)
        {
            ProGpuSfntSimpleGlyphShaper.FillGlyphAdvances(
                new ReadOnlySpan<char>(textString, checked((int)textLength)),
                new ReadOnlySpan<ushort>(clusterMap, checked((int)textLength)),
                new ReadOnlySpan<ushort>(glyphIndices, checked((int)glyphCount)),
                glyphIndex =>
                {
                    GlyphMetrics metrics = font.FontData.GetGlyphMetrics(glyphIndex);
                    int widening = widenSimulatedBold
                        ? font.FontData.GetSimulatedBoldWidening(font.SimulationFlags, glyphIndex, checked((int)metrics.AdvanceWidth))
                        : 0;
                    return new ProGpuSfntSimpleGlyphMetrics(metrics.AdvanceWidth + (uint)widening, metrics.AdvanceHeight);
                },
                font.Metrics.DesignUnitsPerEm,
                fontEmSize,
                scalingFactor,
                isSideways,
                new Span<int>(glyphAdvances, checked((int)glyphCount)));

            for (int i = 0; i < glyphOffsets.Length; i++)
            {
                glyphOffsets[i] = default;
            }
        }

        private static void FillGlyphPlacements(
            char* textString,
            ushort[] clusterMap,
            uint textLength,
            ushort[] glyphIndices,
            uint glyphCount,
            Font font,
            double fontEmSize,
            double scalingFactor,
            bool isSideways,
            bool widenSimulatedBold,
            int[] glyphAdvances,
            GlyphOffset[] glyphOffsets)
        {
            fixed (ushort* pClusterMap = clusterMap)
            fixed (ushort* pGlyphIndices = glyphIndices)
            fixed (int* pGlyphAdvances = glyphAdvances)
            {
                FillGlyphPlacements(
                    textString,
                    pClusterMap,
                    textLength,
                    pGlyphIndices,
                    glyphCount,
                    font,
                    fontEmSize,
                    scalingFactor,
                    isSideways,
                    widenSimulatedBold,
                    pGlyphAdvances,
                    glyphOffsets);
            }
        }

    }

    internal static class DWriteTypeConverter
    {
        internal static ushort Convert(TextFormattingMode textFormattingMode)
        {
            return textFormattingMode == TextFormattingMode.Display ? (ushort)1 : (ushort)0;
        }
    }

    internal sealed unsafe class ItemProps
    {
        internal ItemProps()
            : this(CultureInfo.InvariantCulture)
        {
        }

        internal ItemProps(CultureInfo digitCulture)
            : this(digitCulture, ProGpuOpenTypeTag.DefaultScript, false)
        {
        }

        internal ItemProps(CultureInfo digitCulture, ProGpuOpenTypeTag script, bool hasCombiningMark, bool hasExtendedCharacter = false)
        {
            DigitCulture = digitCulture ?? CultureInfo.InvariantCulture;
            Script = script;
            HasCombiningMark = hasCombiningMark;
            HasExtendedCharacter = hasExtendedCharacter;
            // Computed once per run: the script resolver compares tag strings, and these flags are
            // read repeatedly by line formatting.
            string tag = script.ToString();
            bool isIndicOfWpf = tag is "beng" or "deva" or "gujr" or "guru" or "knda" or "mlym" or "orya" or "taml" or "telu";
            IsIndic = isIndicOfWpf || ProGpuOpenTypeScriptResolver.UsesUniversalShapingEngine(script);
            // The scripts of Classification.ScriptCaretInfo.
            NeedsCaretInfo = isIndicOfWpf || tag is "bugi" or "hang" or "hebr" or "khar" or "khmr" or "lao " or "limb" or
                "mong" or "mymr" or "talu" or "sinh" or "sylo" or "thaa" or "thai" or "tibt";
            IsLatin = script == ProGpuOpenTypeTag.DefaultScript || script == LatinScript;
        }

        internal void* NumberSubstitutionNoAddRef => null;

        internal void* ScriptAnalysis => null;

        internal CultureInfo DigitCulture { get; }

        /// <summary>OpenType script tag of the run; DFLT when the script could not be determined.</summary>
        internal ProGpuOpenTypeTag Script { get; }

        /// <summary>The run has a character above U+FFFF.</summary>
        internal bool HasExtendedCharacter { get; }

        /// <summary>The caret moves by clusters. Without it (and without marks) it stops inside an Arabic ligature, as in WPF.</summary>
        internal bool NeedsCaretInfo { get; }

        internal bool IsIndic { get; }

        internal bool IsLatin { get; }

        internal bool HasCombiningMark { get; }

        private static readonly ProGpuOpenTypeTag LatinScript = new ProGpuOpenTypeTag("latn");

        internal bool CanShapeTogether(ItemProps other)
        {
            return other != null && Equals(DigitCulture, other.DigitCulture) && Script == other.Script;
        }
    }
}

namespace MS.Internal.Text.TextInterface.Native
{
    internal struct IDWriteFactory
    {
    }
}

namespace MS.Internal
{
    internal static unsafe class TrueTypeSubsetter
    {
        internal static byte[] ComputeSubset(void* fontData, int fileSize, Uri sourceUri, int directoryOffset, ushort[] glyphArray)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(fileSize);
            if (fontData == null)
            {
                throw new ArgumentNullException(nameof(fontData));
            }

            byte[] fontCopy = new byte[fileSize];
            Marshal.Copy((IntPtr)fontData, fontCopy, 0, fileSize);
            if (ProGpuSfntFontSubsetter.TryCreateGlyphIdPreservingSubset(
                fontCopy,
                directoryOffset,
                glyphArray,
                out byte[] subset))
            {
                return subset;
            }

            return fontCopy;
        }
    }

    internal static class NativeWPFDLLLoader
    {
        internal static void LoadDwrite()
        {
        }
    }
}
