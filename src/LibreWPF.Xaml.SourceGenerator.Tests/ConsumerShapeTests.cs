using System.Collections.Immutable;
using LibreWPF.Xaml.SourceGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace LibreWPF.Xaml.SourceGenerator.Tests;

/// <summary>
/// The shapes an ordinary C# WPF project has and BAML handled for it: an App.xaml with no hand-written Main, code-behind that reads
/// x:Name fields under nullable checking, and typed text elements in resources (<c>&lt;Color&gt;#FF1C1C1E&lt;/Color&gt;</c>) that
/// must not need TypeDescriptor (not trim/NativeAOT safe) when the generator knows the type.
/// </summary>
public class ConsumerShapeTests
{
    private const string Header = """
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        """;

    private const string Wpf = """
        namespace System.Windows
        {
            public class Application { public System.Uri StartupUri { get; set; } public ResourceDictionary Resources { get; set; } public int Run() => 0; }
            public class ResourceDictionary { public object this[object key] { get => null; set { } } }
            public class FrameworkElement { public string Name { get; set; } }
            public class Window : FrameworkElement { public object Content { get; set; } }
        }
        namespace System.Windows.Media
        {
            public sealed class ColorConverter : System.ComponentModel.TypeConverter { }
            [System.ComponentModel.TypeConverter(typeof(ColorConverter))]
            public struct Color { public static Color FromArgb(byte a, byte r, byte g, byte b) => default; }
        }
        namespace System.Windows.Controls
        {
            public class TextBlock : System.Windows.FrameworkElement { }
        }
        namespace Sample
        {
            public partial class App : System.Windows.Application { }
            public partial class MainWindow : System.Windows.Window { }
        }
        """;

    private static (string Code, ImmutableArray<Diagnostic> Diagnostics) Generate(string xaml, string path, OutputKind kind, string extraSource = "")
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p));
        var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(Wpf) };
        if (extraSource.Length > 0)
        {
            trees.Add(CSharpSyntaxTree.ParseText(extraSource));
        }

        var compilation = CSharpCompilation.Create("Sample", trees, references,
            new CSharpCompilationOptions(kind, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryText(path, xaml)], optionsProvider: new Options());
        var result = driver.RunGenerators(compilation).GetRunResult();
        return (string.Join("\n", result.GeneratedTrees.Select(t => t.ToString())), result.Diagnostics);
    }

    private static string App(OutputKind kind, string extraSource = "") =>
        Generate($"<Application x:Class=\"Sample.App\" {Header} StartupUri=\"MainWindow.xaml\" />", "/src/App.xaml", kind, extraSource).Code;

    [Fact]
    public void AnApplication_InAnExecutableWithNoEntryPoint_GetsTheMainBamlGenerated()
    {
        var code = App(OutputKind.WindowsApplication);

        Assert.Contains("public static void Main()", code);
        Assert.Contains("[global::System.STAThread]", code);
        Assert.Contains("var app = new global::Sample.App();", code);
        Assert.Contains("app.InitializeComponent();", code);
        Assert.Contains("app.Run();", code);
    }

    [Fact]
    public void AHandWrittenMain_IsKept()
    {
        var code = App(OutputKind.WindowsApplication, "namespace Sample { public static class Program { public static int Main(string[] args) => 0; } }");

        Assert.DoesNotContain("public static void Main()", code);
    }

    [Fact]
    public void TopLevelStatements_AreAnEntryPointToo()
    {
        var code = App(OutputKind.ConsoleApplication, "System.Console.WriteLine();");

        Assert.DoesNotContain("public static void Main()", code);
    }

    [Fact]
    public void ALibrary_GetsNoMain()
    {
        Assert.DoesNotContain("public static void Main()", App(OutputKind.DynamicallyLinkedLibrary));
    }

    [Fact]
    public void AWindow_GetsNoMain()
    {
        var (code, _) = Generate($"<Window x:Class=\"Sample.MainWindow\" {Header} />", "/src/MainWindow.xaml", OutputKind.WindowsApplication);

        Assert.DoesNotContain("static void Main", code);
    }

    [Fact]
    public void TheGeneratedApplicationMain_Compiles()
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create("Sample", [CSharpSyntaxTree.ParseText(Wpf)], references,
            new CSharpCompilationOptions(OutputKind.WindowsApplication, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryText("/src/App.xaml", $"<Application x:Class=\"Sample.App\" {Header} />")], optionsProvider: new Options());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        Assert.NotNull(output.GetEntryPoint(default));
        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Id is "CS5001" or "CS0017");
    }

    [Fact]
    public void ANamedField_IsOblivious_LikeBamls()
    {
        var (code, _) = Generate($"<Window x:Class=\"Sample.MainWindow\" {Header}><TextBlock x:Name=\"Value\" /></Window>",
            "/src/MainWindow.xaml", OutputKind.WindowsApplication);

        Assert.Contains("internal global::System.Windows.Controls.TextBlock Value;", code);
        Assert.DoesNotContain("TextBlock? Value;", code);
        Assert.Contains("#nullable disable", code);
    }

    [Fact]
    public void CodeBehindReadingANamedField_HasNoNullableWarning()
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p));
        var codeBehind = "namespace Sample { public static class Reader { public static string? Read(MainWindow w) => w.Value.Name; } }";
        var compilation = CSharpCompilation.Create("Sample", [CSharpSyntaxTree.ParseText(Wpf), CSharpSyntaxTree.ParseText(codeBehind)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver.Create([new XamlSourceGenerator().AsSourceGenerator()],
            additionalTexts: [new InMemoryText("/src/MainWindow.xaml", $"<Window x:Class=\"Sample.MainWindow\" {Header}><TextBlock x:Name=\"Value\" /></Window>")],
            optionsProvider: new Options());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        Assert.DoesNotContain(output.GetDiagnostics(), d => d.Id == "CS8602");
    }

    [Fact]
    public void AColorTextElement_IsCompiled_NotConvertedThroughTypeDescriptor()
    {
        var (code, _) = Generate(
            $"<Application x:Class=\"Sample.App\" {Header}><Application.Resources><Color x:Key=\"Window\">#FF1C1C1E</Color></Application.Resources></Application>",
            "/src/App.xaml", OutputKind.DynamicallyLinkedLibrary);

        Assert.Contains("global::System.Windows.Media.Color.FromArgb(255, 28, 28, 30)", code);
        Assert.DoesNotContain("TypeDescriptor", code);
    }

    private sealed class Options : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values(new() { ["build_property.MSBuildProjectDirectory"] = "/src" });
        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Values([]);
        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Values([]);
    }

    private sealed class Values(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }

    private sealed class InMemoryText(string path, string text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
