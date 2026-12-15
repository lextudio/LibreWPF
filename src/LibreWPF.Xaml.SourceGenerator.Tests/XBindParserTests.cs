using Antlr4.Runtime;
using Xunit;

namespace LibreWPF.Xaml.SourceGenerator.Tests;

/// <summary>
/// The WinUI BindingPath grammar (Microsoft's ANTLR parser, compiled into the generator) accepts the {x:Bind} path forms
/// and rejects malformed ones. See Documentation/XamlSourceGeneratorXBindPlan.md.
/// </summary>
public sealed class XBindParserTests
{
    private static int SyntaxErrors(string path)
    {
        var listener = new CountingListener();
        var lexer = new BindingPathLexer(new AntlrInputStream(path));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(listener);
        var parser = new BindingPathParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        parser.AddErrorListener(listener);
        parser.program();
        return listener.Count;
    }

    [Theory]
    [InlineData("Title")]
    [InlineData("Person.Name")]
    [InlineData("Items[0]")]
    [InlineData("Map['key']")]
    [InlineData("Items[0].Title")]
    [InlineData("(local:Base)Item.Name")]
    [InlineData("((x:String)Item.Name)")]
    [InlineData("Item.(local:Attached.Value)")]
    [InlineData("sys:DateTime.Today")]
    [InlineData("Format(Name, 3, 'a', x:True, x:Null)")]
    [InlineData("local:Util.Join(First, Last)")]
    [InlineData("Vm.Compute(Value)")]
    public void ValidPaths_Parse(string path) => Assert.Equal(0, SyntaxErrors(path));

    [Theory]
    [InlineData("A..B")]
    [InlineData("A.")]
    [InlineData("Items[")]
    [InlineData("A]")]
    [InlineData("1Name")]
    public void MalformedPaths_AreRejected(string path) => Assert.NotEqual(0, SyntaxErrors(path));

    private sealed class CountingListener : IAntlrErrorListener<IToken>, IAntlrErrorListener<int>
    {
        public int Count { get; private set; }

        public void SyntaxError(IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e) => Count++;

        public void SyntaxError(IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e) => Count++;
    }
}
