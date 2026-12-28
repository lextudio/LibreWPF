// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;

namespace MS.Internal.Text.TextInterface.Tests;

public sealed class PortableFontCollectionTests
{
    [Fact]
    public void ArialAliasResolvesPortableSansFamilyWhenArialIsMissing()
    {
        LocalizedStrings names = new()
        {
            [CultureInfo.GetCultureInfo("en-US")] = "DejaVu Sans"
        };
        FontFamily portableSans = new("DejaVu Sans", names, Array.Empty<Font>());
        FontCollection collection = new(new[] { portableSans });

        Assert.True(collection.FindFamilyName("Arial", out uint index));
        Assert.Same(portableSans, collection[index]);
    }

    [Fact]
    public void ArialAliasPrefersActualArialWhenInstalled()
    {
        FontFamily arial = CreateFamily("Arial");
        FontFamily portableSans = CreateFamily("DejaVu Sans");
        FontCollection collection = new(new[] { arial, portableSans });

        Assert.True(collection.FindFamilyName("Arial", out uint index));
        Assert.Same(arial, collection[index]);
    }

    [Fact]
    public void ComicSansAliasResolvesPortableScriptFamilyWhenComicSansIsMissing()
    {
        FontFamily portableScript = CreateFamily("Z003");
        FontFamily portableSans = CreateFamily("DejaVu Sans");
        FontCollection collection = new(new[] { portableSans, portableScript });

        Assert.True(collection.FindFamilyName("Comic Sans MS", out uint index));
        Assert.Same(portableScript, collection[index]);
    }

    [Fact]
    public void AnInstalledFamilyIsFoundWithoutTheStandInsOfItsName()
    {
        FontFamily arial = CreateFamily("Arial");
        FontCollection collection = new(new[] { arial });

        Assert.True(FontCollection.HasStandIn("Segoe UI Semibold"));
        Assert.Null(collection.FindInstalledFamily("Segoe UI Semibold"));
        Assert.Same(arial, collection.FindInstalledFamily("arial"));
    }

    // A browser has only the fonts the application registered: text whose family is missing must not end up in
    // the symbol font, which has no letters.
    [Fact]
    public void ArialDoesNotResolveToTheSymbolFont()
    {
        FontFamily symbols = CreateFamily("LibreWPF Fluent Symbols");
        FontFamily registered = CreateFamily("Inter");
        FontCollection collection = new(new[] { symbols, registered });

        Assert.False(collection.FindFamilyName("Arial", out _));
        Assert.Same(registered, collection.LastResortFamily);
    }

    [Fact]
    public void LastResortIsTheSymbolFontOnlyWhenNothingElseIsThere()
    {
        FontFamily symbols = CreateFamily("LibreWPF Fluent Symbols");
        FontCollection collection = new(new[] { symbols });

        Assert.Same(symbols, collection.LastResortFamily);
    }

    private static FontFamily CreateFamily(string name)
    {
        LocalizedStrings names = new()
        {
            [CultureInfo.GetCultureInfo("en-US")] = name
        };
        return new FontFamily(name, names, Array.Empty<Font>());
    }
}
