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
