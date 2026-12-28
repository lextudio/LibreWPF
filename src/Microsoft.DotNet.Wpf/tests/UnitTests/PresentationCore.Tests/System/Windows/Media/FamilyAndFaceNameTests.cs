// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace System.Windows.Media;

/// <summary>
/// A family name may end with the name of a face, as "Segoe UI Semibold" does. An installed face comes before the
/// stand-in that is used for such a name where the family is missing.
/// </summary>
public sealed class FamilyAndFaceNameTests
{
    [Theory]
    [InlineData("Segoe UI Semibold", 600)]
    [InlineData("Segoe UI Light", 300)]
    public void AnInstalledFaceIsUsed_NotTheStandIn(string name, int weight)
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Segoe UI comes with Windows only.
        }

        Assert.True(new Typeface(name).TryGetGlyphTypeface(out GlyphTypeface face));
        Assert.Contains("Segoe UI", face.FamilyNames.Values);
        Assert.Equal(weight, face.Weight.ToOpenTypeWeight());
    }

    [Fact]
    public void AStandInIsStillUsed_WhereTheFamilyIsMissing()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Everything with a stand-in is installed here.
        }

        // Both names have the same stand-ins.
        Assert.True(new Typeface("Segoe UI").TryGetGlyphTypeface(out GlyphTypeface standIn));
        Assert.True(new Typeface("Segoe UI Semibold").TryGetGlyphTypeface(out GlyphTypeface face));
        Assert.Equal(standIn.FamilyNames.Values, face.FamilyNames.Values);
    }
}
