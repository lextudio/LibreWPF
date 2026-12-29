// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Buffers.Binary;
using System.IO;
using System.Linq;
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
