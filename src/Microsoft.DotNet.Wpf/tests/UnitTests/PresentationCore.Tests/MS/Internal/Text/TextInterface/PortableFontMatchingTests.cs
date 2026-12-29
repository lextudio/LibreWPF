// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using MS.Internal.FontCache;

namespace MS.Internal.Text.TextInterface.Tests;

/// <summary>
/// The faces that DirectWrite's IDWriteFontFamily.GetFirstMatchingFont gives on Windows 11, for families of these weights.
/// </summary>
public sealed class PortableFontMatchingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("librewpf-matching-").FullName;

    [Theory]
    // weights of the family, wanted weight, weight and simulated bold of the answer
    [InlineData("400", 500, 400, false)]
    [InlineData("400", 550, 400, false)]               // equally near: a simulated bold is not taken
    [InlineData("400", 551, 700, true)]
    [InlineData("400", 900, 700, true)]
    [InlineData("500", 600, 500, false)]               // Marlett
    [InlineData("400,700", 550, 700, false)]           // equally near: the heavier face
    [InlineData("300,350,400,600,700,900", 500, 600, false)] // Segoe UI
    [InlineData("400,900", 700, 900, false)]           // a heavy face: no simulated bold
    [InlineData("300", 700, 300, false)]               // too light for a simulated bold
    [InlineData("400,500", 400, 400, false)]
    public void TheNearestWeightIsThatOfDirectWrite(string weights, int wanted, int expected, bool simulated)
    {
        FontFamily family = CreateFamily(weights.Split(',').Select(int.Parse).ToArray());

        Font upright = family.GetFirstMatchingFont((FontWeight)wanted, FontStretch.Normal, FontStyle.Normal);
        Font oblique = family.GetFirstMatchingFont((FontWeight)wanted, FontStretch.Normal, FontStyle.Italic);

        FontSimulations bold = simulated ? FontSimulations.Bold : FontSimulations.None;
        Assert.Equal((expected, FontStyle.Normal, bold), ((int)upright.Weight, upright.Style, upright.SimulationFlags));
        Assert.Equal((expected, FontStyle.Oblique, bold | FontSimulations.Oblique),
            ((int)oblique.Weight, oblique.Style, oblique.SimulationFlags));
        Assert.Same(family, upright.Family);
    }

    [Fact]
    public void AFamilyListsItsSimulatedFaces()
    {
        FontFamily family = CreateFamily(400);

        Assert.Equal(4u, family.Count);
        Assert.Equal(new[] { "Oblique", "Bold", "Bold Oblique" }, family.Skip(1).Select(font => font.FaceNames.Values.First()));
        Assert.Single(family.InstalledFonts);
    }

    [Fact]
    public void TheWeightOfOs2CountsAlsoWithTheBoldBit()
    {
        Assert.Equal(600, (int)CreateFamily(600).First().Weight);
    }

    [Theory]
    [InlineData(300, 300)]
    [InlineData(400, 400)]
    [InlineData(500, 600)]                              // equally near: the heavier one, as DirectWrite does
    [InlineData(900, 700)]
    public void AVariableFontTakesTheWeightsOfItsNamedInstances(int wanted, int expected)
    {
        // wght 200-700 and wdth 75-100; "Light Condensed" is not at the default width.
        int[] weights = PortableFontData.ReadNamedWeights(CreateFvar((300, 100), (350, 100), (400, 100), (600, 100), (700, 100), (500, 75)));

        Assert.Equal(new[] { 300, 350, 400, 600, 700 }, weights);
        Assert.Equal(expected, VariableFontInstancer.SnapWeight(wanted, 200, 700, weights));
        Assert.Empty(PortableFontData.ReadNamedWeights(CreateFvar().AsSpan(0, 20)));
    }

    private static byte[] CreateFvar(params (int Weight, int Width)[] instances)
    {
        var data = new List<byte>();
        void Add16(int value) { data.Add((byte)(value >> 8)); data.Add((byte)value); }
        void Add32(uint value) { Add16((int)(value >> 16)); Add16((int)(value & 0xFFFF)); }
        Add32(0x00010000); Add16(16); Add16(2); Add16(2); Add16(20); Add16(instances.Length); Add16(12);
        foreach ((string tag, uint minimum, uint normal, uint maximum) in new[] { ("wght", 200u, 400u, 700u), ("wdth", 75u, 100u, 100u) })
        {
            data.AddRange(Encoding.ASCII.GetBytes(tag));
            Add32(minimum << 16); Add32(normal << 16); Add32(maximum << 16); Add32(0);
        }

        foreach ((int weight, int width) in instances)
        {
            Add32(0); Add32((uint)weight << 16); Add32((uint)width << 16);
        }

        return data.ToArray();
    }

    /// <summary>The widths of Display text on Windows are those of GDI, which are not always the rounded design widths.</summary>
    [Theory]
    [InlineData("arial.ttf", "Arial", 12)]
    [InlineData("arial.ttf", "Arial", 14)]
    [InlineData("times.ttf", "Times New Roman", 13)]
    public void DisplayWidthsAreThoseOfGdi(string file, string name, int pixels)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);
        Assert.SkipUnless(OperatingSystem.IsWindows() && File.Exists(path) && PortableDWriteFonts.IsEnabled, "Needs the Windows renderer and its fonts.");
        var uri = new Uri(path);
        Font font = Font.CreateStandalone(Assert.Single(PortableFontData.LoadFaces(uri, new FontSource(uri))), FontSimulations.None);

        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr gdiFont = CreateFontW(-pixels, 0, 0, 0, 400, 0, 0, 0, 0, 0, 0, 5 /* CLEARTYPE_QUALITY */, 0, name);
        IntPtr old = SelectObject(dc, gdiFont);
        try
        {
            var expected = new int[95];
            Assert.True(GetCharWidth32W(dc, 32, 126, expected));
            int[] actual = Enumerable.Range(32, 95).Select(character =>
            {
                Assert.True(font.TryGetDeviceAdvance(font.FontData.GetGlyphIndex((uint)character), pixels, out int advance, out _));
                return advance;
            }).ToArray();
            Assert.Equal(expected, actual);
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(gdiFont);
            DeleteDC(dc);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern bool GetCharWidth32W(IntPtr dc, uint first, uint last, [Out] int[] widths);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr value);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private FontFamily CreateFamily(params int[] weights)
    {
        Font[] fonts = weights.Select(weight => new Font(CreateFace(weight), FontSimulations.None)).ToArray();
        var family = new FontFamily("Test", PortableFontData.CreateInvariantStrings("Test"), fonts);
        foreach (Font font in fonts)
        {
            font.SetFamily(family);
        }

        return family;
    }

    private PortableFontData CreateFace(int weight)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "LibreWPF.FluentSymbols.ttf"));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(FindTable(data, "OS/2") + 4), (ushort)weight);
        if (weight >= 600)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(FindTable(data, "head") + 44), 1);
        }

        string path = Path.Combine(_folder, weight + ".ttf");
        File.WriteAllBytes(path, data);
        var uri = new Uri(path);
        return Assert.Single(PortableFontData.LoadFaces(uri, new FontSource(uri)));
    }

    private static int FindTable(byte[] data, string tag)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (int record = 12; record < 12 + count * 16; record += 16)
        {
            if (Encoding.ASCII.GetString(data, record, 4) == tag)
            {
                return BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(record + 8));
            }
        }

        throw new InvalidDataException(tag);
    }
}
