// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Globalization;
using System.Linq;
using MS.Internal.Shaping;
using System.Windows.Media.TextFormatting;

namespace System.Windows.Media;

// Locks the macOS CJK fallback contract of the four default composite fonts. The composite
// maps used to list only Windows families for most CJK ranges, so a request that reached
// them fell through to the base family and drew .notdef (tofu). This exercises the actual
// physical face resolution: for each default family, language and
// representative character it requires a real physical face, a real glyph (never .notdef)
// and a positive advance. The physical-face cases require macOS and the portable media
// backend; the map-order cases also protect the original Windows font priority.
[Collection("Sequential")]
public class CompositeFontCjkFallbackTests
{
    // The four default (system composite) font families.
    private static readonly string[] s_defaultFamilies =
    {
        "Global User Interface", "Global Monospace", "Global Sans Serif", "Global Serif"
    };

    private static readonly string[] s_languages = { "zh-Hans", "zh-Hant" };

    // U+3002 the common Chinese full stop; U+FE10 a vertical form (was missing entirely);
    // U+FF61 halfwidth ideographic full stop (its Traditional map was mislabeled); U+6587 a
    // basic Han ideograph baseline.
    private static readonly string[] s_characters = { "\u3002", "\uFE10", "\uFF61", "\u6587" };

    public static IEnumerable<object[]> Cases()
    {
        foreach (string family in s_defaultFamilies)
            foreach (string language in s_languages)
                foreach (string text in s_characters)
                    yield return new object[] { family, language, text };
    }

    [Theory]
    [InlineData("Global User Interface")]
    [InlineData("Global Monospace")]
    [InlineData("Global Sans Serif")]
    [InlineData("Global Serif")]
    public void HongKongFallbackRetainsItsSpecificMap(string familyName)
    {
        var maps = new FontFamily(familyName).FamilyMaps;
        var culture = CultureInfo.GetCultureInfo("zh-HK");
        var specificMaps = maps.Where(map => map.Language?.IetfLanguageTag == "zh-hk").ToArray();
        Assert.NotEmpty(specificMaps);

        // Lookup can change only at a map boundary. Check every overlapping range,
        // including supplementary characters, through the actual source matchers.
        int[] boundaries = maps.SelectMany(map => map.Ranges)
            .SelectMany(range => new[] { range.First, range.Last }).Distinct().ToArray();
        foreach (var specific in specificMaps)
        {
            foreach (int character in boundaries.Where(specific.InRange))
            {
                var selected = maps.First(map => map.InRange(character) &&
                    FontFamilyMap.MatchCulture(map.Language, culture));
                Assert.True(ReferenceEquals(specific, selected),
                    $"{familyName}/zh-HK U+{character:X}: '{specific.Target}' was shadowed by '{selected.Target}'.");
            }
        }
    }

