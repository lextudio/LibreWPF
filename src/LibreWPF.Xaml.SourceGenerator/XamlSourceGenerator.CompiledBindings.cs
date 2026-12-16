// Licensed to the .NET Foundation under one or more agreements.
// LibreWPF XAML Source Generator: compiled bindings (LibreWpfCompiledBindings) and generated loose/theme ResourceDictionaries.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace LibreWPF.Xaml.SourceGenerator
{
    public sealed partial class XamlSourceGenerator
    {
        private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
        private const string PresentationNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        // What one Generate call needs besides the XAML: the compilation (to resolve x:DataType and binding paths), the switches,
        // and the diagnostics found while generating. One per output callback, on that callback's thread.
        private sealed class GenerationContext
        {
            public GenerationContext(Compilation compilation, XsgFeatures features, string sourcePath)
            {
                Compilation = compilation;
                Features = features;
                SourcePath = sourcePath;
            }

            public Compilation Compilation { get; }

            private Dictionary<string, List<string>>? _xmlnsDefinitions;

            /// <summary>The CLR namespaces that [XmlnsDefinition] attributes of this assembly and its references map to <paramref name="xmlns"/>.</summary>
            public IReadOnlyList<string> XmlnsDefinitions(string xmlns)
            {
                if (_xmlnsDefinitions is null)
                {
                    var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    var assemblies = new List<IAssemblySymbol> { Compilation.Assembly };
                    assemblies.AddRange(Compilation.SourceModule.ReferencedAssemblySymbols);
                    foreach (var assembly in assemblies)
                    {
                        foreach (var attribute in assembly.GetAttributes())
                        {
                            if (attribute.AttributeClass is not { Name: "XmlnsDefinitionAttribute" } || attribute.ConstructorArguments.Length < 2
                                || attribute.ConstructorArguments[0].Value is not string uri || attribute.ConstructorArguments[1].Value is not string clr)
                            {
                                continue;
                            }

                            if (!map.TryGetValue(uri, out var list))
                            {
                                map[uri] = list = new List<string>();
                            }

                            list.Add(clr);
                        }
                    }

                    _xmlnsDefinitions = map;
                }

                return _xmlnsDefinitions.TryGetValue(xmlns, out var found) ? found : (IReadOnlyList<string>)Array.Empty<string>();
            }

            public XsgFeatures Features { get; }

            public string SourcePath { get; }

            // The type the generated code is emitted in (x:Class), for accessibility checks; null for a loose dictionary.
            public INamedTypeSymbol? Within { get; set; }

            // Set once a compiled binding is emitted: the generated class then needs its __XsgCompiledProperty helper.
            public bool UsesCompiledProperty { get; set; }

            // The type the last path compiled by CompiledPathCode ends in (null when it was not compiled); a function bind types its arguments by it.
            public ITypeSymbol? LastCompiledPathType { get; set; }

            // Set once a compound C# expression over DataContext names is emitted as a MultiBinding: the class then needs its __XsgExpressionConverter.
            public bool UsesExpressionConverter { get; set; }

            // Set once a by-name static property path is emitted (an inaccessible type of another assembly): the class then needs __XsgStaticPath.
            public bool UsesStaticLookup { get; set; }

            // Set once a project's own markup extension is constructed in the generated code: the class then needs __XsgApplyExtension.
            public bool UsesMarkupExtensions { get; set; }

            // The resource paths of every XAML file of the project (see DictionaryFromSource).
            public System.Collections.Immutable.ImmutableArray<string> KnownResourcePaths { get; set; }

            // The x:Class root is a FrameworkElement: it registers the x:Name values (RegisterName) in the Visual Basic output.
            public bool RootIsFrameworkElement { get; set; }

            // A loose ResourceDictionary: generated into a class that has no x:Name fields.
            public bool LooseDictionary { get; set; }

            /// <summary>The root is a ResourceDictionary with x:Class (code-behind): it gets the same scopes, FindResource and lazy entries as a loose one.</summary>
            public bool ClassDictionary { get; set; }

            public bool DictionaryScopes => LooseDictionary || ClassDictionary;

            // The methods that create the entries of a loose dictionary lazily (LibreWpfLazyDictionaries), appended to the class.
            public StringBuilder LazyMethods { get; } = new StringBuilder();

            // The resource path of the XAML file being generated (themes/generic.xaml, mainwindow.xaml): what a relative Source URI is resolved against.
            public string ResourcePath { get; set; } = string.Empty;

            // Set once a <ResourceDictionary Source="..."> is emitted: the generated class then needs its __XsgLoadDictionary helper.
            public bool UsesDictionaryLoader { get; set; }

            private IReadOnlyList<string>? _globalUsingNamespaces;

            /// <summary>
            /// The namespaces named by the compilation's own <c>global using</c> directives (the project's, and the SDK's implicit usings that
            /// MSBuild writes as a source file), in the order written. Aliases and <c>global using static</c> are not namespaces; output of other
            /// source generators is not in the compilation yet.
            /// </summary>
            public IReadOnlyList<string> GlobalUsingNamespaces => _globalUsingNamespaces ??= ReadGlobalUsingNamespaces(Compilation);

            private static IReadOnlyList<string> ReadGlobalUsingNamespaces(Compilation compilation)
            {
                var result = new List<string>();
                foreach (var tree in compilation.SyntaxTrees)
                {
                    if (!tree.TryGetRoot(out var root) || root is not Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax unit)
                    {
                        continue;
                    }

                    foreach (var directive in unit.Usings)
                    {
                        if (directive.GlobalKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.None)
                            || directive.Alias is not null
                            || !directive.StaticKeyword.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.None)
                            || directive.Name is not { } name)
                        {
                            continue;
                        }

                        var text = name.ToString();
                        if (!result.Contains(text))
                        {
                            result.Add(text);
                        }
                    }
                }

                return result;
            }

            // The fields that hold event lambdas ({(s, e) => ...}), appended to the class, and how many were emitted.
            public StringBuilder ExpressionMembers { get; } = new StringBuilder();

            public int EventLambdaCount { get; set; }

            // How many methods hold the evaluation of a compound C# expression (__XsgExpression_N), in the order written.
            public int ExpressionMethodCount { get; set; }

            public List<Diagnostic> Diagnostics { get; } = new List<Diagnostic>();
        }

        [ThreadStatic]
        private static GenerationContext? s_context;

