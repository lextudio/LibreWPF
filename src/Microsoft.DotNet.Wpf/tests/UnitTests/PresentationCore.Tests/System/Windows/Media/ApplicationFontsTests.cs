// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace System.Windows.Media.Tests;

[Collection("Sequential")]
public sealed class ApplicationFontsTests
{
    [Fact]
    public void AddDirectory_adds_once_and_GetFontUris_seals_the_lookup()
    {
        ApplicationFonts.ResetForTests();
        string source = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "Inter-Medium.ttf");
        Assert.True(File.Exists(source), source);

        string root = CreateTempDirectory();
        try
        {
            string nested = Path.Combine(root, "nested");
            Directory.CreateDirectory(nested);
            // '#' and '%' are legal file-name characters but URI syntax; the added path must
            // round-trip through GetFontUris and still load.
            string copy = Path.Combine(nested, "Inter #1%.ttf");
            File.Copy(source, copy);

            Assert.Equal(1, ApplicationFonts.AddDirectory(root));
            Assert.Equal(0, ApplicationFonts.AddDirectory(root));
            Assert.Equal(new[] { Path.GetFullPath(root) }, ApplicationFonts.Directories);
            Assert.Equal(0, ApplicationFonts.AddFile(copy));

            Uri[] uris = ApplicationFonts.GetFontUris();
            Assert.Contains(uris, uri => string.Equals(uri.LocalPath, Path.GetFullPath(copy), StringComparison.OrdinalIgnoreCase));

            Assert.Throws<InvalidOperationException>(() => ApplicationFonts.AddFile(copy));
            Assert.Throws<InvalidOperationException>(() => ApplicationFonts.AddDirectory(root));
        }
        finally
        {
            ApplicationFonts.ResetForTests();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Invalid_inputs_throw_before_the_lookup_is_built()
    {
        ApplicationFonts.ResetForTests();
        Assert.Throws<ArgumentNullException>(() => ApplicationFonts.AddDirectory(null!));
        Assert.Throws<ArgumentException>(() => ApplicationFonts.AddDirectory(" "));
        Assert.Throws<DirectoryNotFoundException>(
            () => ApplicationFonts.AddDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));

        string text = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(text, "not a font");
        try
        {
            Assert.Throws<ArgumentException>(() => ApplicationFonts.AddFile(text));
            Assert.Throws<FileNotFoundException>(() => ApplicationFonts.AddFile(text + ".missing"));
        }
        finally
        {
            File.Delete(text);
        }
    }

    [Fact]
    public void System_collection_includes_application_fonts_in_a_fresh_process()
    {
        // The system collection is a one-time snapshot. Only a fresh process can prove that a font
        // added before the first enumeration appears in Fonts.SystemFontFamilies and resolves by
        // name, which is the whole point of the API; other tests may have built the collection.
        string host = Environment.ProcessPath!;
        Assert.True(File.Exists(host), host);
        var start = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        }
        start.ArgumentList.Add("--filter-method");
        start.ArgumentList.Add("*ApplicationFontsChild*");
        start.Environment["LIBREWPF_FONT_CHILD"] = "1";
        start.Environment["DOTNET_ROLL_FORWARD"] = "LatestMajor";

        using Process process = Process.Start(start)!;
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        bool exited = process.WaitForExit(180_000);
        string output = outputTask.GetAwaiter().GetResult();
        string error = errorTask.GetAwaiter().GetResult();
        Assert.True(exited, "The child font test timed out.");
        Assert.True(process.ExitCode == 0, "The child font test failed." + Environment.NewLine + output + Environment.NewLine + error);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "librewpf-application-fonts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}

[Collection("Sequential")]
public sealed class ApplicationFontsChildTests
{
    [Fact]
    public void System_collection_resolves_the_application_font_by_name()
    {
        if (Environment.GetEnvironmentVariable("LIBREWPF_FONT_CHILD") != "1")
            Assert.Skip("Run only by ApplicationFontsTests in a fresh process.");

        string source = Path.Combine(AppContext.BaseDirectory, "LibreWPF", "Fonts", "Inter-Medium.ttf");
        Assert.True(File.Exists(source), source);
        string root = Path.Combine(Path.GetTempPath(), "librewpf-system-collection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string copy = Path.Combine(root, "Inter-Medium.ttf");
            File.Copy(source, copy);
            Assert.Equal(1, ApplicationFonts.AddDirectory(root));

            string familyName = Fonts.GetFontFamilies(new Uri(root + Path.DirectorySeparatorChar)).First().FamilyNames.Values.First();
            Assert.Contains(Fonts.SystemFontFamilies, family => family.FamilyNames.Values.Contains(familyName));

            // Application fonts precede the OS directories, so resolving the name through the
            // collection must land on the copy, not on an installed Inter. Inter-Medium is weight
            // Medium; asking for Normal could select an installed Normal face instead.
            var byName = new Typeface(new FontFamily(familyName), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
            Assert.True(byName.TryGetGlyphTypeface(out var resolved));
            Assert.Equal(Path.GetFullPath(copy), Path.GetFullPath(resolved.FontUri.LocalPath));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
