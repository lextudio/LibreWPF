// Licensed to the .NET Foundation under one or more agreements.
// {x:Bind} paths: syntax check with Microsoft's WinUI BindingPath grammar (compiled in; see Documentation/XamlSourceGeneratorXBindPlan.md).

using System.Collections.Generic;
using Antlr4.Runtime;
using Antlr4.Runtime.Tree;

namespace LibreWPF.Xaml.SourceGenerator
{
    internal static class XBindPath
    {
        /// <summary>True when <paramref name="path"/> is a well-formed WinUI binding path; otherwise the first syntax error.</summary>
        public static bool TryParse(string path, out string error)
        {
            var listener = new FirstError();
            var lexer = new BindingPathLexer(new AntlrInputStream(path));
            lexer.RemoveErrorListeners();
            lexer.AddErrorListener(listener);
            var parser = new BindingPathParser(new CommonTokenStream(lexer));
            parser.RemoveErrorListeners();
            parser.AddErrorListener(listener);
            parser.program();
            error = listener.Message ?? string.Empty;
            return listener.Message is null;
        }

        /// <summary>
        /// The steps of a path in the order they apply: <c>Name</c>, <c>(Owner.Property)</c> (an attached property), <c>[0]</c> / <c>['key']</c>
        /// (an indexer) and <c>\u0002Type</c> (a cast of the value so far). Null, with the reason, for a form that is not generated yet
        /// (function calls, static members) or that cannot be a path (a cast that begins with an attached property).
        /// </summary>
        public static List<string>? TryGetSteps(string path, out string error)
        {
            var lexer = new BindingPathLexer(new AntlrInputStream(path));
            lexer.RemoveErrorListeners();
            var parser = new BindingPathParser(new CommonTokenStream(lexer));
            parser.RemoveErrorListeners();
            var program = parser.program();
            var steps = new List<string>();
            error = Collect(program.path(), steps) ?? string.Empty;
            return error.Length == 0 ? steps : null;
        }

        /// <summary>One argument of a function bind: a path, or a literal (<c>x:True</c>, a number, a quoted string, <c>x:Null</c>).</summary>
        internal sealed class Argument
        {
            public Argument(string kind, string text) { Kind = kind; Text = text; }

            /// <summary>"path", "bool", "number", "string" (Text is unquoted) or "null".</summary>
            public string Kind { get; }
            public string Text { get; }
        }

        /// <summary>A function bind: <c>Method(args)</c> on the source, <c>Path.Method(args)</c> on a value, or <c>ns:Type.Method(args)</c> static.</summary>
        internal sealed class Call
        {
            public Call(string? staticType, string? receiver, string method, List<Argument> arguments)
            {
                StaticType = staticType; Receiver = receiver; Method = method; Arguments = arguments;
            }

            public string? StaticType { get; }
            public string? Receiver { get; }
            public string Method { get; }
            public List<Argument> Arguments { get; }
        }