#pragma warning disable RS2008
        private static readonly DiagnosticDescriptor s_dataTypeNotFound = new DiagnosticDescriptor(
            "LWXSG0005",
            "x:DataType type not found",
            "{0}({1},{2}): x:DataType '{3}' does not name a type the compilation can see",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_bindingPropertyNotFound = new DiagnosticDescriptor(
            "LWXSG0006",
            "Compiled binding path not found",
            "{0}({1},{2}): '{3}' has no readable, accessible instance property '{4}' (binding path '{5}', x:DataType '{6}')",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_xBindDisabled = new DiagnosticDescriptor(
            "LWXSG0014",
            "x:Bind needs compiled bindings",
            "{0}({1},{2}): '{3}' is an x:Bind, which only the XAML source generator understands, and LibreWpfCompiledBindings is off; turn it on (it follows UseLibreWpfXamlSourceGenerator) or use {{Binding}}",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_xBindInvalid = new DiagnosticDescriptor(
            "LWXSG0015",
            "x:Bind cannot be generated",
            "{0}({1},{2}): x:Bind '{3}' cannot be generated: {4}",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_bindingNotCompiled = new DiagnosticDescriptor(
            "LWXSG0007",
            "Binding not compiled",
            "{0}({1},{2}): binding '{3}' is inside an x:DataType scope but is not compiled ({4}); it uses reflection at run time and is not trim/NativeAOT safe",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        // A construct the generator does not handle yet. It used to be left out of the generated code with only a comment, so a
        // theme or binding quietly lost a trigger, a setter or a binding property; now it is a located diagnostic (a warning for
        // JIT apps; the NativeAOT mode of the SDK is meant to make it an error: there the missing construct would be a missing
        // behaviour with no fallback).
        private static readonly DiagnosticDescriptor s_excluded = new DiagnosticDescriptor(
            "LWXSG0009",
            "Resource excluded",
            "{0}({1},{2}): the resource for '{3}' is left out because LibreWpfXsgExcludeTargetTypes names it",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        // x:Shared="false": the generated dictionary holds one instance; for a freezable (a brush) that is the normal, frozen case.
        // The top-level entry whose x:Shared the lazy dictionary honours itself (no LWXSG0010 for it).
        [ThreadStatic]
        private static XElement? s_lazyEntry;

        private static readonly DiagnosticDescriptor s_notShared = new DiagnosticDescriptor(
            "LWXSG0010",
            "x:Shared=\"false\" is treated as shared",
            "{0}({1},{2}): x:Shared=\"false\" is not supported by a generated dictionary: the resource is created once and shared",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor s_notGenerated = new DiagnosticDescriptor(
            "LWXSG0008",
            "Construct not generated",
            "{0}({1},{2}): {3} is not generated yet and is left out of the generated code",
            "LibreWPF.Xaml",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);
#pragma warning restore RS2008

        /// <summary>Reports a construct that is left out of the generated code (see <see cref="s_notGenerated"/>).</summary>
        private static void ReportNotGenerated(XObject? at, string what)
        {
            var context = s_context;
            if (context is not null && at is not null)
            {
                Report(context, s_notGenerated, at, what);
            }
        }

        // x:DataType, x:CompileBindings, x:DefaultBindMode and x:Phase (WPF has no phased rendering: accepted, no effect) are generator directives, never properties.
        private static bool IsCompiledBindingDirective(XAttribute attribute) =>
            attribute.Name.NamespaceName == XamlNamespace
            && (attribute.Name.LocalName == "DataType" || attribute.Name.LocalName == "CompileBindings" || attribute.Name.LocalName == "DefaultBindMode" || attribute.Name.LocalName == "Phase");

        // ---- {x:Bind} function binds ---------------------------------------------------------------------------------------------

        /// <summary>
        /// <c>{x:Bind Method(a, b)}</c>, <c>{x:Bind Path.Method(a)}</c> and <c>{x:Bind ns:Type.Method(a)}</c>: a MultiBinding whose bindings are
        /// the receiver and the path arguments (each a compiled x:Bind), and whose converter calls the method from a generated method of the
        /// class (the shape of a compound C# expression), so it is re-evaluated when any of them changes. Null, after a diagnostic, when
        /// the call cannot be generated.
        /// </summary>
        private static string? XBindFunctionCode(XBindPath.Call call, Dictionary<string, string> parts, XElement owner, string markup)
        {
            var context = s_context!;
            string Fail(string why) { Report(context, s_xBindInvalid, owner, markup.Trim(), why); return null!; }
            if (parts.ContainsKey(XBindBackKey))
            {
                return Fail("BindBack applies to property paths, not to function binds");
            }
            var defaultNs = owner.GetDefaultNamespace().NamespaceName is { Length: > 0 } dns ? dns : PresentationNamespace;

            foreach (var key in parts.Keys.Where(k => k[0] != '\u0001' && k != "Path" && k != "Mode"))
            {
                if (key is not ("FallbackValue" or "TargetNullValue" or "StringFormat"))
                {
                    return Fail($"'{key}' is not supported on a function bind");
                }
            }

            var bindings = new List<string>();
            ITypeSymbol? calleeType;
            string? receiverCode = null;

            string? Operand(string operandPath, out ITypeSymbol? type)
            {
                context.LastCompiledPathType = null;
                var bindingCode = BindingCode("{x:Bind " + operandPath + ", Mode=OneWay}", owner, false);
                type = operandPath == "." ? RootOrItemType(owner, context) : context.LastCompiledPathType;
                return type is null ? null : bindingCode;
            }

            if (call.StaticType is not null)
            {
                calleeType = TypeSymbol(ResolveTypeNameInScope(call.StaticType, owner, defaultNs));
                if (calleeType is null)
                {
                    return Fail($"the type '{call.StaticType}' is not one the compilation can see");
                }
            }
            else if (call.Receiver is not null)
            {
                var code = Operand(call.Receiver, out calleeType);
                if (code is null)
                {
                    return Fail($"'{call.Receiver}' is not a path the generator can compile");
                }
                bindings.Add(code);
                receiverCode = $"(({calleeType!.ToDisplayString(s_typeFormat)})values[0]!)";
            }
            else
            {
                // The source itself: the root object (this) outside a template, the item inside one.
                var inTemplate = owner.Ancestors().Any(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !a.Name.LocalName.Contains("."));
                calleeType = RootOrItemType(owner, context);
                if (calleeType is null)
                {
                    return Fail("the type of the source (the x:Class root or the x:DataType item) is not known");
                }
                if (inTemplate)
                {
                    bindings.Add(BindingCode("{x:Bind ., Mode=OneWay}", owner, false));
                    receiverCode = $"(({calleeType.ToDisplayString(s_typeFormat)})values[0]!)";
                }
                else
                {
                    receiverCode = "this";
                }
            }

            var wantStatic = call.StaticType is not null;
            var candidates = BaseTypesAndSelf(calleeType!).Concat(calleeType!.AllInterfaces)
                .SelectMany(t => t.GetMembers(call.Method).OfType<IMethodSymbol>())
                .Where(m => m.MethodKind == MethodKind.Ordinary && m.IsStatic == wantStatic && m.Parameters.Length == call.Arguments.Count
                    && m.Parameters.All(q => q.RefKind == RefKind.None) && IsAccessible(m, context))
                .Distinct(SymbolEqualityComparer.Default).Cast<IMethodSymbol>().ToList();
            if (candidates.Count != 1)
            {
                return Fail(candidates.Count == 0
                    ? $"'{calleeType.ToDisplayString()}' has no accessible {(wantStatic ? "static" : "instance")} method '{call.Method}' with {call.Arguments.Count} parameter(s)"
                    : $"'{call.Method}' with {call.Arguments.Count} parameter(s) is overloaded; x:Bind needs one candidate");
            }
            var method = candidates[0];
            if (method.ReturnsVoid || method.IsGenericMethod || !method.Parameters.All(q => IsNameable(q.Type)))
            {
                return Fail($"'{call.Method}' must return a value, be non-generic, and have parameters whose types can be named");
            }

            var arguments = new List<string>();
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                var argument = call.Arguments[i];
                var parameterType = method.Parameters[i].Type.ToDisplayString(s_typeFormat);
                switch (argument.Kind)
                {
                    case "path":
                        var code = Operand(argument.Text, out var argumentType);
                        if (code is null || !IsNameable(argumentType!))
                        {
                            return Fail($"the argument '{argument.Text}' is not a path the generator can compile");
                        }
                        var index = bindings.Count;
                        bindings.Add(code);
                        arguments.Add($"({parameterType})({argumentType!.ToDisplayString(s_typeFormat)})values[{index}]!");
                        break;
                    case "bool":
                        arguments.Add(argument.Text);
                        break;
                    case "number":
                        arguments.Add($"({parameterType})({argument.Text})");
                        break;
                    case "string":
                        arguments.Add("\"" + EscapeString(argument.Text) + "\"");
                        break;
                    default:
                        arguments.Add("null");
                        break;
                }
            }

            if (bindings.Count == 0)
            {
                return Fail("a function bind needs at least one path (the receiver or an argument) to re-evaluate on");
            }

            var invocation = (wantStatic ? calleeType.ToDisplayString(s_typeFormat) : receiverCode) + "." + call.Method + "(" + string.Join(", ", arguments) + ")";
            if (context.Features.TargetsFSharp)
            {
                // F# has no collection initializer and no helper method of the generated class: the converter is a lambda over the values, and
                // XsgBindings.WithBindings (F# support text) adds the bindings. It answers UnsetValue for an unset input or an exception, as the C# method does.
                var fsInitializers = new List<string>();
                foreach (var kv in parts)
                {
                    if (kv.Key[0] != '\u0001' && kv.Key != "Path" && BindingPropertyCode(kv.Key, kv.Value, owner) is { } fsInitializer)
                    {
                        fsInitializers.Add(fsInitializer);
                    }
                }
                fsInitializers.Add($"Converter = new global::LibreWPF.Xaml.Generated.XsgMultiConverter(values => (object?)(object)({invocation}))");
                return $"global::LibreWPF.Xaml.Generated.XsgBindings.WithBindings(new global::System.Windows.Data.MultiBinding {{ {string.Join(", ", fsInitializers)} }}, {string.Join(", ", bindings)})";
            }
            var guard = string.Join(" || ", bindings.Select((_, i) => $"values[{i}] == global::System.Windows.DependencyProperty.UnsetValue"));
            var name = "__XsgExpression_" + context.ExpressionMethodCount++;
            context.UsesExpressionConverter = true;
            context.ExpressionMembers.AppendLine();
            context.ExpressionMembers.AppendLine($"        private object? {name}(object?[] values)");
            context.ExpressionMembers.AppendLine("        {");
            context.ExpressionMembers.AppendLine($"            if ({guard}) {{ return global::System.Windows.DependencyProperty.UnsetValue; }}");
            context.ExpressionMembers.AppendLine("            try");
            context.ExpressionMembers.AppendLine("            {");
            context.ExpressionMembers.AppendLine($"                return (object?){invocation};");
            context.ExpressionMembers.AppendLine("            }");
            context.ExpressionMembers.AppendLine("            catch (global::System.Exception) { return global::System.Windows.DependencyProperty.UnsetValue; }");
            context.ExpressionMembers.AppendLine("        }");

            var initializers = new List<string>();
            foreach (var kv in parts)
            {
                if (kv.Key[0] != '\u0001' && kv.Key != "Path" && BindingPropertyCode(kv.Key, kv.Value, owner) is { } initializer)
                {
                    initializers.Add(initializer);
                }
            }
            return $"new global::System.Windows.Data.MultiBinding {{ {string.Join(", ", initializers.Concat(new[] { $"Converter = new __XsgExpressionConverter({name})" }))}, Bindings = {{ {string.Join(", ", bindings)} }} }}";
        }

        // The type x:Bind reads from: the x:Class root outside a template, the template's (or scope's) x:DataType item inside one.
        private static ITypeSymbol? RootOrItemType(XElement owner, GenerationContext context)
        {
            var inTemplate = owner.Ancestors().Any(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !a.Name.LocalName.Contains("."));
            if (!inTemplate)
            {
                return context.Within;
            }
            return FindDataTypeScope(owner, false) is { } scope ? ResolveDataType(scope.DataType, scope.Element, context.Compilation) : null;
        }

        private static void ReportXBindEventInTemplate(XElement owner, string value)
        {
            if (s_context is { } context)
            {
                Report(context, s_xBindInvalid, owner, value.Trim(), "an x:Bind event on a template node needs a routed event (a FrameworkElementFactory takes routed events only)");
            }
        }

        // ---- {x:Bind} event binds ------------------------------------------------------------------------------------------------

        /// <summary>
        /// <c>Click="{x:Bind Save}"</c> / <c>Click="{x:Bind Vm.Save}"</c>: a lambda that calls the method of the root object (through the
        /// properties before the last name, null-tolerant), with no arguments, the event's last argument, or all of the event's arguments,
        /// whichever the method takes. Null, after a diagnostic, when it cannot be generated. The caller attaches it like a <c>{(s, e) =&gt; ...}</c> lambda.
        /// </summary>
        private static string? XBindEventLambda(string value, XElement owner, string typeName, string eventName, bool inTemplate = false)
        {
            var context = s_context;
            if (context is null)
            {
                return null;
            }
            var trimmed = value.Trim();
            if (!context.Features.CompiledBindings)
            {
                Report(context, s_xBindDisabled, owner, trimmed);
                return null;
            }
            string? Fail(string why) { Report(context, s_xBindInvalid, owner, trimmed, why); return null; }

            // Outside a template the root object; in one, the x:DataType item of the node's DataContext (WinUI resolves it against the item there).
            var rootType = inTemplate ? RootOrItemType(owner, context) : context.Within;
            if (rootType is null)
            {
                return Fail(inTemplate
                    ? "an x:Bind event inside a template needs an x:DataType for the item the path starts at"
                    : "the root object is unknown here: an x:Bind event needs an x:Class root element");
            }
            if (inTemplate && (!rootType.IsReferenceType || !IsNameable(rootType)))
            {
                return Fail("the x:DataType of a template with an x:Bind event must be a reference type that generated code can name");
            }
            var match = s_xBind.Match(trimmed);
            var parts = ParseBinding("{Binding" + trimmed.Substring(match.Length), parentheses: true);
            if (parts.Keys.Any(k => k != "Path"))
            {
                return Fail("an event bind takes only the method path");
            }
            parts.TryGetValue("Path", out var path);
            var steps = path is null ? null : XBindPath.TryGetSteps(path, out var syntax) is { } found ? found : null;
            if (steps is null || steps.Count == 0 || steps.Any(step => !s_identifier.IsMatch(step)))
            {
                return Fail("the path must name a method of the root object, through properties: Method or Property.Method");
            }

            INamedTypeSymbol? delegateType = null;
            for (var t = TypeSymbol(typeName); t is not null && delegateType is null; t = t.BaseType)
            {
                delegateType = t.GetMembers(eventName).OfType<IEventSymbol>().FirstOrDefault()?.Type as INamedTypeSymbol;
            }
            if (delegateType?.DelegateInvokeMethod is not { ReturnsVoid: true } invoke)
            {
                return Fail($"'{eventName}' is not an event with a void delegate on '{typeName}'");
            }

            ITypeSymbol current = rootType;
            var expression = inTemplate ? $"(__a0 as global::System.Windows.FrameworkElement)?.DataContext as {rootType.ToDisplayString(s_typeFormat)}" : "this";
            if (inTemplate)
            {
                expression = "(" + expression + ")";
            }
            var nullTolerant = inTemplate;
            for (var i = 0; i < steps.Count - 1; i++)
            {
                var property = FindProperty(current, steps[i], context);
                if (property is null)
                {
                    Report(context, s_bindingPropertyNotFound, owner, current.ToDisplayString(), steps[i], path!, "the x:Class root");
                    return null;
                }
                expression += (nullTolerant ? "?." : ".") + steps[i];
                current = property.Type;
                nullTolerant = current.IsReferenceType || current.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            }

            var name = steps[steps.Count - 1];
            var eventParameters = invoke.Parameters;
            var methods = BaseTypesAndSelf(current).Concat(current.AllInterfaces)
                .SelectMany(t => t.GetMembers(name).OfType<IMethodSymbol>())
                .Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsStatic && !m.IsGenericMethod && IsAccessible(m, context) && m.Parameters.All(q => q.RefKind == RefKind.None))
                .ToList();
            bool Accepts(IMethodSymbol m, int first) => m.Parameters.Length == eventParameters.Length - first
                && m.Parameters.Select((q, k) => (q, k)).All(x => context.Compilation.ClassifyCommonConversion(eventParameters[first + x.k].Type, x.q.Type).IsImplicit);
            var chosen = methods.Where(m => Accepts(m, 0)).ToList();
            var arguments = string.Join(", ", eventParameters.Select((_, k) => "__a" + k));
            if (chosen.Count == 0 && eventParameters.Length > 0)
            {
                chosen = methods.Where(m => Accepts(m, eventParameters.Length - 1)).ToList();
                arguments = "__a" + (eventParameters.Length - 1);
            }
            if (chosen.Count == 0)
            {
                chosen = methods.Where(m => m.Parameters.Length == 0).ToList();
                arguments = string.Empty;
            }
            if (chosen.Count != 1)
            {
                return Fail(chosen.Count == 0
                    ? $"'{current.ToDisplayString()}' has no accessible instance method '{name}' taking no arguments, the event's last argument, or all of its arguments"
                    : $"'{name}' is overloaded for this event; x:Bind needs one candidate");
            }

            var lambdaParameters = string.Join(", ", eventParameters.Select((_, k) => "__a" + k));
            return $"({lambdaParameters}) => {expression}{(nullTolerant ? "?." : ".")}{name}({arguments})";
        }

        // ---- binding markup -----------------------------------------------------------------------------------------------------

        // ---- {x:Bind} ------------------------------------------------------------------------------------------------------------

        // Set by XBindParts on the parsed parts of an x:Bind whose source is the root object (the x:Class instance).
        private const string XBindRootKey = "\u0001x:Bind-root";

        // The path of an x:Bind as steps (XBindPath.TryGetSteps), joined by U+0003; absent when the path has a form that is not generated yet.
        private const string XBindBackKey = "\u0001x:Bind-back";
        private const string XBindStepsKey = "\u0001x:Bind-steps";

        // Set on every x:Bind (root or item source alike): BindingCode takes the function route for a path that is a call.
        private const string XBindMarkerKey = "\u0001x:Bind";

        private static readonly Regex s_xBind = new Regex(@"^\{\s*([A-Za-z_][A-Za-z0-9_]*):Bind(?=[\s}])", RegexOptions.CultureInvariant);

        /// <summary>True for <c>{x:Bind ...}</c>: the prefix may be any one that maps to the XAML namespace (another namespace's <c>Bind</c> is not ours).</summary>
        private static bool IsXBind(string value, XElement? owner)
        {
            var match = s_xBind.Match(value.TrimStart());
            return match.Success && (owner is null ? match.Groups[1].Value == "x" : owner.GetNamespaceOfPrefix(match.Groups[1].Value)?.NamespaceName == XamlNamespace);
        }

        /// <summary>True for <c>{Binding ...}</c> and for <c>{x:Bind ...}</c>.</summary>
        private static bool IsBindingMarkup(string value, XElement? owner) =>
            value.TrimStart().StartsWith("{Binding", StringComparison.Ordinal) || IsXBind(value, owner);

        /// <summary>
        /// The parts of an <c>{x:Bind ...}</c> as a Binding's: WinUI's defaults (Mode=OneTime; the source is the root object, or the
        /// template's x:DataType item inside a template), after the path passed Microsoft's BindingPath grammar. Null when the markup
        /// cannot be generated (a diagnostic has been reported).
        /// </summary>
        private static Dictionary<string, string>? XBindParts(string value, XElement? owner)
        {
            var context = s_context;
            var trimmed = value.Trim();
            var match = s_xBind.Match(trimmed);
            var parts = ParseBinding("{Binding" + trimmed.Substring(match.Length), parentheses: true); // a function call has commas of its own
            if (owner is null || context is null)
            {
                return parts;
            }
            if (!context.Features.CompiledBindings)
            {
                Report(context, s_xBindDisabled, owner, trimmed);
                return null;
            }

            parts.TryGetValue("Path", out var path);
            path = path?.Trim() ?? string.Empty;
            if (path.Length == 0)
            {
                // WinUI: {x:Bind} alone is the source itself.
                path = ".";
            }
            if (path != "." && !XBindPath.TryParse(path, out var error))
            {
                Report(context, s_xBindInvalid, owner, trimmed, "the path is not valid: " + error);
                return null;
            }
            foreach (var unsupported in new[] { "ElementName", "RelativeSource", "Source", "XPath" })
            {
                if (parts.ContainsKey(unsupported))
                {
                    Report(context, s_xBindInvalid, owner, trimmed, $"'{unsupported}' is not supported by x:Bind");
                    return null;
                }
            }

            if (parts.TryGetValue("BindBack", out var bindBack))
            {
                parts.Remove("BindBack");
                parts[XBindBackKey] = bindBack.Trim();
            }

            if (path != "." && XBindPath.TryGetSteps(path, out _) is { } steps)
            {
                parts[XBindStepsKey] = string.Join("\u0003", steps);
            }

            parts[XBindMarkerKey] = "1";
            if (!parts.ContainsKey("Mode"))
            {
                // x:DefaultBindMode on the element or an ancestor changes the default; WinUI's own default is OneTime.
                var defaultMode = owner.AncestorsAndSelf().Select(e => e.Attribute(XName.Get("DefaultBindMode", XamlNamespace))?.Value.Trim()).FirstOrDefault(v => v is not null);
                if (defaultMode is not null && defaultMode is not ("OneTime" or "OneWay" or "TwoWay"))
                {
                    Report(context, s_xBindInvalid, owner, trimmed, $"x:DefaultBindMode '{defaultMode}' is not OneTime, OneWay or TwoWay");
                    return null;
                }
                parts["Mode"] = defaultMode ?? "OneTime";
            }

            // Inside a template the source is the item (x:DataType), as for {Binding}; elsewhere it is the root object.
            var inTemplate = owner.Ancestors().Any(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !a.Name.LocalName.Contains("."));
            if (inTemplate && FindDataTypeScope(owner, false) is null)
            {
                // WinUI requires it too: without x:DataType the item type is unknown and the binding would silently become a reflective DataContext binding.
                Report(context, s_xBindInvalid, owner, trimmed, "inside a template x:Bind needs an x:DataType on the template (or an element above the binding)");
                return null;
            }
            if (!inTemplate)
            {
                if (context.Within is null)
                {
                    Report(context, s_xBindInvalid, owner, trimmed, context.Features.TargetsFSharp ? "the root object is unknown here: the F# tool cannot see the project's own types, so an x:Bind outside a template (and its x:Class root) is not available in F# projects; inside a template with an x:DataType from a referenced assembly it is" : "the root object is unknown here: x:Bind needs an x:Class root element");
                    return null;
                }
                parts[XBindRootKey] = "1";
                RewriteNamedElementPath(parts, path, owner, context);
            }
            return parts;
        }


        /// <summary>
        /// <c>{x:Bind slider.Value}</c>: the first step names an x:Name element of this file (the generator declares those fields itself, so the
        /// analysis compilation has no such member). It becomes an ElementName binding on the rest of the path. A member of the root type wins.
        /// </summary>
        private static void RewriteNamedElementPath(Dictionary<string, string> parts, string path, XElement owner, GenerationContext context)
        {
            if (path == "." || path.Contains("(") || !parts.TryGetValue(XBindStepsKey, out var stepText))
            {
                return;
            }
            var steps = stepText.Split('\u0003').ToList();
            var first = steps[0];
            if (first.Length == 0 || !(char.IsLetter(first[0]) || first[0] == '_') || first.Any(c => !(char.IsLetterOrDigit(c) || c == '_')))
            {
                return;
            }
            if (context.Within is { } root && FindClrProperty(root, first) is not null)
            {
                return;
            }
            var named = owner.Document?.Root?.DescendantsAndSelf().Any(e =>
                !e.Name.LocalName.Contains(".") && (e.Attribute(XName.Get("Name", XamlNamespace)) ?? e.Attribute("Name"))?.Value == first) == true;
            if (!named)
            {
                return;
            }
            steps.RemoveAt(0);
            parts["ElementName"] = first;
            parts.Remove(XBindRootKey);
            if (steps.Count == 0)
            {
                parts["Path"] = ".";
                parts.Remove(XBindStepsKey);
            }
            else
            {
                parts["Path"] = string.Join(".", steps);
                parts[XBindStepsKey] = string.Join("\u0003", steps);
            }
        }

        /// <summary>
        /// C# for a <c>{Binding ...}</c> value. With LibreWpfCompiledBindings on and an x:DataType in scope, a plain property path is
        /// compiled: every step becomes a generated PropertyDescriptor with typed delegates, passed to WPF as an early-bound
        /// PropertyPath parameter, so the binding engine never reflects over the source type. Everything else about the binding (mode,
        /// converters, validation, templates) is the stock Binding.
        /// </summary>
        private static string BindingCode(string value, XElement? owner, bool isDataContext)
        {
            var parts = IsXBind(value, owner) ? XBindParts(value, owner) : ParseBinding(value);
            if (parts is null)
            {
                return "new global::System.Windows.Data.Binding()";
            }
            var fromRoot = parts.ContainsKey(XBindRootKey);
            parts.TryGetValue("Path", out var path);
            path = path?.Trim() ?? string.Empty;
            if (parts.ContainsKey(XBindMarkerKey) && owner is not null && path.EndsWith(")", StringComparison.Ordinal) && XBindPath.TryGetCall(path) is { } call)
            {
                return XBindFunctionCode(call, parts, owner, value) ?? "new global::System.Windows.Data.Binding()";
            }

            var initializers = new List<string>();
            if (fromRoot)
            {
                initializers.Add("Source = this");
            }
            foreach (var kv in parts)
            {
                if (kv.Key[0] == '\u0001')
                {
                    continue; // an x:Bind sentinel, not a Binding property
                }
                var code = BindingPropertyCode(kv.Key, kv.Value, owner);
                if (code is not null)
                {
                    initializers.Add(code);
                }
                else if (kv.Key != "Path")
                {
                    ReportNotGenerated(owner, $"binding property '{kv.Key}={kv.Value}' (binding '{value}')");
                }
            }

            var pathCode = CompiledPathCode(path, parts, owner, isDataContext, value) ?? ParenthesizedPathCode(path, owner);
            if (pathCode is null && owner is not null && path.StartsWith("(", StringComparison.Ordinal) && path.Contains(":"))
            {
                // A prefix has a meaning only while the XAML is being read; the run-time path parser has no namespace context, so this one cannot resolve.
                ReportNotGenerated(owner, $"the binding path '{path}', whose prefixed member cannot be resolved at build time (an inaccessible or unknown type); the run-time path parser does not know the prefix, so the binding will not resolve");
            }
            string head;
            if (pathCode is not null)
            {
                head = "new global::System.Windows.Data.Binding()";
                initializers.Insert(0, "Path = " + pathCode);
            }
            else
            {
                head = $"new global::System.Windows.Data.Binding(\"{EscapeString(path)}\")";
            }

            return initializers.Count == 0 ? head : head + " { " + string.Join(", ", initializers) + " }";
        }

        // {Binding A.B, Mode=TwoWay, Converter={StaticResource c}} -> Path=A.B, Mode=TwoWay, Converter={StaticResource c}
        private static Dictionary<string, string> ParseBinding(string value, bool parentheses = false)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var body = value.Trim();
            if (body.StartsWith("{", StringComparison.Ordinal))
            {
                body = body.Substring(1);
            }
            if (body.EndsWith("}", StringComparison.Ordinal))
            {
                body = body.Substring(0, body.Length - 1);
            }
            body = body.Trim();
            if (body.StartsWith("Binding", StringComparison.Ordinal))
            {
                body = body.Substring("Binding".Length);
            }

            var items = new List<string>();
            var depth = 0;
            var quote = '\0';
            var start = 0;
            for (var i = 0; i < body.Length; i++)
            {
                var c = body[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    continue;
                }
                if (c is '\'' or '"') quote = c;
                else if (c == '{' || (parentheses && c == '(')) depth++;
                else if (c == '}' || (parentheses && c == ')')) depth--;
                else if (c == ',' && depth == 0)
                {
                    items.Add(body.Substring(start, i - start));
                    start = i + 1;
                }
            }
            items.Add(body.Substring(start));

            foreach (var raw in items)
            {
                var item = raw.Trim();
                if (item.Length == 0)
                {
                    continue;
                }
                var eq = IndexOfTopLevel(item, '=');
                if (eq < 0)
                {
                    result["Path"] = item; // positional
                }
                else
                {
                    result[item.Substring(0, eq).Trim()] = item.Substring(eq + 1).Trim();
                }
            }

            return result;
        }

        private static int IndexOfTopLevel(string text, char ch)
        {
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}') depth--;
                else if (text[i] == ch && depth == 0) return i;
            }
            return -1;
        }

        private static string Unquote(string v)
        {
            v = v.Trim();
            if (v.Length >= 2 && (v[0] == '\'' || v[0] == '"') && v[v.Length - 1] == v[0])
            {
                v = v.Substring(1, v.Length - 2);
            }
            if (v.StartsWith("{}", StringComparison.Ordinal))
            {
                v = v.Substring(2);
            }
            return v;
        }

        private static string? BindingPropertyCode(string name, string value, XElement? owner)
        {
            // {x:Static Type.Member} for what is an object, a converter or a relative source in code.
            if (owner is not null && value.TrimStart().StartsWith("{x:Static", StringComparison.Ordinal)
                && name is "Source" or "RelativeSource" or "Converter" or "ConverterParameter" or "ConverterCulture" or "FallbackValue" or "TargetNullValue")
            {
                var staticNs = owner.GetDefaultNamespace().NamespaceName;
                var staticCode = StaticCode(value.Trim().Substring("{x:Static".Length).TrimEnd('}').Trim(), owner, staticNs.Length == 0 ? PresentationNamespace : staticNs);
                return name == "Converter" ? $"Converter = (global::System.Windows.Data.IValueConverter){staticCode}" : $"{name} = {staticCode}";
            }

            // A project/reference markup extension in a binding initializer needs the value it
            // provides, rather than the extension instance. This mirrors the resource and
            // collection paths that use __XsgProvideValue below.
            if (owner is not null && name is "Converter" or "Source" or "ConverterParameter" or "FallbackValue" or "TargetNullValue"
                && CustomMarkupExtensionCode(value, owner) is { } extensionCode)
            {
                var providedValue = $"__XsgProvideValue({extensionCode})";
                return name == "Converter"
                    ? $"Converter = (global::System.Windows.Data.IValueConverter){providedValue}"
                    : $"{name} = {providedValue}";
            }

            switch (name)
            {
                case "Path":
                    return null;
                case "Mode":
                    return $"Mode = global::System.Windows.Data.BindingMode.{value.Trim()}";
                case "UpdateSourceTrigger":
                    return $"UpdateSourceTrigger = global::System.Windows.Data.UpdateSourceTrigger.{value.Trim()}";
                case "StringFormat":
                case "ElementName":
                case "BindingGroupName":
                case "XPath":
                    return $"{name} = \"{EscapeString(Unquote(value))}\"";
                case "FallbackValue":
                case "TargetNullValue":
                case "ConverterParameter":
                    if (value.Trim() == "{x:Null}")
                    {
                        return $"{name} = null";
                    }
                    if (value.TrimStart().StartsWith("{StaticResource", StringComparison.Ordinal))
                    {
                        return $"{name} = {ResourceLookup(ResourceKeyOf(value), owner)}";
                    }
                    return $"{name} = \"{EscapeString(Unquote(value))}\"";
                case "Converter":
                    if (value.TrimStart().StartsWith("{StaticResource", StringComparison.Ordinal))
                    {
                        return $"Converter = (global::System.Windows.Data.IValueConverter){ResourceLookup(ResourceKeyOf(value), owner)}";
                    }
                    return null;
                case "Source":
                    // A static resource is the one markup source that can be named without reflection; a plain value (Source=abc) is the string itself.
                    if (value.TrimStart().StartsWith("{StaticResource", StringComparison.Ordinal))
                    {
                        return $"Source = {ResourceLookup(ResourceKeyOf(value), owner)}";
                    }
                    return value.TrimStart().StartsWith("{", StringComparison.Ordinal) && !value.TrimStart().StartsWith("{}", StringComparison.Ordinal)
                        ? null
                        : $"Source = \"{EscapeString(Unquote(value))}\"";
                case "ConverterCulture":
                    return value.TrimStart().StartsWith("{", StringComparison.Ordinal)
                        ? null
                        : $"ConverterCulture = global::System.Globalization.CultureInfo.GetCultureInfo(\"{EscapeString(Unquote(value))}\")";
                case "Delay":
                    return int.TryParse(value.Trim(), out var delay) ? $"Delay = {delay}" : null;
                case "IsAsync":
                case "NotifyOnSourceUpdated":
                case "NotifyOnTargetUpdated":
                case "NotifyOnValidationError":
                case "ValidatesOnDataErrors":
                case "ValidatesOnExceptions":
                case "ValidatesOnNotifyDataErrors":
                case "BindsDirectlyToSource":
                    return bool.TryParse(value.Trim(), out var flag) ? $"{name} = {(flag ? "true" : "false")}" : null;
                case "RelativeSource":
                    return RelativeSourceCode(value, owner);
                default:
                    return null;
            }
        }

        private static string ResourceKeyOf(string markup)
        {
            var inner = markup.Trim().TrimStart('{').TrimEnd('}').Trim();
            var space = inner.IndexOf(' ');
            return space < 0 ? string.Empty : inner.Substring(space + 1).Trim();
        }

        private static string? RelativeSourceCode(string value, XElement? owner)
        {
            var inner = value.Trim().TrimStart('{').TrimEnd('}').Trim();
            if (!inner.StartsWith("RelativeSource", StringComparison.Ordinal))
            {
                return null;
            }
            inner = inner.Substring("RelativeSource".Length).Trim();
            var items = inner.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            string mode = "FindAncestor";
            string? ancestorType = null;
            string? level = null;
            foreach (var item in items)
            {
                var eq = item.IndexOf('=');
                if (eq < 0)
                {
                    mode = item;
                    continue;
                }
                var key = item.Substring(0, eq).Trim();
                var v = item.Substring(eq + 1).Trim();
                if (key == "Mode") mode = v;
                else if (key == "AncestorType")
                {
                    var t = v.StartsWith("{x:Type", StringComparison.Ordinal) ? v.Substring("{x:Type".Length).Trim().TrimEnd('}').Trim() : v;
                    // A prefixed type (local:Foo) resolves through the element's own xmlns declarations, like every other type name.
                    ancestorType = owner is not null
                        ? ResolveTypeNameInScope(t, owner, PresentationNamespace)
                        : ResolveTypeNameFromName(t, PresentationNamespace) ?? t;
                }
                else if (key == "AncestorLevel") level = v;
            }

            if (mode == "FindAncestor")
            {
                return ancestorType is null
                    ? null
                    : $"RelativeSource = new global::System.Windows.Data.RelativeSource(global::System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(global::{ancestorType}), {level ?? "1"})";
            }
            return $"RelativeSource = new global::System.Windows.Data.RelativeSource(global::System.Windows.Data.RelativeSourceMode.{mode})";
        }

        // ---- compiled path ------------------------------------------------------------------------------------------------------

        private static readonly Regex s_identifier = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

        // (Owner.Property) or (prefix:Owner.Property)
        private static readonly Regex s_attachedSegment = new Regex(@"^\(\s*([A-Za-z_][A-Za-z0-9_:]*)\.([A-Za-z_][A-Za-z0-9_]*)\s*\)$", RegexOptions.CultureInvariant);

        // A.B.(Owner.Prop).C split at the dots outside parentheses; null for an indexer.
        private static List<string>? SplitPath(string path)
        {
            var result = new List<string>();
            var depth = 0;
            var start = 0;
            for (var i = 0; i < path.Length; i++)
            {
                var c = path[i];
                if (c == '[' || c == ']')
                {
                    return null;
                }
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == '.' && depth == 0)
                {
                    result.Add(path.Substring(start, i - start));
                    start = i + 1;
                }
            }
            result.Add(path.Substring(start));
            return result;
        }

        private static readonly SymbolDisplayFormat s_typeFormat = SymbolDisplayFormat.FullyQualifiedFormat;

        /// <summary>
        /// The type a binding with an explicit RelativeSource or ElementName reads from, or null when it has neither. A null Type means the
        /// binding has one of them but its type cannot be told (Description says why).
        /// </summary>
        private static (ITypeSymbol? Type, string Description)? KnownSourceType(Dictionary<string, string> parts, XElement owner)
        {
            var defaultNs = owner.GetDefaultNamespace().NamespaceName;
            if (defaultNs.Length == 0)
            {
                defaultNs = PresentationNamespace;
            }

            // {x:Bind} outside a template reads the root object: the x:Class type.
            if (parts.ContainsKey(XBindRootKey))
            {
                var rootType = s_context?.Within;
                return (rootType, rootType is null ? "the x:Class type of the root object is not known" : "x:Bind source " + rootType.Name);
            }

            if (parts.TryGetValue("ElementName", out var elementName))
            {
                var name = Unquote(elementName);
                // Names are scoped: a binding inside a template sees the names of that template (a theme file declares "Border" in dozens of them).
                var nameScope = owner.Ancestors().FirstOrDefault(a => a.Name.LocalName.EndsWith("Template", StringComparison.Ordinal) && !a.Name.LocalName.Contains("."))
                    ?? owner.AncestorsAndSelf().Last();
                var named = nameScope.DescendantsAndSelf().FirstOrDefault(e =>
                    !e.Name.LocalName.Contains(".") && (e.Attribute(XName.Get("Name", XamlNamespace)) ?? e.Attribute("Name"))?.Value == name);
                // The root element named in its own file is the x:Class type (its members are the ones bound), not the base type the tag names.
                var type = named is null ? null
                    : named == named.Document?.Root && s_context?.Within is { } rootClass && named.Attribute(XName.Get("Class", XamlNamespace)) is not null ? rootClass
                    : TypeSymbol(ResolveTypeName(named, defaultNs));
                return (type, type is null ? $"no element named '{name}' of a known type is declared in this XAML file" : "ElementName=" + name);
            }

            if (!parts.TryGetValue("RelativeSource", out var relative))
            {
                return null;
            }

            relative = relative.Trim();
            string? mode = null;
            string? ancestorType = null;
            if (relative.StartsWith("{x:Static", StringComparison.Ordinal))
            {
                mode = relative.Substring("{x:Static".Length).TrimEnd('}').Trim().Split('.').Last();
            }
            else if (relative.StartsWith("{RelativeSource", StringComparison.Ordinal))
            {
                var arguments = ParseBinding("{Binding " + relative.Substring("{RelativeSource".Length).TrimEnd('}') + "}");
                mode = arguments.TryGetValue("Mode", out var m) ? m : arguments.TryGetValue("Path", out var positional) ? positional : null;
                ancestorType = arguments.TryGetValue("AncestorType", out var a) ? a : null;
                mode ??= ancestorType is not null ? "FindAncestor" : null;
            }

            ITypeSymbol? resolved = null;
            switch (mode)
            {
                case "Self":
                    resolved = TypeSymbol(SelfTypeOf(owner, defaultNs));
                    break;
                case "TemplatedParent":
                    resolved = TypeSymbol(TemplateTargetOf(owner, defaultNs));
                    break;
                case "FindAncestor" when ancestorType is not null:
                    resolved = TypeSymbol(ResolveTypeNameInScope(StripXType(ancestorType), owner, defaultNs));
                    break;
            }
            return (resolved, resolved is null ? $"the type of RelativeSource '{relative}' cannot be told at build time" : "RelativeSource " + mode);
        }

        /// <summary>
        /// The element a RelativeSource Self refers to: the element that carries the binding, found by going up past the binding itself
        /// (a MultiBinding child), property elements, Setters and triggers; for a style or template that is its TargetType.
        /// </summary>
        private static string? SelfTypeOf(XElement owner, string defaultNs)
        {
            for (var e = owner; e is not null; e = e.Parent)
            {
                var local = e.Name.LocalName;
                if (local.EndsWith("Template", StringComparison.Ordinal) || local == "Style")
                {
                    var target = e.Attribute("TargetType");
                    return target is null ? null : ResolveTypeNameInScope(StripXType(target.Value), e, defaultNs);
                }
                if (local.Contains(".") || local is "Binding" or "MultiBinding" or "PriorityBinding" or "Setter" or "Condition" || local.EndsWith("Trigger", StringComparison.Ordinal))
                {
                    continue;
                }
                return ResolveTypeName(e, defaultNs);
            }
            return null;
        }

        /// <summary>
        /// (base:AccessibilitySwitches.X) where the type is an internal one of another assembly (WindowsBase, PresentationFramework: what the in-box
        /// themes read): the generated code finds the static property by the type's name when the binding is created. The run-time path parser knows no
        /// prefix and would drop the binding; reflection works in JIT and, with the type kept (the SDK's rd.xml does so for these), under NativeAOT.
        /// </summary>
        private static string? StaticPathByName(string ownerWritten, string name, XElement owner, GenerationContext context)
        {
            var colon = ownerWritten.IndexOf(':');
            if (colon < 0)
            {
                return null;
            }

            var ns = owner.GetNamespaceOfPrefix(ownerWritten.Substring(0, colon))?.NamespaceName;
            if (ns is null || !ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
            {
                return null;
            }

            var parts = ns.Substring("clr-namespace:".Length).Split(';');
            var assembly = parts.Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("assembly=", StringComparison.Ordinal))?.Substring("assembly=".Length);
            if (assembly is not { Length: > 0 })
            {
                return null;
            }

            // The assembly must be one the compilation references: an internal type is invisible in metadata, but a name that points nowhere stays an error.
            if (!context.Compilation.ReferencedAssemblyNames.Any(r => string.Equals(r.Name, assembly, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            context.UsesStaticLookup = true;
            var typeName = $"{parts[0].Trim()}.{ownerWritten.Substring(colon + 1)}, {assembly}";
            return $"__XsgStaticPath(\"{EscapeString(typeName)}\", \"{EscapeString(name)}\", \"{EscapeString($"({ownerWritten}.{name})")}\")";
        }

        /// <summary>
        /// A path that is one parenthesized member, <c>(Owner.Member)</c> or <c>(prefix:Owner.Member)</c>: a dependency property or a static
        /// property, whatever the source of the binding. At run time that text is resolved with the default XAML namespace only, by reflection,
        /// and a prefix (<c>base:</c>, <c>framework:</c>) cannot be resolved at all; here it is resolved against the file's namespaces. A dependency
        /// property is passed as the DependencyProperty, a static property as a static PropertyInfo (what the binding engine treats as a static
        /// source). Null when the type or member is not found; for a type that is unknown or not accessible from the generated code (an internal type of another assembly) <see cref="StaticPathByName"/> answers instead.
        /// </summary>
        private static string? ParenthesizedPathCode(string path, XElement? owner)
        {
            var context = s_context;
            if (context is null || owner is null || !path.StartsWith("(", StringComparison.Ordinal))
            {
                return null;
            }

            var match = s_attachedSegment.Match(path.Trim());
            if (!match.Success)
            {
                return null;
            }

            var defaultNs = owner.GetDefaultNamespace().NamespaceName;
            var ownerType = TypeSymbol(ResolveTypeNameInScope(match.Groups[1].Value, owner, defaultNs.Length == 0 ? PresentationNamespace : defaultNs));
            var name = match.Groups[2].Value;
            if (ownerType is null || !context.Compilation.IsSymbolAccessibleWithin(ownerType, context.Compilation.Assembly))
            {
                return StaticPathByName(match.Groups[1].Value, name, owner, context);
            }

            if (FindDependencyPropertyField(ownerType, name) is { } dependencyProperty
                && context.Compilation.IsSymbolAccessibleWithin(dependencyProperty, context.Compilation.Assembly))
            {
                return $"new global::System.Windows.PropertyPath(\"(0)\", {dependencyProperty.ContainingType.ToDisplayString(s_typeFormat)}.{name}Property)";
            }

            var staticProperty = ownerType.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault(p => p.IsStatic && p.GetMethod is { DeclaredAccessibility: Accessibility.Public });
            if (staticProperty is not null)
            {
                return $"new global::System.Windows.PropertyPath(\"(0)\", typeof({ownerType.ToDisplayString(s_typeFormat)}).GetProperty(\"{name}\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Static)!)";
            }

            return null;
        }

        private static string? CompiledPathCode(string path, Dictionary<string, string> parts, XElement? owner, bool isDataContext, string markup)
        {
            var context = s_context;
            if (context is null || !context.Features.CompiledBindings || owner is null)
            {
                return null;
            }

            context.LastCompiledPathType = null;

            // Not a path to read from the DataContext's data: nothing to reflect over, or no property to compile.
            if (parts.ContainsKey("Source") || parts.ContainsKey("XPath") || path.Length == 0 || path == ".")
            {
                return null;
            }

            ITypeSymbol? rootType;
            string dataTypeText;
            if (KnownSourceType(parts, owner) is { } explicitSource)
            {
                // RelativeSource / ElementName: the source type is known from the template's TargetType, the AncestorType or the named element.
                if (explicitSource.Type is null)
                {
                    Report(context, s_bindingNotCompiled, owner, markup, explicitSource.Description);
                    return null;
                }
                rootType = explicitSource.Type;
                dataTypeText = explicitSource.Description;
            }
            else
            {
                var scope = FindDataTypeScope(owner, isDataContext);
                if (scope is null)
                {
                    return null;
                }

                var (scopeElement, text) = scope.Value;
                dataTypeText = text;
                rootType = ResolveDataType(dataTypeText, scopeElement, context.Compilation);
                if (rootType is null)
                {
                    Report(context, s_dataTypeNotFound, scopeElement, dataTypeText);
                    return null;
                }
            }

            var segments = parts.TryGetValue(XBindStepsKey, out var stepText) ? stepText.Split('\u0003').ToList() : SplitPath(path);
            if (segments is null || segments.Any(segment => !s_identifier.IsMatch(segment.Trim()) && !s_attachedSegment.IsMatch(segment.Trim())
                && !(parts.ContainsKey(XBindStepsKey) && (segment.StartsWith("[", StringComparison.Ordinal) || segment.Length > 0 && segment[0] == XBindPath.CastMarker))))
            {
                Report(context, s_bindingNotCompiled, owner, markup, "only a dotted path of property names (and (Owner.Property) attached properties) is compiled; "
                    + (parts.ContainsKey(XBindStepsKey) ? "function calls and static members are not" : "indexers are not"));
                return null;
            }

            var steps = new List<string>();
            ITypeSymbol current = rootType;
            for (var i = 0; i < segments.Count; i++)
            {
                var name = segments[i].Trim();

                // x:Bind (T)value: the value so far, converted. Written first, applied last: the steps arrive in application order.
                if (name.Length > 0 && name[0] == XBindPath.CastMarker)
                {
                    var castDefaultNs = owner.GetDefaultNamespace().NamespaceName is { Length: > 0 } cns ? cns : PresentationNamespace;
                    var castType = TypeSymbol(ResolveTypeNameInScope(name.Substring(1), owner, castDefaultNs));
                    if (castType is null || !IsNameable(castType) || !IsNameable(current))
                    {
                        Report(context, s_xBindInvalid, owner, markup, $"the cast type '{name.Substring(1)}' is not a type the compilation can name");
                        return null;
                    }
                    steps.Add($"new __XsgCompiledProperty<{current.ToDisplayString(s_typeFormat)}, {castType.ToDisplayString(s_typeFormat)}>(\"(cast)\", static o => (({castType.ToDisplayString(s_typeFormat)})(object)o!), null)");
                    context.UsesCompiledProperty = true;
                    current = castType;
                    continue;
                }

                // x:Bind Items[0] / Map['key']: an indexer with one int or string parameter. WPF's collections raise PropertyChanged("Item[]"),
                // so the step is named that.
                if (name.StartsWith("[", StringComparison.Ordinal))
                {
                    var argument = name.Substring(1, name.Length - 2);
                    var isText = argument.Length > 0 && argument[0] is '\'' or '"';
                    var argumentCode = isText ? "\"" + EscapeString(argument.Substring(1, argument.Length - 2).Replace("^\"", "\"").Replace("^'", "'")) + "\"" : argument;
                    if (FindIndexer(current, isText, context) is not { } indexer || !IsNameable(indexer.Type) || !IsNameable(current))
                    {
                        Report(context, s_bindingPropertyNotFound, owner, current.ToDisplayString(), "this[" + argument + "]", path, dataTypeText);
                        return null;
                    }
                    var indexerWritable = indexer.Setter is not null && current.IsReferenceType && IsAccessible(indexer.Setter, context);
                    var indexerValue = indexer.Type.ToDisplayString(s_typeFormat);
                    steps.Add($"new __XsgCompiledProperty<{current.ToDisplayString(s_typeFormat)}, {indexerValue}>(\"Item[]\", static o => o[{argumentCode}]!, {(indexerWritable ? $"static (o, v) => o[{argumentCode}] = v" : "null")})");
                    context.UsesCompiledProperty = true;
                    current = indexer.Type;
                    continue;
                }

                // (Owner.Property): an attached dependency property is the early-bound path parameter itself.
                if (s_attachedSegment.Match(name) is { Success: true } attached)
                {
                    var attachedOwner = TypeSymbol(ResolveTypeNameInScope(attached.Groups[1].Value, owner, owner.GetDefaultNamespace().NamespaceName is { Length: > 0 } ns ? ns : PresentationNamespace));
                    var attachedField = FindDependencyPropertyField(attachedOwner, attached.Groups[2].Value);
                    var getter = attachedOwner?.GetMembers("Get" + attached.Groups[2].Value).OfType<IMethodSymbol>().FirstOrDefault(m => m.IsStatic && m.Parameters.Length == 1);
                    // (MenuItem.IsSubmenuOpen) is also how an ordinary dependency property is named: its value type is the CLR property's.
                    var attachedType = getter?.ReturnType ?? FindClrProperty(attachedOwner, attached.Groups[2].Value)?.Type;
                    if (attachedField is null || attachedType is null)
                    {
                        Report(context, s_bindingNotCompiled, owner, markup, $"the attached property '{name}' is not a dependency property the compilation can see");
                        return null;
                    }
                    steps.Add($"{attachedField.ContainingType.ToDisplayString(s_typeFormat)}.{attached.Groups[2].Value}Property");
                    current = attachedType;
                    continue;
                }

                var property = FindProperty(current, name, context);
                if (property is null)
                {
                    // Behind an explicit source (RelativeSource, ElementName) a member of a base-typed value (TemplatedParent, Parent, ...) exists
                    // only on the run-time type: that is reflection by nature, not a mistake. Behind x:DataType it is a mistake.
                    // A member the declared type does not have is not an error when that type is only what is known, not what is declared: the source
                    // of a RelativeSource / ElementName (TemplatedParent's TargetType, an ancestor) or a plain `object` (DesignItem.Component).
                    // Those stay reflective bindings, with the warning.
                    if ((!parts.ContainsKey(XBindRootKey) && KnownSourceType(parts, owner) is not null) || current.SpecialType == SpecialType.System_Object)
                    {
                        // ListView.View is a ViewBase; Columns is declared only by GridView, its one subclass that has it. Such a member is
                        // compiled against that subclass: the descriptor answers UnsetValue for any other run-time type. (Only the base type's own
                        // assembly is searched: a subclass of another assembly that has the same member is not reached, as it was reflectively.)
                        if (current.SpecialType != SpecialType.System_Object && UniqueDerivedWithProperty(current, name, context, segments.Skip(i + 1).Select(x => x.Trim()).ToList()) is { } narrow && IsNameable(narrow.Property.Type) && IsNameable(narrow.Owner))
                        {
                            // A dependency property goes in as the DependencyProperty itself (its change notification), as below.
                            if (FindDependencyPropertyField(narrow.Owner, name) is { } narrowDependencyProperty)
                            {
                                steps.Add($"{narrowDependencyProperty.ContainingType.ToDisplayString(s_typeFormat)}.{name}Property");
                                current = narrow.Property.Type;
                                continue;
                            }
                            var narrowWritable = narrow.Property.SetMethod is { IsInitOnly: false } narrowSetter && narrow.Owner.IsReferenceType && IsAccessible(narrowSetter, context);
                            var narrowSetterCode = narrowWritable ? $"static (o, v) => o.{name} = v" : "null";
                            steps.Add($"new __XsgCompiledProperty<{narrow.Owner.ToDisplayString(s_typeFormat)}, {narrow.Property.Type.ToDisplayString(s_typeFormat)}>(\"{name}\", static o => o.{name}!, {narrowSetterCode})");
                            context.UsesCompiledProperty = true;
                            current = narrow.Property.Type;
                            continue;
                        }
                        Report(context, s_bindingNotCompiled, owner, markup, $"'{name}' is a member of the run-time type of a '{current.ToDisplayString()}' value");
                        return null;
                    }
                    Report(context, s_bindingPropertyNotFound, owner, current.ToDisplayString(), name, path, dataTypeText);
                    return null;
                }

                // A dependency property goes in as the DependencyProperty itself (the early-bound path parameter WPF understands): the
                // DP system raises the change notification, which a descriptor of our own could not.
                if (FindDependencyPropertyField(current, name) is { } dependencyProperty)
                {
                    steps.Add($"{dependencyProperty.ContainingType.ToDisplayString(s_typeFormat)}.{name}Property");
                    current = property.Type;
                    continue;
                }

                if (!IsNameable(property.Type) || !IsNameable(current))
                {
                    Report(context, s_bindingNotCompiled, owner, markup, $"the type of '{name}' cannot be named in generated code");
                    return null;
                }

                var ownerType = current.ToDisplayString(s_typeFormat);
                var valueType = property.Type.ToDisplayString(s_typeFormat);
                var writable = property.SetMethod is { IsInitOnly: false } setter
                    && current.IsReferenceType
                    && IsAccessible(setter, context);
                var setterCode = writable ? $"static (o, v) => o.{name} = v" : "null";
                steps.Add($"new __XsgCompiledProperty<{ownerType}, {valueType}>(\"{name}\", static o => o.{name}!, {setterCode})");
                context.UsesCompiledProperty = true;
                current = property.Type;
            }

            if (parts.TryGetValue(XBindBackKey, out var bindBackMethod) && !ApplyBindBack(steps, current, bindBackMethod, parts, owner, markup, context))
            {
                return null;
            }

            context.LastCompiledPathType = current;
            var pathText = string.Join(".", Enumerable.Range(0, steps.Count).Select(i => $"({i})"));
            return $"new global::System.Windows.PropertyPath(\"{pathText}\", {string.Join(", ", steps)})";
        }

        /// <summary>
        /// BindBack=Method: the last step's setter becomes a call of that method of the root object, as WinUI writes a two-way value back through it.
        /// The method returns void, takes one parameter the value converts to, and the binding must read the root (no template).
        /// </summary>
        private static bool ApplyBindBack(List<string> steps, ITypeSymbol valueType, string method, Dictionary<string, string> parts, XElement owner, string markup, GenerationContext context)
        {
            bool Fail(string why) { Report(context, s_xBindInvalid, owner, markup, why); return false; }
            if (!parts.ContainsKey(XBindRootKey) || context.Within is not { } root)
            {
                return Fail("BindBack needs a binding that reads the x:Class root object (not inside a template)");
            }
            if (steps.Count == 0)
            {
                return Fail("BindBack needs a property path to write to");
            }
            var candidates = BaseTypesAndSelf(root).SelectMany(t => t.GetMembers(method).OfType<IMethodSymbol>())
                .Where(m => m.MethodKind == MethodKind.Ordinary && !m.IsStatic && !m.IsGenericMethod && m.ReturnsVoid && m.Parameters.Length == 1
                    && m.Parameters[0].RefKind == RefKind.None && IsAccessible(m, context)
                    && context.Compilation.ClassifyCommonConversion(valueType, m.Parameters[0].Type).IsImplicit)
                .ToList();
            if (candidates.Count != 1)
            {
                return Fail($"BindBack '{method}' must name exactly one accessible instance method of {root.Name} that returns void and takes the bound value ({valueType.ToDisplayString()})");
            }
            var last = steps[steps.Count - 1];
            // The step is "new __XsgCompiledProperty<T, V>(\"name\", getter, setter)": swap the setter.
            var getterEnd = last.LastIndexOf(", static (o, v)", StringComparison.Ordinal);
            var setterStart = getterEnd >= 0 ? getterEnd : (last.EndsWith(", null)", StringComparison.Ordinal) ? last.Length - ", null)".Length : -1);
            if (setterStart < 0)
            {
                return Fail("the last step of the path cannot take a BindBack setter");
            }
            steps[steps.Count - 1] = last.Substring(0, setterStart) + $", (o, v) => this.{method}(v))";
            return true;
        }

        /// <summary>
        /// The nearest x:DataType that describes the DataContext a binding on <paramref name="element"/> reads. A template boundary
        /// without its own type ends the scope (its children read the item, not the outer data), as does an element that sets its own
        /// DataContext, and x:CompileBindings="False" turns compilation off below it. A binding OF DataContext reads the parent's.
        /// </summary>
        private static (XElement Element, string DataType)? FindDataTypeScope(XElement element, bool isDataContext)
        {
            for (var e = element; e is not null; e = e.Parent)
            {
                if (e.Name.LocalName.Contains("."))
                {
                    continue; // property element
                }

                var compile = e.Attribute(XName.Get("CompileBindings", XamlNamespace));
                if (compile is not null && string.Equals(compile.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                var self = ReferenceEquals(e, element) && isDataContext;
                var dataType = e.Attribute(XName.Get("DataType", XamlNamespace));
                if (dataType is not null && !self)
                {
                    return (e, dataType.Value.Trim());
                }

                var isTemplate = e.Name.LocalName.EndsWith("Template", StringComparison.Ordinal);
                if (isTemplate)
                {
                    var templateType = e.Attribute("DataType");
                    return templateType is null ? null : (e, templateType.Value.Trim());
                }

                if (!self && SetsDataContext(e))
                {
                    return null;
                }
            }

            return null;
        }

        private static bool SetsDataContext(XElement e) =>
            e.Attributes().Any(a => a.Name.LocalName == "DataContext" && (a.Name.NamespaceName.Length == 0 || a.Name.NamespaceName == PresentationNamespace))
            || e.Elements().Any(c => c.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal));

        private static ITypeSymbol? ResolveDataType(string text, XElement scope, Compilation compilation)
        {
            text = text.Trim();
            if (text.StartsWith("{x:Type", StringComparison.Ordinal))
            {
                text = text.Substring("{x:Type".Length).Trim().TrimEnd('}').Trim();
            }

            string metadataName;
            var colon = text.IndexOf(':');
            var prefix = colon < 0 ? string.Empty : text.Substring(0, colon);
            var local = colon < 0 ? text : text.Substring(colon + 1);
            var ns = prefix.Length == 0 ? scope.GetDefaultNamespace().NamespaceName : scope.GetNamespaceOfPrefix(prefix)?.NamespaceName;

            if (ns is not null && ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
            {
                var clrNs = ns.Substring("clr-namespace:".Length);
                var semi = clrNs.IndexOf(';');
                if (semi >= 0) clrNs = clrNs.Substring(0, semi);
                metadataName = clrNs.Length == 0 ? local : clrNs + "." + local;
            }
            else if (ns is not null && ns.StartsWith("using:", StringComparison.Ordinal))
            {
                metadataName = ns.Substring("using:".Length) + "." + local;
            }
            else if (ns is not null && ResolveXmlnsDefinitionType(ns, local) is { } mappedName)
            {
                metadataName = mappedName;
            }
            else
            {
                metadataName = ResolveTypeNameFromName(local, PresentationNamespace) ?? local;
            }

            return compilation.GetTypeByMetadataName(metadataName) ?? compilation.GetTypeByMetadataName(text);
        }

        /// <summary>
        /// The one public, non-abstract class deriving from <paramref name="baseType"/> that declares a public readable instance property
        /// <paramref name="name"/> and, when <paramref name="rest"/> is given, whose value type then resolves the rest of the path (through a unique
        /// subclass where needed); null when there is none or more than one. The search covers the base type's own assembly and, for a base type of
        /// the framework's core (DependencyObject), the Presentation* assemblies the compilation references: <c>TemplatedParent.View.Columns</c> reaches
        /// ListView because it alone has a <c>View</c> whose type leads to <c>Columns</c>.
        /// </summary>
        private static (INamedTypeSymbol Owner, IPropertySymbol Property)? UniqueDerivedWithProperty(ITypeSymbol baseType, string name, GenerationContext context,
            IReadOnlyList<string>? rest = null, int depth = 0)
        {
            if (baseType.ContainingAssembly is null || baseType.TypeKind != TypeKind.Class || depth > 4)
            {
                return null;
            }

            var assemblies = new List<IAssemblySymbol> { baseType.ContainingAssembly };
            if (baseType.ContainingAssembly.Name is "WindowsBase" or "PresentationCore")
            {
                assemblies.AddRange(context.Compilation.SourceModule.ReferencedAssemblySymbols.Where(a => a.Name.StartsWith("Presentation", StringComparison.Ordinal)
                    && !assemblies.Contains(a, SymbolEqualityComparer.Default)));
            }

            (INamedTypeSymbol, IPropertySymbol)? found = null;
            var count = 0;
            void Visit(INamespaceOrTypeSymbol container)
            {
                foreach (var member in container.GetMembers())
                {
                    if (member is INamespaceSymbol childNamespace)
                    {
                        Visit(childNamespace);
                        continue;
                    }
                    if (member is not INamedTypeSymbol type)
                    {
                        continue;
                    }
                    if (type is { DeclaredAccessibility: Accessibility.Public, IsAbstract: false, TypeKind: TypeKind.Class, IsGenericType: false }
                        && !SymbolEqualityComparer.Default.Equals(type, baseType)
                        && BaseTypesAndSelf(type).Any(b => SymbolEqualityComparer.Default.Equals(b, baseType))
                        && FindProperty(type, name, context) is { } property
                        && SymbolEqualityComparer.Default.Equals(property.ContainingType, type)   // declared here, not inherited (a subclass is not a second owner)
                        && (rest is not { Count: > 0 } || PathResolves(property.Type, rest, context, depth + 1)))
                    {
                        found = (type, property);
                        count++;
                    }
                    Visit(type);
                }
            }
            foreach (var assembly in assemblies)
            {
                Visit(assembly.GlobalNamespace);
            }
            return count == 1 ? found : null;
        }

        // Whether the segments name properties one after the other from <paramref name="type"/>, a segment missing on the declared type found on its unique subclass.
        private static bool PathResolves(ITypeSymbol type, IReadOnlyList<string> segments, GenerationContext context, int depth)
        {
            for (var i = 0; i < segments.Count; i++)
            {
                // (Owner.Property): an attached property is looked up by its owner, not on this type; the chain cannot be followed further, and it is not a reason to refuse.
                if (s_attachedSegment.IsMatch(segments[i].Trim()))
                {
                    return true;
                }

                var property = FindProperty(type, segments[i], context);
                if (property is null)
                {
                    var narrow = UniqueDerivedWithProperty(type, segments[i], context, segments.Skip(i + 1).ToList(), depth);
                    if (narrow is null)
                    {
                        return false;
                    }
                    property = narrow.Value.Property;
                }
                type = property.Type;
            }
            return true;
        }

        private static IPropertySymbol? FindProperty(ITypeSymbol type, string name, GenerationContext context)
        {
            IEnumerable<ITypeSymbol> candidates = BaseTypesAndSelf(type);
            if (type.TypeKind == TypeKind.Interface)
            {
                candidates = candidates.Concat(type.AllInterfaces);
            }

            foreach (var candidate in candidates)
            {
                foreach (var member in candidate.GetMembers(name))
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, GetMethod: { } getter } property
                        && IsAccessible(getter, context))
                    {
                        return property;
                    }
                }
            }

            return null;
        }

        /// <summary>The element type and setter of the indexer of <paramref name="type"/> taking one int (or, for <paramref name="text"/>, one string); an array is indexed by int.</summary>
        private static (ITypeSymbol Type, IMethodSymbol? Setter)? FindIndexer(ITypeSymbol type, bool text, GenerationContext context)
        {
            if (type is IArrayTypeSymbol { Rank: 1 } array && !text)
            {
                return (array.ElementType, null);
            }
            var wanted = text ? SpecialType.System_String : SpecialType.System_Int32;
            foreach (var candidate in BaseTypesAndSelf(type).Concat(type.AllInterfaces))
            {
                foreach (var property in candidate.GetMembers().OfType<IPropertySymbol>())
                {
                    if (property.IsIndexer && property.Parameters.Length == 1 && property.Parameters[0].Type.SpecialType == wanted
                        && property.GetMethod is { } getter && IsAccessible(getter, context))
                    {
                        return (property.Type, property.SetMethod is { IsInitOnly: false } ? property.SetMethod : null);
                    }
                }
            }
            return null;
        }

        private static IEnumerable<ITypeSymbol> BaseTypesAndSelf(ITypeSymbol type)
        {
            for (ITypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                yield return t;
            }
        }

        private static bool IsAccessible(ISymbol symbol, GenerationContext context) =>
            context.Within is not null
                ? context.Compilation.IsSymbolAccessibleWithin(symbol, context.Within)
                : context.Compilation.IsSymbolAccessibleWithin(symbol, context.Compilation.Assembly);

        private static bool IsNameable(ITypeSymbol type) =>
            type.TypeKind != TypeKind.Error
            && type.TypeKind != TypeKind.TypeParameter
            && !type.IsAnonymousType
            && !(type is INamedTypeSymbol named && named.TypeArguments.Any(a => !IsNameable(a)))
            && !(type is IArrayTypeSymbol array && !IsNameable(array.ElementType));

        private static void Report(GenerationContext context, DiagnosticDescriptor descriptor, XObject at, params object[] args)
        {
            // NativeAOT mode: what would silently fall back to reflection (LWXSG0007) or be left out (LWXSG0008) is an error.
            if (context.Features.AotStrict && descriptor.DefaultSeverity == DiagnosticSeverity.Warning
                && (descriptor.Id == s_bindingNotCompiled.Id || descriptor.Id == s_notGenerated.Id))
            {
                descriptor = new DiagnosticDescriptor(descriptor.Id, descriptor.Title, descriptor.MessageFormat, descriptor.Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
            }

            var info = (IXmlLineInfo)at;
            var all = new object[args.Length + 3];
            all[0] = context.SourcePath;
            all[1] = info.HasLineInfo() ? info.LineNumber : 0;
            all[2] = info.HasLineInfo() ? info.LinePosition : 0;
            Array.Copy(args, 0, all, 3, args.Length);
            context.Diagnostics.Add(Diagnostic.Create(descriptor, Location.None, all));
        }

        /// <summary>
        /// The run-time half of a compiled binding, emitted (privately, nested) into each generated class that uses one. A
        /// PropertyDescriptor is an accessor the stock PropertyPathWorker already accepts as an early-bound path parameter: it reads
        /// and writes through the descriptor, listens to INotifyPropertyChanged by the descriptor's Name, and honours IsReadOnly for
        /// TwoWay, so no change to the binding engine is needed and nothing is looked up by reflection.
        /// </summary>
        /// <summary>
        /// Where a <c>Source</c> URI written in the XAML file at <paramref name="currentResourcePath"/> points: the assembly name (null: this
        /// assembly) and the project-relative resource path, lower-case with '/' separators. Handles relative paths (resolved against the
        /// file's directory), rooted ones (<c>/Styles/a.xaml</c>), <c>pack://application:,,,/a.xaml</c> and <c>pack://application:,,,/Other;component/a.xaml</c>.
        /// </summary>
        private static (string? Assembly, string Path) ResolveResourceUri(string source, string currentResourcePath)
        {
            var text = source.Trim().Replace('\\', '/');
            string? assembly = null;
            const string packPrefix = "pack://application:,,,";
            if (text.StartsWith(packPrefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(packPrefix.Length);
            }
            var marker = text.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
            if (marker >= 0)
            {
                var assemblyPart = text.Substring(0, marker).TrimStart('/');
                var version = assemblyPart.IndexOf(';');
                assembly = version >= 0 ? assemblyPart.Substring(0, version) : assemblyPart;
                text = "/" + text.Substring(marker + ";component/".Length);
            }

            if (!text.StartsWith("/", StringComparison.Ordinal))
            {
                var slash = currentResourcePath.LastIndexOf('/');
                text = (slash >= 0 ? currentResourcePath.Substring(0, slash + 1) : string.Empty) + text;
            }

            // normalise ./ and ../
            var parts = new List<string>();
            foreach (var part in text.Split('/'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part == ".." ) { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
                parts.Add(part);
            }
            return (assembly, string.Join("/", parts).ToLowerInvariant());
        }

        /// <summary>
        /// <c>&lt;ResourceDictionary Source="Styles/Brushes.xaml"/&gt;</c>: the dictionary file is compiled into this assembly (or the one named
        /// by a pack URI) and registered under its resource path, so the reference is a registry lookup at build-known coordinates, not a run-time
        /// load of a BAML or XAML resource.
        /// </summary>
        private static string DictionaryFromSource(string source)
        {
            var context = s_context!;
            var (assembly, path) = ResolveResourceUri(source, context.ResourcePath);
            // F# has no module initializer to register dictionaries at start-up: a dictionary of this project is constructed by its generated class
            // (the tool generates loose dictionaries too). Visual Basic's __XsgLoadDictionary registers the assembly's dictionaries first.
            if (context.Features.TargetsFSharp && assembly is null && !context.KnownResourcePaths.IsDefault && context.KnownResourcePaths.Contains(path))
            {
                return "new global::LibreWPF.Xaml.Generated.__XsgResourceDictionary_" + Regex.Replace(path, "[^A-Za-z0-9_]", "_") + "()";
            }

            context.UsesDictionaryLoader = true;
            var assemblyName = assembly ?? context.Features.ResourceAssemblyName ?? context.Compilation.AssemblyName ?? string.Empty;
            return $"__XsgLoadDictionary(\"{EscapeString(assemblyName)}\", \"{EscapeString(path)}\")";
        }

        private static void AppendDictionaryLoaderIfUsed(StringBuilder sb)
        {
            if (s_context is not { UsesDictionaryLoader: true })
            {
                return;
            }

            sb.AppendLine();
            sb.AppendLine("        private static global::System.Windows.ResourceDictionary __XsgLoadDictionary(string assembly, string path)");
            sb.AppendLine("        {");
            sb.AppendLine("            if (global::System.Windows.Markup.XamlSourceGeneratedResources.TryCreateDictionary(assembly, path, out var dictionary)) return dictionary;");
            // Not generated: the dictionary belongs to an assembly compiled with BAML (or is a loose resource). The stock Source path loads it, and
            // that path also asks the generated registry first, so an assembly that registers late is found there.
            sb.AppendLine("            try { return new global::System.Windows.ResourceDictionary { Source = new global::System.Uri(\"/\" + assembly + \";component/\" + path, global::System.UriKind.Relative) }; }");
            sb.AppendLine("            catch (global::System.IO.IOException e) { throw new global::System.IO.FileNotFoundException(\"The resource dictionary '\" + path + \"' is neither compiled into '\" + assembly + \"' by the XAML source generator nor a BAML resource of it.\", path, e); }");
            sb.AppendLine("        }");
        }

        private static void AppendCompiledPropertyHelperIfUsed(StringBuilder sb)
        {
            AppendExpressionConverterIfUsed(sb);
            AppendMarkupExtensionHelperIfUsed(sb);

            if (s_context is { UsesStaticLookup: true })
            {
                sb.AppendLine("""
                            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
                            private static global::System.Windows.PropertyPath __XsgStaticPath(string typeName, string member, string written)
                            {
                                var property = global::System.Type.GetType(typeName)?.GetProperty(member,
                                    global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic | global::System.Reflection.BindingFlags.Static);
                                // A type that cannot be found leaves the binding unresolved, exactly as the text did before: the path as written.
                                return property is null ? new global::System.Windows.PropertyPath(written) : new global::System.Windows.PropertyPath("(0)", property);
                            }
                    """);
            }

            if (s_context is not { UsesCompiledProperty: true })
            {
                return;
            }

            sb.AppendLine("""
                        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
                        private sealed class __XsgCompiledProperty<TOwner, TValue> : global::System.ComponentModel.PropertyDescriptor
                        {
                            private readonly global::System.Func<TOwner, TValue> _get;
                            private readonly global::System.Action<TOwner, TValue>? _set;

                            public __XsgCompiledProperty(string name, global::System.Func<TOwner, TValue> get, global::System.Action<TOwner, TValue>? set)
                                : base(name, null)
                            {
                                _get = get;
                                _set = set;
                            }

                            public override global::System.Type ComponentType => typeof(TOwner);
                            public override global::System.Type PropertyType => typeof(TValue);
                            public override bool IsReadOnly => _set is null;
                            public override bool CanResetValue(object component) => false;
                            public override void ResetValue(object component) { }
                            public override bool ShouldSerializeValue(object component) => false;

                            public override object? GetValue(object? component) =>
                                component is TOwner owner ? _get(owner) : global::System.Windows.DependencyProperty.UnsetValue;

                            public override void SetValue(object? component, object? value)
                            {
                                if (_set is null)
                                {
                                    throw new global::System.InvalidOperationException("'" + Name + "' is read-only.");
                                }
                                if (component is TOwner owner)
                                {
                                    _set(owner, (TValue)value!);
                                    OnValueChanged(component, global::System.EventArgs.Empty);
                                }
                            }
                        }
                """);
        }

        // ---- loose ResourceDictionary (themes) ----------------------------------------------------------------------------------

        // The path a loose dictionary is registered under, relative to the project and lower-cased with '/' separators, the form WPF
        // uses for theme resources ("themes/generic.xaml", "themes/aero2.normalcolor.xaml").
        private static string ResourcePathOf(AdditionalText file, AnalyzerConfigOptionsProvider provider)
        {
            var options = provider.GetOptions(file);
            string? relative = null;
            if (options.TryGetValue("build_metadata.AdditionalFiles.Link", out var link) && !string.IsNullOrWhiteSpace(link))
            {
                relative = link;
            }
            else if ((provider.GlobalOptions.TryGetValue("build_property.MSBuildProjectDirectory", out var dir)
                      || provider.GlobalOptions.TryGetValue("build_property.projectdir", out dir))
                     && !string.IsNullOrWhiteSpace(dir))
            {
                var full = file.Path.Replace('\\', '/');
                var root = dir!.Replace('\\', '/').TrimEnd('/') + "/";
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    relative = full.Substring(root.Length);
                }
            }

            if (relative is null)
            {
                var full = file.Path.Replace('\\', '/');
                var themes = full.LastIndexOf("/themes/", StringComparison.OrdinalIgnoreCase);
                relative = themes >= 0 ? full.Substring(themes + 1) : full.Substring(full.LastIndexOf('/') + 1);
            }

            return relative.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        }

        /// <summary>
        /// A ResourceDictionary file without x:Class: generate a ResourceDictionary subclass that builds its content in code, and
        /// register it with <c>System.Windows.Markup.XamlSourceGeneratedResources</c> under its resource path. WPF's theme lookup
        /// (SystemResources: themes/generic.xaml, themes/&lt;theme&gt;.xaml) asks that registry before it looks for BAML, so a
        /// control library compiled by the generator supplies its default styles without BAML or System.Xaml at run time.
        /// </summary>
        // The scopes and the StaticResource lookup of a generated dictionary class (a loose one, or an x:Class one).
        private static void AppendDictionaryFindResource(StringBuilder sb)
        {
            sb.AppendLine("        // The dictionaries of Style/template/element .Resources being built, innermost last (see EmitResourceChildren).");
            sb.AppendLine("        private readonly global::System.Collections.Generic.List<global::System.Windows.ResourceDictionary> __scopes = new global::System.Collections.Generic.List<global::System.Windows.ResourceDictionary>();");
            sb.AppendLine();
            sb.AppendLine("        // StaticResource inside the dictionary: the .Resources being built, then what this dictionary already holds, else the application's resources.");
            sb.AppendLine("        private object FindResource(object key)");
            sb.AppendLine("        {");
            sb.AppendLine("            for (var i = __scopes.Count - 1; i >= 0; i--) if (__scopes[i].Contains(key)) return global::System.Windows.Markup.XamlSourceGeneratedResources.ResolveEntry(__scopes[i][key], this);");
            sb.AppendLine("            if (this.Contains(key) && !global::System.Windows.Markup.XamlSourceGeneratedResources.IsEntryBeingCreated(this, key)) return global::System.Windows.Markup.XamlSourceGeneratedResources.ResolveEntry(this[key], this);");
            sb.AppendLine("            var app = global::System.Windows.Application.Current?.TryFindResource(key);");
            sb.AppendLine("            return app ?? throw new global::System.Windows.ResourceReferenceKeyNotFoundException(\"Cannot find resource named '\" + key + \"'.\", key);");
            sb.AppendLine("        }");
        }

        private static void GenerateLooseResourceDictionary(SourceProductionContext spc, XElement root, string resourcePath, string sourcePath, string? assemblyName)
        {
            var defaultNs = root.GetDefaultNamespace().NamespaceName;
            if (string.IsNullOrEmpty(defaultNs))
            {
                defaultNs = PresentationNamespace;
            }

            s_context!.LooseDictionary = true;
            var className = "__XsgResourceDictionary_" + Regex.Replace(resourcePath, "[^A-Za-z0-9_]", "_");
            var body = new StringBuilder();
            var localId = 0;
            GenerateRootElement(body, root, defaultNs, sourcePath, 12, ref localId);
            // Generated element code can call the (non-existent) static FrameworkElement.FindResource; here it means this dictionary.
            var bodyText = body.ToString().Replace("global::System.Windows.FrameworkElement.FindResource(", "this.FindResource(");

            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated by LibreWPF.Xaml.SourceGenerator />");
            sb.AppendLine("#nullable enable");
            sb.AppendLine("#pragma warning disable CA2255 // module initializer in a library: it only registers a factory");
            sb.AppendLine("namespace LibreWPF.Xaml.Generated");
            sb.AppendLine("{");
            sb.AppendLine($"    internal sealed partial class {className} : global::System.Windows.ResourceDictionary");
            sb.AppendLine("    {");
            sb.AppendLine($"        internal const string ResourcePath = \"{EscapeString(resourcePath)}\";");
            sb.AppendLine();
            sb.AppendLine($"        public {className}()");
            sb.AppendLine("        {");
            sb.AppendLine("            InitializeComponent();");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
            sb.AppendLine("        internal static void __XsgRegister()");
            sb.AppendLine("        {");
            var registerAs = assemblyName is null ? $"typeof({className}).Assembly" : $"\"{EscapeString(assemblyName)}\"";
            sb.AppendLine($"            global::System.Windows.Markup.XamlSourceGeneratedResources.RegisterDictionary({registerAs}, ResourcePath, static () => new {className}());");
            sb.AppendLine("        }");
            sb.AppendLine();
            AppendDictionaryFindResource(sb);
            sb.AppendLine();
            sb.AppendLine("        private void InitializeComponent()");
            sb.AppendLine("        {");
            sb.Append(bodyText);
            sb.AppendLine("        }");
            if (s_context.LazyMethods.Length > 0)
            {
                // The entries are LazyEntry markers that ResourceDictionary creates on first use (see the one method per entry below).
                sb.AppendLine();
                sb.Append(s_context.LazyMethods.ToString().Replace("global::System.Windows.FrameworkElement.FindResource(", "this.FindResource("));
            }
            AppendCompiledPropertyHelperIfUsed(sb);
            AppendDictionaryLoaderIfUsed(sb);
            sb.AppendLine("    }");
            sb.AppendLine("}");

            if (IsVisualBasic)
            {
                AddVisualBasicSource(spc, className, sb.ToString(), sourcePath);
                return;
            }
            spc.AddSource(className + ".g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
        }

        /// <summary>
        /// Children of a root ResourceDictionary (<c>this</c>): merged dictionaries and keyed (or implicitly type-keyed) resources.
        /// </summary>
        // A top-level resource styling (TargetType / DataType) or keyed by ({x:Type}) a type named in LibreWpfXsgExcludeTargetTypes.
        private static bool IsExcludedResource(XElement child, string defaultNs)
        {
            var list = s_context?.Features.ExcludedTargetTypes;
            if (string.IsNullOrEmpty(list))
            {
                return false;
            }

            var excluded = new HashSet<string>(list!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()), StringComparer.Ordinal);
            var written = child.Attribute("TargetType")?.Value ?? child.Attribute("DataType")?.Value;
            if (written is null && child.Attribute(XName.Get("Key", XamlNamespace))?.Value is { } key && key.TrimStart().StartsWith("{x:Type", StringComparison.Ordinal))
            {
                written = key;
            }
            if (written is null)
            {
                return false;
            }

            var simple = StripXType(written);
            var colon = simple.LastIndexOf(':');
            simple = colon >= 0 ? simple.Substring(colon + 1) : simple;
            var full = ResolveTypeNameInScope(StripXType(written), child, defaultNs);
            if (!excluded.Contains(simple) && !excluded.Contains(full))
            {
                return false;
            }

            if (s_context is not null)
            {
                Report(s_context, s_excluded, child, simple);
            }
            return true;
        }

        private static void GenerateRootDictionaryContent(StringBuilder sb, XElement el, string defaultNs, string sourcePath, int indent, ref int localId)
        {
            var pad = new string(' ', indent);
            foreach (var child in el.Elements())
            {
                if (child.Name.LocalName.EndsWith(".MergedDictionaries", StringComparison.Ordinal))
                {
                    foreach (var md in child.Elements())
                    {
                        var mdVar = GenerateElement(sb, md, defaultNs, sourcePath, indent, ref localId);
                        sb.AppendLine($"{pad}this.MergedDictionaries.Add({mdVar});");
                    }
                    continue;
                }
                if (child.Name.LocalName.Contains("."))
                {
                    ReportNotGenerated(child, child.Name.LocalName);
                    continue;
                }

                if (IsExcludedResource(child, defaultNs))
                {
                    continue;
                }

                if (s_context is { DictionaryScopes: true, Features.LazyDictionaries: true }
                    && ((child.Attribute(XName.Get("Key", XamlNamespace)) ?? child.Attribute("Key")) is not null || (child.Attribute("TargetType") ?? child.Attribute("DataType")) is not null))
                {
                    // One method per entry: JIT-compiled only when the entry is asked for (a LazyEntry that ResourceDictionary creates on first use).
                    var method = $"__Create_{++localId}";
                    var methodBody = new StringBuilder();
                    // x:Shared="false": the entry is created again for every lookup (the dictionary does not cache it), as in WPF.
                    var shared = !string.Equals((child.Attribute(XName.Get("Shared", XamlNamespace)))?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
                    s_lazyEntry = child;
                    string created;
                    try { created = GenerateElement(methodBody, child, defaultNs, sourcePath, 12, ref localId); }
                    finally { s_lazyEntry = null; }
                    s_context.LazyMethods.AppendLine($"        private object {method}()");
                    s_context.LazyMethods.AppendLine("        {");
                    s_context.LazyMethods.Append(methodBody);
                    // A markup extension written as a resource (<x:StaticExtension x:Key=.../>) holds what it provides.
                    if (TypeSymbol(ResolveTypeName(child, defaultNs)) is { } lazyExtension && DerivesFrom(lazyExtension, "System.Windows.Markup.MarkupExtension"))
                    {
                        s_context.UsesMarkupExtensions = true;
                        created = $"__XsgProvideValue({created})";
                    }
                    s_context.LazyMethods.AppendLine($"            return {created};");
                    s_context.LazyMethods.AppendLine("        }");
                    s_context.LazyMethods.AppendLine();
                    EmitKeyedResource(sb, "this", child, $"new global::System.Windows.Markup.XamlSourceGeneratedResources.LazyEntry({method}, {(shared ? "true" : "false")})", defaultNs, pad);
                    continue;
                }

                var cVar = GenerateElement(sb, child, defaultNs, sourcePath, indent, ref localId);
                EmitKeyedResource(sb, "this", child, cVar, defaultNs, pad);
            }
        }

        private static string ResolveTypeNameInScope(string text, XElement scope, string defaultNs)
        {
            var colon = text.IndexOf(':');
            if (colon > 0)
            {
                var ns = scope.GetNamespaceOfPrefix(text.Substring(0, colon))?.NamespaceName;
                var local = text.Substring(colon + 1);
                if (ns is not null && ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
                {
                    var clrNs = ns.Substring("clr-namespace:".Length);
                    var semi = clrNs.IndexOf(';');
                    if (semi >= 0) clrNs = clrNs.Substring(0, semi);
                    // An empty CLR namespace is the global namespace: no leading dot.
                    return clrNs.Length == 0 ? local : clrNs + "." + local;
                }
                if (ns is not null && ResolveXmlnsDefinitionType(ns, local) is { } mapped)
                {
                    return mapped;
                }
                return ResolveTypeNameFromName(local, defaultNs) ?? local;
            }
            return ResolveTypeNameFromName(text, defaultNs) ?? text;
        }
    }
}
