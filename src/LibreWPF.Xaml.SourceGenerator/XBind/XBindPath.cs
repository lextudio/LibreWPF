// Licensed to the .NET Foundation under one or more agreements.
// {x:Bind} paths: syntax check with Microsoft's WinUI BindingPath grammar (compiled in; see Documentation/XamlSourceGeneratorXBindPlan.md).

using Antlr4.Runtime;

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
