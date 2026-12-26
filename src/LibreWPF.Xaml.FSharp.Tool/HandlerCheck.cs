using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace LibreWPF.Xaml.FSharp;

// The generated classes find an event method by its name when the window is created: the F# compiler says nothing about one that is missing. This looks
// for it in the compiled assembly, in the class itself and in the classes derived from it (F# has no partial classes, so that is where such methods are).
internal static partial class HandlerCheck
{
    internal static List<string> Run(string generatedFolder, string assembly, IEnumerable<string> references, IReadOnlyList<string> xamlFiles)
    {
        var warnings = new List<string>();
        var wanted = Directory.EnumerateFiles(generatedFolder, "*.g.fs").Order(StringComparer.Ordinal)
            .Select(File.ReadAllText)
            .Select(text => (Class: ClassName(text),
                Events: WiredEvent().Matches(text).Select(m => (Event: m.Groups[1].Value, Method: m.Groups[2].Value)).Distinct().ToList()))
            .Where(entry => entry.Events.Count > 0).ToList();
        if (wanted.Count == 0)
        {
            return warnings;
        }

        var reference = MetadataReference.CreateFromFile(assembly);
        var compilation = CSharpCompilation.Create("check", references: references.Select(r => (MetadataReference)MetadataReference.CreateFromFile(r)).Append(reference),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, metadataImportOptions: MetadataImportOptions.All));
        if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol symbol)
        {
            return warnings;
        }

        var types = AllTypes(symbol.GlobalNamespace).ToList();
        foreach (var (name, events) in wanted)
        {
            if (symbol.GetTypeByMetadataName(name) is not { } type)
            {
                continue;
            }

            var candidates = types.Where(t => SelfAndBases(t).Contains(type, SymbolEqualityComparer.Default)).ToList();
            foreach (var (eventName, method) in events)
            {
                if (!candidates.Any(t => HasMethod(t, method)))
                {
                    warnings.Add($"{Position(xamlFiles, name, eventName, method)}: warning LWXSG1004: No class derived from {name} has a method '{method}' for the event {eventName}; " +
                        $"creating {name} will fail. Write it as a member of a class that inherits {name}, and create that class.");
                }
            }
        }

        return warnings;
    }

    // The full name of the class in a generated file.
    private static string ClassName(string text)
    {
        var space = Namespace().Match(text).Groups[1].Value.Replace("`", "");
        var name = GeneratedClass().Match(text).Groups[1].Value.Replace("`", "");
        return space is "" or "global" ? name : space + "." + name;
    }

    // What Type.GetMethod finds on the object: everything of its own class, and of the base classes all but private methods.
    private static bool HasMethod(INamedTypeSymbol type, string name) =>
        SelfAndBases(type).Any(t => t.GetMembers(name).OfType<IMethodSymbol>().Any(m =>
            !m.IsStatic && (m.DeclaredAccessibility != Microsoft.CodeAnalysis.Accessibility.Private || SymbolEqualityComparer.Default.Equals(t, type))));

    private static IEnumerable<INamedTypeSymbol> SelfAndBases(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
        {
            yield return t;
        }
    }

    private static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceOrTypeSymbol container) =>
        container.GetMembers().OfType<INamespaceOrTypeSymbol>().SelectMany(m => m is INamedTypeSymbol t ? AllTypes(t).Prepend(t) : AllTypes(m));

    private static string Position(IReadOnlyList<string> xamlFiles, string className, string eventName, string method)
    {
        foreach (var file in xamlFiles)
        {
            var text = File.ReadAllText(file);
            if (!Regex.IsMatch(text, $@"\bx:Class\s*=\s*[""']{Regex.Escape(className)}[""']"))
            {
                continue;
            }

            var attribute = Regex.Match(text, $@"\b{Regex.Escape(eventName)}\s*=\s*[""']\s*{Regex.Escape(method)}\s*[""']");
            if (!attribute.Success)
            {
                return file;
            }

            var before = text.AsSpan(0, attribute.Index);
            return $"{file}({before.Count('\n') + 1},{attribute.Index - before.LastIndexOf('\n')})";
        }

        return className;
    }

    [GeneratedRegex("""\.__wireEvent\(.*, "([^"]+)", "([^"]+)"\)""")]
    private static partial Regex WiredEvent();

    [GeneratedRegex("""^namespace (\S+)""", RegexOptions.Multiline)]
    private static partial Regex Namespace();

    [GeneratedRegex("""^ *type (?:internal )?(\S+)\(\) as this =""", RegexOptions.Multiline)]
    private static partial Regex GeneratedClass();
}