        /// <summary>The function call a path is, or null when it is not one (or an argument is itself a call, which is not generated).</summary>
        public static Call? TryGetCall(string path)
        {
            var lexer = new BindingPathLexer(new AntlrInputStream(path));
            lexer.RemoveErrorListeners();
            var parser = new BindingPathParser(new CommonTokenStream(lexer));
            parser.RemoveErrorListeners();
            var root = parser.program().path();
            BindingPathParser.FunctionContext? function;
            string? staticType = null;
            string? receiver = null;
            switch (root)
            {
                case BindingPathParser.PathFunctionContext plain:
                    function = plain.function();
                    break;
                case BindingPathParser.PathPathToFunctionContext onValue:
                    function = onValue.function();
                    receiver = onValue.path().GetText();
                    break;
                case BindingPathParser.PathStaticFuctionContext onType:
                    function = onType.function();
                    staticType = onType.static_type().GetText();
                    break;
                default:
                    return null;
            }

            var arguments = new List<Argument>();
            foreach (var parameter in function.function_param())
            {
                switch (parameter)
                {
                    case BindingPathParser.FunctionParamPathContext value:
                        arguments.Add(new Argument("path", value.path().GetText()));
                        break;
                    case BindingPathParser.FunctionParamBoolContext flag:
                        arguments.Add(new Argument("bool", flag.boolean_value().TRUE() is not null ? "true" : "false"));
                        break;
                    case BindingPathParser.FunctionParamNumberContext number:
                        arguments.Add(new Argument("number", number.decimal_value().GetText()));
                        break;
                    case BindingPathParser.FunctionParamStringContext text:
                        var quoted = text.QuotedString().GetText();
                        arguments.Add(new Argument("string", quoted.Substring(1, quoted.Length - 2).Replace("^\"", "\"").Replace("^'", "'")));
                        break;
                    case BindingPathParser.FunctionParamNullValueContext:
                        arguments.Add(new Argument("null", "null"));
                        break;
                    default:
                        return null;
                }
            }
            return new Call(staticType, receiver, function.IDENTIFIER().GetText(), arguments);
        }

        /// <summary>The marker that starts a cast step.</summary>
        public const char CastMarker = '\u0002';

        private static string? Collect(BindingPathParser.PathContext? node, List<string> steps)
        {
            switch (node)
            {
                case BindingPathParser.PathIdentifierContext identifier:
                    steps.Add(identifier.IDENTIFIER().GetText());
                    return null;
                case BindingPathParser.PathDotIdentifierContext dotted:
                    var error = Collect(dotted.path(), steps);
                    steps.Add(dotted.IDENTIFIER().GetText());
                    return error;
                case BindingPathParser.PathIndexerContext indexer:
                    error = Collect(indexer.path(), steps);
                    steps.Add("[" + indexer.Digits().GetText() + "]");
                    return error;
                case BindingPathParser.PathStringIndexerContext text:
                    error = Collect(text.path(), steps);
                    steps.Add("[" + text.QuotedString().GetText() + "]");
                    return error;
                case BindingPathParser.PathDotAttachedContext attached:
                    error = Collect(attached.path(), steps);
                    steps.Add(AttachedText(attached.attached_expr()));
                    return error;
                case BindingPathParser.PathCastContext cast:
                    steps.Add(CastMarker + CastType(cast.cast_expr()));
                    return null;
                case BindingPathParser.PathCastPathContext castPath:
                    error = Collect(castPath.path(), steps);
                    steps.Add(CastMarker + CastType(castPath.cast_expr()));
                    return error;
                case BindingPathParser.PathCastPathParenContext paren:
                    error = Collect(paren.path(), steps);
                    steps.Add(CastMarker + CastType(paren.cast_expr()));
                    return error;
                case BindingPathParser.PathCastInvalidContext:
                    return "a path cannot begin with an attached property; cast the source first, (local:Owner)Path";
                default:
                    return "function calls and static members are not generated yet";
            }
        }

        private static string CastType(BindingPathParser.Cast_exprContext cast) =>
            cast.static_type() is { } type ? type.namespace_qualifier().GetText() + type.IDENTIFIER().GetText() : cast.IDENTIFIER().GetText();

        private static string AttachedText(BindingPathParser.Attached_exprContext attached)
        {
            var names = attached.IDENTIFIER();
            return attached.static_type() is { } type
                ? "(" + type.namespace_qualifier().GetText() + type.IDENTIFIER().GetText() + "." + names[0].GetText() + ")"
                : "(" + names[0].GetText() + "." + names[1].GetText() + ")";
        }

        private sealed class FirstError : IAntlrErrorListener<IToken>, IAntlrErrorListener<int>
        {
            public string? Message { get; private set; }

            public void SyntaxError(IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e) =>
                Message ??= $"{msg} (column {charPositionInLine + 1})";

            public void SyntaxError(IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e) =>
                Message ??= $"{msg} (column {charPositionInLine + 1})";
        }
    }
}