    // Android ships its CJK glyphs as the Noto Sans CJK families (NotoSansCJK-Regular.ttc) and has none of the
    // macOS families. Every map that falls back to a macOS CJK family must also name the Noto family of the same
    // script, after the macOS ones so that Windows and macOS keep their original priority.
    [Theory]
    [InlineData("Global User Interface")]
    [InlineData("Global Monospace")]
    [InlineData("Global Sans Serif")]
    [InlineData("Global Serif")]
    public void MacOSCjkFallbackIsFollowedByTheMatchingNotoFamily(string familyName)
    {
        var notoByMacFamily = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PingFang SC"] = "Noto Sans CJK SC", ["Hiragino Sans GB"] = "Noto Sans CJK SC",
            ["Heiti SC"] = "Noto Sans CJK SC", ["Songti SC"] = "Noto Sans CJK SC",
            ["PingFang TC"] = "Noto Sans CJK TC", ["Heiti TC"] = "Noto Sans CJK TC", ["Songti TC"] = "Noto Sans CJK TC",
            ["PingFang HK"] = "Noto Sans CJK HK",
            ["Hiragino Sans"] = "Noto Sans CJK JP",
            ["Apple SD Gothic Neo"] = "Noto Sans CJK KR",
        };
        int checkedMaps = 0;
        foreach (var map in new FontFamily(familyName).FamilyMaps)
        {
            string[] targets = map.Target.Split(',', StringSplitOptions.TrimEntries);
            int lastMac = Array.FindLastIndex(targets, notoByMacFamily.ContainsKey);
            if (lastMac < 0)
                continue;
            checkedMaps++;
            foreach (string mac in targets.Where(notoByMacFamily.ContainsKey))
            {
                int noto = Array.FindIndex(targets, target => target.Equals(notoByMacFamily[mac], StringComparison.OrdinalIgnoreCase));
                Assert.True(noto > lastMac,
                    $"{familyName}/{map.Language}: '{map.Target}' does not list '{notoByMacFamily[mac]}' after the macOS families.");
            }
        }
        Assert.True(checkedMaps > 0, $"{familyName}: no map names a macOS CJK family.");
    }

    // PasswordBox draws U+25CF (BLACK CIRCLE). Android has none of the Windows or macOS families the maps list for
    // it (Roboto lacks it too), so every map covering it must end with Noto Sans Symbols, which Android ships.
    [Theory]
    [InlineData("Global User Interface")]
    [InlineData("Global Monospace")]
    [InlineData("Global Sans Serif")]
    [InlineData("Global Serif")]
    public void PasswordDotFallsBackToAnAndroidFamily(string familyName)
    {
        int checkedMaps = 0;
        foreach (var map in new FontFamily(familyName).FamilyMaps.Where(map => map.InRange(0x25CF)))
        {
            checkedMaps++;
            string[] targets = map.Target.Split(',', StringSplitOptions.TrimEntries);
            Assert.True(targets.Contains("Noto Sans Symbols", StringComparer.OrdinalIgnoreCase),
                $"{familyName}/{map.Language}: '{map.Target}' has no Android family for U+25CF.");
        }
        Assert.True(checkedMaps > 0, $"{familyName}: no map covers U+25CF.");
    }

    // The portable backend must be selected before WPF is constructed. Other platforms
    // have different installed font inventories and do not qualify macOS face selection.
    private sealed class MacOSPortableMediaTheoryAttribute : TheoryAttribute
    {
        public MacOSPortableMediaTheoryAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
            [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = 0) : base(sourceFilePath, sourceLineNumber)
        {
            if (!OperatingSystem.IsMacOS())
                Skip = "Requires the macOS font collection.";
            else if (ProGPU.Wpf.Interop.PortableWpfRuntime.ConfiguredMediaBackend != ProGPU.Wpf.Interop.PortableWpfMediaBackend.Portable)
                Skip = "Requires a process initialized with portable media before WPF construction.";
        }
    }

    // Only Windows has Segoe UI Emoji and Segoe UI Symbol, so the system is asked for a font with the character. A text
    // that names one of them keeps its letters and digits in the text font.
    [MacOSPortableMediaTheory]
    [InlineData("Global User Interface", "\U0001F3E0", "Apple Color Emoji")]
    [InlineData("Global User Interface", "\U0001FA9F", "Apple Color Emoji")]
    [InlineData("Global User Interface", "\u270F", null)]
    [InlineData("Global User Interface", "\u2605", null)]
    [InlineData("Global User Interface", "\u2713", null)]
    [InlineData("Global User Interface", "\uA984", null)] // Javanese
    [InlineData("Global User Interface", "\U00013000", null)] // Egyptian hieroglyph
    [InlineData("Global Sans Serif", "\U0001F3E0", "Apple Color Emoji")] // has no fallback family
    [InlineData("Segoe UI Emoji", "\U0001F3E0", "Apple Color Emoji")]
    [InlineData("Segoe UI Emoji", "a 1", "Arial")]
    [InlineData("Segoe UI Symbol", "\u2713", null)]
    [InlineData("Segoe UI Symbol", "a 1", "Arial")]
    public void CharactersWithoutANamedFontUseTheSystemFont(string requested, string text, string? expectedFamily)
    {
        GlyphTypeface face = Assert.Single(GetRuns(new GlyphingCache(16), requested, text)).Value.ShapeTypeface.GlyphTypeface;

        Assert.True(face.HasCharacter((uint)char.ConvertToUtf32(text, 0)));
        Assert.DoesNotContain(face.FamilyNames.Values, name => name.Contains("LastResort", StringComparison.OrdinalIgnoreCase));
        if (expectedFamily != null)
            Assert.Contains(expectedFamily, face.FamilyNames.Values);
    }

    // The mapping cache fails the process if a character gets two faces, so its face must not depend on its neighbors.
    [MacOSPortableMediaTheory]
    [InlineData("Global User Interface")]
    [InlineData("Global Sans Serif")]
    public void SystemFontOfACharacterDoesNotDependOnItsNeighbors(string requested)
    {
        string[] characters = ["\U0001F3E0", "\u2713", "\uA984", "\u2605", "\U0001D11E", "\u270F\uFE0F", "\U00013000", "a"];
        var alone = new GlyphingCache(16);
        string[] expected = [.. characters.Select(text => GetRuns(alone, requested, text)[0].Value.ShapeTypeface.GlyphTypeface.FontUri.ToString())];
        var together = new GlyphingCache(16);
        for (int first = 0; first < characters.Length; first++)
        {
            for (int second = 0; second < characters.Length; second++)
            {
                var runs = GetRuns(together, requested, characters[first] + characters[second]);
                Assert.Equal(expected[first], runs[0].Value.ShapeTypeface.GlyphTypeface.FontUri.ToString());
                Assert.Equal(expected[second], runs[^1].Value.ShapeTypeface.GlyphTypeface.FontUri.ToString());
            }
        }
    }

    [MacOSPortableMediaTheory]
    [InlineData(0x09)] // control
    [InlineData(0x200D)] // format
    [InlineData(0xE000)] // private use: a different picture in every icon font
    [InlineData(0xD800)] // lone surrogate
    [InlineData(0x0378)] // not assigned: only LastResort has it
    public void CharactersWithoutAGlyphOfTheirOwnHaveNoSystemFont(int character)
        => Assert.Null(MS.Internal.FontCache.DWriteFactory.Instance.MatchCharacter((uint)character, CultureInfo.InvariantCulture));

    // What Android gets, which has no lookup the portable text code can call.
    [MacOSPortableMediaTheory]
    [InlineData(0x1F3E0, "Apple Color Emoji")]
    [InlineData(0x13000, "Noto Sans Egyptian Hieroglyphs")]
    [InlineData(0x0378, null)]
    public void SearchOfTheInstalledFontsFindsTheCharacterWithoutLoadingThemAll(int character, string? expectedFamily)
    {
        var fonts = MS.Internal.FontCache.DWriteFactory.SystemFontCollection;
        int ResidentFonts() => Enumerable.Range(0, (int)fonts.FamilyCount).SelectMany(index => fonts[(uint)index]).Count(font => font.FontData.IsFontDataResident);
        int before = ResidentFonts();

        string? family = fonts.FindFamilyWithCharacter((uint)character)?.OrdinalName;
        Assert.Equal(expectedFamily == null, family == null);
        Assert.Contains(expectedFamily ?? "", family ?? ""); // the emoji file also holds ".Apple Color Emoji UI"
        Assert.Equal(before, ResidentFonts());
    }

    private static List<TextSpan<ScaledShapeTypeface>> GetRuns(GlyphingCache cache, string requested, string text)
    {
        var typeface = new Typeface(new FontFamily(requested), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var runs = new List<TextSpan<ScaledShapeTypeface>>();
        cache.GetPortableFontRuns(typeface, new CharacterBufferRange(text, 0, text.Length), CultureInfo.InvariantCulture, runs);
        return runs;
    }

    [MacOSPortableMediaTheory]
    [MemberData(nameof(Cases))]
    public void DefaultCompositeFontResolvesChineseFallbackToARealGlyph(string familyName, string language, string text)
    {
        var family = new FontFamily(familyName);
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var culture = CultureInfo.GetCultureInfo(language);

        // The face the composite fallback actually selects for this character.
        var cache = new GlyphingCache(16);
        var runs = new List<TextSpan<ScaledShapeTypeface>>();
        cache.GetPortableFontRuns(typeface, new CharacterBufferRange(text, 0, text.Length), culture, runs);
        var face = runs.Select(run => run.Value?.ShapeTypeface?.GlyphTypeface).FirstOrDefault(f => f != null);

        Assert.True(face != null, $"{familyName}/{language}: no physical face resolved for '{text}' (U+{(int)text[0]:X4}).");
        Assert.True(face!.HasCharacter(text[0]),
            $"{familyName}/{language}: '{face.FamilyNames.Values.First()}' has no glyph for U+{(int)text[0]:X4} (would draw .notdef).");

        // Require a real glyph with positive advance. This does not measure ink or
        // establish shaping, control layout or rendered-pixel parity.
        Assert.True(face.CharacterToGlyphMap.TryGetValue(text[0], out ushort glyph) && glyph != 0 &&
            face.AdvanceWidths.TryGetValue(glyph, out double advance) && advance > 0,
            $"{familyName}/{language}: '{text}' (U+{(int)text[0]:X4}) has no positive advance width.");

        // The selected map must prioritize the matching macOS script. Original Windows
        // families remain ahead of the added macOS fallbacks if installed on this host.
        var map = family.FamilyMaps.First(candidate => candidate.InRange(text[0]) &&
            FontFamilyMap.MatchCulture(candidate.Language, culture));
        string[] targets = map.Target.Split(',', StringSplitOptions.TrimEntries);
        string[] traditionalFamilies = { "PingFang TC", "PingFang HK", "Heiti TC", "Songti TC" };
        string[] simplifiedFamilies = { "PingFang SC", "Hiragino Sans GB", "Heiti SC", "Songti SC" };
        string[] expectedFamilies = language == "zh-Hant" ? traditionalFamilies : simplifiedFamilies;
        string[] otherFamilies = language == "zh-Hant" ? simplifiedFamilies : traditionalFamilies;
        int expectedPriority = Array.FindIndex(targets, expectedFamilies.Contains);
        int otherPriority = Array.FindIndex(targets, otherFamilies.Contains);
        Assert.True(expectedPriority >= 0 && (otherPriority < 0 || expectedPriority < otherPriority),
            $"{familyName}/{language}: '{map.Target}' does not prioritize the matching macOS script.");
        string names = string.Join(" | ", face.FamilyNames.Values);
        Assert.True(face.FamilyNames.Values.Any(name => targets.Contains(name, StringComparer.OrdinalIgnoreCase)),
            $"{familyName}/{language}: '{text}' resolved outside the selected map to '{names}'.");

        // A full control layout (TextBlock.DesiredSize.Width > 0) needs the real text-shaping
        // provider, which only a host process registers; the unit-test process has no such
        // provider. These assertions leave full control layout and pixel qualification
        // to a host integration run.
    }
}
